using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>
    ///     The folders of the repository as they are in `HEAD`, shown as a flat list of rows with a depth.
    ///     A folder is listed when it is expanded. Nothing is written to the disk.
    ///
    ///     All members are used from the UI thread, `svn` and the XML work in background.
    /// </summary>
    public class SvnRepositoryTree : ObservableObject
    {
        public ObservableCollection<SvnRepositoryFolder> Rows { get; } = [];

        /// <summary>A part of a folder name. Only the loaded folders are searched.</summary>
        public string Filter
        {
            get => _filter;
            set
            {
                if (SetProperty(ref _filter, value ?? ""))
                    Update();
            }
        }

        public bool IsFiltering => _filter.Trim().Length > 0;

        public bool IsNothingFound
        {
            get => _isNothingFound;
            private set => SetProperty(ref _isNothingFound, value);
        }

        /// <summary>The selected folder, or null when the selection is outside of the tree.</summary>
        public SvnRepositoryFolder SelectedRow
        {
            get => _selected;
            set
            {
                // The list box pushes null or another row while its items change.
                if (!_isSyncing && value != null && SetProperty(ref _selected, value))
                    FolderSelected?.Invoke(value);
            }
        }

        public Action<SvnRepositoryFolder> FolderSelected { get; set; }

        /// <summary>The selected folder is not on the server anymore.</summary>
        public Action SelectionRemoved { get; set; }

        /// <summary>The root is being listed.</summary>
        public bool IsLoading
        {
            get => _isLoading;
            private set => SetProperty(ref _isLoading, value);
        }

        /// <summary>The first failure among the root and the shown folders.</summary>
        public string ErrorText
        {
            get => _errorText;
            private set => SetProperty(ref _errorText, value);
        }

        public SvnRepositoryTree(string repositoryRoot, Commands.SvnRunner run)
        {
            _repositoryRoot = repositoryRoot;
            _run = run;
        }

        /// <summary>The folders of the root by name, `trunk` first. Deeper ones by the last change, newest first.</summary>
        public static List<Models.SvnListEntry> Sort(IEnumerable<Models.SvnListEntry> entries, bool isTopLevel)
        {
            var folders = entries.Where(x => x.IsDirectory).ToList();
            folders.Sort((l, r) =>
            {
                if (isTopLevel)
                {
                    var isLeftTrunk = l.Name == "trunk";
                    if (isLeftTrunk != (r.Name == "trunk"))
                        return isLeftTrunk ? -1 : 1;
                }
                else
                {
                    // A missing date is the oldest one.
                    var byDate = r.Date.CompareTo(l.Date);
                    if (byDate != 0)
                        return byDate;
                }

                return Models.NumericSort.Compare(l.Name, r.Name);
            });

            return folders;
        }

        /// <summary>Lists the root and the expanded folders again. The old rows stay until the new ones arrive.</summary>
        public Task RefreshAsync()
        {
            _cancellation?.Cancel();
            _cancellation = new CancellationTokenSource();

            // The cancelled requests do not reset this.
            foreach (var folder in Walk(_root))
                folder.IsLoading = false;

            return ReloadAsync(_root, _cancellation.Token);
        }

        public void Retry()
        {
            _ = RefreshAsync();
        }

        public Task ToggleAsync(SvnRepositoryFolder folder)
        {
            return folder.IsExpanded ? CollapseAsync(folder) : ExpandAsync(folder);
        }

        /// <summary>Expanding under a filter loads the folder, the filter applies to what comes.</summary>
        public async Task ExpandAsync(SvnRepositoryFolder folder)
        {
            if (folder.IsExpanded || !folder.CanExpand)
                return;

            folder.IsExpanded = true;
            Update();

            if (folder.Children == null && !folder.IsLoading)
            {
                _cancellation ??= new CancellationTokenSource();
                await LoadAsync(folder, _cancellation.Token);
            }
        }

        public Task CollapseAsync(SvnRepositoryFolder folder)
        {
            if (!folder.IsExpanded)
                return Task.CompletedTask;

            folder.IsExpanded = false;

            // A hidden row cannot stay selected: its folder takes the selection, as in a file manager.
            // The filter shows the found folders under a collapsed one too.
            var selectFolder = !IsFiltering && _selected != null && _selected != folder && Walk(folder).Contains(_selected);
            Update(selectFolder ? folder : null);
            return Task.CompletedTask;
        }

        public void ClearSelection()
        {
            if (_selected == null)
                return;

            _selected = null;
            OnPropertyChanged(nameof(SelectedRow));
        }

        public void SetWorkingCopies(IReadOnlyList<SvnWorkingCopyItem> copies)
        {
            _copies = copies;
            foreach (var folder in Rows)
                SetCopies(folder);
        }

        /// <summary>The working copy to open for a folder: the one of this tab, else the first. Null without one.</summary>
        public static SvnWorkingCopyItem GetWorkingCopy(SvnRepositoryFolder folder)
        {
            return folder.WorkingCopies.Find(x => x.IsCurrent) ?? folder.WorkingCopies.FirstOrDefault();
        }

        public string GetUrl(SvnRepositoryFolder folder)
        {
            return Models.SvnUrl.Encode(_repositoryRoot, folder.Path);
        }

        public void Close()
        {
            _cancellation?.Cancel();
            _cancellation = null;
        }

        private async Task ReloadAsync(SvnRepositoryFolder folder, CancellationToken token)
        {
            if (!await LoadAsync(folder, token))
                return;

            var reloads = new List<Task>();
            foreach (var child in folder.Children)
            {
                // A collapsed folder is listed too when it holds the selected one or a found one: they must stay.
                if (child.IsExpanded || Walk(child).Skip(1).Any(x => x == _selected || (IsFiltering && IsFound(x))))
                {
                    reloads.Add(ReloadAsync(child, token));
                }
                else
                {
                    // Listed again when it is expanded.
                    child.Children = null;
                    child.ErrorText = null;
                }
            }

            await Task.WhenAll(reloads);
        }

        private async Task<bool> LoadAsync(SvnRepositoryFolder folder, CancellationToken token)
        {
            folder.IsLoading = true;
            folder.ErrorText = null;
            Update();

            try
            {
                var args = Commands.SvnListCommand.GetArguments(_repositoryRoot, folder.Path, "HEAD");
                var entries = await Task.Run(async () =>
                {
                    var output = await _run(args, token);
                    return Sort(Commands.SvnListCommand.Parse(output), folder.Depth < 0);
                }, token);
                token.ThrowIfCancellationRequested();

                Merge(folder, entries);
                folder.IsLoading = false;
                Update();
                return true;
            }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested)
                {
                    folder.IsLoading = false;
                    folder.ErrorText = e.Message;
                    Update();
                }

                return false;
            }
        }

        /// <summary>Folders which are still there keep their objects, so their state is kept.</summary>
        private static void Merge(SvnRepositoryFolder folder, List<Models.SvnListEntry> entries)
        {
            var old = folder.Children?.ToDictionary(x => x.Name, StringComparer.Ordinal);
            var children = new List<SvnRepositoryFolder>(entries.Count);
            foreach (var entry in entries)
            {
                if (old == null || !old.TryGetValue(entry.Name, out var child))
                {
                    var path = folder.Path.Length == 0 ? entry.Name : $"{folder.Path}/{entry.Name}";
                    child = new SvnRepositoryFolder(entry.Name, path, folder.Depth + 1);
                }

                child.SetLastChange(entry);
                children.Add(child);
            }

            folder.Children = children;
        }

        private static IEnumerable<SvnRepositoryFolder> Walk(SvnRepositoryFolder folder)
        {
            yield return folder;
            if (folder.Children == null)
                yield break;

            foreach (var child in folder.Children)
            {
                foreach (var one in Walk(child))
                    yield return one;
            }
        }

        private static void CollectRows(SvnRepositoryFolder folder, List<SvnRepositoryFolder> rows)
        {
            if (!folder.IsExpanded || folder.Children == null)
                return;

            foreach (var child in folder.Children)
            {
                rows.Add(child);
                CollectRows(child, rows);
            }
        }

        private bool IsFound(SvnRepositoryFolder folder)
        {
            return folder.Name.Contains(_filter.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The found folders and their parents, whether these are expanded or not.</summary>
        private void CollectFound(SvnRepositoryFolder folder, List<SvnRepositoryFolder> rows)
        {
            if (folder.Children == null)
                return;

            foreach (var child in folder.Children)
            {
                var at = rows.Count;
                CollectFound(child, rows);
                if (rows.Count > at || IsFound(child))
                    rows.Insert(at, child);
            }
        }

        /// <summary>Makes `Rows` show the expanded folders, or the found ones. `select` is a folder to be selected afterwards.</summary>
        private void Update(SvnRepositoryFolder select = null)
        {
            var rows = new List<SvnRepositoryFolder>();
            if (IsFiltering)
                CollectFound(_root, rows);
            else
                CollectRows(_root, rows);

            var comesBack = _selected != null && !Rows.Contains(_selected) && rows.Contains(_selected);

            // Changed in place: the list keeps its scroll position.
            _isSyncing = true;
            var shown = new HashSet<SvnRepositoryFolder>(rows);
            for (var i = Rows.Count - 1; i >= 0; i--)
            {
                if (!shown.Contains(Rows[i]))
                    Rows.RemoveAt(i);
            }

            for (var i = 0; i < rows.Count; i++)
            {
                if (i < Rows.Count && Rows[i] == rows[i])
                    continue;

                var old = Rows.IndexOf(rows[i]);
                if (old >= 0)
                    Rows.Move(old, i);
                else
                    Rows.Insert(i, rows[i]);
            }

            foreach (var folder in Rows)
                SetCopies(folder);

            _isSyncing = false;

            IsLoading = _root.IsLoading;
            ErrorText = _root.ErrorText ?? rows.Where(x => x.IsExpanded && x.HasError)
                .Select(x => $"^/{x.Path}: {x.ErrorText}")
                .FirstOrDefault();

            if (select != null)
            {
                SelectedRow = select;
            }
            else if (_selected != null && !Walk(_root).Contains(_selected))
            {
                _selected = null;
                OnPropertyChanged(nameof(SelectedRow));
                SelectionRemoved?.Invoke();
            }
            else
            {
                // A binding does not set the same object twice: a row which was hidden needs null first.
                if (comesBack)
                {
                    var selected = _selected;
                    _selected = null;
                    OnPropertyChanged(nameof(SelectedRow));
                    _selected = selected;
                }

                // The list may have lost it while its rows changed.
                OnPropertyChanged(nameof(SelectedRow));
            }

            IsNothingFound = IsFiltering && Rows.Count == 0 && !_root.IsLoading;
        }

        private void SetCopies(SvnRepositoryFolder folder)
        {
            var found = _copies.Where(x => x.BranchPath == folder.Path).ToList();
            if (!found.SequenceEqual(folder.WorkingCopies))
                folder.WorkingCopies = found;
        }

        private readonly string _repositoryRoot;
        private readonly Commands.SvnRunner _run;
        private readonly SvnRepositoryFolder _root = new("", "", -1) { IsExpanded = true };

        private CancellationTokenSource _cancellation = null;
        private IReadOnlyList<SvnWorkingCopyItem> _copies = [];
        private SvnRepositoryFolder _selected = null;
        private bool _isSyncing = false;
        private bool _isNothingFound = false;
        private string _filter = "";
        private bool _isLoading = false;
        private string _errorText = null;
    }
}
