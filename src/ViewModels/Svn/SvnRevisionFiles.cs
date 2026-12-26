using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>
    ///     All files of the shown branch or folder as they were in a revision, shown as a flat list of rows with a
    ///     depth, and the content of the selected file. A past revision does not change, so whatever is read once
    ///     is cached and never read again.
    ///
    ///     All members are used from the UI thread, `svn` and the cache work in background.
    /// </summary>
    public class SvnRevisionFiles : ObservableObject
    {
        /// <summary>The path of the root and the revision, shown above the tree.</summary>
        public string Title => $"^/{_rootPath}@r{_revision}";

        public ObservableCollection<SvnRevisionFile> Rows { get; } = [];

        public SvnRevisionFile SelectedRow
        {
            get => _selected;
            set
            {
                // The list box pushes null or another row while its items change.
                if (!_isSyncing && value != null && SetProperty(ref _selected, value) && !value.IsFolder)
                    _ = ShowAsync(value);
            }
        }

        /// <summary>The path of the file whose content is shown, or null.</summary>
        public string FilePath
        {
            get => _filePath;
            private set => SetProperty(ref _filePath, value);
        }

        /// <summary>
        ///     For `RevisionFileContentViewer`: `Null`, `RevisionTextFile`, `SvnDiffMessage` or `SvnDiffLoading`.
        /// </summary>
        public object Content
        {
            get => _content;
            private set => SetProperty(ref _content, value);
        }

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

        /// <summary>`rootPath` is the path the shown branch or folder had in `revision`.</summary>
        public SvnRevisionFiles(Models.SvnInfo repository, string rootPath, long revision, Commands.SvnCache cache, Commands.SvnRunner run, TimeSpan pause)
        {
            _repository = repository;
            _rootPath = rootPath;
            _revision = revision;
            _cache = cache;
            _run = run;
            _pause = pause;
        }

        /// <summary>Folders, then files, each by name.</summary>
        public static List<Models.SvnListEntry> Sort(IEnumerable<Models.SvnListEntry> entries)
        {
            var sorted = entries.ToList();
            sorted.Sort((l, r) => l.IsDirectory == r.IsDirectory
                ? Models.NumericSort.Compare(l.Name, r.Name)
                : (l.IsDirectory ? -1 : 1));
            return sorted;
        }

        /// <summary>
        ///     Text of a file, or a message for a binary one. A file with a zero byte is binary. `ansi` replaces
        ///     the code page of the system in tests.
        /// </summary>
        public static object Decode(string path, byte[] data, Encoding ansi = null)
        {
            if (Array.IndexOf(data, (byte)0) >= 0)
                return new Models.SvnDiffMessage("Binary file", FormatSize(data.Length));

            var start = data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
            var text = start == 0 ? data : data[start..];
            var encoding = Commands.SvnDiffParser.DetectEncoding([text], ansi);
            return new Models.RevisionTextFile { FileName = path, Content = encoding.GetString(text) };
        }

        /// <summary>Lists the root. The server is asked after the pause, the cache is shown without it.</summary>
        public Task LoadAsync()
        {
            return ListAsync(_root, _pause);
        }

        /// <summary>Lists the failed folders again.</summary>
        public Task RetryAsync()
        {
            return Task.WhenAll(Walk(_root).Where(x => x.HasError).ToList().Select(x => ListAsync(x, TimeSpan.Zero)));
        }

        public void Retry()
        {
            _ = RetryAsync();
        }

        public Task ToggleAsync(SvnRevisionFile folder)
        {
            if (!folder.IsExpanded)
                return ExpandAsync(folder);

            Collapse(folder);
            return Task.CompletedTask;
        }

        public async Task ExpandAsync(SvnRevisionFile folder)
        {
            if (folder.IsExpanded || !folder.CanExpand)
                return;

            folder.IsExpanded = true;
            if (folder.Children != null)
                ShowChildren(folder);
            else if (!folder.IsLoading)
                await ListAsync(folder, TimeSpan.Zero);
        }

        public void Collapse(SvnRevisionFile folder)
        {
            if (!folder.IsFolder || !folder.IsExpanded)
                return;

            folder.IsExpanded = false;

            var index = Rows.IndexOf(folder);
            var selectFolder = false;
            _isSyncing = true;
            while (index >= 0 && index + 1 < Rows.Count && Rows[index + 1].Depth > folder.Depth)
            {
                selectFolder |= Rows[index + 1] == _selected;
                Rows.RemoveAt(index + 1);
            }

            _isSyncing = false;

            // A hidden row cannot stay selected: its folder takes the selection. The shown file stays.
            if (selectFolder)
                SelectedRow = folder;
            else
                OnPropertyChanged(nameof(SelectedRow));

            UpdateError();
        }

        /// <summary>Text for the clipboard: the path from the root of the tree, or the URL.</summary>
        public string GetPathText(SvnRevisionFile file, bool asUrl)
        {
            return asUrl ? Models.SvnUrl.Encode(_repository.RepositoryRoot, GetRepositoryPath(file)) : file.Path;
        }

        /// <summary>Creates the diff in the history of a file.</summary>
        public SvnRevisionDetail.DiffFactory CreateDiff { get; init; } = null;

        /// <summary>History of a file from this revision and older.</summary>
        public SvnFileHistory CreateFileHistory(SvnRevisionFile file)
        {
            return new SvnFileHistory(_repository, GetRepositoryPath(file), _revision, _cache, _run, CreateDiff) { DiffPause = _pause };
        }

        /// <summary>Cancels all requests.</summary>
        public void Close()
        {
            _cancellation.Cancel();
            _fileCancellation?.Cancel();
        }

        private static string FormatSize(long size)
        {
            return $"Size: {size.ToString("N0", CultureInfo.InvariantCulture)} bytes";
        }

        private static IEnumerable<SvnRevisionFile> Walk(SvnRevisionFile folder)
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

        private string GetRepositoryPath(SvnRevisionFile file)
        {
            if (_rootPath.Length == 0)
                return file.Path;

            return file.Path.Length == 0 ? _rootPath : $"{_rootPath}/{file.Path}";
        }

        private string GetCacheKey(string path, string kind)
        {
            return _cache == null || _repository.RepositoryUUID.Length == 0
                ? null
                : Commands.SvnCache.GetKey(_repository.RepositoryUUID, path, _revision.ToString(CultureInfo.InvariantCulture), kind);
        }

        private async Task ListAsync(SvnRevisionFile folder, TimeSpan pause)
        {
            var token = _cancellation.Token;
            if (token.IsCancellationRequested)
                return;

            folder.ErrorText = null;
            folder.IsLoading = true;
            UpdateError();

            try
            {
                var path = GetRepositoryPath(folder);
                var key = GetCacheKey(path, "list");
                var entries = await Task.Run(async () =>
                {
                    if (key != null && _cache.Get(key) is { } cached)
                        return Commands.SvnListCommand.Parse(cached);

                    await Task.Delay(pause, token);
                    var peg = _revision.ToString(CultureInfo.InvariantCulture);
                    var output = await _run(Commands.SvnListCommand.GetArguments(_repository.RepositoryRoot, path, peg), token);
                    token.ThrowIfCancellationRequested();

                    // Parsed first: only a complete output is stored.
                    var parsed = Commands.SvnListCommand.Parse(output);
                    if (key != null)
                        _cache.Put(key, output);

                    return parsed;
                }, token);
                token.ThrowIfCancellationRequested();

                folder.Children = Sort(entries).ConvertAll(x => new SvnRevisionFile(folder, x));
                folder.IsLoading = false;

                // Not when it, or a parent, was collapsed meanwhile.
                if (folder.IsExpanded)
                    ShowChildren(folder);
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested)
                    return;

                folder.IsLoading = false;
                folder.ErrorText = e.Message;
            }

            UpdateError();
        }

        /// <summary>Adds the rows of an expanded folder after its own row.</summary>
        private void ShowChildren(SvnRevisionFile folder)
        {
            var index = 0;
            if (folder != _root)
            {
                index = Rows.IndexOf(folder) + 1;
                if (index == 0)
                    return;
            }

            var rows = new List<SvnRevisionFile>();
            Collect(folder, rows);

            _isSyncing = true;
            foreach (var row in rows)
                Rows.Insert(index++, row);
            _isSyncing = false;

            OnPropertyChanged(nameof(SelectedRow));
            UpdateError();
        }

        private static void Collect(SvnRevisionFile folder, List<SvnRevisionFile> rows)
        {
            if (!folder.IsExpanded || folder.Children == null)
                return;

            foreach (var child in folder.Children)
            {
                rows.Add(child);
                Collect(child, rows);
            }
        }

        private void UpdateError()
        {
            IsLoading = _root.IsLoading;

            var failed = _root.HasError ? _root : Rows.FirstOrDefault(x => x.IsExpanded && x.HasError);
            ErrorText = failed == null ? null
                : failed == _root ? failed.ErrorText
                : $"{failed.Path}: {failed.ErrorText}";
        }

        /// <summary>
        ///     The name above the content changes together with the content: the previous file is never shown
        ///     under the name of the next one.
        /// </summary>
        private async Task ShowAsync(SvnRevisionFile file)
        {
            // The same file again, e.g. after a folder was selected: nothing to do unless it failed.
            if (file == _file && !_isFileFailed)
                return;

            _fileCancellation?.Cancel();
            _fileCancellation = new CancellationTokenSource();
            var token = _fileCancellation.Token;
            if (_cancellation.IsCancellationRequested)
                return;

            _file = file;
            _isFileFailed = false;

            if (file.Size > Commands.SvnDiffCommand.MaxFileSize)
            {
                Show(file, new Models.SvnDiffMessage("File is too large to show", FormatSize(file.Size)));
                return;
            }

            if (file.Size == 0)
            {
                Show(file, new Models.SvnDiffMessage("Empty file"));
                return;
            }

            try
            {
                var path = GetRepositoryPath(file);
                var key = GetCacheKey(path, "cat");
                var cached = key == null ? null : await Task.Run(() =>
                {
                    var data = _cache.Get(key);
                    return data == null ? null : Decode(file.Path, data);
                }, token);
                token.ThrowIfCancellationRequested();

                if (cached != null)
                {
                    Show(file, cached);
                    return;
                }

                Show(file, new Models.SvnDiffLoading());
                var content = await Task.Run(async () =>
                {
                    await Task.Delay(_pause, token);
                    var output = await _run(Commands.SvnCatCommand.GetArguments(_repository.RepositoryRoot, path, _revision), token);
                    token.ThrowIfCancellationRequested();
                    if (key != null)
                        _cache.Put(key, output);

                    return Decode(file.Path, output);
                }, token);
                token.ThrowIfCancellationRequested();

                Show(file, content);
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested)
                    return;

                _isFileFailed = true;
                Show(file, new Models.SvnDiffMessage("Cannot load file", e.Message));
            }
        }

        private void Show(SvnRevisionFile file, object content)
        {
            FilePath = file.Path;
            Content = content;
        }

        private readonly Models.SvnInfo _repository;
        private readonly string _rootPath;
        private readonly long _revision;
        private readonly Commands.SvnCache _cache;
        private readonly Commands.SvnRunner _run;
        private readonly TimeSpan _pause;
        private readonly SvnRevisionFile _root = new();
        private readonly CancellationTokenSource _cancellation = new();

        private CancellationTokenSource _fileCancellation = null;
        private SvnRevisionFile _selected = null;
        private SvnRevisionFile _file = null;
        private object _content = Models.Null.Instance;
        private string _filePath = null;
        private string _errorText = null;
        private bool _isFileFailed = false;
        private bool _isSyncing = false;
        private bool _isLoading = false;
    }
}
