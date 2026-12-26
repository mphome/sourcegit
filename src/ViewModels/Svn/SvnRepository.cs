using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Avalonia.Collections;
using Avalonia.Threading;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>A tab with one SVN working copy. It is changed by the commands of changelists and by `svn add`, never its content.</summary>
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

        /// <summary>A command which changes the working copy is running. Only one at a time.</summary>
        public bool IsWriting
        {
            get => _isWriting;
            private set => SetProperty(ref _isWriting, value);
        }

        /// <summary>Why the last command which changes the working copy failed. A refresh keeps it.</summary>
        public string CommandErrorText
        {
            get => _commandErrorText;
            private set => SetProperty(ref _commandErrorText, value);
        }

        /// <summary>The command of the failed load, shortened. Or null.</summary>
        public string ErrorCommand
        {
            get => _errorCommand;
            private set => SetProperty(ref _errorCommand, value);
        }

        /// <summary>The command of `CommandErrorText`, shortened. Or null.</summary>
        public string FailedCommand
        {
            get => _failedCommand;
            private set => SetProperty(ref _failedCommand, value);
        }

        /// <summary>The commands which changed the working copy, or tried to. The newest first.</summary>
        public AvaloniaList<CommandLog> Logs { get; } = [];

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

        /// <summary>
        ///     The working copy whose branch history is shown, or null when a folder of `Tree` is selected.
        ///     Exactly one row of the two lists is selected.
        /// </summary>
        public SvnWorkingCopyItem SelectedWorkingCopy
        {
            get => _selectedCopyPath == null ? null : _workingCopies.Find(x => x.FullPath == _selectedCopyPath);
            set
            {
                // The list box pushes null while its items are replaced.
                if (value != null && value.FullPath != _selectedCopyPath)
                {
                    _tree?.ClearSelection();
                    SelectCopy(value.FullPath, SelectionPause);
                }
            }
        }

        /// <summary>Folders of the repository. Null until the dashboard is opened: it reads the server.</summary>
        public SvnRepositoryTree Tree
        {
            get => _tree;
            private set => SetProperty(ref _tree, value);
        }

        /// <summary>Runs `svn` in the root of the working copy.</summary>
        public Commands.SvnRunner Run { get; init; }

        /// <summary>Runs the commands which change the working copy.</summary>
        public Commands.SvnWriter Write { get; init; }

        /// <summary>
        ///     Opens an entry of the log, `Complete` closes it. All calls are made on the UI thread: `CommandLog`
        ///     would block another one until the UI thread takes its line.
        /// </summary>
        public Func<string, (Models.ICommandLog Log, Action Complete)> OpenLog { get; init; }

        /// <summary>Hands a result of the background load to the UI thread.</summary>
        public Action<Action> Dispatch { get; init; } = action => Dispatcher.UIThread.Post(action);

        /// <summary>Why a name cannot be given to a changelist, or null.</summary>
        public Func<string, string> CheckChangelistName { get; init; } = Models.SvnChangelist.CheckName;

        /// <summary>The running or the last load of `Refresh`.</summary>
        public Task Loading { get; private set; } = Task.CompletedTask;

        /// <summary>Of the past revisions. Null for the folder of the application.</summary>
        public Commands.SvnCache Cache { get; init; }

        /// <summary>The first tab of a revision. Null for the setting of the application.</summary>
        public int? InitialDetailTab { get; init; }

        /// <summary>How long a row must stay selected before the server is asked for its history.</summary>
        public TimeSpan SelectionPause { get; init; } = TimeSpan.FromMilliseconds(200);

        public SvnRepository(string fullPath)
        {
            FullPath = fullPath;
            _selectedCopyPath = fullPath;
            Run = (args, token) => Commands.SvnCommand.RunAsync(FullPath, args, token);
            Write = args => Commands.SvnCommand.RunWriteAsync(FullPath, args);
            OpenLog = name =>
            {
                var log = new CommandLog(name);
                Logs.Insert(0, log);
                return (log, log.Complete);
            };
        }

        /// <summary>Reloads in background. A running reload is cancelled and its result is dropped.</summary>
        public void Refresh()
        {
            _cancellation?.Cancel();
            _cancellation = new CancellationTokenSource();

            var token = _cancellation.Token;
            IsLoading = true;
            // Not cancelled before it starts: `Loading` is awaited.
            Loading = Task.Run(() => LoadAsync(token));

            if (!IsDashboardVisible)
                return;

            if (_history != null)
                _ = _history.RefreshAsync();
            if (_tree != null)
                _ = _tree.RefreshAsync();
        }

        public void Close()
        {
            _cancellation?.Cancel();
            _cancellation = null;
            _isClosed = true;
            _history?.Close();
            _tree?.Close();
        }

        /// <summary>History of a file of this working copy. The window does not depend on this page.</summary>
        public SvnFileHistory CreateFileHistory(Models.SvnChange change)
        {
            var workingCopy = FullPath;
            return new SvnFileHistory(change.Path, GetCache(), Run, (option, previous) => new DiffContext(workingCopy, option, previous));
        }

        public void DismissCommandError()
        {
            CommandErrorText = null;
            FailedCommand = null;
        }

        /// <summary>The names of the shown changelists.</summary>
        public List<string> GetChangelistNames()
        {
            return _groups.FindAll(x => x.IsChangelist).ConvertAll(x => x.Name);
        }

        /// <summary>The files of the selection which can change their changelist. A folder stands for its files.</summary>
        public static List<Models.SvnChange> GetMovable(ChangeSelection selection)
        {
            var files = new List<Models.SvnChange>();
            foreach (var change in selection?.Changes ?? [])
            {
                if (change is Models.SvnChange file && Models.SvnChangelist.CanMove(file))
                    files.Add(file);
            }

            return files;
        }

        public Task MoveToChangelistAsync(List<string> paths, string name)
        {
            return WriteAsync(name, async () =>
            {
                ThrowIfBadName(name);
                await RunBatchesAsync(Commands.SvnChangelistCommand.GetAssignArguments(name, paths));
            });
        }

        public Task RemoveFromChangelistAsync(List<string> paths)
        {
            return WriteAsync(null, () => RunBatchesAsync(Commands.SvnChangelistCommand.GetRemoveArguments(paths)));
        }

        /// <summary>Moves all files of a changelist, the unchanged ones too, to a new one.</summary>
        public Task RenameChangelistAsync(string oldName, string newName)
        {
            return WriteAsync(newName, async () =>
            {
                ThrowIfBadName(newName);

                var (all, paths) = await ReadChangelistAsync(oldName);
                if (all.Exists(x => x.Changelist == newName))
                    throw new Commands.SvnException($"Changelist '{newName}' already exists.");

                await RunBatchesAsync(Commands.SvnChangelistCommand.GetAssignArguments(newName, paths));
            });
        }

        /// <summary>Takes all files out of a changelist. Their content is not touched.</summary>
        public Task RemoveChangelistAsync(string name)
        {
            return WriteAsync(null, async () =>
            {
                var (_, paths) = await ReadChangelistAsync(name);
                await RunBatchesAsync(Commands.SvnChangelistCommand.GetRemoveArguments(paths));
            });
        }

        /// <summary>The unversioned files and folders of the selection.</summary>
        public static List<Models.SvnChange> GetAddable(ChangeSelection selection)
        {
            var found = new List<Models.SvnChange>();
            foreach (var change in selection?.Changes ?? [])
            {
                if (change is Models.SvnChange item && Models.SvnAdd.CanAdd(item))
                    found.Add(item);
            }

            return found;
        }

        /// <summary>
        ///     Adds unversioned files and folders, folders `withContents` or alone. With `changelist` the files added
        ///     by this command go into it; folders cannot.
        /// </summary>
        public Task AddAsync(List<Models.SvnChange> items, bool withContents, string changelist = null)
        {
            return WriteAsync(changelist, async () =>
            {
                if (changelist != null)
                    ThrowIfBadName(changelist);

                // What is not unversioned anymore is skipped.
                var unversioned = await ReadUnversionedAsync();
                var files = new List<string>();
                var folders = new List<string>();
                foreach (var item in items)
                {
                    if (unversioned.TryGetValue(item.Path, out var fresh))
                        (fresh.IsDirectory ? folders : files).Add(fresh.Path);
                }

                if (files.Count == 0 && folders.Count == 0)
                    throw new Commands.SvnException("Nothing to add: the selected files are not unversioned anymore.");

                var errors = new List<Commands.SvnException>();
                await RejectLinksAsync(files, folders, errors);
                foreach (var batch in Commands.SvnAddCommand.GetFileArguments(files))
                    await AddBatchAsync(batch, files, errors);

                foreach (var folder in folders)
                    await TryRunAsync(Commands.SvnAddCommand.GetFolderArguments(folder, withContents), errors);

                if (changelist != null)
                    await MoveAddedAsync(changelist, files, folders, errors);

                if (errors.Count > 0)
                {
                    // The command of the first error which has one.
                    throw new Commands.SvnException(Models.SvnAdd.JoinErrors(errors.ConvertAll(x => x.Message)))
                    {
                        Arguments = errors.Find(x => x.Arguments != null)?.Arguments,
                    };
                }
            });
        }

        public void OpenInFileManager()
        {
            Native.OS.OpenInFileManager(FullPath);
        }

        private async Task LoadAsync(CancellationToken token)
        {
            // Shown with a failure.
            List<string> last = null;
            Commands.SvnRunner run = (args, t) => Run(last = args, t);

            try
            {
                var info = await Commands.SvnInfoCommand.GetResultAsync(run, FullPath, token).ConfigureAwait(false);

                // The history does not wait for `svn status`, which is slow in a big working copy.
                Post(token, () => ApplyInfo(info));
                var status = await Commands.SvnStatusCommand.GetResultAsync(run, FullPath, token).ConfigureAwait(false);
                var groups = Models.SvnChangeGroup.Build(status.Changes, status.Unchanged);
                Post(token, () => Apply(status.Changes.Count, groups));

                var workingCopies = await FindWorkingCopiesAsync(info, token).ConfigureAwait(false);
                Post(token, () => ApplyWorkingCopies(workingCopies));
            }
            catch (OperationCanceledException)
            {
                // Replaced by a newer refresh, or the tab is closed.
            }
            catch (Exception e)
            {
                var command = last == null ? null : Models.SvnCommandText.Format(last, MaxShownPaths);
                Post(token, () => Fail(e.Message, command));
            }
        }

        /// <summary>
        ///     Runs a command which changes the working copy, then reads its status again, also after a failure: some
        ///     files may have moved. `target` is the changelist which gets the files, null for `No changelist`.
        ///     Neither F5 nor closing the tab stops the command.
        /// </summary>
        private async Task WriteAsync(string target, Func<Task> command)
        {
            if (IsWriting || _isClosed)
                return;

            IsWriting = true;
            DismissCommandError();
            try
            {
                await command();
            }
            catch (Exception e)
            {
                var args = (e as Commands.SvnException)?.Arguments;
                FailedCommand = args == null ? null : Models.SvnCommandText.Format(args, MaxShownPaths);
                CommandErrorText = e.Message;
            }

            if (!_isClosed)
            {
                // Shown if the selected group is gone.
                _nextGroup = target == null
                    ? (Models.SvnChangeGroupKind.NoChangelist, "No changelist")
                    : (Models.SvnChangeGroupKind.Changelist, target);

                Refresh();
                await Loading;
            }

            IsWriting = false;
        }

        private void ThrowIfBadName(string name)
        {
            if (CheckChangelistName(name) is { } error)
                throw new Commands.SvnException(error);
        }

        /// <summary>`svn add` of a junction succeeds and leaves it obstructed: links are taken out of the targets.</summary>
        private async Task RejectLinksAsync(List<string> files, List<string> folders, List<Commands.SvnException> errors)
        {
            var links = await Task.Run(() => files
                .Concat(folders)
                .Where(x => Models.SvnLink.IsRejected(Path.Combine(FullPath, x)))
                .ToHashSet(StringComparer.Ordinal));

            foreach (var link in links)
                errors.Add(new Commands.SvnException($"'{link}' is a link or junction: SVN cannot add it."));

            files.RemoveAll(links.Contains);
            folders.RemoveAll(links.Contains);
        }

        /// <summary>
        ///     A rejected file stops `svn add`, and the targets after it are not added: the ones which are still
        ///     unversioned are then added one by one.
        /// </summary>
        private async Task AddBatchAsync(List<string> batch, List<string> files, List<Commands.SvnException> errors)
        {
            var failure = new List<Commands.SvnException>();
            if (await TryRunAsync(batch, failure))
                return;

            try
            {
                var targets = new HashSet<string>(batch, StringComparer.Ordinal);
                var status = await ReadStatusAsync();
                var fresh = status.Changes.ToDictionary(x => x.Path, StringComparer.Ordinal);
                var count = errors.Count;
                var isLost = false;

                foreach (var path in files)
                {
                    if (!targets.Contains(Commands.SvnCommand.EscapePath(path)))
                        continue;

                    if (!fresh.TryGetValue(path, out var item))
                        isLost = true;
                    else if (Models.SvnAdd.CanAdd(item))
                        await TryRunAsync(Commands.SvnAddCommand.GetFileArguments([path])[0], errors);
                }

                // E.g. removed from disk meanwhile: no single run tells about it.
                if (isLost && errors.Count == count)
                    errors.AddRange(failure);
            }
            catch (Exception e)
            {
                errors.AddRange(failure);
                errors.Add(AsSvnException(e));
            }
        }

        private async Task MoveAddedAsync(string changelist, List<string> files, List<string> folders, List<Commands.SvnException> errors)
        {
            try
            {
                var selected = new HashSet<string>(files, StringComparer.Ordinal);
                var status = await ReadStatusAsync();
                var added = status.Changes
                    .Where(x => x.Item == "added" && !x.IsDirectory && Models.SvnAdd.IsCovered(x.Path, selected, folders))
                    .Select(x => x.Path)
                    .ToList();

                foreach (var args in Commands.SvnChangelistCommand.GetAssignArguments(changelist, added))
                    await TryRunAsync(args, errors);
            }
            catch (Exception e)
            {
                errors.Add(AsSvnException(e));
            }
        }

        private async Task<Dictionary<string, Models.SvnChange>> ReadUnversionedAsync()
        {
            var status = await ReadStatusAsync();
            return status.Changes.Where(Models.SvnAdd.CanAdd).ToDictionary(x => x.Path, StringComparer.Ordinal);
        }

        private Task<Models.SvnStatus> ReadStatusAsync()
        {
            return Task.Run(async () =>
            {
                List<string> last = null;
                try
                {
                    return await Commands.SvnStatusCommand.GetResultAsync((args, token) => Run(last = args, token), FullPath, CancellationToken.None);
                }
                catch (Commands.SvnException e)
                {
                    e.Arguments ??= last;
                    throw;
                }
            });
        }

        /// <summary>Runs a command which changes the working copy and writes it to the log.</summary>
        private async Task RunWriteAsync(List<string> args)
        {
            var (log, complete) = OpenLog($"svn {args[0]}");
            log.AppendLine($"$ {Models.SvnCommandText.Format(args)}\n");
            try
            {
                var result = await Task.Run(() => Write(args));

                var output = Commands.SvnCommand.MessageEncoding.GetString(result.Output).ReplaceLineEndings("\n").TrimEnd();
                if (output.Length > 0)
                    log.AppendLine(output);
                if (result.Error.Length > 0)
                    log.AppendLine(result.Error.ReplaceLineEndings("\n"));

                if (result.Failure is { } failure)
                {
                    log.AppendLine($"exit code {result.ExitCode}");
                    throw new Commands.SvnException(failure) { Arguments = args };
                }
            }
            catch (Exception e) when (e is not Commands.SvnException { Arguments: not null })
            {
                // `svn` did not run at all.
                log.AppendLine(e.Message);
                if (e is Commands.SvnException svn)
                    svn.Arguments = args;

                throw;
            }
            finally
            {
                complete();
            }
        }

        private async Task<bool> TryRunAsync(List<string> args, List<Commands.SvnException> errors)
        {
            try
            {
                await RunWriteAsync(args);
                return true;
            }
            catch (Exception e)
            {
                errors.Add(AsSvnException(e));
                return false;
            }
        }

        private static Commands.SvnException AsSvnException(Exception e)
        {
            return e as Commands.SvnException ?? new Commands.SvnException(e.Message, e);
        }

        /// <summary>A fresh status: all files of changelists and the paths of the ones of `name`.</summary>
        private async Task<(List<Models.SvnChange> All, List<string> Paths)> ReadChangelistAsync(string name)
        {
            var status = await ReadStatusAsync();

            List<Models.SvnChange> all = [.. status.Changes, .. status.Unchanged];
            var paths = all.FindAll(x => x.Changelist == name && !x.IsDirectory).ConvertAll(x => x.Path);
            return (all, paths);
        }

        /// <summary>A failure does not stop the other batches: `svn` also goes on after a bad target.</summary>
        private async Task RunBatchesAsync(List<List<string>> batches)
        {
            Exception first = null;
            foreach (var args in batches)
            {
                try
                {
                    await RunWriteAsync(args);
                }
                catch (Exception e)
                {
                    first ??= e;
                }
            }

            if (first != null)
                throw first;
        }

        private void Post(CancellationToken token, Action action)
        {
            // Checked on the UI thread, where `Refresh` and `Close` cancel the token.
            Dispatch(() =>
            {
                if (!token.IsCancellationRequested)
                    action();
            });
        }

        /// <summary>The result of `svn info` of this working copy.</summary>
        public void ApplyInfo(Models.SvnInfo info)
        {
            // Another repository address has other folders.
            if (_tree != null && _info.RepositoryRoot != info.RepositoryRoot)
            {
                _tree.Close();
                Tree = null;
                _selectedCopyPath = FullPath;
                OnPropertyChanged(nameof(SelectedWorkingCopy));
            }

            Info = info;
            UpdateHistory(TimeSpan.Zero);
            OpenTree();
        }

        /// <summary>The working copies found next to this one, including it.</summary>
        public void ApplyWorkingCopies(List<SvnWorkingCopyItem> copies)
        {
            WorkingCopies = copies;
            _tree?.SetWorkingCopies(copies);

            if (_selectedCopyPath != null && _selectedCopyPath != FullPath && SelectedWorkingCopy == null)
                _selectedCopyPath = FullPath;

            OnPropertyChanged(nameof(SelectedWorkingCopy));
            UpdateHistory(TimeSpan.Zero);
        }

        private void SelectCopy(string path, TimeSpan pause)
        {
            _selectedCopyPath = path;
            OnPropertyChanged(nameof(SelectedWorkingCopy));
            UpdateHistory(pause);
        }

        private void OnFolderSelected(SvnRepositoryFolder folder)
        {
            _selectedCopyPath = null;
            OnPropertyChanged(nameof(SelectedWorkingCopy));
            UpdateHistory(SelectionPause);
        }

        private void OpenHistory()
        {
            UpdateHistory(TimeSpan.Zero);
            OpenTree();
        }

        private void OpenTree()
        {
            if (!IsDashboardVisible || _tree != null || _info == null || _isClosed)
                return;

            var tree = new SvnRepositoryTree(_info.RepositoryRoot, Run)
            {
                FolderSelected = OnFolderSelected,
                SelectionRemoved = () => SelectCopy(FullPath, SelectionPause),
            };
            tree.SetWorkingCopies(_workingCopies);
            Tree = tree;
            _ = tree.RefreshAsync();
        }

        /// <summary>Shows the history of the selected row. Another path is another history.</summary>
        private void UpdateHistory(TimeSpan pause)
        {
            if (_info == null || _isClosed)
                return;

            var current = SvnHistory.GetPath(_info);
            var path = current;
            var revision = ParseRevision(_info);
            if (_selectedCopyPath == null)
            {
                path = _tree.SelectedRow.Path;
                if (path != current)
                    revision = 0;
            }
            else if (_selectedCopyPath != FullPath && SelectedWorkingCopy is { } copy)
            {
                path = copy.BranchPath;
                revision = copy.Revision;
            }

            var key = $"{_info.RepositoryRoot}\n{path}";
            if (_history != null && _historyKey == key)
            {
                _history.IsOtherPath = path != current;
                _history.WorkingRevision = revision;
                return;
            }

            if (_history != null)
            {
                _detailTab = _history.CurrentDetailTab;
                _history.Close();
            }

            if (!IsDashboardVisible)
            {
                // Created when the dashboard is opened.
                History = null;
                return;
            }

            _detailTab ??= InitialDetailTab ?? (Preferences.Instance.ShowChangesInCommitDetailByDefault ? 1 : 0);
            var history = new SvnHistory(_info.RepositoryUUID, _info.RepositoryRoot, path, GetCache(), Run)
            {
                CreateDiff = (option, previous) => new DiffContext(FullPath, option, previous),
                DetailTabIndex = _detailTab.Value,
                IsOtherPath = path != current,
                WorkingRevision = revision,
            };

            _historyKey = key;
            History = history;
            _ = history.RefreshAsync(pause);
        }

        private Commands.SvnCache GetCache()
        {
            return Cache ?? new Commands.SvnCache(Path.Combine(Native.OS.BasicDirectories.CacheDir, "svn"));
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
            if (group == null && _nextGroup is { } next)
                group = groups.Find(x => x.Kind == next.Kind && x.Name == next.Name);

            group ??= groups.Count > 0 ? groups[0] : null;
            _nextGroup = null;
            var change = group?.Changes.Find(x => x.Path == oldPath);

            ErrorText = null;
            ErrorCommand = null;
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

        private void Fail(string error, string command)
        {
            // Keep the previously loaded lists.
            IsLoading = false;
            ErrorCommand = command;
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
            var found = new List<SvnWorkingCopyItem> { new(FullPath, current, true) };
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
                        found.Add(new(path, info, false));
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

        /// <summary>A longer list of paths of a command is cut in the error bars; the log has all.</summary>
        private const int MaxShownPaths = 5;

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
        private string _historyKey = null;
        private int? _detailTab = null;
        private string _selectedCopyPath = null;
        private SvnRepositoryTree _tree = null;
        private bool _isClosed = false;
        private bool _isWriting = false;
        private string _commandErrorText = null;
        private string _errorCommand = null;
        private string _failedCommand = null;
        private (Models.SvnChangeGroupKind Kind, string Name)? _nextGroup = null;
        private List<SvnWorkingCopyItem> _workingCopies = [];
    }
}
