using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using SourceGit.Commands;
using SourceGit.Models;
using SourceGit.ViewModels;
using Xunit;

namespace SourceGit.Svn.Tests
{
    /// <summary>Changelist commands of a tab, with a fake `svn`.</summary>
    public sealed class SvnChangelistTests
    {
        private const string Root = "https://svn.example.com/repo";

        /// <summary>Path to (item, changelist): the working copy of the fake.</summary>
        private readonly Dictionary<string, (string Item, string Changelist)> _files = new()
        {
            ["a.txt"] = ("modified", "task"),
            ["b.txt"] = ("normal", "task"),
            ["c.txt"] = ("added", null),
            ["u.txt"] = ("unversioned", null),
        };

        private readonly List<List<string>> _writes = [];
        private string _error = null;
        private string _statusError = null;
        private TaskCompletionSource _gate = null;

        private async Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            if (args[0] == "info")
                return Bytes($"<info><entry revision=\"3\"><url>{Root}/trunk</url><repository><root>{Root}</root><uuid>1111</uuid></repository></entry></info>");

            if (args[0] == "status")
                return _statusError == null ? Status() : throw new SvnException(_statusError);

            Assert.Equal("changelist", args[0]);
            Assert.False(token.CanBeCanceled);
            _writes.Add(args);
            if (_gate != null)
                await _gate.Task;

            var remove = args[1] == "--remove";
            var name = remove ? null : args[3];
            foreach (var path in args.Skip(args.IndexOf("--") + (remove ? 1 : 2)))
            {
                var key = path.TrimEnd('@');
                if (_files.TryGetValue(key, out var file))
                    _files[key] = (file.Item, name);
            }

            return _error == null ? [] : throw new SvnException(_error);
        }

        private static byte[] Bytes(string xml)
        {
            return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>{xml}");
        }

        private byte[] Status()
        {
            string Entries(string changelist) => string.Concat(_files
                .Where(x => x.Value.Changelist == changelist)
                .Select(x => $"<entry path=\"{x.Key}\"><wc-status item=\"{x.Value.Item}\" props=\"none\"></wc-status></entry>"));

            var lists = string.Concat(_files.Values
                .Select(x => x.Changelist)
                .Where(x => x != null)
                .Distinct()
                .Select(x => $"<changelist name=\"{x}\">{Entries(x)}</changelist>"));

            return Bytes($"<status><target path=\".\">{Entries(null)}</target>{lists}</status>");
        }

        private async Task<SvnRepository> Open()
        {
            var repository = new SvnRepository("Z:/no-such-folder/wc")
            {
                Run = Run,
                Write = async args => new SvnOutput(await Run(args, default), "", 0),
                OpenLog = _ => (new NoLog(), () => { }),
                Dispatch = action => action(),
                CheckChangelistName = name => SvnChangelist.CheckName(name) ?? (name == "bad" ? "Cannot use this name." : null),
            };
            repository.Refresh();
            await repository.Loading;
            return repository;
        }

        private static void Select(SvnRepository repository, string group)
        {
            repository.SelectedGroup = repository.Groups.Find(x => x.Name == group);
        }

        [Fact]
        public async Task UnchangedFilesAreNotChanges()
        {
            var repository = await Open();

            Assert.Equal(3, repository.LocalChangesCount);
            Assert.Equal(1, repository.ChangelistCount);
            Assert.Equal(["task", "No changelist", "Unversioned"], repository.Groups.Select(x => x.Name));
            Assert.Equal(["b.txt"], repository.Groups[0].Unchanged);
        }

        [Fact]
        public async Task ChangelistOfUnchangedFilesOnly()
        {
            _files.Clear();
            _files["b.txt"] = ("normal", "old");

            var repository = await Open();

            Assert.True(repository.HasNoChanges);
            Assert.Equal(0, repository.LocalChangesCount);
            Assert.Empty(Assert.Single(repository.Groups).Changes);
            Assert.Equal(["old"], repository.GetChangelistNames());
        }

        [Fact]
        public async Task MoveKeepsSelectedGroup()
        {
            var repository = await Open();
            Select(repository, "No changelist");
            _files["d.txt"] = ("deleted", null);

            await repository.MoveToChangelistAsync(["c.txt"], "-new one");

            Assert.Equal(["changelist", "--non-interactive", "--", "-new one", "c.txt"], Assert.Single(_writes));
            Assert.Equal("No changelist", repository.SelectedGroup.Name);
            Assert.Null(repository.CommandErrorText);
            Assert.False(repository.IsWriting);
        }

        [Fact]
        public async Task VanishedGroupGivesWayToTarget()
        {
            var repository = await Open();
            Select(repository, "No changelist");

            await repository.MoveToChangelistAsync(["c.txt"], "new");

            Assert.Equal("new", repository.SelectedGroup.Name);
        }

        [Fact]
        public async Task LastFileRemoved()
        {
            _files.Remove("b.txt");
            var repository = await Open();

            await repository.RemoveFromChangelistAsync(["a.txt"]);

            Assert.Equal(["changelist", "--remove", "--non-interactive", "--", "a.txt"], Assert.Single(_writes));
            Assert.Equal(0, repository.ChangelistCount);
            Assert.Equal("No changelist", repository.SelectedGroup.Name);
        }

