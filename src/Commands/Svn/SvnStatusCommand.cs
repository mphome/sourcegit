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

            // With history of another path: all of a moved or copied folder.
            var copied = new HashSet<Models.SvnChange>();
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
                var isCopied = (string)status.Attribute("copied") == "true";
                if (!isConflicted && item is "normal" or "none" or "" && props is "normal" or "none" or "" &&
                    !(isCopied && changelist != null))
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
                    Props = props,
                    Revision = (string)status.Attribute("revision") ?? "",
                    IsCopied = isCopied,
                    MovedTo = movedTo,
                    MovedFrom = movedFrom,
                    IsDirectory = isDirectory(path) || parents.Contains(path) || (movedTo.Length > 0 && isDirectory(movedTo)),
                    WorkTree = isConflicted ? Models.ChangeState.Conflicted : GetState(item, movedFrom, movedTo),
                    StatusText = GetStatusText(item, props, isTreeConflicted, movedFrom, movedTo),
                };

                if (item == "added" && movedFrom.Length > 0)
                    change.OriginalPath = movedFrom;

                changes.Add(change);
                if (isCopied)
                    copied.Add(change);
            }

            DescribeMoves(changes, copied);
            return new Models.SvnStatus(changes, unchanged);
        }

        private static string Normalize(string path)
        {
            return string.IsNullOrEmpty(path) ? "" : path.Replace('\\', '/').TrimEnd('/');
        }

        /// <summary>What an entry tells only together with the others.</summary>
        private static void DescribeMoves(List<Models.SvnChange> changes, HashSet<Models.SvnChange> copied)
        {
            var byPath = new Dictionary<string, Models.SvnChange>(StringComparer.Ordinal);
            foreach (var change in changes)
                byPath[change.Path] = change;

            foreach (var change in changes)
            {
                if (change.IsConflicted)
                    continue;

                if (change.Item == "normal" && change.StatusText == "normal" && copied.Contains(change))
                {
                    // A file of a changelist inside a moved or copied folder.
                    var root = FindParent(byPath, change.Path, x => x.MovedFrom.Length > 0 || x.Item is "added" or "replaced");
                    if (root is { MovedFrom.Length: > 0 })
                    {
                        change.WorkTree = Models.ChangeState.Renamed;
                        change.OriginalPath = root.MovedFrom + change.Path.Substring(root.Path.Length);
                        change.StatusText = $"moved with its folder from {root.MovedFrom}";
                    }
                    else
                    {
                        change.WorkTree = Models.ChangeState.Added;
                        change.StatusText = "added with its copied folder";
                    }
                }
                else if (change.Item == "deleted" && change.MovedTo.Length == 0 && !copied.Contains(change))
                {
                    if (FindParent(byPath, change.Path, x => x.MovedTo.Length > 0) is { } folder)
                    {
                        change.WorkTree = Models.ChangeState.Renamed;
                        change.StatusText = $"deleted, its folder moved to {folder.MovedTo}";
                    }
                }

                // Sides of a moved file in two changelists: each tells about the other.
                if (change.IsDirectory || change.Changelist == null)
                    continue;

                foreach (var path in new[] { change.MovedTo, change.MovedFrom })
                {
                    if (byPath.TryGetValue(path, out var other) && other.Changelist != null && other.Changelist != change.Changelist)
                        change.StatusText += $" (the other side is in changelist '{other.Changelist}')";
                }
            }
        }

        /// <summary>The nearest listed folder above `path` which matches, or null.</summary>
        private static Models.SvnChange FindParent(Dictionary<string, Models.SvnChange> byPath, string path, Predicate<Models.SvnChange> match)
        {
            for (var sep = path.LastIndexOf('/'); sep > 0; sep = path.LastIndexOf('/', sep - 1))
            {
                if (byPath.TryGetValue(path.Substring(0, sep), out var parent) && match(parent))
                    return parent;
            }

            return null;
        }

        /// <summary>Both sides of a move are shown as renamed.</summary>
        private static Models.ChangeState GetState(string item, string movedFrom, string movedTo)
        {
            if (movedFrom.Length > 0 && item is "added" or "replaced" || movedTo.Length > 0 && item is "deleted")
                return Models.ChangeState.Renamed;

            return item switch
            {
                "added" => Models.ChangeState.Added,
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
