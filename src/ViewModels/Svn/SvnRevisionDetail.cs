using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>
    ///     The selected revision of a history: its files, the selected file and the diff of it.
    ///     The diff is asked for only while the Changes tab is open.
    /// </summary>
    public class SvnRevisionDetail : ObservableObject
    {
        public const int ChangesTab = 1;

        /// <summary>`previous` is the diff shown until now, or null.</summary>
        public delegate DiffContext DiffFactory(Models.SvnDiffOption option, DiffContext previous);

        /// <summary>Replaced only by a newer copy of the same revision, e.g. with a fixed message.</summary>
        public Models.SvnRevision Revision
        {
            get => _revision;
            set => SetProperty(ref _revision, value);
        }

        public List<Models.Change> Changes { get; }

        /// <summary>The folder of the changed files, shown above them.</summary>
        public string CommonFolder => "/" + _commonFolder;

        public ChangeSelection ChangeSelection
        {
            get => _changeSelection;
            set
            {
                if (SetProperty(ref _changeSelection, value))
                    SelectedChange = value is { Count: 1, HasFolder: false } ? value.Changes[0] as Models.SvnRevisionChange : null;
            }
        }

        public Models.SvnRevisionChange SelectedChange
        {
            get => _selectedChange;
            private set
            {
                if (SetProperty(ref _selectedChange, value))
                    UpdateDiff();
            }
        }

        public int ActiveTabIndex
        {
            get => _activeTabIndex;
            set
            {
                // The tab control pushes -1 while it has no items.
                if (value >= 0 && SetProperty(ref _activeTabIndex, value))
                    UpdateDiff();
            }
        }

        public DiffContext DiffContext
        {
            get => _diffContext;
            private set => SetProperty(ref _diffContext, value);
        }

        public SvnRevisionDetail(
            Models.SvnRevision revision,
            Models.SvnInfo repository,
            string historyPath,
            Commands.SvnCache cache,
            Commands.SvnRunner run,
            DiffFactory createDiff,
            TimeSpan diffPause,
            int activeTabIndex)
        {
            _revision = revision;
            _commonFolder = revision.CommonFolder;
            _repository = repository;
            _historyPath = historyPath;
            _cache = cache;
            _createDiff = createDiff;
            _activeTabIndex = activeTabIndex;

            // Only requests to the server wait: the cache is read before this is called.
            _run = async (args, token) =>
            {
                await Task.Delay(diffPause, token).ConfigureAwait(false);
                return await run(args, token).ConfigureAwait(false);
            };

            Changes = [.. revision.Changes];

            // Folders are listed too: the first file says more.
            var first = revision.Changes.Find(x => x.Kind != "dir") ?? (Changes.Count > 0 ? revision.Changes[0] : null);
            if (first != null)
            {
                _selectedChange = first;
                _changeSelection = new ChangeSelection(new List<Models.Change> { first });
            }

            UpdateDiff();
        }

        /// <summary>
        ///     The path from the root of the shown branch or folder. Paths outside of it, e.g. of the branch it was
        ///     copied from, are from the repository root.
        /// </summary>
        public string GetCopyPath(string repositoryPath)
        {
            return _historyPath.Length > 0 && repositoryPath.StartsWith(_historyPath + "/", StringComparison.Ordinal)
                ? repositoryPath.Substring(_historyPath.Length + 1)
                : repositoryPath;
        }

        /// <summary>Text for the clipboard: paths, or URLs when `asUrl`. A selected folder is copied as itself.</summary>
        public string GetPathsText(ChangeSelection selection, bool asUrl)
        {
            string Format(string path) => asUrl ? Models.SvnUrl.Encode(_repository.RepositoryRoot, path) : GetCopyPath(path);

            // Folders of the tree have display paths.
            if (selection.IsSingleFolder)
                return Format(_commonFolder.Length == 0 ? selection.SingleFolderPath : $"{_commonFolder}/{selection.SingleFolderPath}");

            if (selection.Count == 1)
                return Format(((Models.SvnRevisionChange)selection.Changes[0]).RepositoryPath);

            var builder = new StringBuilder();
            foreach (var change in selection.Changes)
                builder.AppendLine(Format(((Models.SvnRevisionChange)change).RepositoryPath));

            return builder.ToString();
        }

        /// <summary>Cancels a running request of the diff.</summary>
        public void Close()
        {
            _isClosed = true;
            _cancellation?.Cancel();
        }

        private void UpdateDiff()
        {
            if (_isClosed || _selectedChange == _diffChange)
                return;

            // The selection may change on the Changes tab only, so another tab never has to drop a diff.
            if (_selectedChange != null && _activeTabIndex != ChangesTab)
                return;

            _cancellation?.Cancel();
            _diffChange = _selectedChange;

            if (_selectedChange == null || _createDiff == null)
            {
                _diffOption = null;
                DiffContext = null;
                return;
            }

            _cancellation = new CancellationTokenSource();
            var option = new Models.SvnDiffOption(_selectedChange, _repository, _cache, _run, _cancellation.Token)
            {
                ShowLoadingAtOnce = _diffOption is { IsLoaded: false },
            };

            _diffOption = option;
            DiffContext = _createDiff(option, _diffContext);
        }

        private readonly string _commonFolder;
        private readonly Models.SvnInfo _repository;
        private readonly string _historyPath;
        private readonly Commands.SvnCache _cache;
        private readonly Commands.SvnRunner _run;
        private readonly DiffFactory _createDiff;

        private Models.SvnRevision _revision;
        private ChangeSelection _changeSelection = new(null);
        private Models.SvnRevisionChange _selectedChange = null;
        private Models.SvnRevisionChange _diffChange = null;
        private Models.SvnDiffOption _diffOption = null;
        private DiffContext _diffContext = null;
        private CancellationTokenSource _cancellation = null;
        private int _activeTabIndex = 0;
        private bool _isClosed = false;
    }
}