        [Fact]
        public async Task RenameTakesUnchangedFilesToo()
        {
            var repository = await Open();

            await repository.RenameChangelistAsync("task", "Task");

            Assert.Equal(["changelist", "--non-interactive", "--", "Task", "a.txt", "b.txt"], Assert.Single(_writes));
            Assert.Equal("Task", repository.SelectedGroup.Name);
        }

        [Fact]
        public async Task RenameToExistingNameIsRefused()
        {
            _files["c.txt"] = ("added", "other");
            var repository = await Open();

            await repository.RenameChangelistAsync("task", "other");

            Assert.Empty(_writes);
            Assert.Contains("already exists", repository.CommandErrorText);
        }

        [Fact]
        public async Task RemoveChangelistReadsFreshStatus()
        {
            var repository = await Open();
            _files["c.txt"] = ("added", "task");

            await repository.RemoveChangelistAsync("task");

            Assert.Equal(["a.txt", "c.txt", "b.txt"], Assert.Single(_writes).Skip(4).ToArray());
            Assert.Equal(0, repository.ChangelistCount);
        }

        [Fact]
        public async Task BadNameDoesNotRunSvn()
        {
            var repository = await Open();

            await repository.MoveToChangelistAsync(["c.txt"], "bad");
            Assert.Equal("Cannot use this name.", repository.CommandErrorText);
            await repository.RenameChangelistAsync("task", "bad");

            Assert.Empty(_writes);
        }

        [Fact]
        public async Task ErrorStaysAfterRefresh()
        {
            var repository = await Open();
            _error = "svn: E155004: Working copy is locked";

            await repository.MoveToChangelistAsync(["c.txt"], "new");

            Assert.Equal(_error, repository.CommandErrorText);
            Assert.Null(repository.ErrorText);
            // The fake moved the file before failing: the list was read again.
            Assert.Contains("new", repository.GetChangelistNames());

            repository.Refresh();
            await repository.Loading;
            Assert.Equal(_error, repository.CommandErrorText);

            repository.DismissCommandError();
            Assert.Null(repository.CommandErrorText);
        }

        [Fact]
        public async Task FailedRefreshKeepsBothErrors()
        {
            var repository = await Open();
            _error = "command failed";
            _statusError = "status failed";

            await repository.RemoveFromChangelistAsync(["a.txt"]);

            Assert.Equal("command failed", repository.CommandErrorText);
            Assert.Equal("status failed", repository.ErrorText);
            Assert.False(repository.IsWriting);
        }

        [Fact]
        public async Task OneCommandAtATimeAndRefreshDoesNotStopIt()
        {
            var repository = await Open();
            _gate = new TaskCompletionSource();

            var first = repository.MoveToChangelistAsync(["c.txt"], "new");
            Assert.True(repository.IsWriting);
            await repository.RemoveFromChangelistAsync(["a.txt"]);
            repository.Refresh();
            _gate.SetResult();
            await first;

            Assert.Single(_writes);
            Assert.Equal("new", _files["c.txt"].Changelist);
            Assert.False(repository.IsWriting);
        }

        [Fact]
        public async Task ClosedTabDoesNotStopCommand()
        {
            var repository = await Open();
            _gate = new TaskCompletionSource();

            var write = repository.MoveToChangelistAsync(["c.txt"], "new");
            repository.Close();
            _gate.SetResult();
            await write;

            Assert.Equal("new", _files["c.txt"].Changelist);
        }

        [Fact]
        public void MovableFilesOfSelection()
        {
            var selection = new ChangeSelection(new List<Change>
            {
                new SvnChange { Path = "dir", Item = "added", IsDirectory = true },
                new SvnChange { Path = "dir/a.txt", Item = "added" },
                new SvnChange { Path = "u.txt", Item = "unversioned" },
            });

            Assert.Equal(["dir/a.txt"], SvnRepository.GetMovable(selection).Select(x => x.Path));
        }

        [Fact]
        public async Task Dialogs()
        {
            var repository = await Open();

            var added = new SvnNewChangelist(repository, ["c.txt"]);
            Assert.False(added.Check());
            added.Name = "bad";
            Assert.False(added.Check());
            added.Name = "  new  ";
            Assert.True(added.Check());
            Assert.True(await added.Sure());
            Assert.Equal("new", _files["c.txt"].Changelist);

            var rename = new SvnRenameChangelist(repository, "task");
            Assert.False(rename.Check());
            rename.Name = "new";
            Assert.False(rename.Check());
            rename.Name = "other";
            Assert.True(rename.Check());

            var delete = new SvnDeleteChangelist(repository, repository.Groups.Find(x => x.Name == "task"));
            Assert.Contains(": 2.", delete.Text);
        }

        [Fact]
        public async Task DeleteDialogDoesNotCountFolders()
        {
            var repository = await Open();
            var group = SvnChangeGroup.Build(
            [
                new SvnChange { Path = "dir", Item = "added", IsDirectory = true },
                new SvnChange { Path = "dir/a.txt", Item = "added", Changelist = "task" },
            ])[0];

            // The folder is shown together with its file.
            Assert.Equal(2, group.Changes.Count);
            Assert.Contains(": 1.", new SvnDeleteChangelist(repository, group).Text);
        }
    }
}
