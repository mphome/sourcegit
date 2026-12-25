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
    public sealed class SvnRevisionDetailTests : IDisposable
    {
        private const string Root = "https://svn.example.com/repo";
        private const string UUID = "11111111-2222-3333-4444-555555555555";

        private readonly string _folder = Directory.CreateTempSubdirectory("svn-detail-test").FullName;
        private readonly List<string> _calls = [];
        private readonly List<SvnDiffOption> _diffs = [];

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        private Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            _calls.Add(args[^1]);
            return Task.FromResult<byte[]>([]);
        }

        private DiffContext Record(SvnDiffOption option, DiffContext previous)
        {
            _diffs.Add(option);
            return null;
        }

        private static SvnRevisionChange Change(string path, string action = "M", string from = "")
        {
            return new SvnRevisionChange
            {
                Revision = 7,
                RepositoryPath = path,
                Action = action,
                Kind = "file",
                CopyFromPath = from,
                CopyFromRevision = from.Length > 0 ? 6 : 0,
                WorkTree = from.Length > 0 ? ChangeState.Renamed : ChangeState.Modified,
                TextModified = true,
            };
        }

        private static SvnRevision Revision(params SvnRevisionChange[] changes)
        {
            var revision = new SvnRevision { Revision = 7, Changes = [.. changes] };
            revision.SetDisplayPaths();
            return revision;
        }

        private SvnRevisionDetail Create(SvnRevision revision, int tab = SvnRevisionDetail.ChangesTab, SvnCache cache = null, TimeSpan pause = default)
        {
            var repository = new SvnInfo { RepositoryUUID = UUID, RepositoryRoot = Root };
            return new SvnRevisionDetail(revision, repository, "trunk", cache, Run, Record, pause, tab);
        }

        private static void Select(SvnRevisionDetail detail, int index)
        {
            detail.ChangeSelection = new ChangeSelection(new List<Change> { detail.Changes[index] });
        }

        private static Task<SvnDiffCommand.Result> Load(SvnDiffOption option)
        {
            return option.LoadAsync("unused", 4, false, false, option.CancellationToken);
        }

        [Theory]
        [InlineData("trunk/src/a.txt", "trunk/src", "a.txt")] // One file.
        [InlineData("trunk/src/a.txt|trunk/doc/b.txt", "trunk", "src/a.txt|doc/b.txt")] // Different folders.
        [InlineData("a.txt|trunk/b.txt", "", "a.txt|trunk/b.txt")] // A file in the root.
        [InlineData("trunk/dir|trunk/dir/a.txt", "trunk", "dir|dir/a.txt")] // A changed folder with a file inside.
        [InlineData("trunk/a.txt|branches/one/a.txt", "", "trunk/a.txt|branches/one/a.txt")] // Outside of the branch.
        [InlineData("trunk/src/a.txt|trunk/srcx/b.txt", "trunk", "src/a.txt|srcx/b.txt")]
        public void CommonFolder(string paths, string folder, string display)
        {
            var revision = Revision(paths.Split('|').Select(x => Change(x)).ToArray());

            Assert.Equal(folder, revision.CommonFolder);
            Assert.Equal(display.Split('|'), revision.Changes.Select(x => x.Path));
        }

        [Theory]
        [InlineData("trunk/src/old.txt", "old.txt")] // Inside the common folder.
        [InlineData("trunk/lib/old.txt", "/trunk/lib/old.txt")] // Outside.
        public void MoveSource(string from, string expected)
        {
            var revision = Revision(Change("trunk/src/new.txt", "A", from), Change("trunk/src/b.txt"));

            Assert.Equal(expected, revision.Changes[0].OriginalPath);
            Assert.Equal($"moved from /{from}@6", revision.Changes[0].StatusText);
        }

        [Fact]
        public async Task CommandAndCacheUseTheFullPath()
        {
            var cache = new SvnCache(_folder);
            var detail = Create(Revision(Change("trunk/src/a.txt")), cache: cache);

            await Load(Assert.Single(_diffs));

            Assert.Equal("a.txt", detail.SelectedChange.Path);
            Assert.Equal(Root + "/trunk/src/a.txt@7", Assert.Single(_calls));
            Assert.NotNull(cache.Get(SvnCache.GetKey(UUID, "trunk/src/a.txt", "7", "diff -U4")));
        }

        [Fact]
        public async Task CacheDoesNotWaitForThePause()
        {
            var cache = new SvnCache(_folder);
            cache.Put(SvnCache.GetKey(UUID, "trunk/a.txt", "7", "diff -U4"), []);
            Create(Revision(Change("trunk/a.txt")), cache: cache, pause: TimeSpan.FromHours(1));

            await Load(_diffs[0]).WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Empty(_calls);
        }

        [Fact]
        public async Task AnotherFileBeforeThePauseEndsDoesNotRunSvn()
        {
            var detail = Create(Revision(Change("trunk/a.txt"), Change("trunk/b.txt")), pause: TimeSpan.FromHours(1));
            var first = Load(_diffs[0]);

            Select(detail, 1);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.Empty(_calls);
            Assert.Equal(2, _diffs.Count);
            Assert.True(_diffs[1].ShowLoadingAtOnce);
            Assert.False(_diffs[1].CancellationToken.IsCancellationRequested);
        }

        [Fact]
        public async Task LateOutputOfACancelledDiffIsDropped()
        {
            var output = new TaskCompletionSource<byte[]>();
            var repository = new SvnInfo { RepositoryUUID = UUID, RepositoryRoot = Root };
            var cache = new SvnCache(_folder);
            var detail = new SvnRevisionDetail(Revision(Change("trunk/a.txt"), Change("trunk/b.txt")),
                repository, "trunk", cache, (_, _) => output.Task, Record, default, SvnRevisionDetail.ChangesTab);
            var first = Load(_diffs[0]);

            Select(detail, 1);
            output.SetResult([]);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.Empty(Directory.GetFiles(_folder));
        }

        [Fact]
        public void FirstFileIsSelectedNotAFolder()
        {
            var folder = Change("trunk/a");
            folder.Kind = "dir";

            Assert.Equal("b.txt", Create(Revision(folder, Change("trunk/b.txt"))).SelectedChange.Path);
            Assert.Equal("a", Create(Revision(folder)).SelectedChange.Path);
        }

        [Fact]
        public void NoDiffWhileInformationIsOpen()
        {
            var detail = Create(Revision(Change("trunk/a.txt")), tab: 0);
            Assert.Empty(_diffs);
            Assert.NotNull(detail.SelectedChange);

            detail.ActiveTabIndex = SvnRevisionDetail.ChangesTab;
            detail.ActiveTabIndex = 0;
            detail.ActiveTabIndex = SvnRevisionDetail.ChangesTab;

            Assert.Single(_diffs);
        }

        [Fact]
        public void SelectionOfSeveralFilesDropsTheDiff()
        {
            var detail = Create(Revision(Change("trunk/a.txt"), Change("trunk/b.txt")));

            detail.ChangeSelection = new ChangeSelection(detail.Changes);

            Assert.Null(detail.SelectedChange);
            Assert.True(_diffs[0].CancellationToken.IsCancellationRequested);
        }

        [Fact]
        public void CopiedPaths()
        {
            var detail = Create(Revision(Change("trunk/src/a b.txt"), Change("branches/old/x@1.txt")));
            var all = new ChangeSelection(detail.Changes);

            Assert.Equal(
                $"src/a b.txt{Environment.NewLine}branches/old/x@1.txt{Environment.NewLine}",
                detail.GetPathsText(all, false));
            Assert.Equal(
                $"{Root}/trunk/src/a%20b.txt{Environment.NewLine}{Root}/branches/old/x%401.txt{Environment.NewLine}",
                detail.GetPathsText(all, true));
        }

        [Fact]
        public void CopiedFolderOfTheTree()
        {
            var detail = Create(Revision(Change("trunk/src/ui/a.txt"), Change("trunk/src/b.txt")));
            var folder = new ChangeSelection(new List<object> { new ChangeTreeNode("ui", true) });

            Assert.Equal("src/ui", detail.GetPathsText(folder, false));
            Assert.Equal(Root + "/trunk/src/ui", detail.GetPathsText(folder, true));
        }

        private static byte[] Log(string message)
        {
            return Encoding.UTF8.GetBytes(
                $"<?xml version=\"1.0\"?><log><logentry revision=\"7\"><msg>{message}</msg><paths>" +
                "<path action=\"M\" kind=\"file\" text-mods=\"true\">/trunk/a.txt</path>" +
                "<path action=\"M\" kind=\"file\" text-mods=\"true\">/trunk/b.txt</path>" +
                "</paths></logentry></log>");
        }

        private async Task<SvnHistory> OpenHistory(Func<byte[]> log)
        {
            var history = new SvnHistory(UUID, Root, "trunk", null, (_, _) => Task.FromResult(log()))
            {
                CreateDiff = Record,
                DetailTabIndex = SvnRevisionDetail.ChangesTab,
            };
            await history.RefreshAsync();
            history.SelectedRevision = history.Revisions[0];
            return history;
        }

        [Fact]
        public async Task RefreshKeepsTheFileAndItsDiff()
        {
            var message = "first";
            var history = await OpenHistory(() => Log(message));
            var detail = history.Detail;
            Select(detail, 1);
            var selected = detail.SelectedChange;

            await history.RefreshAsync();
            message = "fixed";
            await history.RefreshAsync();

            Assert.Same(detail, history.Detail);
            Assert.Same(selected, detail.SelectedChange);
            Assert.Equal("fixed", detail.Revision.Message);
            Assert.Equal(2, _diffs.Count);
            Assert.False(_diffs[1].CancellationToken.IsCancellationRequested);
        }

        [Fact]
        public async Task ClosedHistoryCancelsTheDiff()
        {
            var history = await OpenHistory(() => Log("m"));

            history.Close();

            Assert.True(Assert.Single(_diffs).CancellationToken.IsCancellationRequested);
        }
    }
}
