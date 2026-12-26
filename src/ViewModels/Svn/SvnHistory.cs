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
        /// <summary>Size of one request of `Search older`.</summary>
        public const int SearchPageSize = 500;

        /// <summary>How many revisions one `Search older` reads.</summary>
        public const int SearchLimit = 5000;

        public string Path { get; }
        public string Title => $"^/{Path}";

        /// <summary>This is not the branch of the open working copy.</summary>
        public bool IsOtherPath
        {
            get => _isOtherPath;
            set => SetProperty(ref _isOtherPath, value);
        }

        /// <summary>The whole loaded history.</summary>
        public ObservableCollection<Models.SvnRevision> Revisions { get; } = [];

        /// <summary>The revisions which match `Filter`. Without a filter the same as `Revisions`.</summary>
        public ObservableCollection<Models.SvnRevision> VisibleRevisions
        {
            get => _visible;
            private set => SetProperty(ref _visible, value);
        }

        /// <summary>Text searched in the loaded revisions, see `Matches`.</summary>
        public string Filter
        {
            get => _filter;
            set
            {
                if (!SetProperty(ref _filter, value ?? ""))
                    return;

                OnPropertyChanged(nameof(IsFiltering));
                if (!IsFiltering)
                    StopSearch();

                // Another collection, not changes of the shown one: thousands of rows may come back at once.
                _isSyncing = true;
                VisibleRevisions = new ObservableCollection<Models.SvnRevision>(FilterRevisions());
                _isSyncing = false;

                OnPropertyChanged(nameof(SearchSummary));
                SelectAgain();
            }
        }

        public bool IsFiltering => _filter.Trim().Length > 0;

        public string SearchSummary
        {
            get
            {
                var text = $"{VisibleRevisions.Count} found in {Revisions.Count} revisions";
                if (Revisions.Count > 0 && Revisions[^1].HasDate)
                    text += $", back to {Revisions[^1].Date.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

                return text;
            }
        }

        /// <summary>`Search older` is running.</summary>
        public bool IsSearching
        {
            get => _isSearching;
            private set => SetProperty(ref _isSearching, value);
        }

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
                if (SetProperty(ref _workingRevision, value))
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

        /// <summary>
        ///     Whether nothing is older than a page of `pageCount` entries which ends with `lastRevision`, when
        ///     `pageSize` entries were asked for.
        /// </summary>
        public static bool IsEnd(int pageCount, long lastRevision, int pageSize = Commands.SvnLogCommand.PageSize)
        {
            return pageCount < pageSize || lastRevision <= 1;
        }

        /// <summary>
        ///     Whether the message or the author contains `query`, or `query` is the number of the revision, also as
        ///     `r1234`. An empty query matches everything.
        /// </summary>
        public static bool Matches(Models.SvnRevision revision, string query)
        {
            var text = query.Trim();
            if (text.Length == 0 ||
                revision.Message.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                revision.Author.Contains(text, StringComparison.OrdinalIgnoreCase))
                return true;

            var digits = text[0] is 'r' or 'R' ? text.AsSpan(1) : text.AsSpan();
            return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number == revision.Revision;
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
        public Task RefreshAsync(TimeSpan pause = default)
        {
            StopSearch();
            return _firstPage = LoadFirstPageAsync(pause);
        }

        private async Task LoadFirstPageAsync(TimeSpan pause)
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
            _isSearchFailed = false;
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

        /// <summary>
        ///     Called when the list is scrolled to its end. Does nothing after an error, see `RetryAsync`, and while a
        ///     filter is set: a short filtered list would ask for pages by itself.
        /// </summary>
        public Task LoadNextPageAsync()
        {
            return IsFiltering ? Task.CompletedTask : StartNextPageAsync();
        }

        /// <summary>
        ///     Loads pages until at least `count` revisions are in the list, or the history ends or fails. Running
        ///     loads are waited for, an earlier failure is tried again.
        /// </summary>
        public async Task EnsureLoadedAsync(int count, CancellationToken token)
        {
            if (ErrorText != null && !IsLoading && _cancellation != null && Revisions.Count < count && !IsEndReached)
                await Task.WhenAny(RetryAsync(), Task.Delay(Timeout.Infinite, token));

            while (!token.IsCancellationRequested && _cancellation != null && Revisions.Count < count && !IsEndReached)
            {
                if (IsLoading || IsLoadingNext)
                {
                    await Task.WhenAny(IsLoading ? _firstPage : _nextPage, Task.Delay(Timeout.Infinite, token));
                    continue;
                }

                var before = Revisions.Count;
                await Task.WhenAny(StartNextPageAsync(), Task.Delay(Timeout.Infinite, token));
                if (Revisions.Count == before && !IsLoading && !IsLoadingNext)
                    break;
            }
        }

        /// <summary>
        ///     Loads older revisions in big pages, up to `SearchLimit` of them or to the start of the history.
        ///     The next call continues.
        /// </summary>
        public async Task SearchOlderAsync()
        {
            if (_cancellation == null || IsSearching)
                return;

            var search = CancellationTokenSource.CreateLinkedTokenSource(_cancellation.Token);
            var token = search.Token;
            _search = search;
            _isSearchFailed = false;
            IsSearching = true;

            // An old error does not stop a new attempt.
            if (!IsLoading)
            {
                _isNextFailed = false;
                ErrorText = null;
            }

            try
            {
                while ((IsLoading || IsLoadingNext) && !token.IsCancellationRequested)
                    await Task.WhenAny(IsLoading ? _firstPage : _nextPage, Task.Delay(Timeout.Infinite, token));

                var loaded = 0;
                while (!token.IsCancellationRequested && ErrorText == null && !IsEndReached && Revisions.Count > 0 && loaded < SearchLimit)
                    loaded += await LoadOlderAsync(SearchPageSize, token);
            }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested)
                {
                    IsLoadingNext = false;
                    _isSearchFailed = true;
                    ErrorText = e.Message;
                }
            }
            finally
            {
                // `StopSearch` has already done this, and another search may be running.
                if (_search == search)
                {
                    _search = null;
                    IsSearching = false;
                }

                search.Dispose();
            }
        }

        public void SearchOlder()
        {
            _ = SearchOlderAsync();
        }

        /// <summary>Cancels the running request of the search. The loaded pages stay.</summary>
        public void StopSearch()
        {
            if (_search == null)
                return;

            var search = _search;
            _search = null;

            // An ordinary page, which the search may be waiting for, goes on.
            if (IsLoadingNext && _isSearchPage)
                IsLoadingNext = false;

            IsSearching = false;
            search.Cancel();
        }

        /// <summary>Repeats the failed request.</summary>
        public Task RetryAsync()
        {
            if (_isSearchFailed)
                return SearchOlderAsync();

            if (!_isNextFailed)
                return RefreshAsync();

            _isNextFailed = false;
            ErrorText = null;
            return StartNextPageAsync();
        }

        public void Retry()
        {
            _ = RetryAsync();
        }

        public void Close()
        {
            StopSearch();
            _cancellation?.Cancel();
            _cancellation = null;
            _detail?.Close();
        }

        private Task StartNextPageAsync()
        {
            if (IsLoading)
            {
                _isNextWanted = true;
                return Task.CompletedTask;
            }

            if (_cancellation == null || IsLoadingNext || IsSearching || IsEndReached || ErrorText != null || Revisions.Count == 0)
                return Task.CompletedTask;

            return _nextPage = LoadNextAsync(_cancellation.Token);
        }

        private async Task LoadNextAsync(CancellationToken token)
        {
            try
            {
                await LoadOlderAsync(Commands.SvnLogCommand.PageSize, token);
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested)
                    return;

                IsLoadingNext = false;
                _isNextFailed = true;
                ErrorText = e.Message;
            }
        }

        /// <summary>
        ///     Appends up to `size` revisions older than the loaded ones, to the list and to the cache. Returns how many
        ///     came. On a failure `IsLoadingNext` is left to the caller.
        /// </summary>
        private async Task<int> LoadOlderAsync(int size, CancellationToken token)
        {
            var shown = _history;
            var args = Commands.SvnLogCommand.GetNextPageArguments(_repositoryRoot, Path, Revisions[0].Revision, Revisions[^1].Revision, size);
            _isSearchPage = size == SearchPageSize;
            IsLoadingNext = true;

            byte[] page;
            try
            {
                page = await RunAsync(args, token);
            }
            catch (Commands.SvnException e) when (!token.IsCancellationRequested && e.Message.Contains("E195012", StringComparison.Ordinal))
            {
                // The page starts before the history does.
                IsEndReached = true;
                IsLoadingNext = false;
                return 0;
            }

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
            IsEndReached = IsEnd(pageCount, revisions[^1].Revision, size);
            IsLoadingNext = false;
            return pageCount;
        }

        /// <summary>
        ///     A list with new rows has lost its selection. A binding does not set the same object twice, so null
        ///     goes first.
        /// </summary>
        private void SelectAgain()
        {
            var selected = _selectedRevision;
            _selectedRevision = null;
            OnPropertyChanged(nameof(SelectedRevision));
            _selectedRevision = selected;
            OnPropertyChanged(nameof(SelectedRevision));
        }

        private IEnumerable<Models.SvnRevision> FilterRevisions()
        {
            foreach (var revision in Revisions)
            {
                if (Matches(revision, _filter))
                    yield return revision;
            }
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
            Sync(VisibleRevisions, [.. FilterRevisions()]);
            _isSyncing = false;
            UpdateMark();
            OnPropertyChanged(nameof(SearchSummary));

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
        private bool _isSearching = false;
        private bool _isSearchFailed = false;
        private bool _isSearchPage = false;
        private Task _firstPage = null;
        private Task _nextPage = null;
        private CancellationTokenSource _search = null;
        private ObservableCollection<Models.SvnRevision> _visible = [];
        private string _filter = "";
        private bool _isEndReached = false;
        private bool _isBranchMissing = false;
        private bool _isOtherPath = false;
        private string _errorText = null;
    }
}
