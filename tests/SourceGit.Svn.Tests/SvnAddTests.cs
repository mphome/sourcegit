using System;
using System.Collections.Generic;
using System.IO;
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
    /// <summary>`svn add` of a tab, with a fake `svn`. The folders of the fake exist on disk.</summary>
    public sealed class SvnAddTests : IDisposable
    {
        private const string Root = "https://svn.example.com/repo";

        private readonly string _folder = Directory.CreateTempSubdirectory("svn-add-test").FullName;

        /// <summary>Path to (item, changelist).</summary>
        private readonly Dictionary<string, (string Item, string Changelist)> _files = new()
        {
            ["a.txt"] = ("unversioned", null),
            ["b@1.txt"] = ("unversioned", null),
            ["c.txt"] = ("unversioned", null),
            ["m.txt"] = ("modified", null),
            ["dir"] = ("unversioned", null),
        };

        private readonly List<List<string>> _writes = [];
        private readonly HashSet<string> _rejected = [];
        private string _changelistError = null;

        public SvnAddTests()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "dir"));
        }

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        private Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            if (args[0] == "info")
                return Task.FromResult(Bytes($"<info><entry revision=\"3\"><url>{Root}/trunk</url><repository><root>{Root}</root><uuid>1111</uuid></repository></entry></info>"));

            if (args[0] == "status")
                return Task.FromResult(Status());

            _writes.Add(args);
            var targets = args.Skip(args.IndexOf("--") + 1).ToList();
            if (args[0] == "changelist")
            {
                if (_changelistError != null)
                    throw new SvnException(_changelistError);

                foreach (var path in targets.Skip(1))
                    _files[path.TrimEnd('@')] = (_files[path.TrimEnd('@')].Item, targets[0]);

                return Task.FromResult(Array.Empty<byte>());
            }

            Assert.Equal("add", args[0]);
            foreach (var target in targets)
            {
                var path = target.TrimEnd('@');

                // As `svn`: a rejected file stops the run.
                if (_rejected.Contains(path))
                    throw new SvnException($"svn: E200009: {path}");

                _files[path] = ("added", null);
                if (path == "dir")
                    _files["dir/inner.txt"] = (args[2] == "infinity" ? "added" : "unversioned", null);
            }

            return Task.FromResult(Array.Empty<byte>());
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
            var repository = new SvnRepository(_folder.Replace('\\', '/'))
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

        private static List<SvnChange> Items(params string[] paths)
        {
            return paths.Select(x => new SvnChange { Path = x, Item = "unversioned", IsDirectory = x == "dir" }).ToList();
        }

        private string Added() => string.Join(' ', _files.Where(x => x.Value.Item == "added").Select(x => x.Key));
        private string[] Writes() => [.. _writes.Select(x => string.Join(' ', x))];

        [Fact]
        public void Arguments()
        {
            var args = Assert.Single(SvnAddCommand.GetFileArguments(["-x.txt", "a@b.txt"]));
            Assert.Equal(["add", "--depth", "empty", "--non-interactive", "--", "-x.txt", "a@b.txt@"], args);

            Assert.Equal(["add", "--depth", "infinity", "--non-interactive", "--", "d@@"], SvnAddCommand.GetFolderArguments("d@", true));
            Assert.Equal("empty", SvnAddCommand.GetFolderArguments("d", false)[2]);

            var batches = SvnAddCommand.GetFileArguments(["aaaa", "bbbb", "cccc"], 60);
            Assert.True(batches.Count > 1);
            Assert.Equal(["aaaa", "bbbb", "cccc"], batches.SelectMany(x => x.Skip(5)));
        }

        [Fact]
        public void Errors()
        {
            Assert.Equal("a\nb", SvnAdd.JoinErrors(["a", "b"]));
            Assert.Equal("1\n2\n3\n4\n5\n... and 2 more errors", SvnAdd.JoinErrors(["1", "2", "3", "4", "5", "6", "7"]));
        }

        [Fact]
        public void OnlyUnversionedAreAddable()
        {
            var selection = new ChangeSelection(new List<Change>
            {
                new SvnChange { Path = "a", Item = "unversioned" },
                new SvnChange { Path = "m", Item = "modified" },
                new SvnChange { Path = "t", Item = "unversioned", IsTreeConflicted = true },
            });

            Assert.Equal(["a"], SvnRepository.GetAddable(selection).Select(x => x.Path));
        }

        [Fact]
        public async Task FilesInOneRun()
        {
            var repository = await Open();

            await repository.AddAsync(Items("a.txt", "b@1.txt"), true);

            Assert.Equal(["add --depth empty --non-interactive -- a.txt b@1.txt@"], Writes());
            Assert.Null(repository.CommandErrorText);
        }

        [Fact]
        public async Task WhatIsNotUnversionedIsSkipped()
        {
            var repository = await Open();
            _files.Remove("a.txt");

            await repository.AddAsync(Items("a.txt", "m.txt", "c.txt"), true);
            Assert.Equal(["add --depth empty --non-interactive -- c.txt"], Writes());

            await repository.AddAsync(Items("a.txt", "c.txt"), true);
            Assert.Single(_writes);
            Assert.StartsWith("Nothing to add", repository.CommandErrorText);
        }

        [Fact]
        public async Task RejectedFileDoesNotStopTheOthers()
        {
            var repository = await Open();
            _rejected.Add("a.txt");

            await repository.AddAsync(Items("a.txt", "b@1.txt", "c.txt"), true);

            Assert.Equal("b@1.txt c.txt", Added());
            Assert.Equal(4, _writes.Count);
            Assert.Equal("svn: E200009: a.txt", repository.CommandErrorText);
        }

        [Theory]
        [InlineData(true, "infinity", "dir dir/inner.txt")]
        [InlineData(false, "empty", "dir")]
        public async Task Folders(bool withContents, string depth, string added)
        {
            var repository = await Open();

            await repository.AddAsync(Items("dir"), withContents);

            Assert.Equal([$"add --depth {depth} --non-interactive -- dir"], Writes());
            Assert.Equal(added, Added());
        }

        [Fact]
        public async Task FailedFolderIsNotRetried()
        {
            var repository = await Open();
            _rejected.Add("dir");

            await repository.AddAsync(Items("dir", "a.txt"), true);

            Assert.Equal(2, _writes.Count);
            Assert.Equal("a.txt", Added());
            Assert.NotNull(repository.CommandErrorText);
        }

        [Fact]
        public async Task ChangelistGetsAddedFilesOnly()
        {
            var repository = await Open();
            _rejected.Add("a.txt");

            await repository.AddAsync(Items("a.txt", "c.txt", "dir"), true, "new");

            Assert.Equal("changelist --non-interactive -- new c.txt dir/inner.txt", Writes()[^1]);
            Assert.Null(_files["m.txt"].Changelist);
            Assert.Equal("svn: E200009: a.txt", repository.CommandErrorText);
            Assert.Equal(["new", "No changelist", "Unversioned"], repository.Groups.Select(x => x.Name));
        }

        [Fact]
        public async Task FolderOnlyChangesNoChangelist()
        {
            var repository = await Open();

            await repository.AddAsync(Items("dir"), false, "new");

            Assert.Single(_writes);
            Assert.Null(repository.CommandErrorText);
        }

        [Fact]
        public async Task BadNameAddsNothing()
        {
            var repository = await Open();

            await repository.AddAsync(Items("a.txt"), true, "bad");

            Assert.Empty(_writes);
            Assert.Equal("Cannot use this name.", repository.CommandErrorText);
        }

        [Fact]
        public async Task FailedChangelistKeepsAddedFiles()
        {
            var repository = await Open();
            _changelistError = "svn: E155004: locked";

            await repository.AddAsync(Items("a.txt"), true, "new");

            Assert.Equal("a.txt", Added());
            Assert.Equal(_changelistError, repository.CommandErrorText);
        }

        [Fact]
        public async Task NewChangelistDialogAdds()
        {
            var repository = await Open();
            var dialog = new SvnNewChangelist(repository, Items("a.txt"));
            dialog.Name = " new ";

            Assert.Equal("Files to add: 1", dialog.CountText);
            Assert.True(await dialog.Sure());

            Assert.Equal("new", _files["a.txt"].Changelist);
        }

        [Fact]
        public async Task FoldersDialog()
        {
            var repository = await Open();
            var dialog = new SvnAddFolders(repository, Items("dir", "a.txt"), asksName: true, scan: _ => new SvnFolderScan(12, false, false));
            await dialog.Scanning;

            Assert.Equal(["dir"], dialog.Folders);
            Assert.Equal("And selected files: 1", dialog.FilesText);
            Assert.Equal("Files on disk: 12", dialog.CountText);
            Assert.True(dialog.WithContents);
            Assert.Null(dialog.Warning);
            Assert.False(dialog.Check());

            dialog.Name = "new";
            Assert.True(dialog.Check());
            Assert.True(await dialog.Sure());
            Assert.Equal("new", _files["dir/inner.txt"].Changelist);
        }

        [Fact]
        public async Task MetadataChoosesFoldersOnly()
        {
            var repository = await Open();
            var dialog = new SvnAddFolders(repository, Items("dir"), scan: _ => new SvnFolderScan(10000, true, true));
            await dialog.Scanning;

            Assert.Equal("Files on disk: more than 10000", dialog.CountText);
            Assert.True(dialog.FoldersOnly);
            Assert.NotNull(dialog.Warning);
            Assert.True(dialog.Check());

            // The user may still choose all contents.
            dialog.WithContents = true;
            Assert.True(await dialog.Sure());
            Assert.Equal("infinity", _writes[0][2]);
        }

        [Fact]
        public async Task OkWaitsForTheCount()
        {
            var repository = await Open();
            using var gate = new ManualResetEventSlim();
            var dialog = new SvnAddFolders(repository, Items("dir"), scan: _ =>
            {
                gate.Wait();
                return new SvnFolderScan(1, false, true);
            });

            var sure = dialog.Sure();
            Assert.False(sure.IsCompleted);
            gate.Set();

            // The warning came late: the dialog stays.
            Assert.False(await sure);
            Assert.Empty(_writes);
            Assert.True(await dialog.Sure());
            Assert.Equal("empty", _writes[0][2]);
        }

        [Fact]
        public void Scan()
        {
            var dir = Path.Combine(_folder, "scan");
            var git = Directory.CreateDirectory(Path.Combine(dir, "sub", ".git"));
            git.Attributes |= FileAttributes.Hidden;
            File.WriteAllText(Path.Combine(git.FullName, "config"), "x");
            File.WriteAllText(Path.Combine(dir, "a.txt"), "x");
            File.WriteAllText(Path.Combine(dir, ".hidden"), "x");
            File.SetAttributes(Path.Combine(dir, ".hidden"), FileAttributes.Hidden);

            Assert.Equal(new SvnFolderScan(3, false, true), SvnFolderScan.Run([dir], default));
            // The metadata folder itself may be selected.
            Assert.Equal(new SvnFolderScan(1, false, true), SvnFolderScan.Run([git.FullName], default));
            Assert.Equal(new SvnFolderScan(2, true, true), SvnFolderScan.Run([dir], default, 2));
            Assert.Equal(new SvnFolderScan(0, false, false), SvnFolderScan.Run([Path.Combine(dir, "no-such")], default));
        }

        /// <summary>A junction `relative` to a folder with one file outside of it. Windows only.</summary>
        private string Junction(string relative)
        {
            var outside = Directory.CreateDirectory(Path.Combine(_folder, "outside"));
            File.WriteAllText(Path.Combine(outside.FullName, "a.txt"), "x");

            var link = Path.Combine(_folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(link));
            using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/J", link.Replace('/', '\\'), outside.FullName }, CreateNoWindow = true, RedirectStandardOutput = true }))
                process.WaitForExit();

            Assert.True(Directory.Exists(link));
            return link;
        }

        [Fact]
        public async Task SelectedJunctionIsRejected()
        {
            if (!OperatingSystem.IsWindows())
                return;

            var link = Junction("link");
            _files["link"] = ("unversioned", null);
            try
            {
                var repository = await Open();

                await repository.AddAsync([.. Items("a.txt"), new SvnChange { Path = "link", Item = "unversioned", IsDirectory = true }], true, "new");

                Assert.Equal(["add --depth empty --non-interactive -- a.txt", "changelist --non-interactive -- new a.txt"], Writes());
                Assert.Equal("'link' is a link or junction: SVN cannot add it.", repository.CommandErrorText);

                _writes.Clear();
                await repository.AddAsync([new SvnChange { Path = "link", Item = "unversioned", IsDirectory = true }], true);
                Assert.Empty(_writes);
                Assert.Equal("'link' is a link or junction: SVN cannot add it.", repository.CommandErrorText);
            }
            finally
            {
                Directory.Delete(link);
            }
        }

        [Theory]
        [InlineData(false, true, "link")]
        [InlineData(true, true, ".git|link")]
        [InlineData(true, false, ".git")]
        public async Task WarningsOfTheDialog(bool hasMetadata, bool hasLink, string about)
        {
            var repository = await Open();
            var dialog = new SvnAddFolders(repository, Items("dir"), scan: _ => new SvnFolderScan(1, false, hasMetadata, hasLink));
            await dialog.Scanning;

            var lines = dialog.Warning.Split('\n');
            var expected = about.Split('|');
            Assert.Equal(expected.Length, lines.Length);
            for (var i = 0; i < lines.Length; i++)
                Assert.Contains(expected[i], lines[i]);

            Assert.True(dialog.FoldersOnly);
        }

        [Fact]
        public void ScanDoesNotEnterJunctions()
        {
            if (!OperatingSystem.IsWindows())
                return;

            var link = Junction("with-link/link");
            var dir = Path.GetDirectoryName(link);
            try
            {
                Assert.Equal(new SvnFolderScan(0, false, false, true), SvnFolderScan.Run([dir], default));
                Assert.Equal(new SvnFolderScan(0, false, false), SvnFolderScan.Run([link], default));
            }
            finally
            {
                Directory.Delete(link);
            }
        }
    }
}
