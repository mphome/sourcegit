using System;
using System.Collections.Generic;

namespace SourceGit.Models
{
    public enum SvnChangeGroupKind
    {
        Changelist,
        NoChangelist,
        Unversioned,
    }

    public class SvnChangeGroup
    {
        public SvnChangeGroupKind Kind { get; }
        public string Name { get; }
        public List<Change> Changes { get; } = [];

        /// <summary>Files of the changelist without changes.</summary>
        public List<string> Unchanged { get; } = [];

        public bool IsChangelist => Kind == SvnChangeGroupKind.Changelist;
        public bool HasUnchanged => Unchanged.Count > 0;
        public string UnchangedText => $"Unchanged files: {Unchanged.Count}";

        /// <summary>For a tooltip: the first paths of the unchanged files.</summary>
        public string UnchangedPaths => Unchanged.Count <= MaxShownPaths
            ? string.Join('\n', Unchanged)
            : $"{string.Join('\n', Unchanged.GetRange(0, MaxShownPaths))}\n... and {Unchanged.Count - MaxShownPaths} more";

        private const int MaxShownPaths = 30;

        public SvnChangeGroup(SvnChangeGroupKind kind, string name)
        {
            Kind = kind;
            Name = name;
        }

        /// <summary>
        ///     Changelists by name, then `No changelist`, then `Unversioned`. Empty groups are omitted; a changelist
        ///     with unchanged files only is not empty.
        ///     A structural directory without a changelist is shown in every changelist that has files
        ///     inside it (or inside the other side of its move) instead of `No changelist`. A side of a moved file
        ///     without a changelist is shown in the changelist of the other side. What is shown so does not belong
        ///     to the changelist: its `Changelist` stays null.
        /// </summary>
        public static List<SvnChangeGroup> Build(IReadOnlyList<SvnChange> changes, IReadOnlyList<SvnChange> unchanged = null)
        {
            var changelists = new Dictionary<string, SvnChangeGroup>(StringComparer.Ordinal);
            foreach (var change in changes)
            {
                if (change.Changelist == null || change.IsDirectory)
                    continue;

                if (!changelists.TryGetValue(change.Changelist, out var group))
                {
                    group = new SvnChangeGroup(SvnChangeGroupKind.Changelist, change.Changelist);
                    changelists.Add(change.Changelist, group);
                }

                group.Changes.Add(change);
            }

            var moved = new Dictionary<string, SvnChange>(StringComparer.Ordinal);
            foreach (var change in changes)
            {
                if (!change.IsDirectory && change.Changelist != null && (change.MovedTo.Length > 0 || change.MovedFrom.Length > 0))
                    moved[change.Path] = change;
            }

            var noChangelist = new SvnChangeGroup(SvnChangeGroupKind.NoChangelist, "No changelist");
            var unversioned = new SvnChangeGroup(SvnChangeGroupKind.Unversioned, "Unversioned");

            foreach (var change in changes)
            {
                if (change.Changelist != null)
                {
                    // Directories cannot normally be in a changelist, but never hide one that is.
                    if (change.IsDirectory)
                    {
                        if (!changelists.TryGetValue(change.Changelist, out var own))
                        {
                            own = new SvnChangeGroup(SvnChangeGroupKind.Changelist, change.Changelist);
                            changelists.Add(change.Changelist, own);
                        }

                        own.Changes.Add(change);
                    }

                    continue;
                }

                if (change.Item == "unversioned" && !change.IsTreeConflicted)
                {
                    unversioned.Changes.Add(change);
                    continue;
                }

                var projected = false;
                if (change.IsDirectory && change.IsStructural)
                {
                    foreach (var group in changelists.Values)
                    {
                        if (ContainsFileOf(change, group))
                        {
                            group.Changes.Add(change);
                            projected = true;
                        }
                    }
                }
                else if (!change.IsDirectory)
                {
                    foreach (var path in new[] { change.MovedTo, change.MovedFrom })
                    {
                        if (moved.TryGetValue(path, out var other) && !changelists[other.Changelist].Changes.Contains(change))
                        {
                            changelists[other.Changelist].Changes.Add(change);
                            projected = true;
                        }
                    }
                }

                if (!projected)
                    noChangelist.Changes.Add(change);
            }

            // After the folders are placed: they follow the changed files.
            foreach (var file in unchanged ?? [])
            {
                if (!changelists.TryGetValue(file.Changelist, out var group))
                {
                    group = new SvnChangeGroup(SvnChangeGroupKind.Changelist, file.Changelist);
                    changelists.Add(file.Changelist, group);
                }

                group.Unchanged.Add(file.Path);
            }

            var groups = new List<SvnChangeGroup>(changelists.Values);
            groups.Sort((l, r) => NumericSort.Compare(l.Name, r.Name));

            if (noChangelist.Changes.Count > 0)
                groups.Add(noChangelist);
            if (unversioned.Changes.Count > 0)
                groups.Add(unversioned);

            foreach (var group in groups)
            {
                group.Changes.Sort((l, r) => NumericSort.Compare(l.Path, r.Path));
                group.Unchanged.Sort(NumericSort.Compare);
            }

            return groups;
        }

        private static bool ContainsFileOf(SvnChange directory, SvnChangeGroup group)
        {
            foreach (var change in group.Changes)
            {
                // Only the own files of the changelist, not the ones shown next to them.
                if (change is SvnChange { IsDirectory: false } file && file.Changelist == group.Name &&
                    (IsInside(file.Path, directory.Path) || IsInside(file.Path, directory.MovedTo) || IsInside(file.Path, directory.MovedFrom)))
                    return true;
            }

            return false;
        }

        private static bool IsInside(string path, string parent)
        {
            return parent.Length > 0 &&
                path.Length > parent.Length &&
                path[parent.Length] == '/' &&
                path.StartsWith(parent, StringComparison.Ordinal);
        }
    }
}
