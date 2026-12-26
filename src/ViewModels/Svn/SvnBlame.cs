using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>
    ///     Blame of the revision selected in the history of a file. All members are used from the UI thread, `svn`
    ///     and the cache work in background.
    /// </summary>
    public class SvnBlame : ObservableObject
    {
        /// <summary>By default blame looks at this many changes of the file: a whole history may take minutes.</summary>
        public const int Depth = 100;

        /// <summary>For the editor while there is no blame: it fails on null.</summary>
        public static Models.BlameData NoData { get; } = new();

        /// <summary>Never null: the editor of the upstream cannot lose its data. Empty when there is nothing to show.</summary>
        public Models.BlameData Data
        {
            get => _data;
            private set
            {
                if (SetProperty(ref _data, value))
                {
                    OnPropertyChanged(nameof(HasData));
                    OnPropertyChanged(nameof(CanRunFull));
                }
            }
        }

        public bool HasData => _data.LineInfos.Count > 0;

        /// <summary>The path the file had in the shown revision, for the syntax highlighting.</summary>
        public string FilePath
        {
            get => _filePath;
            private set => SetProperty(ref _filePath, value);
        }

        /// <summary>A short blame is being loaded: there is nothing to show yet.</summary>
        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                    OnPropertyChanged(nameof(CanRunFull));
            }
        }

        public bool IsFullRunning
        {
            get => _isFullRunning;
            private set
            {
                if (SetProperty(ref _isFullRunning, value))
                    OnPropertyChanged(nameof(CanRunFull));
            }
        }

        public bool CanRunFull => HasData && !_isFull && !_isLoading && !_isFullRunning;

        /// <summary>How far the shown blame looks back.</summary>
        public string RangeText
        {
            get => _rangeText;
            private set => SetProperty(ref _rangeText, value);
        }

        /// <summary>Why there are no lines, e.g. of a binary file. Or null.</summary>
        public string Message
        {
            get => _message;
            private set => SetProperty(ref _message, value);
        }

        public string ErrorText
        {
            get => _errorText;
            private set => SetProperty(ref _errorText, value);
        }

        /// <summary>The revision of the selected line, e.g. `r12` or `< r5`. Null when no line is selected.</summary>
        public string LineRevision
        {
            get => _lineRevision;
            private set => SetProperty(ref _lineRevision, value);
        }

        public string LineAuthor
        {
            get => _lineAuthor;
            private set => SetProperty(ref _lineAuthor, value);
        }

        /// <summary>First line of the message of the revision of the line. Empty when the list has not loaded it.</summary>
        public string LineMessage
        {
            get => _lineMessage;
            private set => SetProperty(ref _lineMessage, value);
        }

        /// <summary>The revision of the selected line is not the shown one.</summary>
        public bool CanGoToRevision
        {
            get => _canGoToRevision;
            private set => SetProperty(ref _canGoToRevision, value);
        }

        /// <summary>The ANSI code page of files which are not UTF-8, the one of the system by default.</summary>
        public System.Text.Encoding Ansi { get; init; } = null;

        public SvnBlame(SvnHistory history, Models.SvnInfo repository, Commands.SvnCache cache, Commands.SvnRunner run, TimeSpan pause)
        {
            _history = history;
            _repository = repository;
            _cache = cache;
            _run = run;
            _pause = pause;
        }

        /// <summary>
        ///     Shows the blame of `revision`. The same revision again, e.g. after F5, does nothing unless it failed.
        /// </summary>
        public Task ShowAsync(Models.SvnRevision revision)
        {
            if (_isClosed || revision == null || (revision.Revision == _revision && ErrorText == null))
                return Task.CompletedTask;

            _revision = revision.Revision;
            return LoadAsync(false);
        }

        /// <summary>Looks at the whole history. Only on request: it may run for minutes.</summary>
        public Task RunFullAsync()
        {
            return CanRunFull ? LoadAsync(true) : Task.CompletedTask;
        }

        public void RunFull()
        {
            _ = RunFullAsync();
        }

        /// <summary>Stops a full blame, the short one stays.</summary>
        public void CancelFull()
        {
            if (!IsFullRunning)
                return;

            _cancellation.Cancel();
            _cancellation = new CancellationTokenSource();
            IsFullRunning = false;
        }

        public Task RetryAsync()
        {
            return ErrorText == null || _isClosed ? Task.CompletedTask : LoadAsync(_isFullFailed);
        }

        public void Retry()
        {
            _ = RetryAsync();
        }

        /// <summary>`line` starts from 1.</summary>
        public void SelectLine(int line)
        {
            if (line < 1 || line > _data.LineInfos.Count)
            {
                ClearLine();
                return;
            }

            var info = _data.LineInfos[line - 1];
            _lineNumber = ParseRevision(info.CommitSHA);
            var found = Find(_lineNumber);

            LineRevision = info.CommitSHA;
            LineAuthor = info.Author;
            LineMessage = found?.Subject ?? "";
            CanGoToRevision = _lineNumber > 0 && _lineNumber != _revision;
        }

        /// <summary>
        ///     Selects the revision of the selected line in the list. Older pages are loaded until it is there.
        /// </summary>
        public async Task GoToRevisionAsync()
        {
            var number = _lineNumber;
            if (!CanGoToRevision)
                return;

            var token = _cancellation.Token;
            while (Find(number) == null && !token.IsCancellationRequested)
            {
                var count = _history.Revisions.Count;
                await _history.EnsureLoadedAsync(count + 1, token);
                if (_history.Revisions.Count == count)
                    break;
            }

            if (!token.IsCancellationRequested && Find(number) is { } revision)
                _history.SelectedRevision = revision;
        }

        public void GoToRevision()
        {
            _ = GoToRevisionAsync();
        }

        public void Close()
        {
            _isClosed = true;
            _cancellation?.Cancel();
        }

        private async Task LoadAsync(bool full)
        {
            _cancellation?.Cancel();
            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            var revision = _revision;

            ErrorText = null;
            _isFullFailed = false;

            if (full)
            {
                IsFullRunning = true;
            }
            else
            {
                Clear();
                IsLoading = true;
            }

            try
            {
                var path = Models.SvnRevisionPath.Find(_history.Path, _history.Revisions, revision);
                if (Find(revision) is { } entry && SvnFileHistory.GetFileRevision(entry, path).Changes[0].Action == "D")
                {
                    ShowMessage("The file was deleted in this revision.");
                    return;
                }

                var (start, date) = full ? (1L, default(DateTimeOffset)) : await FindStartAsync(revision, token);
                token.ThrowIfCancellationRequested();

                // Text first: a binary or a huge file needs no blame.
                var content = await ReadAsync(Commands.SvnCatCommand.GetArguments(_repository.RepositoryRoot, path, revision), path, "cat", !full, token);
                if (content.Length > Commands.SvnDiffCommand.MaxFileSize)
                {
                    ShowMessage("The file is too large for blame.");
                    return;
                }

                if (Array.IndexOf(content, (byte)0) >= 0)
                {
                    ShowMessage("Binary file.");
                    return;
                }

                var args = Commands.SvnBlameCommand.GetArguments(_repository.RepositoryRoot, path, start, revision);
                var output = await ReadAsync(args, path, $"blame {start.ToString(CultureInfo.InvariantCulture)}", !full, token);
                var ansi = Ansi;
                var (data, isBinary) = await Task.Run(() =>
                {
                    var lines = Commands.SvnBlameCommand.Parse(output);
                    return lines == null
                        ? (null, true)
                        : (Commands.SvnBlameCommand.Build(path, content, lines, start, date, ansi), false);
                }, token);
                token.ThrowIfCancellationRequested();

                if (isBinary)
                {
                    ShowMessage("Binary file.");
                    return;
                }

                if (data.LineInfos.Count == 0)
                {
                    ShowMessage("The file is empty.");
                    return;
                }

                ClearLine();
                _isFull = start <= 1;
                FilePath = path;
                RangeText = _isFull ? "Whole history" : $"Changes since r{start.ToString(CultureInfo.InvariantCulture)}";
                Data = data;
                IsLoading = false;
                IsFullRunning = false;
                OnPropertyChanged(nameof(CanRunFull));
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested)
                    return;

                _isFullFailed = full;
                ErrorText = e.Message;
                IsLoading = false;
                IsFullRunning = false;
            }
        }

        /// <summary>
        ///     The revision of the `Depth`th change of the file, counted from `revision`, and its date. 1 when the
        ///     history is not longer than that.
        /// </summary>
        private async Task<(long, DateTimeOffset)> FindStartAsync(long revision, CancellationToken token)
        {
            while (true)
            {
                var index = IndexOf(revision);
                var needed = index + Depth;
                await _history.EnsureLoadedAsync(needed, token);
                token.ThrowIfCancellationRequested();

                // A newer page may have moved the revision down the list meanwhile.
                index = IndexOf(revision);
                var revisions = _history.Revisions;
                if (index + Depth <= revisions.Count)
                {
                    var start = revisions[index + Depth - 1];
                    var isOldest = index + Depth == revisions.Count && _history.IsEndReached;
                    return isOldest ? (1L, default) : (start.Revision, start.Date);
                }

                if (_history.IsEndReached)
                    return (1L, default);

                if (index + Depth == needed)
                    throw new Commands.SvnException(_history.ErrorText ?? "Cannot load the history of the file.");
            }
        }

        /// <summary>Past revisions do not change, so both outputs are kept on disk.</summary>
        private async Task<byte[]> ReadAsync(List<string> args, string path, string kind, bool wait, CancellationToken token)
        {
            var key = _cache == null || _repository.RepositoryUUID.Length == 0
                ? null
                : Commands.SvnCache.GetKey(_repository.RepositoryUUID, path, _revision.ToString(CultureInfo.InvariantCulture), kind);

            var cached = key == null ? null : await Task.Run(() => _cache.Get(key), token);
            token.ThrowIfCancellationRequested();
            if (cached != null)
                return cached;

            // Only requests to the server wait.
            if (wait)
                await Task.Delay(_pause, token);

            var output = await Task.Run(async () =>
            {
                var result = await _run(args, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (key != null)
                    _cache.Put(key, result);

                return result;
            }, token);
            token.ThrowIfCancellationRequested();
            return output;
        }

        private void ShowMessage(string message)
        {
            Clear();
            Message = message;
            IsLoading = false;
            IsFullRunning = false;
        }

        private void Clear()
        {
            ClearLine();
            _isFull = false;
            IsFullRunning = false;
            Message = null;
            RangeText = "";
            Data = new Models.BlameData();
        }

        private void ClearLine()
        {
            _lineNumber = 0;
            LineRevision = null;
            LineAuthor = null;
            LineMessage = null;
            CanGoToRevision = false;
        }

        private int IndexOf(long revision)
        {
            var revisions = _history.Revisions;
            for (var i = 0; i < revisions.Count; i++)
            {
                if (revisions[i].Revision <= revision)
                    return i;
            }

            return revisions.Count;
        }

        private Models.SvnRevision Find(long revision)
        {
            var index = IndexOf(revision);
            return index < _history.Revisions.Count && _history.Revisions[index].Revision == revision ? _history.Revisions[index] : null;
        }

        /// <summary>0 for a line older than the blamed range.</summary>
        private static long ParseRevision(string text)
        {
            return long.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        }

        private readonly SvnHistory _history;
        private readonly Models.SvnInfo _repository;
        private readonly Commands.SvnCache _cache;
        private readonly Commands.SvnRunner _run;
        private readonly TimeSpan _pause;

        private CancellationTokenSource _cancellation = null;
        private long _revision = 0;
        private long _lineNumber = 0;
        private Models.BlameData _data = new();
        private string _filePath = "";
        private bool _isFull = false;
        private bool _isFullFailed = false;
        private bool _isLoading = false;
        private bool _isFullRunning = false;
        private bool _isClosed = false;
        private bool _canGoToRevision = false;
        private string _rangeText = "";
        private string _message = null;
        private string _errorText = null;
        private string _lineRevision = null;
        private string _lineAuthor = null;
        private string _lineMessage = null;
    }
}
