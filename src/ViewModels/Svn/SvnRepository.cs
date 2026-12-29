using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Avalonia.Collections;
using Avalonia.Threading;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>
    ///     A tab with one SVN working copy. It is changed by the commands of changelists, by `svn add`, by `svn commit`
    ///     by `svn update` and by `svn resolve`. Only the last two change the content of its files. Unversioned
    ///     files are deleted to the Recycle Bin. `svn revert` is in `SvnRepositoryRevert.cs`.
    /// </summary>
    public partial class SvnRepository : ObservableObject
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

        /// <summary>The merge tool of Preferences.</summary>
        public Func<Commands.SvnMergeTool.Settings> MergeTool { get; init; } = Commands.SvnMergeTool.GetSettings;

        /// <summary>Moves a full path to the Recycle Bin. Null on success, else why it stays.</summary>
        public Func<string, string> Recycle { get; init; } = Native.SvnRecycleBin.Delete;

        /// <summary>The encoding of a targets file of `svn`.</summary>
        public Encoding TargetsEncoding { get; init; } = Commands.SvnCommitCommand.TargetsEncoding;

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

        /// <summary>What of the unversioned `paths` may be deleted. Only reads.</summary>
        public Task<Models.SvnDeletePlan> CheckDeleteAsync(List<string> paths)
        {
            return Task.Run(async () =>
            {
                var status = await ReadStatusAsync();
                var conflicts = await ReadConflictsAsync();
                return Models.SvnDeletePlan.Build(FullPath, paths, status.Changes, conflicts);
            });
        }

        /// <summary>
        ///     Moves the unversioned files and folders which were `shown` to the Recycle Bin. All is checked again.
        ///     `svn` changes nothing here.
        /// </summary>
        public Task DeleteUnversionedAsync(List<Models.SvnDeleteTarget> shown)
        {
            return WriteAsync(null, async () =>
            {
                var plan = await CheckDeleteAsync(shown.ConvertAll(x => x.Path));
                if (plan.Blocked != null)
                    throw new Commands.SvnException(plan.Blocked);

                var errors = plan.Refused
                    .Where(x => !x.IsGone)
                    .Select(x => $"'{x.Path}' was not deleted: {x.Reason}.")
                    .ToList();

                if (plan.Targets.Count == 0 && errors.Count == 0)
                    throw new Commands.SvnException("Nothing to delete: the selected files are not unversioned anymore.");

                var (log, complete) = OpenLog("delete unversioned");
                try
                {
                    foreach (var error in errors)
                        log.AppendLine(error);

                    foreach (var target in plan.Targets)
                    {
                        // A folder which was shown as a file: its content was not told about.
                        var error = target.IsDirectory && !shown.Exists(x => x.Path == target.Path && x.IsDirectory)
                            ? "it is a folder now."
                            : await Task.Run(() => TryRecycle(target.Path));

                        if (error == null)
                        {
                            log.AppendLine($"Moved to the Recycle Bin: {target.Path}");
                            continue;
                        }

                        errors.Add($"'{target.Path}' was not deleted: {error}");
                        log.AppendLine(errors[^1]);
                    }
                }
                finally
                {
                    complete();
                }

                if (errors.Count > 0)
                    throw new Commands.SvnException(Models.SvnAdd.JoinErrors(errors));
            });
        }

        private string TryRecycle(string path)
        {
            try
            {
                return Recycle(Path.Combine(FullPath, path));
            }
            catch (Exception e)
            {
                // The others are still deleted.
                return e.Message;
            }
        }

        /// <summary>
        ///     Commits the rows of `selected` when the status still gives the plan of `signature`, which was shown.
        ///     Nothing is cancelled or run again.
        /// </summary>
        public async Task<Models.SvnCommitResult> CommitAsync(Models.SvnCommitScope scope, IReadOnlySet<string> selected, string signature, string message)
        {
            var result = new Models.SvnCommitResult(Models.SvnCommitState.Busy);
            await WriteAsync(scope.Changelist, async () =>
            {
                try
                {
                    result = await RunCommitAsync(scope, selected, signature, message);
                }
                catch (Exception e)
                {
                    var args = (e as Commands.SvnException)?.Arguments;
                    var hint = args is ["commit", ..] ? Commands.SvnCommitCommand.GetHint(e.Message) : "";
                    var error = hint.Length > 0 ? $"{e.Message}\n\n{hint}" : e.Message;

                    // Above the text of `svn`, which tells neither the line nor what to do.
                    if (args is ["commit", ..] && Commands.SvnCommitCommand.IsMixedLineEndings(e.Message))
                    {
                        var cause = await ExplainLineEndingsAsync(e.Message, selected);
                        error = cause.Length > 0 ? $"{cause}\n\n{error}" : error;
                    }

                    result = new(Models.SvnCommitState.Failed)
                    {
                        Error = error,
                        Command = args == null ? null : Models.SvnCommandText.Format(args, MaxShownPaths),
                    };

                    // Also shown by the tab.
                    throw new Commands.SvnException(error, e) { Arguments = args };
                }
            });

            if (result.State == Models.SvnCommitState.Committed)
                RefreshHidden();

            return result;
        }

        /// <summary>What an update would meet. Only reads, `token` cancels it.</summary>
        public Task<(Models.SvnInfo Info, Models.SvnUpdatePlan Plan)> CheckUpdateAsync(CancellationToken token)
        {
            return Task.Run(async () =>
            {
                List<string> last = null;
                Commands.SvnRunner run = (args, t) => Run(last = args, t);
                try
                {
                    var info = await Commands.SvnInfoCommand.GetResultAsync(run, FullPath, token);
                    var output = await run(Commands.SvnUpdateCommand.GetStatusArguments(), token);
                    Func<string, bool> isDirectory = path => Directory.Exists(Path.Combine(FullPath, path));
                    var incoming = Commands.SvnUpdateCommand.ParseIncoming(output, isDirectory);
                    var status = Commands.SvnStatusCommand.ParseStatus(output, isDirectory);
                    return (info, Models.SvnUpdatePlan.Build(incoming, status));
                }
                catch (Commands.SvnException e)
                {
                    e.Arguments ??= last;
                    throw;
                }
            }, token);
        }

        /// <summary>
        ///     Updates the whole working copy to HEAD unless it has conflicts. What happened is read from a fresh status
        ///     and info, also after a failure. Nothing is cancelled or run again.
        /// </summary>
        public async Task<Models.SvnUpdateResult> UpdateAsync()
        {
            var result = new Models.SvnUpdateResult(Models.SvnUpdateState.Busy);
            var isRun = false;
            await WriteAsync(null, async () =>
            {
                var revision = "";
                Exception failure = null;
                try
                {
                    var conflicts = Models.SvnConflict.Find((await ReadStatusAsync()).Changes);
                    if (conflicts.Count > 0)
                    {
                        result = new(Models.SvnUpdateState.Refused) { Conflicts = conflicts };
                        return;
                    }

                    revision = (await ReadInfoAsync()).Revision;
                    isRun = true;
                    await RunWriteAsync(Commands.SvnUpdateCommand.GetArguments());
                }
                catch (Exception e)
                {
                    failure = e;
                }

                result = new(failure == null ? Models.SvnUpdateState.Updated : Models.SvnUpdateState.Failed) { OldRevision = revision };

                // The exit code is 0 with conflicts, and a failed update has changed a part of the files.
                var unread = "";
                if (isRun)
                {
                    try
                    {
                        result = result with
                        {
                            Conflicts = Models.SvnConflict.Find((await ReadStatusAsync()).Changes),
                            NewRevision = (await ReadInfoAsync()).Revision,
                        };
                    }
                    catch (Exception e)
                    {
                        unread = $"The result of the update cannot be read, check the working copy: {e.Message}";
                        failure ??= e;
                        result = result with { State = Models.SvnUpdateState.Failed };
                    }
                }

                if (failure == null)
                    return;

                var args = (failure as Commands.SvnException)?.Arguments;
                var lines = new List<string> { failure.Message };
                if (isRun && args is ["update", ..])
                    lines.Add("The update did not finish: some files may already be updated. It can be run again.");
                if (Commands.SvnUpdateCommand.GetHint(failure.Message) is { Length: > 0 } hint)
                    lines.Add(hint);
                if (unread.Length > 0 && args is ["update", ..])
                    lines.Add(unread);

                var error = string.Join("\n\n", lines);
                result = result with { Error = error, Command = args == null ? null : Models.SvnCommandText.Format(args, MaxShownPaths) };

                // Also shown by the tab.
                throw new Commands.SvnException(error, failure) { Arguments = args };
            });

            if (isRun)
                RefreshHidden();

            return result;
        }

        /// <summary>The conflicts of the working copy as `svn` sees them now, by path. Only reads.</summary>
        public Task<List<Models.SvnConflictInfo>> ReadConflictsAsync()
        {
            return Task.Run(async () =>
            {
                var paths = Models.SvnConflict.Find((await ReadStatusAsync()).Changes).ConvertAll(x => x.Path);
                if (paths.Count == 0)
                    return [];

                // One name which `svn` cannot take must not hide the other conflicts.
                var unreachable = paths.FindAll(x => !CanPass(x));
                paths.RemoveAll(unreachable.Contains);

                var files = new List<string>();
                List<string> args = null;
                try
                {
                    var found = new List<Models.SvnConflictInfo>();
                    if (paths.Count > 0)
                    {
                        var targets = Commands.SvnCommitCommand.NeedsTargetsFile(paths) ? await WriteTargetsAsync(paths, files) : null;
                        args = Commands.SvnConflictCommand.GetInfoArguments(paths, targets);
                        found = Commands.SvnConflictCommand.Parse(await Run(args, CancellationToken.None));
                    }

                    found.AddRange(unreachable.ConvertAll(x => new Models.SvnConflictInfo(x) { IsUnreachable = true }));
                    found.Sort((l, r) => Models.NumericSort.Compare(l.Path, r.Path));
                    return found;
                }
                catch (Commands.SvnException e)
                {
                    e.Arguments ??= args;
                    throw;
                }
                finally
                {
                    foreach (var file in files)
                        DeleteTemp(file);
                }
            });
        }

        /// <summary>
        ///     The changed text files which have a whole set of conflict markers: resolved by hand or by
        ///     `Mark as resolved` elsewhere, with the markers left. Big and binary files are not read.
        /// </summary>
        public Task<HashSet<string>> FindMarkedAsync(List<Models.SvnChange> changes)
        {
            var paths = changes.FindAll(x => !x.IsDirectory && x.WorkTree == Models.ChangeState.Modified).ConvertAll(x => x.Path);
            return Task.Run(() =>
            {
                var marked = new HashSet<string>(StringComparer.Ordinal);
                foreach (var path in paths)
                {
                    try
                    {
                        var file = new FileInfo(Path.Combine(FullPath, path));
                        if (!file.Exists || file.Length > Commands.SvnDiffCommand.MaxFileSize)
                            continue;

                        var content = File.ReadAllBytes(file.FullName);
                        if (Array.IndexOf(content, (byte)0) < 0 && Models.SvnConflictMarkers.Find(new MemoryStream(content)).IsComplete)
                            marked.Add(path);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // Only a warning is lost.
                    }
                }

                return marked;
            });
        }

        private bool CanPass(string path)
        {
            if (!Commands.SvnCommitCommand.NeedsTargetsFile([path]))
                return true;

            try
            {
                Commands.SvnCommitCommand.EncodeTargets([path], TargetsEncoding);
                return true;
            }
            catch (Commands.SvnException)
            {
                return false;
            }
        }

        /// <summary>What may be done with a conflict now: the file is read and its conflict files are looked for.</summary>
        public Models.SvnConflictChoices GetConflictChoices(Models.SvnConflictInfo conflict)
        {
            var path = Path.Combine(FullPath, conflict.Path);
            var markers = new Models.SvnConflictMarkers(0, false);
            var exists = File.Exists(path);
            if (exists && conflict is { HasText: true, IsBinary: false })
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    markers = Models.SvnConflictMarkers.Find(stream);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Held by another program: it cannot be told that there are no markers.
                    exists = false;
                }
            }

            return Models.SvnConflictChoices.Build(conflict, markers, exists, File.Exists);
        }

        /// <summary>
        ///     Runs `svn resolve` for the conflict which was shown, when it is still the same and the action is still
        ///     allowed. The result is read from a fresh status, not from the exit code.
        /// </summary>
        public async Task<Models.SvnResolveResult> ResolveAsync(Models.SvnConflictInfo shown, string accept)
        {
            var result = new Models.SvnResolveResult(Models.SvnResolveState.Busy);

            // Kept selected if its group is gone.
            var changelist = _groups.Find(x => x.IsChangelist && x.Changes.Exists(c => c.Path == shown.Path))?.Name;
            await WriteAsync(changelist, async () =>
            {
                var files = new List<string>();
                List<Models.SvnConflictInfo> conflicts = null;
                Exception failure = null;
                try
                {
                    conflicts = await ReadConflictsAsync();
                    var current = conflicts.Find(x => x.Path == shown.Path);
                    var action = current == shown ? GetConflictChoices(current).Actions.Find(x => x.Accept == accept) : null;
                    if (action is not { IsEnabled: true })
                    {
                        result = new(Models.SvnResolveState.Changed) { Conflicts = conflicts };
                        return;
                    }

                    var targets = Commands.SvnCommitCommand.NeedsTargetsFile([shown.Path]) ? await WriteTargetsAsync([shown.Path], files) : null;
                    conflicts = null;
                    try
                    {
                        await RunWriteAsync(
                            Commands.SvnConflictCommand.GetResolveArguments(shown.Path, accept, targets),
                            targets == null ? null : $"Targets:\n{shown.Path}\n");
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }

                    conflicts = await ReadConflictsAsync();
                }
                catch (Exception e)
                {
                    failure ??= e;
                }
                finally
                {
                    foreach (var file in files)
                        DeleteTemp(file);
                }

                if (conflicts != null && !conflicts.Exists(x => x.Path == shown.Path))
                {
                    result = new(Models.SvnResolveState.Resolved) { Conflicts = conflicts };
                    return;
                }

                var args = (failure as Commands.SvnException)?.Arguments;
                var error = failure?.Message ?? "`svn` reported success, but the conflict is still there.";
                result = new(Models.SvnResolveState.Failed)
                {
                    Conflicts = conflicts,
                    Error = error,
                    Command = args == null ? null : Models.SvnCommandText.Format(args, MaxShownPaths),
                };

                // Also shown by the tab.
                throw new Commands.SvnException(error, failure) { Arguments = args };
            });

            return result;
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

        /// <summary>Looks into the file named by `error`, one of `paths`. Empty when it cannot be explained.</summary>
        private Task<string> ExplainLineEndingsAsync(string error, IEnumerable<string> paths)
        {
            return Task.Run(() =>
            {
                // The longest one: `a.cs` is also a part of `a.cshtml`. The words around the path may be translated.
                var text = error.Replace('\\', '/');
                var path = paths
                    .Where(x => text.Contains(x, StringComparison.Ordinal) && File.Exists(Path.Combine(FullPath, x)))
                    .MaxBy(x => x.Length);
                if (path == null)
                    return "";

                try
                {
                    using var stream = new FileStream(Path.Combine(FullPath, path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return Models.SvnLineEndings.Find(stream).Explain(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // The text of `svn` is still shown.
                    return "";
                }
            });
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

        /// <summary>The comments of the commit window, by changelist or "": kept while the tab is open.</summary>
        public Dictionary<string, string> CommitDrafts { get; } = new(StringComparer.Ordinal);

        public bool IsClosed => _isClosed;

        /// <summary>
        ///     Opens the merge tool for a text conflict and returns when it is closed. Nothing is locked and
        ///     `svn resolve` is not run: the tool may work for a long time.
        /// </summary>
        public async Task RunMergeToolAsync(Models.SvnConflictInfo conflict)
        {
            var tool = MergeTool();
            var merged = Path.GetFullPath(Path.Combine(FullPath, conflict.Path));
            var arguments = Commands.SvnMergeTool.FormatArguments(tool.Arguments, conflict.BaseFile, conflict.MineFile, conflict.TheirsFile, merged);
            await Task.Run(() => Commands.SvnMergeTool.RunAsync(FullPath, tool.Executable, arguments));
        }

        /// <summary>After a command which made new revisions known: `Refresh` leaves a hidden history as it is.</summary>
        private void RefreshHidden()
        {
            if (_isClosed || IsDashboardVisible)
                return;

            if (_history != null)
                _ = _history.RefreshAsync();
            if (_tree != null)
                _ = _tree.RefreshAsync();
        }

        private Task<Models.SvnInfo> ReadInfoAsync()
        {
            return Task.Run(async () =>
            {
                List<string> last = null;
                try
                {
                    return await Commands.SvnInfoCommand.GetResultAsync((args, token) => Run(last = args, token), FullPath, CancellationToken.None);
                }
                catch (Commands.SvnException e)
                {
                    e.Arguments ??= last;
                    throw;
                }
            });
        }

        /// <summary>A diff of a change of the working copy, `previous` is the one it replaces.</summary>
        public DiffContext CreateDiff(Models.SvnChange change, DiffContext previous)
        {
            return new DiffContext(FullPath, new Models.SvnDiffOption(change), previous);
        }

        /// <summary>A fresh `svn status`, apart from the one shown by the tab.</summary>
        public Task<Models.SvnStatus> ReadStatusAsync()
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

        private async Task<Models.SvnCommitResult> RunCommitAsync(Models.SvnCommitScope scope, IReadOnlySet<string> selected, string signature, string message)
        {
            var status = await ReadStatusAsync();
            var plan = Models.SvnCommitPlan.Build(status, scope, selected);
            if (plan.Signature != signature || !plan.CanCommit)
                return new(Models.SvnCommitState.Changed) { Status = status };

            var files = new List<string>();
            try
            {
                foreach (var folder in plan.FoldersToUpdate)
                {
                    var targets = Commands.SvnCommitCommand.NeedsTargetsFile([folder]) ? await WriteTargetsAsync([folder], files) : null;
                    await RunWriteAsync(Commands.SvnCommitCommand.GetUpdateArguments(folder, targets), targets == null ? null : $"Targets:\n{folder}\n");
                }

                if (plan.FoldersToUpdate.Count > 0)
                    await ThrowIfRefusedAsync(plan.Targets);

                // LF, UTF-8 without BOM, outside of the working copy.
                var text = message.ReplaceLineEndings("\n").TrimEnd() + "\n";
                var messageFile = await WriteTempAsync(new UTF8Encoding(false).GetBytes(text), files);

                var note = $"Message:\n{text}";
                string targetsFile = null;
                if (Commands.SvnCommitCommand.NeedsTargetsFile(plan.Targets))
                {
                    targetsFile = await WriteTargetsAsync(plan.Targets, files);
                    note += $"\nTargets:\n{string.Join('\n', plan.Targets)}\n";
                }

                var args = Commands.SvnCommitCommand.GetArguments(messageFile, plan.Targets, targetsFile);
                var output = await RunWriteAsync(args, note);
                var printed = Commands.SvnCommand.MessageEncoding.GetString(output.Output);

                // E.g. all targets went missing: `svn` skips them silently.
                if (string.IsNullOrWhiteSpace(printed))
                {
                    var reason = output.Error.Length > 0 ? $"\n{output.Error}" : "";
                    throw new Commands.SvnException($"Nothing was committed: `svn` found no changes in the targets.{reason}") { Arguments = args };
                }

                var (revision, warning) = Commands.SvnCommitCommand.ParseOutput(printed, output.Error);
                return new(Models.SvnCommitState.Committed) { Revision = revision, Warning = warning };
            }
            finally
            {
                foreach (var file in files)
                    DeleteTemp(file);
            }
        }

        /// <summary>An update exits with 0 when it brings a conflict.</summary>
        private async Task ThrowIfRefusedAsync(List<string> targets)
        {
            var status = await ReadStatusAsync();
            var paths = targets.ToHashSet(StringComparer.Ordinal);
            var refused = status.Changes
                .Where(x => paths.Contains(x.Path) && Models.SvnCommitPlan.GetRefusal(x) != null)
                .Select(x => $"{x.Path} ({Models.SvnCommitPlan.GetRefusal(x)})")
                .ToList();

            if (refused.Count > 0)
                throw new Commands.SvnException($"Nothing was committed: the update of the folders left\n  {string.Join("\n  ", refused)}\nResolve them with `Resolve conflict...` in the menu of the entry.");
        }

        private Task<string> WriteTargetsAsync(IReadOnlyList<string> paths, List<string> files)
        {
            return WriteTempAsync(Commands.SvnCommitCommand.EncodeTargets(paths, TargetsEncoding), files);
        }

        private static async Task<string> WriteTempAsync(byte[] content, List<string> files)
        {
            var file = Path.Combine(Path.GetTempPath(), $"sourcegit-svn-{Guid.NewGuid():N}.txt");
            files.Add(file);
            await File.WriteAllBytesAsync(file, content);
            return file;
        }

        private static void DeleteTemp(string file)
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                // Left in the temporary folder: it does not change the result of the commit.
            }
        }

        /// <summary>
        ///     Runs a command which changes the working copy and writes it to the log, `note` after its arguments.
        /// </summary>
        private async Task<Commands.SvnOutput> RunWriteAsync(List<string> args, string note = null)
        {
            var (log, complete) = OpenLog($"svn {args[0]}");
            log.AppendLine($"$ {Models.SvnCommandText.Format(args)}\n");
            if (note != null)
                log.AppendLine(note);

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

                return result;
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
