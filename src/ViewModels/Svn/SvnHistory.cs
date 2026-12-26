using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>
    ///     History of one path of a repository, newest first. The cache is shown first, then the fresh page of the
    ///     server is merged into it.
    ///
    ///     All members are used from the UI thread. `svn`, the XML and the cache work in background, the results are
    ///     applied after `await`, which returns to the UI thread.
    /// </summary>
    public class SvnHistory : ObservableObject
    {
        public string Path { get; }
        public string Title => $"^/{Path}";

        /// <summary>This is not the branch of the open working copy.</summary>
        public bool IsOtherPath
        {
            get => _isOtherPath;
            set => SetProperty(ref _isOtherPath, value);
        }

        public ObservableCollection<Models.SvnRevision> Revisions { get; } = [];

        public Models.SvnRevision SelectedRevision
        {
            get => _selectedRevision;
            set
            {
                // The grid pushes null or another row while its items change.
                if (!_isSyncing && value != null && SetProperty(ref _selectedRevision, value))
                    UpdateDetail();
            }
        }

        /// <summary>The selected revision with its files and diff, or null.</summary>
        public SvnRevisionDetail Detail
        {
            get => _detail;
            private set => SetProperty(ref _detail, value);
        }

        /// <summary>The tab of `Detail`, kept from one revision to another.</summary>
        public int DetailTabIndex { get; set; } = 0;

        /// <summary>The tab which is shown now, or would be shown.</summary>
        public int CurrentDetailTab => _detail?.ActiveTabIndex ?? DetailTabIndex;

        /// <summary>The newest revision is selected as soon as the list has no selection.</summary>
        public bool SelectNewest { get; init; } = false;

        /// <summary>
        ///     Replaces the selected revision before its detail is created: a history of a file shows one change only.
        ///     Gets the revision and the path `Path` had in it.
        /// </summary>
        public Func<Models.SvnRevision, string, Models.SvnRevision> Narrow { get; init; } = null;

        /// <summary>Creates the diff of a file of a revision. Without it no diff is shown.</summary>
        public SvnRevisionDetail.DiffFactory CreateDiff { get; init; } = null;

        /// <summary>How long a file must stay selected before the server is asked for its diff.</summary>
        public TimeSpan DiffPause { get; init; } = TimeSpan.FromMilliseconds(200);

        /// <summary>The first page is being loaded.</summary>
        public bool IsLoading
        {
            get => _isLoading;
            private set => SetProperty(ref _isLoading, value);
        }

        public bool IsLoadingNext
        {
            get => _isLoadingNext;
            private set => SetProperty(ref _isLoadingNext, value);
        }

        public string ErrorText
        {
            get => _errorText;
            private set => SetProperty(ref _errorText, value);
        }

        public bool IsEndReached
        {
            get => _isEndReached;
            private set => SetProperty(ref _isEndReached, value);
        }

        /// <summary>The path is not in `HEAD` anymore: the history is read as of the working copy revision.</summary>
        public bool IsBranchMissing
        {
            get => _isBranchMissing;
            private set => SetProperty(ref _isBranchMissing, value);
        }

        /// <summary>Revision of the working copy of this path, or 0 when there is none.</summary>
        public long WorkingRevision
        {
            get => _workingRevision;
            set
            {
                _workingRevision = value;
                UpdateMark();
            }
        }

        /// <summary>`peg` is the newest revision of the history, or 0 for `HEAD`.</summary>
        public SvnHistory(string repositoryUUID, string repositoryRoot, string path, Commands.SvnCache cache, Commands.SvnRunner run, long peg = 0)
        {
            _repository = new Models.SvnInfo { RepositoryUUID = repositoryUUID ?? "", RepositoryRoot = repositoryRoot };
            _repositoryRoot = repositoryRoot;
            _cacheKey = string.IsNullOrEmpty(repositoryUUID) ? null : Commands.SvnCache.GetKey(repositoryUUID, path, peg > 0 ? peg.ToString(CultureInfo.InvariantCulture) : "", "log");
            _peg = peg > 0 ? peg.ToString(CultureInfo.InvariantCulture) : "HEAD";
            _cache = cache;
            _run = run;
            Path = path;
        }

        /// <summary>Path inside the repository of the working copy, empty at the repository root.</summary>
        public static string GetPath(Models.SvnInfo info)
        {
            var branch = info.Branch;
            return (branch.StartsWith("^/", StringComparison.Ordinal) ? branch.Substring(2) : branch).Trim('/');
        }

        /// <summary>The newest revision which is not newer than the working copy, or null when it is not loaded.</summary>
        public static Models.SvnRevision FindWorkingRevision(IReadOnlyList<Models.SvnRevision> revisions, long workingRevision)
        {
            foreach (var revision in revisions)
            {
                if (revision.Revision <= workingRevision)
                    return revision;
            }

            return null;
        }

        /// <summary>Whether nothing is older than a page of `pageCount` entries which ends with `lastRevision`.</summary>
        public static bool IsEnd(int pageCount, long lastRevision)
        {
            return pageCount < Commands.SvnLogCommand.PageSize || lastRevision <= 1;
        }

        /// <summary>
        ///     Makes `target` equal to `source`, both newest first. Unchanged entries keep their objects, so the grid
        ///     keeps its scroll position and the selected row.
        /// </summary>
        public static void Sync(IList<Models.SvnRevision> target, IReadOnlyList<Models.SvnRevision> source)
        {
            var i = 0;
            foreach (var revision in source)
            {
                while (i < target.Count && target[i].Revision > revision.Revision)
                    target.RemoveAt(i);

                if (i < target.Count && target[i].Revision == revision.Revision)
                {
                    // Only these may be changed on the server.
                    var old = target[i];
                    if (old.Author != revision.Author || old.Message != revision.Message || old.Date != revision.Date)
                        target[i] = revision;
                }
                else
                {
                    target.Insert(i, revision);
                }

                i++;
            }

            while (target.Count > i)
                target.RemoveAt(target.Count - 1);
        }

        /// <summary>
        ///     Loads the first page. A running load is cancelled and its result is dropped.
        ///     The server is asked after `pause`, the cache is shown without it.
        /// </summary>
        public async Task RefreshAsync(TimeSpan pause = default)
        {
            _cancellation?.Cancel();
            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;

            // A cancelled next page is asked again after the first one.
            if (IsLoadingNext)
            {
                _isNextWanted = true;
                IsLoadingNext = false;
            }

            _isNextFailed = false;
            ErrorText = null;
            IsLoading = true;

            try
            {
                if (_history == null)
                    await ShowCacheAsync(token);

                if (pause > TimeSpan.Zero)
                    await Task.Delay(pause, token);

                var shown = _history;
                var missing = false;
                byte[] fresh;
                try
                {
                    fresh = await RunAsync(Commands.SvnLogCommand.GetFirstPageArguments(_repositoryRoot, Path, _peg), token);
                }
                catch (Commands.SvnException e) when (_workingRevision > 0 && e.Message.Contains("E160013", StringComparison.Ordinal))
                {
                    var peg = _workingRevision.ToString(CultureInfo.InvariantCulture);
                    fresh = await RunAsync(Commands.SvnLogCommand.GetFirstPageArguments(_repositoryRoot, Path, peg), token);
                    missing = true;
                }

                var (history, revisions, pageCount) = await Task.Run(() =>
                {
                    var count = Commands.SvnLogCommand.Parse(fresh).Count;
                    var merged = Commands.SvnCache.MergeHistory(fresh, shown);
                    var list = Commands.SvnLogCommand.Parse(merged);
                    Save(merged, list.Count, token);
                    return (merged, list, count);
                }, token);
                token.ThrowIfCancellationRequested();

                // Older pages which are still shown may already reach the start of the history.
                var last = revisions.Count > 0 ? revisions[^1].Revision : 0;
                var wasEnd = IsEndReached && Revisions.Count > 0 && Revisions[^1].Revision == last;

                IsBranchMissing = missing;
                Show(history, revisions);
                IsEndReached = wasEnd || IsEnd(pageCount, last);
                IsLoading = false;
            }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested)
                {
                    IsLoading = false;
                    ErrorText = e.Message;
                }

                return;
            }

            if (_isNextWanted)
            {
                _isNextWanted = false;
                await LoadNextPageAsync();
            }
        }

        /// <summary>Called when the list is scrolled to its end. Does nothing after an error, see `RetryAsync`.</summary>
        public async Task LoadNextPageAsync()
        {
            if (IsLoading)
            {
                _isNextWanted = true;
                return;
            }

            if (_cancellation == null || IsLoadingNext || IsEndReached || ErrorText != null || Revisions.Count == 0)
                return;

            var token = _cancellation.Token;
            var shown = _history;
            var args = Commands.SvnLogCommand.GetNextPageArguments(_repositoryRoot, Path, Revisions[0].Revision, Revisions[^1].Revision);
            IsLoadingNext = true;

            try
            {
                var page = await RunAsync(args, token);
                var (history, revisions, pageCount) = await Task.Run(() =>
                {
                    var count = Commands.SvnLogCommand.Parse(page).Count;
                    var appended = Commands.SvnCache.AppendHistory(shown, page);
                    var list = Commands.SvnLogCommand.Parse(appended);
                    Save(appended, list.Count, token);
                    return (appended, list, count);
                }, token);
                token.ThrowIfCancellationRequested();

                Show(history, revisions);
                IsEndReached = IsEnd(pageCount, revisions[^1].Revision);
                IsLoadingNext = false;
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested)
                    return;

                IsLoadingNext = false;

                // The page starts before the history does.
                if (e is Commands.SvnException && e.Message.Contains("E195012", StringComparison.Ordinal))
                {
                    IsEndReached = true;
                }
                else
                {
                    _isNextFailed = true;
                    ErrorText = e.Message;
                }
            }
        }

        /// <summary>Repeats the failed request.</summary>
        public Task RetryAsync()
        {
            if (!_isNextFailed)
                return RefreshAsync();

            _isNextFailed = false;
            ErrorText = null;
            return LoadNextPageAsync();
        }

        public void Retry()
        {
            _ = RetryAsync();
        }

        public void Close()
        {
            _cancellation?.Cancel();
            _cancellation = null;
            _detail?.Close();
        }

        private void UpdateDetail()
        {
            // The same revision has the same files: keep the selected one and its diff.
            if (_detail != null && _selectedRevision?.Revision == _detail.Revision.Revision)
            {
                _detail.Revision = _selectedRevision;
                return;
            }

            if (_detail != null)
            {
                DetailTabIndex = _detail.ActiveTabIndex;
                _detail.Close();
            }

            if (_selectedRevision == null)
            {
                Detail = null;
                return;
            }

            var path = Models.SvnRevisionPath.Find(Path, Revisions, _selectedRevision.Revision);
            var shown = Narrow?.Invoke(_selectedRevision, path) ?? _selectedRevision;
            Detail = new SvnRevisionDetail(shown, _repository, Path, _cache, _run, CreateDiff, DiffPause, DetailTabIndex, path);
        }

        private async Task<byte[]> RunAsync(List<string> args, CancellationToken token)
        {
            var output = await Task.Run(() => _run(args, token), token);
            token.ThrowIfCancellationRequested();
            return output;
        }

        private async Task ShowCacheAsync(CancellationToken token)
        {
            var (history, revisions) = await Task.Run(() =>
            {
                var saved = _cacheKey == null ? null : _cache?.Get(_cacheKey);
                if (saved == null)
                    return (null, null);

                try
                {
                    return (saved, Commands.SvnLogCommand.Parse(saved));
                }
                catch (Commands.SvnException)
                {
                    return ((byte[])null, (List<Models.SvnRevision>)null);
                }
            }, token);
            token.ThrowIfCancellationRequested();

            if (revisions is { Count: > 0 })
            {
                Show(history, revisions);
                IsEndReached = revisions[^1].Revision <= 1;
            }
        }

        private void Save(byte[] history, int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_cacheKey != null && count > 0)
                _cache?.Put(_cacheKey, history);
        }

        private void Show(byte[] history, List<Models.SvnRevision> revisions)
        {
            var selected = _selectedRevision?.Revision;

            _history = history;
            _isSyncing = true;
            Sync(Revisions, revisions);
            _isSyncing = false;
            UpdateMark();

            // Raised even when the object is the same: the grid may have changed its row meanwhile.
            _selectedRevision = null;
            if (selected != null)
            {
                foreach (var revision in Revisions)
                {
                    if (revision.Revision == selected)
                    {
                        _selectedRevision = revision;
                        break;
                    }
                }
            }

            if (_selectedRevision == null && SelectNewest && Revisions.Count > 0)
                _selectedRevision = Revisions[0];

            OnPropertyChanged(nameof(SelectedRevision));
            UpdateDetail();
        }

        private void UpdateMark()
        {
            var marked = FindWorkingRevision(Revisions, _workingRevision);
            foreach (var revision in Revisions)
                revision.IsWorkingRevision = revision == marked;
        }

        private readonly Models.SvnInfo _repository;
        private readonly string _repositoryRoot;
        private readonly string _cacheKey;
        private readonly string _peg;
        private readonly Commands.SvnCache _cache;
        private readonly Commands.SvnRunner _run;

        private CancellationTokenSource _cancellation = null;
        private byte[] _history = null;
        private Models.SvnRevision _selectedRevision = null;
        private SvnRevisionDetail _detail = null;
        private long _workingRevision = 0;
        private bool _isSyncing = false;
        private bool _isLoading = false;
        private bool _isLoadingNext = false;
        private bool _isNextWanted = false;
        private bool _isNextFailed = false;
        private bool _isEndReached = false;
        private bool _isBranchMissing = false;
        private bool _isOtherPath = false;
        private string _errorText = null;
    }
}
