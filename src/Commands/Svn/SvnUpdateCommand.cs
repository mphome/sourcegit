using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SourceGit.Commands
{
    /// <summary>`svn update` of the whole working copy and the look at the server before it.</summary>
    public static partial class SvnUpdateCommand
    {
        public static List<string> GetStatusArguments()
        {
            return ["status", "-u", "--xml", "--non-interactive", "--ignore-externals"];
        }

        /// <summary>Always to HEAD: an older revision would bring back the old content of files committed here.</summary>
        public static List<string> GetArguments()
        {
            return ["update", "--non-interactive", "--accept", "postpone", "--ignore-externals", "--", "."];
        }

        /// <summary>
        ///     Parses the server side of `svn status -u --xml`. `isDirectory` tells whether a relative path is a
        ///     folder on disk; the others are recognized by the entries inside them.
        /// </summary>
        public static Models.SvnIncoming ParseIncoming(byte[] xml, Func<string, bool> isDirectory)
        {
            var target = SvnXml.Load(xml, "status", "status -u");

            // Files of changelists are listed in separate `changelist` elements.
            var entries = target.Elements().SelectMany(x => x.Elements("entry")).ToList();
            var parents = new HashSet<string>(StringComparer.Ordinal) { "." };
            foreach (var entry in entries)
            {
                var path = Normalize(entry.Attribute("path")?.Value);
                for (var sep = path.LastIndexOf('/'); sep > 0; sep = path.LastIndexOf('/', sep - 1))
                    parents.Add(path.Substring(0, sep));
            }

            var changes = new List<Models.SvnIncomingChange>();
            var missing = new List<string>();
            foreach (var entry in entries)
            {
                var path = Normalize(entry.Attribute("path")?.Value);
                if (path.Length == 0)
                    continue;

                var local = entry.Element("wc-status");
                var localItem = local?.Attribute("item")?.Value ?? "";

                // -1: added here and then removed from disk, the server has nothing to restore it from.
                if (localItem == "missing" && local.Attribute("revision")?.Value != "-1")
                    missing.Add(path);

                var repos = entry.Element("repos-status");
                var item = repos?.Attribute("item")?.Value ?? "none";
                var props = repos?.Attribute("props")?.Value ?? "none";

                // E.g. only a lock.
                if (item is "none" or "normal" or "" && props is "none" or "normal" or "")
                    continue;

                // A folder is `modified` when something inside it changes: that is listed on its own.
                var isDir = parents.Contains(path) || isDirectory(path);
                if (isDir && item == "modified" && props is "none" or "normal" or "")
                    continue;

                changes.Add(new Models.SvnIncomingChange(path, item, props, localItem, isDir));
            }

            var head = SvnXml.Number(target.Element("target")?.Element("against")?.Attribute("revision")?.Value);
            return new Models.SvnIncoming(head, changes, missing);
        }

        /// <summary>What to do after a failed update, or an empty string.</summary>
        public static string GetHint(string error)
        {
            if (BusyFile().IsMatch(error))
                return "A file is open in another program. Close that program and update again.";

            if (LockedCopy().IsMatch(error))
                return "The working copy is locked. Make sure that no other SVN command is running, then run Cleanup in TortoiseSVN.";

            if (MissingBranch().IsMatch(error))
                return "The folder of this working copy is not in the repository anymore.";

            return "";
        }

        private static string Normalize(string path)
        {
            return string.IsNullOrEmpty(path) ? "" : path.Replace('\\', '/').TrimEnd('/');
        }

        [GeneratedRegex(@"\bE(720005|720032|720033):")]
        private static partial Regex BusyFile();

        [GeneratedRegex(@"\bE(155004|155037):")]
        private static partial Regex LockedCopy();

        [GeneratedRegex(@"\bE160005:")]
        private static partial Regex MissingBranch();
    }
}
