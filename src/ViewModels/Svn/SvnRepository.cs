using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Avalonia.Threading;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>A tab with one SVN working copy. Read-only.</summary>
    public class SvnRepository : ObservableObject
    {
        public string FullPath { get; }

        public int SelectedViewIndex
        {
            get => _selectedViewIndex;
            set
            {
                if (SetProperty(ref _selectedViewIndex, value))
                {
                    OnPropertyChanged(nameof(IsDashboardVisible));
                    OnPropertyChanged(nameof(IsLocalChangesVisible));
                    OpenHistory();
                }
            }
        }

        public bool IsDashboardVisible => _selectedViewIndex == 0;
        public bool IsLocalChangesVisible => _selectedViewIndex == 1;

        public Models.SvnInfo Info
        {
            get => _info;
            private set
            {
                if (SetProperty(ref _info, value))
                {
                    OnPropertyChanged(nameof(BranchLabel));
                    OnPropertyChanged(nameof(BranchTooltip));
                }
            }
        }

        public string BranchTooltip => _info == null ? FullPath : $"{FullPath}\n{_info.Url}";

        /// <summary>History of the current branch. Null until the dashboard is opened: it reads the server.</summary>
        public SvnHistory History
        {
            get => _history;
            private set => SetProperty(ref _history, value);
        }

        public string BranchLabel => _info == null ? "--" : $"{_info.Branch} · r{_info.Revision}";

        public string ErrorText
        {
            get => _errorText;
            private set => SetProperty(ref _errorText, value);
        }

        public bool IsLoading
        {
            get => _isLoading;
            private set => SetProperty(ref _isLoading, value);
        }

        /// <summary>True only after a successful load which found nothing.</summary>
        public bool HasNoChanges
        {
            get => _hasNoChanges;
            private set => SetProperty(ref _hasNoChanges, value);
        }

        public int LocalChangesCount
        {
            get => _localChangesCount;
            private set => SetProperty(ref _localChangesCount, value);
        }

        public int ChangelistCount
        {
            get => _changelistCount;
            private set => SetProperty(ref _changelistCount, value);
        }

        public List<Models.SvnChangeGroup> Groups
        {
            get => _groups;
            private set => SetProperty(ref _groups, value);
        }

        public Models.SvnChangeGroup SelectedGroup
        {
            get => _selectedGroup;
            set
            {
                // The list box pushes null while its items are replaced.
                if (value != null)
                    SelectGroup(value);
            }
        }

        public List<Models.Change> Changes
        {
            get => _changes;
            private set => SetProperty(ref _changes, value);
        }

        public ChangeSelection ChangeSelection
        {
            get => _changeSelection;
            set
            {
                if (SetProperty(ref _changeSelection, value))
                    SelectedChange = value is { Count: 1, HasFolder: false } ? value.Changes[0] as Models.SvnChange : null;
            }
        }

        public Models.SvnChange SelectedChange
        {
            get => _selectedChange;
            private set
            {
                if (SetProperty(ref _selectedChange, value))
                    DiffContext = value == null ? null : new DiffContext(FullPath, new Models.SvnDiffOption(value), _diffContext);
            }
        }

        public DiffContext DiffContext
        {
            get => _diffContext;
            private set => SetProperty(ref _diffContext, value);
        }

        public List<SvnWorkingCopyItem> WorkingCopies
        {
            get => _workingCopies;
            private set => SetProperty(ref _workingCopies, value);
        }

        public SvnRepository(string fullPath)
        {
            FullPath = fullPath;
        }

        /// <summary>Reloads in background. A running reload is cancelled and its result is dropped.</summary>
        public void Refresh()
        {
            _cancellation?.Cancel();
            _cancellation = new CancellationTokenSource();

            var token = _cancellation.Token;
            IsLoading = true;
            _ = Task.Run(() => LoadAsync(token), token);

            if (IsDashboardVisible && _history != null)
                _ = _history.RefreshAsync();
        }

        public void Close()
        {
            _cancellation?.Cancel();
            _cancellation = null;
            _history?.Close();
        }

        public void OpenInFileManager()
        {
            Native.OS.OpenInFileManager(FullPath);
        }

        private async Task LoadAsync(CancellationToken token)
        {
            try
            {
                var info = await Commands.SvnInfoCommand.GetResultAsync(FullPath, token).ConfigureAwait(false);

                // The history does not wait for `svn status`, which is slow in a big working copy.
                Post(token, () => ApplyInfo(info));
                var changes = await Commands.SvnStatusCommand.GetResultAsync(FullPath, token).ConfigureAwait(false);
                var groups = Models.SvnChangeGroup.Build(changes);
                Post(token, () => Apply(changes.Count, groups));

                var workingCopies = await FindWorkingCopiesAsync(info, token).ConfigureAwait(false);
                Post(token, () => WorkingCopies = workingCopies);
            }
            catch (OperationCanceledException)
            {
                // Replaced by a newer refresh, or the tab is closed.
            }
            catch (Exception e)
            {
                Post(token, () => Fail(e.Message));
            }
        }

        private static void Post(CancellationToken token, Action action)
        {
            // Checked on the UI thread, where `Refresh` and `Close` cancel the token.
            Dispatcher.UIThread.Post(() =>
            {
                if (!token.IsCancellationRequested)
                    action();
            });
        }

        private void ApplyInfo(Models.SvnInfo info)
        {
            Info = info;

            // Another branch is another history, another revision only moves the mark.
            if (_history != null && _historyUrl != info.Url)
            {
                _history.Close();
                History = null;
            }
            else if (_history != null)
            {
                _history.WorkingRevision = ParseRevision(info);
            }

            OpenHistory();
        }

        private void OpenHistory()
        {
            if (!IsDashboardVisible || _history != null || _info == null || _cancellation == null)
                return;

            var cache = new Commands.SvnCache(Path.Combine(Native.OS.BasicDirectories.CacheDir, "svn"));
            var history = new SvnHistory(
                _info.RepositoryUUID,
                _info.RepositoryRoot,
                SvnHistory.GetPath(_info),
                cache,
                (args, token) => Commands.SvnCommand.RunAsync(FullPath, args, token))
            {
                CreateDiff = (option, previous) => new DiffContext(FullPath, option, previous),
                DetailTabIndex = Preferences.Instance.ShowChangesInCommitDetailByDefault ? 1 : 0,
            };
            history.WorkingRevision = ParseRevision(_info);

            _historyUrl = _info.Url;
            History = history;
            _ = history.RefreshAsync();
        }

        private static long ParseRevision(Models.SvnInfo info)
        {
            return long.TryParse(info.Revision, out var revision) ? revision : 0;
        }

        private void Apply(int count, List<Models.SvnChangeGroup> groups)
        {
            var oldGroup = _selectedGroup;
            var oldPath = _selectedChange?.Path;

            var group = oldGroup == null ? null : groups.Find(x => x.Kind == oldGroup.Kind && x.Name == oldGroup.Name);
            group ??= groups.Count > 0 ? groups[0] : null;
            var change = group?.Changes.Find(x => x.Path == oldPath);

            ErrorText = null;
            IsLoading = false;
            HasNoChanges = count == 0;
            LocalChangesCount = count;
            ChangelistCount = groups.FindAll(x => x.IsChangelist).Count;
            Groups = groups;

            // Not through `SelectGroup`: clearing the selection in between would close the diff.
            _selectedGroup = group;
            OnPropertyChanged(nameof(SelectedGroup));
            Changes = group?.Changes;
            _changeSelection = new ChangeSelection(change == null ? null : new List<Models.Change> { change });
            OnPropertyChanged(nameof(ChangeSelection));
            SelectedChange = change as Models.SvnChange;
        }

        private void Fail(string error)
        {
            // Keep the previously loaded lists.
            IsLoading = false;
            ErrorText = error;
            HasNoChanges = false;
        }

        private void SelectGroup(Models.SvnChangeGroup group)
        {
            if (!SetProperty(ref _selectedGroup, group, nameof(SelectedGroup)))
                return;

            Changes = group?.Changes;
            ChangeSelection = new ChangeSelection(null);
        }

        /// <summary>Working copies of the same repository next to this one (not recursive).</summary>
        private async Task<List<SvnWorkingCopyItem>> FindWorkingCopiesAsync(Models.SvnInfo current, CancellationToken token)
        {
            var found = new List<SvnWorkingCopyItem> { new(FullPath, current.BranchName, true) };
            var parent = Path.GetDirectoryName(Path.GetFullPath(FullPath));

            var siblings = Array.Empty<string>();
            try
            {
                if (parent != null)
                    siblings = Directory.GetDirectories(parent);
            }
            catch
            {
                // The parent folder cannot be listed: show the current copy only.
            }

            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var sibling in siblings)
            {
                token.ThrowIfCancellationRequested();

                var path = sibling.Replace('\\', '/').TrimEnd('/');
                if (path.Equals(FullPath, comparison))
                    continue;

                try
                {
                    if (!Models.SvnWorkingCopy.IsRoot(path))
                        continue;

                    var info = await Commands.SvnInfoCommand.GetResultAsync(path, token).ConfigureAwait(false);
                    if (info.RepositoryUUID == current.RepositoryUUID)
                        found.Add(new(path, info.BranchName, false));
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // A broken sibling must not hide the others.
                }
            }

            found.Sort((l, r) =>
            {
                var isLeftTrunk = l.Name == "trunk";
                if (isLeftTrunk != (r.Name == "trunk"))
                    return isLeftTrunk ? -1 : 1;

                var byName = Models.NumericSort.Compare(l.Name, r.Name);
                return byName != 0 ? byName : Models.NumericSort.Compare(l.Folder, r.Folder);
            });

            return found;
        }

        private CancellationTokenSource _cancellation = null;
        private int _selectedViewIndex = 1;
        private Models.SvnInfo _info = null;
        private string _errorText = null;
        private bool _isLoading = false;
        private bool _hasNoChanges = false;
        private int _localChangesCount = 0;
        private int _changelistCount = 0;
        private List<Models.SvnChangeGroup> _groups = [];
        private Models.SvnChangeGroup _selectedGroup = null;
        private List<Models.Change> _changes = null;
        private ChangeSelection _changeSelection = new(null);
        private Models.SvnChange _selectedChange = null;
        private DiffContext _diffContext = null;
        private SvnHistory _history = null;
        private string _historyUrl = null;
        private List<SvnWorkingCopyItem> _workingCopies = [];
    }
}
