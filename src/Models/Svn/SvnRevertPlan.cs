using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SourceGit.Models
{
    /// <summary>One entry of the revert dialog. `Note`: why the plan added it, empty for a selected one.</summary>
    public record SvnRevertRow(SvnChange Change, string Effect, string Note = "");

    /// <summary>An entry which stays as it is, with the reason.</summary>
    public record SvnRevertBlock(string Path, string Reason);

    /// <summary>
    ///     The targets of `svn revert --depth empty`, built from a status and the selected paths. Nothing is read from
    ///     disk. The status must list the entries inside deleted folders, which `svn status` alone does not.
    /// </summary>
    public class SvnRevertPlan
    {
        /// <summary>What is reverted, by path.</summary>
        public List<SvnRevertRow> Rows { get; } = [];

        public List<SvnRevertBlock> Blocked { get; } = [];

        /// <summary>The paths given to `svn`, in the order in which it must get them. Not escaped.</summary>
        public List<string> Targets { get; } = [];

        /// <summary>The files whose content `svn` would lose: to the Recycle Bin first, when they are on disk.</summary>
        public List<string> Recycle { get; } = [];

        /// <summary>Changes with the rows and their states.</summary>
        public string Signature { get; private set; } = "";

        /// <summary>
        ///     `diskBlocks`: paths which must not be reverted because of what lies on disk, with the reason.
        /// </summary>
        public static SvnRevertPlan Build(SvnStatus status, IReadOnlyList<string> paths, IReadOnlyDictionary<string, string> diskBlocks = null)
        {
            return new Builder(status, diskBlocks).Run(paths);
        }

        /// <summary>Whether an entry of a later status shows that `svn revert` has done its work.</summary>
        public static bool IsReverted(SvnChange change)
        {
            return !change.IsTreeConflicted && (change.Item == "unversioned" || (change.Item == "normal" && change.Props is not ("modified" or "conflicted")));
        }

        /// <summary>Added without history and removed from disk: `missing` without a revision.</summary>
        private static bool IsAdded(SvnChange change)
        {
            return change.Item == "added" || (change.Item == "missing" && change.Revision == "-1");
        }

        private static bool IsAddedFolder(SvnChange change)
        {
            return change.IsDirectory && IsAdded(change);
        }

        private static bool IsRemovedFolder(SvnChange change)
        {
            return change.IsDirectory && !IsAdded(change) && change.Item is "deleted" or "missing";
        }

        private static bool IsMovedOrCopiedFolder(SvnChange change)
        {
            return change.IsDirectory &&
                (change.MovedTo.Length > 0 || change.MovedFrom.Length > 0 || (change.IsCopied && change.Item is "added" or "replaced"));
        }

        private static bool IsInside(string path, string folder)
        {
            return path.Length > folder.Length && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.Ordinal);
        }

        private sealed class Builder
        {
            public Builder(SvnStatus status, IReadOnlyDictionary<string, string> diskBlocks)
            {
                _diskBlocks = diskBlocks;
                foreach (var change in status.Changes)
                {
                    if (change.Item != "unversioned" || change.IsTreeConflicted)
                        _byPath[change.Path] = change;
                }
            }

            public SvnRevertPlan Run(IReadOnlyList<string> paths)
            {
                Collect(paths);
                Block();

                var rows = _shown.Keys.Order(Comparer<string>.Create(NumericSort.Compare)).ToList();
                var signature = new StringBuilder();
                var targets = new List<SvnChange>();
                foreach (var path in rows)
                {
                    var change = _byPath[path];
                    var isBlocked = _blocked.TryGetValue(path, out var reason);
                    signature.Append(path).Append('|').Append(change.Item).Append('|').Append(change.Props).Append('|')
                        .Append(change.Changelist).Append('|').Append(change.MovedTo).Append('|').Append(change.MovedFrom)
                        .Append('|').Append(change.Revision).Append('|').Append(change.IsCopied).Append('|')
                        .Append(change.IsDirectory).Append('|').Append(reason).Append('\n');

                    if (isBlocked)
                    {
                        _plan.Blocked.Add(new(path, reason));
                        continue;
                    }

                    _plan.Rows.Add(new(change, GetEffect(change), _shown[path]));
                    targets.Add(change);

                    // Kept by `svn`: the content of properties only changes and of files added without history.
                    var isKept = change.Item is "normal" or "none" || (change.Item == "added" && !change.IsCopied);
                    if (!change.IsDirectory && !isKept)
                        _plan.Recycle.Add(path);
                }

                Sort(targets);
                _plan.Signature = signature.ToString();
                return _plan;
            }

            /// <summary>The selected entries and all which the rules add to them.</summary>
            private void Collect(IReadOnlyList<string> paths)
            {
                var pending = new Queue<(SvnChange Change, bool Expands)>();
                var expanded = new HashSet<string>(StringComparer.Ordinal);

                void Show(string path, string note, bool expands)
                {
                    if (!_byPath.TryGetValue(path, out var change))
                        return;

                    var isNew = _shown.TryAdd(path, note);
                    if (isNew || (expands && !expanded.Contains(path)))
                        pending.Enqueue((change, expands));
                }

                foreach (var path in paths)
                    Show(path, "", true);

                while (pending.Count > 0)
                {
                    var (change, expands) = pending.Dequeue();
                    foreach (var (path, note) in GetParents(change))
                        Show(path, note, false);

                    foreach (var (path, note) in GetSides(change))
                        Show(path, note, true);

                    if (!expands || !expanded.Add(change.Path))
                        continue;

                    if (IsAddedFolder(change) || IsRemovedFolder(change))
                    {
                        var kind = IsAddedFolder(change) ? "added" : change.Item;
                        foreach (var child in _byPath.Values)
                        {
                            if (IsInside(child.Path, change.Path))
                                Show(child.Path, $"inside the {kind} folder {change.Path}", true);
                        }
                    }
                }
            }

            /// <summary>The deleted and missing folders above an entry: it cannot come back without them.</summary>
            private IEnumerable<(string, string)> GetParents(SvnChange change)
            {
                for (var sep = change.Path.LastIndexOf('/'); sep > 0; sep = change.Path.LastIndexOf('/', sep - 1))
                {
                    if (_byPath.TryGetValue(change.Path.Substring(0, sep), out var parent) && IsRemovedFolder(parent))
                        yield return (parent.Path, $"folder of {change.Path}");
                }
            }

            private static IEnumerable<(string, string)> GetSides(SvnChange change)
            {
                if (change.MovedTo.Length > 0)
                    yield return (change.MovedTo, $"other side of the move of {change.Path}");
                if (change.MovedFrom.Length > 0)
                    yield return (change.MovedFrom, $"other side of the move of {change.Path}");
            }

            /// <summary>Without which an entry is not reverted.</summary>
            private IEnumerable<string> GetRequired(SvnChange change)
            {
                foreach (var (path, _) in GetParents(change).Concat(GetSides(change)))
                    yield return path;

                // `svn` refuses to revert an added folder with versioned entries in it.
                if (IsAddedFolder(change))
                {
                    foreach (var child in _byPath.Values)
                    {
                        if (IsInside(child.Path, change.Path))
                            yield return child.Path;
                    }
                }
            }

            private string GetRefusal(SvnChange change)
            {
                if (change.WorkTree == ChangeState.Conflicted || change.IsTreeConflicted)
                    return "conflicted: use 'Resolve conflict...'";
                if (change.Item is "obstructed" or "incomplete")
                    return $"{change.Item}: revert could remove what lies there";
                if (change.IsDirectory && change.Item == "replaced")
                    return "a replaced folder";
                if (IsMovedOrCopiedFolder(change))
                    return "a moved or copied folder";

                // Only a modification of a file can be taken back apart from its folder.
                if (change.Item != "modified")
                {
                    for (var sep = change.Path.LastIndexOf('/'); sep > 0; sep = change.Path.LastIndexOf('/', sep - 1))
                    {
                        if (_byPath.TryGetValue(change.Path.Substring(0, sep), out var folder) &&
                            (IsMovedOrCopiedFolder(folder) || (folder.IsDirectory && folder.Item == "replaced")))
                            return $"belongs to the folder {folder.Path}";
                    }
                }

                return _diskBlocks != null && _diskBlocks.TryGetValue(change.Path, out var reason) ? reason : null;
            }

            private void Block()
            {
                foreach (var path in _shown.Keys)
                {
                    if (GetRefusal(_byPath[path]) is { } refusal)
                        _blocked[path] = refusal;
                }

                // Until nothing changes: a blocked entry blocks the ones which need it.
                var isChanged = _blocked.Count > 0;
                while (isChanged)
                {
                    isChanged = false;
                    foreach (var path in _shown.Keys)
                    {
                        if (_blocked.ContainsKey(path))
                            continue;

                        if (GetRequired(_byPath[path]).FirstOrDefault(_blocked.ContainsKey) is { } needed)
                        {
                            _blocked[path] = $"needs {needed}, which cannot be reverted";
                            isChanged = true;
                        }
                    }
                }
            }

            /// <summary>
            ///     Added, copied and moved ones first, the deepest first: the new side of a rename of the case must be
            ///     first. Then the others from the top folders down.
            /// </summary>
            private void Sort(List<SvnChange> targets)
            {
                static bool IsNew(SvnChange x) => IsAdded(x) || x.MovedFrom.Length > 0 || (x.Item == "replaced" && x.IsCopied);
                static int Depth(SvnChange x) => x.Path.Count(c => c == '/');

                _plan.Targets.AddRange(targets.Where(IsNew).OrderByDescending(Depth).Select(x => x.Path));
                _plan.Targets.AddRange(targets.Where(x => !IsNew(x)).OrderBy(Depth).Select(x => x.Path));
            }

            private static string GetEffect(SvnChange change)
            {
                var effect = change.Item switch
                {
                    "normal" or "none" => "the property changes will be lost",
                    "added" when change.MovedFrom.Length > 0 => $"the file will be deleted, {change.MovedFrom} comes back",
                    "added" when change.IsCopied => "the copied file will be deleted",
                    "added" => "stays on disk as unversioned",
                    "missing" when change.Revision == "-1" => "is not added anymore",
                    "missing" or "deleted" => "will be restored",
                    "replaced" => "the new content will be lost, the old one comes back",
                    _ => "the changes will be lost",
                };

                return change.Props == "modified" && change.Item is not ("normal" or "none") ? $"{effect}, property changes too" : effect;
            }

            private readonly SvnRevertPlan _plan = new();
            private readonly IReadOnlyDictionary<string, string> _diskBlocks;
            private readonly Dictionary<string, SvnChange> _byPath = new(StringComparer.Ordinal);
            private readonly Dictionary<string, string> _shown = new(StringComparer.Ordinal);
            private readonly Dictionary<string, string> _blocked = new(StringComparer.Ordinal);
        }
    }
}
