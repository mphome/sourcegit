using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using SourceGit.Models;
using SourceGit.ViewModels;
using Xunit;

namespace SourceGit.Svn.Tests
{
    /// <summary>Deleting of unversioned files with a fake `svn` and a fake Recycle Bin. The files exist on disk.</summary>
    public sealed class SvnDeleteTests : IDisposable
    {
        private const string Root = "https://svn.example.com/repo";

        private readonly string _folder = Directory.CreateTempSubdirectory("svn-delete-test").FullName;

        /// <summary>Path to item.</summary>
        private readonly Dictionary<string, string> _files = [];

        private readonly List<string> _recycled = [];
        private readonly Dictionary<string, string> _failures = [];

        /// <summary>The entries of `svn info` of the conflicted paths.</summary>
        private string _conflicts = "";

        public SvnDeleteTests()
        {
            File("a.txt", "unversioned");
            File("b@1 .x.txt", "unversioned");
            File("m.txt", "modified");
            Folder("dir", "unversioned");
            Write("dir/one.txt");
            Write("dir/sub/two.txt");
        }

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        private void Write(string path)
        {
            var full = Path.Combine(_folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            System.IO.File.WriteAllText(full, "x");
        }

        private void File(string path, string item)
        {
            Write(path);
            _files[path] = item;
        }

        private void Folder(string path, string item)
        {
            Directory.CreateDirectory(Path.Combine(_folder, path));
            _files[path] = item;
        }

        private Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            var xml = args[0] switch
            {
                "info" when args.Contains("--") => $"<info>{_conflicts}</info>",
                "info" => $"<info><entry revision=\"3\"><url>{Root}/trunk</url><repository><root>{Root}</root><uuid>1111</uuid></repository></entry></info>",
                "status" => $"<status><target path=\".\">{string.Concat(_files.Select(x => $"<entry path=\"{x.Key}\"><wc-status item=\"{x.Value}\" props=\"none\"></wc-status></entry>"))}</target></status>",
                _ => throw new InvalidOperationException($"Unexpected: {args[0]}"),
            };

            return Task.FromResult(Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>{xml}"));
        }

        private string Recycle(string path)
        {
            var relative = Path.GetRelativePath(_folder, path).Replace('\\', '/');
            if (_failures.TryGetValue(relative, out var error))
                return error;

            _recycled.Add(relative);
            _files.Remove(relative);
            return null;
        }

        private async Task<SvnRepository> Open()
        {
            var repository = new SvnRepository(_folder.Replace('\\', '/'))
            {
                Run = Run,
                Write = _ => throw new InvalidOperationException("`svn` changes nothing here."),
                Recycle = Recycle,
                OpenLog = _ => (new NoLog(), () => { }),
                Dispatch = action => action(),
            };
            repository.Refresh();
            await repository.Loading;
            return repository;
        }

        private static List<SvnDeleteTarget> Shown(params string[] paths)
        {
            return paths.Select(x => new SvnDeleteTarget(x, x == "dir", 0)).ToList();
        }

        private static string[] Paths(SvnDeletePlan plan) => [.. plan.Targets.Select(x => x.Path)];
        private static string[] Refused(SvnDeletePlan plan) => [.. plan.Refused.Select(x => x.Path)];

        [Fact]
        public async Task OnlyUnversionedOfTheSelection()
        {
            var repository = await Open();

            var plan = await repository.CheckDeleteAsync(["a.txt", "m.txt", "dir"]);

            Assert.Equal(["a.txt", "dir"], Paths(plan));
            Assert.Equal(new SvnDeleteTarget("dir", true, 2), plan.Targets[1]);
            Assert.Equal(["m.txt"], Refused(plan));
            Assert.Null(plan.Blocked);
        }

        [Fact]
        public async Task ConflictFilesStay()
        {
            File("c.txt", "conflicted");
            File("c.txt.mine", "unversioned");
            File("c.txt.r1", "unversioned");
            File("c.txt.r2", "unversioned");
            File("d.prej", "unversioned");
            File("e.r7", "unversioned");
            var full = _folder.Replace('\\', '/');
            _conflicts = "<entry path=\"c.txt\" kind=\"file\"><conflict type=\"text\">" +
                $"<prev-base-file>{full}/c.txt.r1</prev-base-file><prev-wc-file>{full}/c.txt.mine</prev-wc-file>" +
                $"<cur-base-file>{full}/c.txt.r2</cur-base-file></conflict>" +
                $"<conflict type=\"property\"><prop-file>{full}/d.prej</prop-file></conflict></entry>";
            var repository = await Open();

            var plan = await repository.CheckDeleteAsync(["c.txt.mine", "c.txt.r1", "c.txt.r2", "d.prej", "e.r7"]);

            // Not by the extension.
            Assert.Equal(["e.r7"], Paths(plan));
            Assert.Equal(4, plan.Refused.Count);
        }

        [Fact]
        public void UnreachableConflictBlocksAll()
        {
            var plan = SvnDeletePlan.Build(
                _folder,
                ["a.txt"],
                [new SvnChange { Path = "a.txt", Item = "unversioned" }],
                [new SvnConflictInfo("c.txt") { IsUnreachable = true }]);

            Assert.Contains("c.txt", plan.Blocked);
            Assert.Empty(plan.Targets);
        }

        [Theory]
        [InlineData("dir/sub/.git/HEAD")]
        [InlineData("dir/sub/.svn/wc.db")]
        [InlineData("dir/sub/.git")]
        public async Task FolderWithRepositoryStays(string metadata)
        {
            Write(metadata);
            var repository = await Open();

            var plan = await repository.CheckDeleteAsync(["dir", "a.txt"]);

            Assert.Equal(["a.txt"], Paths(plan));
            Assert.Equal(["dir"], Refused(plan));
        }

        [Fact]
        public async Task FolderWithLongPathStays()
        {
            // Windows would offer to delete such a folder forever.
            Write($"dir/{new string('a', 130)}/{new string('b', 130)}.txt");
            var repository = await Open();

            var plan = await repository.CheckDeleteAsync(["dir", "a.txt"]);

            Assert.Equal(["a.txt"], Paths(plan));
            Assert.Equal(["dir"], Refused(plan));
        }

        [Fact]
        public async Task LinkStays()
        {
            if (!OperatingSystem.IsWindows())
                return;

            var target = Path.Combine(_folder, "dir");
            var link = Path.Combine(_folder, "link");
            using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, RedirectStandardOutput = true }))
            {
                await mklink.WaitForExitAsync();
                Assert.Equal(0, mklink.ExitCode);
            }

            _files["link"] = "unversioned";
            var repository = await Open();

            var plan = await repository.CheckDeleteAsync(["link"]);
            Directory.Delete(link);

            Assert.Empty(plan.Targets);
            Assert.Equal(["link"], Refused(plan));
        }

        [Fact]
        public async Task CheckedAgainBeforeDeleting()
        {
            var repository = await Open();
            _files["a.txt"] = "added";
            Write("dir/.git/HEAD");

            await repository.DeleteUnversionedAsync(Shown("a.txt", "b@1 .x.txt", "dir"));

            Assert.Equal(["b@1 .x.txt"], _recycled);
            Assert.StartsWith("'dir' was not deleted", repository.CommandErrorText);
            Assert.DoesNotContain("a.txt", repository.CommandErrorText);
        }

        [Fact]
        public async Task FailureDoesNotStopTheOthers()
        {
            var repository = await Open();
            _failures["a.txt"] = "it is open.";

            await repository.DeleteUnversionedAsync(Shown("a.txt", "b@1 .x.txt", "dir"));

            Assert.Equal(["b@1 .x.txt", "dir"], _recycled);
            Assert.Equal("'a.txt' was not deleted: it is open.", repository.CommandErrorText);
            Assert.False(repository.IsWriting);
        }

        [Fact]
        public async Task NothingLeft()
        {
            var repository = await Open();
            _files.Remove("a.txt");

            await repository.DeleteUnversionedAsync(Shown("a.txt"));

            Assert.Empty(_recycled);
            Assert.StartsWith("Nothing to delete", repository.CommandErrorText);
        }

        [Fact]
        public async Task DialogShowsBeforeItDeletes()
        {
            var repository = await Open();
            var items = new List<SvnChange> { new() { Path = "a.txt", Item = "unversioned" }, new() { Path = "dir", Item = "unversioned", IsDirectory = true } };

            var popup = new SvnDeleteUnversioned(repository, items);
            await popup.Checking;

            Assert.Equal(["a.txt", "dir/  (folder, files inside: 2)"], popup.Targets);
            Assert.Equal("Files: 1, folders: 1", popup.CountText);
            Assert.False(popup.HasRefused);
            Assert.Empty(_recycled);

            // Cancel is closing the popup: only OK deletes.
            Assert.True(await popup.Sure());
            Assert.Equal(["a.txt", "dir"], _recycled);
        }

        [Fact]
        public void RecycleBinRefuses()
        {
            if (!OperatingSystem.IsWindows())
                return;

            var longPath = Path.Combine(_folder, new string('n', 250));
            Assert.Contains("longer than", Native.SvnRecycleBin.Delete(longPath));
            Assert.Contains("dot or a space", Native.SvnRecycleBin.Delete(Path.Combine(_folder, "a.txt.")));
            Assert.Contains("not found", Native.SvnRecycleBin.Delete(Path.Combine(_folder, "none")));
            Assert.True(System.IO.File.Exists(Path.Combine(_folder, "a.txt")));
        }
    }
}
