using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    /// <summary>`svn revert` of a tab. The content which would be lost goes to the Recycle Bin first.</summary>
    public partial class SvnRepository
    {
        /// <summary>False where there is no Recycle Bin: nothing of a revert can be restored there.</summary>
        public bool CanRecycle { get; init; } = OperatingSystem.IsWindows();

        /// <summary>The entries of the selection which have something to revert.</summary>
        public static List<Models.SvnChange> GetRevertable(ChangeSelection selection)
        {
            var found = new List<Models.SvnChange>();
            foreach (var change in selection?.Changes ?? [])
            {
                if (change is Models.SvnChange { Item: not "unversioned" } item)
                    found.Add(item);
            }

            return found;
        }

        /// <summary>What a revert of `paths` would do now. Only reads.</summary>
        public Task<Models.SvnRevertPlan> CheckRevertAsync(List<string> paths)
        {
            return Task.Run(async () =>
            {
                var status = await ReadStatusAsync();
                await AddHiddenAsync(status);
                return Models.SvnRevertPlan.Build(status, paths, await FindDiskBlocksAsync(status));
            });
        }

        /// <summary>
        ///     Reverts what the plan of `signature`, which was shown, says. Does nothing when the state has changed, and
        ///     does not run `svn` when a file cannot be moved to the Recycle Bin.
        /// </summary>
        public Task RevertAsync(List<string> paths, string signature, string changelist = null)
        {
            return WriteAsync(changelist, async () =>
            {
                var plan = await CheckRevertAsync(paths);
                if (plan.Signature != signature || plan.Targets.Count == 0)
                    throw new Commands.SvnException("Nothing was reverted: the files have changed since the list was shown.");

                var temp = new List<string>();
                try
                {
                    // Before any file is moved: a name which `svn` cannot take throws here.
                    var batches = await GetRevertBatchesAsync(plan.Targets, temp);
                    var recycled = CanRecycle ? await RecycleAsync(plan.Recycle) : [];
                    var errors = new List<Commands.SvnException>();

                    foreach (var (args, targets) in batches)
                        await RevertBatchAsync(args, targets, temp, errors);

                    await CheckRevertedAsync(plan.Targets, errors);
                    if (errors.Count == 0)
                        return;

                    var text = Models.SvnAdd.JoinErrors(errors.ConvertAll(x => x.Message));
                    if (recycled.Count > 0)
                    {
                        text += "\n\nThe changes are in the Recycle Bin, and the files which are not reverted are shown as missing. " +
                            "Revert them again to get the BASE version, after Cleanup in TortoiseSVN if the working copy is locked.";
                    }

                    throw new Commands.SvnException(text) { Arguments = errors.Find(x => x.Arguments != null)?.Arguments };
                }
                finally
                {
                    foreach (var file in temp)
                        DeleteTemp(file);
                }
            });
        }

        /// <summary>Stops at the first file which stays: `svn` must not run then.</summary>
        private async Task<List<string>> RecycleAsync(List<string> paths)
        {
            var done = new List<string>();
            if (paths.Count == 0)
                return done;

            var (log, complete) = OpenLog("revert: Recycle Bin");
            try
            {
                foreach (var path in paths)
                {
                    // E.g. missing, or the other side of a rename of the case, which is the same file.
                    var error = await Task.Run(() => File.Exists(Path.Combine(FullPath, path)) ? TryRecycle(path) ?? "" : null);
                    if (error == null)
                        continue;

                    if (error.Length == 0)
                    {
                        done.Add(path);
                        log.AppendLine($"Moved to the Recycle Bin: {path}");
                        continue;
                    }

                    var text = $"Nothing was reverted: '{path}' was not moved to the Recycle Bin: {error}";
                    if (done.Count > 0)
                        text += $"\nAlready in the Recycle Bin, shown as missing:\n  {Models.SvnAdd.JoinErrors(done).Replace("\n", "\n  ")}";

                    log.AppendLine(text);
                    throw new Commands.SvnException(text);
                }
            }
            finally
            {
                complete();
            }

            return done;
        }

        /// <summary>The runs of `svn revert`, each with its paths.</summary>
        private async Task<List<(List<string> Args, List<string> Targets)>> GetRevertBatchesAsync(List<string> targets, List<string> temp)
        {
            if (targets.Any(x => !Ascii.IsValid(x)))
                return [(Commands.SvnRevertCommand.GetTargetsArguments(await WriteTargetsAsync(targets, temp)), targets)];

            var batches = new List<(List<string>, List<string>)>();
            var start = 0;
            foreach (var args in Commands.SvnRevertCommand.GetArguments(targets))
            {
                var count = args.Count - args.IndexOf("--") - 1;
                batches.Add((args, targets.GetRange(start, count)));
                start += count;
            }

            return batches;
        }

        /// <summary>A failed target stops `svn`: what is left of the batch is then reverted one by one.</summary>
        private async Task RevertBatchAsync(List<string> args, List<string> targets, List<string> temp, List<Commands.SvnException> errors)
        {
            var failure = new List<Commands.SvnException>();
            if (await TryRevertAsync(args, targets, failure))
                return;

            try
            {
                var left = await ReadUnrevertedAsync(targets);
                var count = errors.Count;
                foreach (var path in left)
                {
                    var (single, one) = (await GetRevertBatchesAsync([path], temp))[0];
                    await TryRevertAsync(single, one, errors);
                }

                if (left.Count == 0 && errors.Count == count)
                    errors.AddRange(failure);
            }
            catch (Exception e)
            {
                errors.AddRange(failure);
                errors.Add(AsSvnException(e));
            }
        }

        /// <summary>The log also names the paths of a targets file.</summary>
        private async Task<bool> TryRevertAsync(List<string> args, List<string> targets, List<Commands.SvnException> errors)
        {
            try
            {
                await RunWriteAsync(args, args.Contains("--targets") ? $"Targets:\n{string.Join('\n', targets)}\n" : null);
                return true;
            }
            catch (Exception e)
            {
                errors.Add(AsSvnException(e));
                return false;
            }
        }

        /// <summary>The exit code 0 is not success: `svn` skips what it cannot revert.</summary>
        private async Task CheckRevertedAsync(List<string> targets, List<Commands.SvnException> errors)
        {
            try
            {
                foreach (var path in await ReadUnrevertedAsync(targets))
                    errors.Add(new Commands.SvnException($"'{path}' was not reverted."));
            }
            catch (Exception e)
            {
                errors.Add(AsSvnException(e));
            }
        }

        private async Task<List<string>> ReadUnrevertedAsync(List<string> targets)
        {
            var status = await ReadStatusAsync();
            var left = status.Changes.Where(x => !Models.SvnRevertPlan.IsReverted(x)).Select(x => x.Path).ToHashSet(StringComparer.Ordinal);
            return targets.FindAll(left.Contains);
        }

        /// <summary>`svn status` names a deleted folder alone: its entries are read and added to `status`.</summary>
        private async Task AddHiddenAsync(Models.SvnStatus status)
        {
            var roots = status.Changes.Where(x => x.Item is "deleted" or "replaced").Select(x => x.Path).ToList();
            roots.RemoveAll(x => roots.Exists(y => IsInside(x, y)));
            if (roots.Count == 0)
                return;

            var byPath = status.Changes.ToDictionary(x => x.Path, StringComparer.Ordinal);
            var hidden = new List<Models.SvnChange>();
            foreach (var args in Commands.SvnRevertCommand.GetHiddenArguments(roots))
            {
                var output = await Run(args, CancellationToken.None);
                var found = Commands.SvnStatusCommand.ParseStatus(output, path => Directory.Exists(Path.Combine(FullPath, path)));
                foreach (var change in found.Changes)
                {
                    if (change.Item != "deleted" || !roots.Exists(x => IsInside(change.Path, x)))
                        continue;

                    if (byPath.TryAdd(change.Path, change))
                        hidden.Add(change);
                }
            }

            status.Changes.AddRange(hidden);

            // A deleted folder which is gone from disk is known by what it holds only.
            foreach (var change in hidden)
            {
                for (var sep = change.Path.LastIndexOf('/'); sep > 0; sep = change.Path.LastIndexOf('/', sep - 1))
                {
                    if (byPath.TryGetValue(change.Path.Substring(0, sep), out var folder))
                        folder.IsDirectory = true;
                }
            }
        }

        /// <summary>
        ///     `svn revert` of a deleted file removes a folder which lies at its path, with all in it. Also links are
        ///     left alone.
        /// </summary>
        private async Task<Dictionary<string, string>> FindDiskBlocksAsync(Models.SvnStatus status)
        {
            var blocks = new Dictionary<string, string>(StringComparer.Ordinal);
            var folders = new List<string>();
            foreach (var change in status.Changes.Where(x => x.Item is "deleted" or "replaced"))
            {
                var full = Path.Combine(FullPath, change.Path);
                var isFolder = Directory.Exists(full);
                if (Models.SvnLink.IsLink(isFolder ? new DirectoryInfo(full) : new FileInfo(full)))
                    blocks[change.Path] = "a link or junction lies at its path";
                else if (isFolder && change.Item == "deleted" && Directory.EnumerateFileSystemEntries(full).Any())
                    folders.Add(change.Path);
            }

            if (folders.Count == 0)
                return blocks;

            // Which of them was a file is known by `svn info` alone.
            var temp = new List<string>();
            try
            {
                var targets = Commands.SvnCommitCommand.NeedsTargetsFile(folders) ? await WriteTargetsAsync(folders, temp) : null;
                var output = await Run(Commands.SvnConflictCommand.GetInfoArguments(folders, targets), CancellationToken.None);
                foreach (var entry in Commands.SvnXml.Load(output, "info", "info").Elements("entry"))
                {
                    if (entry.Attribute("kind")?.Value != "dir")
                    {
                        var path = entry.Attribute("path")?.Value.Replace('\\', '/') ?? "";
                        blocks[path] = "a folder lies at the path of this deleted file, revert would remove it with all in it: move it away first";
                    }
                }
            }
            finally
            {
                foreach (var file in temp)
                    DeleteTemp(file);
            }

            return blocks;
        }

        private static bool IsInside(string path, string folder)
        {
            return path.Length > folder.Length && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.Ordinal);
        }
    }
}
