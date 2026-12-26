using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace SourceGit.Commands
{
    public static class SvnStatusCommand
    {
        public static async Task<Models.SvnStatus> GetResultAsync(SvnRunner run, string root, CancellationToken token)
        {
            List<string> args = ["status", "--xml", "--non-interactive", "--ignore-externals"];
            var output = await run(args, token).ConfigureAwait(false);
            return ParseStatus(output, path => Directory.Exists(Path.Combine(root, path)));
        }

        /// <summary>The changes only, see `ParseStatus`.</summary>
        public static List<Models.SvnChange> Parse(byte[] xml, Func<string, bool> isDirectory)
        {
            return ParseStatus(xml, isDirectory).Changes;
        }

        /// <summary>
        ///     Parses `svn status --xml`. `isDirectory` tells whether a relative path is a folder on disk;
        ///     a deleted or missing folder is recognized by its nested entries or its move destination.
        /// </summary>
        public static Models.SvnStatus ParseStatus(byte[] xml, Func<string, bool> isDirectory)
        {
            XDocument doc;
            try
            {
                using var stream = new MemoryStream(xml);
                doc = XDocument.Load(stream);
            }
            catch (XmlException e)
            {
                throw new SvnException($"Invalid XML from `svn status`: {e.Message}", e);
            }

            if (doc.Root?.Name != "status")
                throw new SvnException("Unexpected XML from `svn status`.");

            // Entries of files in a changelist are listed in separate `changelist` elements.
            var entries = new List<(XElement Entry, string Changelist)>();
            foreach (var container in doc.Root.Elements())
            {
                var changelist = container.Name == "changelist" ? (string)container.Attribute("name") : null;
                foreach (var entry in container.Elements("entry"))
                    entries.Add((entry, changelist));
            }

            var parents = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (entry, _) in entries)
            {
                var path = Normalize((string)entry.Attribute("path"));
                for (var sep = path.LastIndexOf('/'); sep > 0; sep = path.LastIndexOf('/', sep - 1))
                    parents.Add(path.Substring(0, sep));
            }

            var changes = new List<Models.SvnChange>();
            var unchanged = new List<Models.SvnChange>();
            foreach (var (entry, changelist) in entries)
            {
                var status = entry.Element("wc-status");
                var path = Normalize((string)entry.Attribute("path"));
                if (status == null || path.Length == 0)
                    continue;

                var item = (string)status.Attribute("item") ?? "";
                var props = (string)status.Attribute("props") ?? "";
                var isTreeConflicted = (string)status.Attribute("tree-conflicted") == "true";
                var isConflicted = isTreeConflicted || item == "conflicted" || props == "conflicted";
                if (item is "ignored" or "external")
                    continue;
                if (!isConflicted && item is "normal" or "none" or "" && props is "normal" or "none" or "")
                {
                    // Not a change, but it keeps its changelist alive, e.g. after `svn revert`.
                    if (changelist != null)
                        unchanged.Add(new Models.SvnChange { Path = path, Item = "normal", Changelist = changelist });

                    continue;
                }

                var movedFrom = Normalize((string)status.Attribute("moved-from"));
                var movedTo = Normalize((string)status.Attribute("moved-to"));
                var change = new Models.SvnChange
                {
                    Path = path,
                    Item = item,
                    Changelist = changelist,
                    IsTreeConflicted = isTreeConflicted,
                    MovedTo = movedTo,
                    IsDirectory = isDirectory(path) || parents.Contains(path) || (movedTo.Length > 0 && isDirectory(movedTo)),
                    WorkTree = isConflicted ? Models.ChangeState.Conflicted : GetState(item, movedFrom),
                    StatusText = GetStatusText(item, props, isTreeConflicted, movedFrom, movedTo),
                };

                if (item == "added" && movedFrom.Length > 0)
                    change.OriginalPath = movedFrom;

                changes.Add(change);
            }

            return new Models.SvnStatus(changes, unchanged);
        }

        private static string Normalize(string path)
        {
            return string.IsNullOrEmpty(path) ? "" : path.Replace('\\', '/').TrimEnd('/');
        }

        private static Models.ChangeState GetState(string item, string movedFrom)
        {
            return item switch
            {
                "added" => movedFrom.Length > 0 ? Models.ChangeState.Renamed : Models.ChangeState.Added,
                "deleted" or "missing" or "incomplete" => Models.ChangeState.Deleted,
                "unversioned" => Models.ChangeState.Untracked,
                "obstructed" => Models.ChangeState.TypeChanged,
                _ => Models.ChangeState.Modified,
            };
        }

        private static string GetStatusText(string item, string props, bool isTreeConflicted, string movedFrom, string movedTo)
        {
            if (isTreeConflicted)
                return "tree conflict";
            if (item == "conflicted")
                return "conflicted";
            if (props == "conflicted")
                return "property conflict";
            if (item is "normal" or "none" && props == "modified")
                return "properties only";
            if (movedFrom.Length > 0)
                return $"{item}, moved from {movedFrom}";
            if (movedTo.Length > 0)
                return $"{item}, moved to {movedTo}";
            return props == "modified" ? $"{item}, properties modified" : item;
        }
    }
}
