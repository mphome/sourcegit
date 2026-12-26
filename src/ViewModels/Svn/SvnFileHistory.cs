using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>
    ///     The window with the history of one file. The list and the paging are `SvnHistory`, the diff is the one of
    ///     `SvnRevisionDetail` of a revision which has the change of this file only.
    /// </summary>
    public class SvnFileHistory : ObservableObject
    {
        /// <summary>The path of the file in the repository, or in the working copy until it is found.</summary>
        public string Title => _history?.Title ?? _filePath;

        /// <summary>Null until the address of the file is known, and when the file has no history.</summary>
        public SvnHistory History
        {
            get => _history;
            private set
            {
                if (SetProperty(ref _history, value))
                    OnPropertyChanged(nameof(Title));
            }
        }

        /// <summary>The file was never committed.</summary>
        public bool HasNoHistory
        {
            get => _hasNoHistory;
            private set => SetProperty(ref _hasNoHistory, value);
        }

        /// <summary>The address of a file of the working copy is being read.</summary>
        public bool IsResolving
        {
            get => _isResolving;
            private set => SetProperty(ref _isResolving, value);
        }

        /// <summary>Why the address is not known. Errors of the history are kept by it.</summary>
        public string ErrorText
        {
            get => _errorText;
            private set => SetProperty(ref _errorText, value);
        }

        /// <summary>Blame of the selected revision is shown in place of its change.</summary>
        public bool IsBlameMode
        {
            get => _isBlameMode;
            set
            {
                if (!SetProperty(ref _isBlameMode, value))
                    return;

                OnPropertyChanged(nameof(IsChangeMode));
                ApplyMode();
            }
        }

        public bool IsChangeMode
        {
            get => !_isBlameMode;
            set => IsBlameMode = !value;
        }

        /// <summary>Null until the blame mode is opened.</summary>
        public SvnBlame Blame
        {
            get => _blame;
            private set => SetProperty(ref _blame, value);
        }

        public TimeSpan DiffPause { get; init; } = TimeSpan.FromMilliseconds(200);

        /// <summary>A file of the working copy. `run` must work in its root, `filePath` is relative to it.</summary>
        public SvnFileHistory(string filePath, Commands.SvnCache cache, Commands.SvnRunner run, SvnRevisionDetail.DiffFactory createDiff)
        {
            _filePath = filePath;
            _isWorkingFile = true;
            _cache = cache;
            _run = run;
            _createDiff = createDiff;
        }

        /// <summary>A file of a past revision: its history from `peg` and older.</summary>
        public SvnFileHistory(
            Models.SvnInfo repository,
            string repositoryPath,
            long peg,
            Commands.SvnCache cache,
            Commands.SvnRunner run,
            SvnRevisionDetail.DiffFactory createDiff)
        {
            _filePath = repositoryPath;
            _address = new Models.SvnFileAddress
            {
                RepositoryRoot = repository.RepositoryRoot,
                RepositoryUUID = repository.RepositoryUUID,
                Path = repositoryPath,
            };
            _peg = peg;
            _cache = cache;
            _run = run;
            _createDiff = createDiff;
        }

        /// <summary>
        ///     The revision with the change of one file only. `path` is the one the file had in this revision.
        /// </summary>
        public static Models.SvnRevision GetFileRevision(Models.SvnRevision revision, string path)
        {
            var found = revision.Changes.Find(x => x.RepositoryPath == path);
            Models.SvnRevisionChange change;
            if (found != null)
            {
                change = new Models.SvnRevisionChange
                {
                    Action = found.Action,
                    Kind = found.Kind,
                    CopyFromPath = found.CopyFromPath,
                    CopyFromRevision = found.CopyFromRevision,
                    TextModified = found.TextModified,
                    PropertiesModified = found.PropertiesModified,
                    WorkTree = found.WorkTree,
                };
            }
            else if (Models.SvnRevisionPath.FindCopy(revision.Changes, path) is { } folder)
            {
                // The file came with a copied folder, e.g. when a branch was created.
                change = new Models.SvnRevisionChange
                {
                    Action = "A",
                    Kind = "file",
                    CopyFromPath = folder.CopyFromPath + path.Substring(folder.RepositoryPath.Length),
                    CopyFromRevision = folder.CopyFromRevision,
                    TextModified = false,
                    WorkTree = folder.WorkTree,
                };
            }
            else
            {
                change = new Models.SvnRevisionChange { Action = "M", Kind = "file", WorkTree = Models.ChangeState.Modified };
            }

            change.Revision = revision.Revision;
            change.RepositoryPath = path;

            var result = new Models.SvnRevision
            {
                Revision = revision.Revision,
                Author = revision.Author,
                Date = revision.Date,
                Message = revision.Message,
                Changes = [change],
            };
            result.SetDisplayPaths();
            return result;
        }

        /// <summary>Also F5: the address of a file of the working copy is read again, then the list.</summary>
        public async Task LoadAsync()
        {
            if (_isClosed)
                return;

            _cancellation?.Cancel();
            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            ErrorText = null;

            if (_isWorkingFile)
            {
                IsResolving = true;
                try
                {
                    var args = Commands.SvnInfoCommand.GetNodeArguments(_filePath);
                    var address = await Task.Run(async () =>
                    {
                        var output = await _run(args, token).ConfigureAwait(false);
                        return Models.SvnFileAddress.Find(Commands.SvnInfoCommand.ParseNodes(output));
                    }, token);
                    token.ThrowIfCancellationRequested();

                    Apply(address);
                    IsResolving = false;
                }
                catch (Exception e)
                {
                    if (!token.IsCancellationRequested)
                    {
                        IsResolving = false;
                        ErrorText = e.Message;
                    }

                    return;
                }
            }
            else if (_history == null)
            {
                Apply(_address);
            }

            if (_history == null)
                return;

            await _history.RefreshAsync();

            // F5 also repeats a failed blame.
            if (_blame != null)
                await _blame.RetryAsync();
        }

        public void Retry()
        {
            _ = LoadAsync();
        }

        /// <summary>Cancels all requests.</summary>
        public void Close()
        {
            _isClosed = true;
            _cancellation?.Cancel();
            _blame?.Close();
            _history?.Close();
        }

        private void Apply(Models.SvnFileAddress address)
        {
            HasNoHistory = address == null;

            // Another address, e.g. after a switch, is another history.
            var key = address == null ? null : $"{address.RepositoryRoot}\n{address.Path}";
            if (key != _key)
            {
                _key = key;
                _blame?.Close();
                Blame = null;
                _history?.Close();
                History = address == null ? null : CreateHistory(address);

                if (_history != null)
                {
                    _repository = new Models.SvnInfo { RepositoryRoot = address.RepositoryRoot, RepositoryUUID = address.RepositoryUUID };
                    _history.PropertyChanged += OnHistoryChanged;
                    ApplyMode();
                }
            }

            if (_history != null)
                _history.WorkingRevision = address.Revision;
        }

        private void ApplyMode()
        {
            if (_history == null)
                return;

            // The diff is asked for only while its tab is open: blame mode has none.
            var tab = _isBlameMode ? 0 : SvnRevisionDetail.ChangesTab;
            _history.DetailTabIndex = tab;
            if (_history.Detail != null)
                _history.Detail.ActiveTabIndex = tab;

            if (_isBlameMode)
            {
                Blame ??= new SvnBlame(_history, _repository, _cache, _run, DiffPause);
                _ = _blame.ShowAsync(_history.SelectedRevision);
            }
        }

        private void OnHistoryChanged(object sender, PropertyChangedEventArgs e)
        {
            // Raised after the list is filled: the start of the blame is counted in it.
            if (_isBlameMode && sender == _history && e.PropertyName == nameof(SvnHistory.Detail) && _blame != null)
                _ = _blame.ShowAsync(_history.SelectedRevision);
        }

        private SvnHistory CreateHistory(Models.SvnFileAddress address)
        {
            return new SvnHistory(address.RepositoryUUID, address.RepositoryRoot, address.Path, _cache, _run, _peg)
            {
                CreateDiff = _createDiff,
                DiffPause = DiffPause,
                DetailTabIndex = SvnRevisionDetail.ChangesTab,
                SelectNewest = true,
                Narrow = GetFileRevision,
            };
        }

        private readonly string _filePath;
        private readonly bool _isWorkingFile = false;
        private readonly Models.SvnFileAddress _address = null;
        private readonly long _peg = 0;
        private readonly Commands.SvnCache _cache;
        private readonly Commands.SvnRunner _run;
        private readonly SvnRevisionDetail.DiffFactory _createDiff;

        private CancellationTokenSource _cancellation = null;
        private SvnHistory _history = null;
        private string _key = null;
        private string _errorText = null;
        private bool _hasNoHistory = false;
        private bool _isResolving = false;
        private bool _isClosed = false;
        private bool _isBlameMode = false;
        private SvnBlame _blame = null;
        private Models.SvnInfo _repository = null;
    }
}
