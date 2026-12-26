using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SourceGit.Models
{
    /// <summary>
    ///     What a commit was asked for: all files of a changelist, or the selected entries when `Changelist` is null.
    /// </summary>
    public record SvnCommitScope(string Changelist, IReadOnlyList<string> Paths);

    /// <summary>One line of the commit window.</summary>
    public class SvnCommitRow
    {
        public SvnChange Change { get; init; }
        public bool IsChecked { get; init; }

        /// <summary>False when other rows need it, when it goes with its folder or when it cannot be committed.</summary>
        public bool CanToggle { get; init; }

        /// <summary>Why it cannot be toggled, or empty.</summary>
        public string Note { get; init; } = "";
    }

    /// <summary>
    ///     The targets of `svn commit --depth empty`, built from a status and the rows checked by the user.
    ///     Nothing is read from disk.
    /// </summary>
    public class SvnCommitPlan
    {
        public List<SvnCommitRow> Rows { get; } = [];

        /// <summary>The paths given to `svn`, not escaped.</summary>
        public List<string> Targets { get; } = [];

        /// <summary>Checked folders with changed properties: `svn update --depth empty` before the commit.</summary>
        public List<string> FoldersToUpdate { get; } = [];

        /// <summary>Why the commit cannot be made.</summary>
        public List<string> Blocks { get; } = [];

        public List<string> Warnings { get; } = [];

        public int CheckedCount => Rows.Count(x => x.IsChecked);
        public bool CanCommit => Targets.Count > 0 && Blocks.Count == 0;

        /// <summary>Changes with the targets, their states and everything which may stop or follow the commit.</summary>
        public string Signature { get; private set; } = "";

        /// <summary>Folders with changed properties which are not checked.</summary>
        public int UncheckedFolders { get; private set; } = 0;

        /// <summary>Why `change` cannot be committed, or null.</summary>
        public static string GetRefusal(SvnChange change)
        {
            if (change.WorkTree == ChangeState.Conflicted || change.IsTreeConflicted)
                return "conflicted";

            return change.Item is "missing" or "incomplete" or "obstructed" or "unversioned" ? change.Item : null;
        }

        /// <summary>The rows which are checked when the window opens.</summary>
        public static HashSet<string> GetDefaultChecked(SvnStatus status, SvnCommitScope scope)
        {
            return GetScope(status, scope)
                .Where(x => GetRefusal(x) == null)
                .Select(x => x.Path)
                .ToHashSet(StringComparer.Ordinal);
        }

        public static SvnCommitPlan Build(SvnStatus status, SvnCommitScope scope, IReadOnlySet<string> selected)
        {
            var builder = new Builder(status, scope, selected);
            return builder.Run();
        }

        private static IEnumerable<SvnChange> GetScope(SvnStatus status, SvnCommitScope scope)
        {
            if (scope.Changelist != null)
                return status.Changes.Where(x => x.Changelist == scope.Changelist);

            var paths = scope.Paths.ToHashSet(StringComparer.Ordinal);
            return status.Changes.Where(x => paths.Contains(x.Path) && x.Item != "unversioned");
        }

        private static bool IsInside(string path, string folder)
        {
            return path.Length > folder.Length && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.Ordinal);
        }

        private static bool IsRemoval(SvnChange change)
        {
            return change.Item is "deleted" or "replaced";
        }

        /// <summary>A file of a moved or copied folder without own changes: only that folder can carry it.</summary>
        private static bool IsCarried(SvnChange change)
        {
            return change.Item == "normal" && change.IsCopied && change.Props != "modified" && GetRefusal(change) == null;
        }

        private static bool HasFolderProperties(SvnChange change)
        {
            return change.IsDirectory && change.Item == "normal" && (change.Props is "modified" or "conflicted");
        }

        private sealed class Builder
        {
            public Builder(SvnStatus status, SvnCommitScope scope, IReadOnlySet<string> selected)
            {
                _status = status;
                _scope = scope;
                _selected = selected;
                foreach (var change in status.Changes)
                    _byPath[change.Path] = change;
            }

            public SvnCommitPlan Run()
            {
                var listed = GetScope(_status, _scope).ToList();

                // All which the scope may ever need is shown, also while it is not checked.
                var shown = new HashSet<string>(listed.Select(x => x.Path), StringComparer.Ordinal);
                var pending = new Queue<SvnChange>(listed);
                while (pending.Count > 0)
                {
                    foreach (var (path, _) in GetRequired(pending.Dequeue()))
                    {
                        if (_byPath.TryGetValue(path, out var required) && shown.Add(path))
                            pending.Enqueue(required);
                    }
                }

                var folders = _scope.Changelist == null
                    ? []
                    : _status.Changes.Where(x => HasFolderProperties(x) && !shown.Contains(x.Path)).ToList();
                foreach (var folder in folders)
                    shown.Add(folder.Path);

                Check(shown);
                TakeWithFolders(shown);
                Inspect();
                Fill(shown, folders);
                return _plan;
            }

            /// <summary>The checked rows and all which they cannot be committed without.</summary>
            private void Check(HashSet<string> shown)
            {
                var pending = new Queue<SvnChange>();
                foreach (var path in shown.Order(StringComparer.Ordinal))
                {
                    if (_selected.Contains(path) && GetRefusal(_byPath[path]) == null && _checked.Add(path))
                        pending.Enqueue(_byPath[path]);
                }

                while (pending.Count > 0)
                {
                    var change = pending.Dequeue();
                    foreach (var (path, reason) in GetRequired(change))
                    {
                        if (!_byPath.TryGetValue(path, out var required))
                        {
                            Block($"'{change.Path}' needs '{path}', which has no changes in the status.");
                            continue;
                        }

                        // What the user checked stays free: the rows which need it would lock each other otherwise.
                        if (!_selected.Contains(path))
                            _locks.TryAdd(path, reason);

                        if (GetRefusal(required) is { } refusal)
                        {
                            Block($"'{change.Path}' cannot be committed without '{path}', which is {refusal}.");
                        }
                        else if (_checked.Add(path))
                        {
                            pending.Enqueue(required);
                        }
                    }
                }
            }

            /// <summary>Paths without which `change` is rejected or incomplete, each with the reason.</summary>
            private IEnumerable<(string, string)> GetRequired(SvnChange change)
            {
                SvnChange removed = null;
                for (var sep = change.Path.LastIndexOf('/'); sep > 0; sep = change.Path.LastIndexOf('/', sep - 1))
                {
                    if (!_byPath.TryGetValue(change.Path.Substring(0, sep), out var parent))
                        continue;

                    if (parent.Item is "added" or "replaced")
                        yield return (parent.Path, $"new folder of {change.Path}");

                    // The outermost one: it takes the others with it.
                    if (IsRemoval(parent))
                        removed = parent;
                }

                if (change.Item == "deleted" && removed != null)
                    yield return (removed.Path, $"deleted folder of {change.Path}");

                if (change.MovedTo.Length > 0)
                    yield return (change.MovedTo, $"other side of the move of {change.Path}");
                if (change.MovedFrom.Length > 0)
                    yield return (change.MovedFrom, $"other side of the move of {change.Path}");
            }

            /// <summary>
            ///     What goes with a checked folder whether it is a target or not: the files of a copy which have no own
            ///     changes, and the deleted ones of a deleted folder which the user has checked itself.
            /// </summary>
            private void TakeWithFolders(HashSet<string> shown)
            {
                foreach (var folder in _status.Changes.Where(x => x.IsDirectory && _checked.Contains(x.Path)))
                {
                    var isChosen = IsRemoval(folder) && _selected.Contains(folder.Path);
                    foreach (var child in _status.Changes)
                    {
                        if (!IsInside(child.Path, folder.Path))
                            continue;

                        var isCarried = folder.IsCopied && IsCarried(child);
                        var isRemoved = isChosen && child.Item == "deleted" && GetRefusal(child) == null;
                        if (!isCarried && !isRemoved)
                            continue;

                        shown.Add(child.Path);
                        _checked.Add(child.Path);
                        _taken.TryAdd(child.Path, $"goes with the folder {folder.Path}");
                    }
                }
            }

            /// <summary>Deleted and moved folders go as a whole: what lies inside and is not checked.</summary>
            private void Inspect()
            {
                foreach (var folder in _status.Changes.Where(x => x.IsDirectory && _checked.Contains(x.Path)))
                {
                    var isWhole = IsRemoval(folder) || folder.MovedTo.Length > 0 || folder.MovedFrom.Length > 0;
                    var isCopy = folder.IsCopied;
                    if (!isWhole && !isCopy)
                        continue;

                    var blocked = new List<string>();
                    var local = new List<string>();
                    foreach (var child in _status.Changes)
                    {
                        if (!IsInside(child.Path, folder.Path) || child.Item == "unversioned")
                            continue;

                        var isChecked = _checked.Contains(child.Path);
                        var isForeign = child.Changelist != null && child.Changelist != _scope.Changelist;
                        if (isWhole && isForeign && (!isChecked || _taken.ContainsKey(child.Path)))
                            blocked.Add($"{child.Path} (changelist '{child.Changelist}')");
                        else if (isWhole && !isChecked && child.Item == "deleted")
                            blocked.Add($"{child.Path} (deleted, not checked)");
                        else if (isCopy && !isChecked && !IsCarried(child) && child.Item != "deleted")
                            local.Add(child.Path);
                    }

                    if (blocked.Count > 0)
                        Block($"'{folder.Path}' goes as a whole, but contains:{Join(blocked)}");
                    if (local.Count > 0)
                        _plan.Warnings.Add($"'{folder.Path}' goes without these changes, they stay local:{Join(local)}");
                }
            }

            private void Fill(HashSet<string> shown, List<SvnChange> folders)
            {
                var atEnd = folders.Select(x => x.Path).ToHashSet(StringComparer.Ordinal);
                var paths = shown.ToList();
                paths.Sort((l, r) => atEnd.Contains(l) != atEnd.Contains(r)
                    ? atEnd.Contains(l).CompareTo(atEnd.Contains(r))
                    : NumericSort.Compare(l, r));

                var signature = new StringBuilder();
                foreach (var path in paths)
                {
                    var change = _byPath[path];
                    var isChecked = _checked.Contains(path);
                    var refusal = GetRefusal(change);
                    var note = refusal ?? _taken.GetValueOrDefault(path) ?? _locks.GetValueOrDefault(path);
                    var isInDeleted = isChecked && change.Item == "deleted" && IsUnderCheckedRemoval(path);
                    _plan.Rows.Add(new SvnCommitRow
                    {
                        Change = change,
                        IsChecked = isChecked,
                        CanToggle = note == null,
                        Note = note ?? (isInDeleted ? "goes with its deleted folder" : ""),
                    });

                    // Unchecked rows too: a file which joined the changelist changes what the user was shown.
                    signature.Append(path).Append('|').Append(change.Item).Append('|').Append(change.Props).Append('|')
                        .Append(change.Changelist).Append('|').Append(change.MovedTo).Append('|').Append(change.MovedFrom)
                        .Append('|').Append(refusal).Append('|').Append(isChecked).Append('\n');

                    // An update may merge into a target and leave its state as it was.
                    signature.Append(change.Revision).Append('\n');

                    if (!isChecked)
                    {
                        if (HasFolderProperties(change))
                            _plan.UncheckedFolders++;
                        continue;
                    }

                    if (IsCarried(change) || isInDeleted)
                        continue;

                    _plan.Targets.Add(path);

                    // A new folder, or one inside a new one, is not in the repository yet.
                    if (HasFolderProperties(change) && !IsNew(path))
                        _plan.FoldersToUpdate.Add(path);
                }

                foreach (var text in _plan.Blocks.Concat(_plan.Warnings))
                    signature.Append(text).Append('\n');

                _plan.Signature = signature.ToString();
            }

            private bool IsUnderCheckedRemoval(string path)
            {
                return _status.Changes.Any(x => IsRemoval(x) && _checked.Contains(x.Path) && IsInside(path, x.Path));
            }

            private bool IsNew(string path)
            {
                return _status.Changes.Any(x => x.Item is "added" or "replaced" && IsInside(path, x.Path));
            }

            private void Block(string text)
            {
                if (!_plan.Blocks.Contains(text))
                    _plan.Blocks.Add(text);
            }

            private static string Join(List<string> paths)
            {
                const int max = 10;
                paths.Sort(NumericSort.Compare);
                var text = "\n  " + string.Join("\n  ", paths.Take(max));
                return paths.Count > max ? $"{text}\n  ... and {paths.Count - max} more" : text;
            }

            private readonly SvnStatus _status;
            private readonly SvnCommitScope _scope;
            private readonly IReadOnlySet<string> _selected;
            private readonly SvnCommitPlan _plan = new();
            private readonly Dictionary<string, SvnChange> _byPath = new(StringComparer.Ordinal);
            private readonly HashSet<string> _checked = new(StringComparer.Ordinal);
            private readonly Dictionary<string, string> _locks = new(StringComparer.Ordinal);
            private readonly Dictionary<string, string> _taken = new(StringComparer.Ordinal);
        }
    }
}
