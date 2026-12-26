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
    /// <summary>The window with the history of one file.</summary>
    public sealed class SvnFileHistoryTests
    {
        private const string Root = "https://svn.example.com/repo";
        private const string UUID = "11111111-2222-3333-4444-555555555555";

        private readonly List<string> _calls = [];
        private Func<List<string>, CancellationToken, Task<byte[]>> _reply = null;

        private Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            _calls.Add(string.Join(' ', args));
            return _reply(args, token);
        }

        private static string Entry(string url, string schedule = "normal", string revision = "7", string copyFrom = null, long copyRevision = 0, string workingCopy = "C:/wc")
        {
            var copy = copyFrom == null ? "" : $"<copy-from-url>{Root}/{copyFrom}</copy-from-url><copy-from-rev>{copyRevision}</copy-from-rev>";
            return $"<entry kind=\"file\" revision=\"{revision}\"><url>{Root}/{url}</url>" +
                $"<repository><root>{Root}</root><uuid>{UUID}</uuid></repository>" +
                $"<wc-info><wcroot-abspath>{workingCopy}</wcroot-abspath><schedule>{schedule}</schedule>{copy}</wc-info></entry>";
        }

        private static byte[] Info(params string[] entries)
        {
            return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><info>{string.Concat(entries)}</info>");
        }

        private static SvnFileAddress Find(params string[] entries)
        {
            return SvnFileAddress.Find(SvnInfoCommand.ParseNodes(Info(entries)));
        }

        private static void Check(SvnFileAddress address, string path, long revision)
        {
            Assert.Equal((path, revision), (address.Path, address.Revision));
            Assert.Equal((Root, UUID), (address.RepositoryRoot, address.RepositoryUUID));
        }

        [Theory]
        [InlineData("normal")] // Also modified and missing files.
        [InlineData("delete")]
        public void OwnAddress(string schedule)
        {
            Check(Find(Entry("trunk/src/app.txt", schedule), Entry("trunk/src"), Entry("trunk")), "trunk/src/app.txt", 7);
        }

        [Fact]
        public void MovedOrCopiedFile()
        {
            var file = Entry("trunk/new.txt", "add", copyFrom: "trunk/old.txt", copyRevision: 4);

            Check(Find(file, Entry("trunk")), "trunk/old.txt", 4);
        }

        [Fact]
        public void FileInCopiedFolder()
        {
            var file = Entry("trunk/copy/sub/app.txt");
            var folder = Entry("trunk/copy", "add", copyFrom: "trunk/src", copyRevision: 4);

            Check(Find(file, Entry("trunk/copy/sub"), folder, Entry("trunk")), "trunk/src/sub/app.txt", 4);
        }

        [Fact]
        public void NearestCopiedFolderWins()
        {
            var file = Entry("trunk/copy/inner/app.txt");
            var inner = Entry("trunk/copy/inner", "add", copyFrom: "trunk/lib", copyRevision: 3);
            var outer = Entry("trunk/copy", "add", copyFrom: "trunk/src", copyRevision: 4);

            Check(Find(file, inner, outer, Entry("trunk")), "trunk/lib/app.txt", 3);
        }

        [Fact]
        public void AddedHasNoHistory()
        {
            var folder = Entry("trunk/copy", "add", copyFrom: "trunk/src", copyRevision: 4);

            Assert.Null(Find(Entry("trunk/app.txt", "add", "Resource is not under version control."), Entry("trunk")));
            Assert.Null(Find(Entry("trunk/copy/app.txt", "add"), folder, Entry("trunk")));
        }

        [Fact]
        public void ReplacedWithoutSource()
        {
            var file = Entry("trunk/app.txt", "replace", "Resource is not under version control.");

            Check(Find(file, Entry("trunk")), "trunk/app.txt", 0);
        }

        [Fact]
        public void FolderOfAnotherWorkingCopyDoesNotCount()
        {
            var outer = Entry("trunk/copy", "add", copyFrom: "trunk/src", copyRevision: 4, workingCopy: "C:/other");

            Check(Find(Entry("lib/app.txt"), outer), "lib/app.txt", 7);
        }

        [Fact]
        public void EncodedUrlIsDecoded()
        {
            const string encoded = "trunk/%D0%BF%D0%B0%D0%BF%D0%BA%D0%B0%20100%25/a%40b.txt";

            Check(Find(Entry(encoded)), "trunk/папка 100%/a@b.txt", 7);
            Check(Find(Entry("trunk/x", "add", copyFrom: encoded, copyRevision: 2)), "trunk/папка 100%/a@b.txt", 2);
        }

        [Fact]
        public void InfoArgumentsListTheFileAndItsFolders()
        {
            Assert.Equal(
                ["info", "--xml", "--non-interactive", "--", "src/sub 1/a@b.txt@", "src/sub 1", "src", "."],
                SvnInfoCommand.GetNodeArguments("src/sub 1/a@b.txt"));
        }

        [Fact]
        public void PageArgumentsWithPeg()
        {
            Assert.Equal(["log", "--xml", "-v", "--non-interactive", "-l", "100", "--", Root + "/trunk/a.txt@HEAD"], SvnLogCommand.GetFirstPageArguments(Root, "trunk/a.txt"));
            Assert.Equal(Root + "/trunk/a.txt@7", SvnLogCommand.GetFirstPageArguments(Root, "trunk/a.txt", "7")[^1]);
            Assert.Equal(["log", "--xml", "-v", "--non-interactive", "-l", "100", "-r", "4:1", "--", Root + "/trunk/a.txt@7"], SvnLogCommand.GetNextPageArguments(Root, "trunk/a.txt", 7, 5));
        }

        [Fact]
        public async Task HistoriesFromHeadAndFromRevisionAreCachedApart()
        {
            var folder = System.IO.Directory.CreateTempSubdirectory("svn-file-history-test").FullName;
            try
            {
                var cache = new SvnCache(folder);
                _reply = (_, _) => Task.FromResult(Log(LogEntry(5, ("M", "trunk/a.txt", null))));
                await new SvnHistory(UUID, Root, "trunk/a.txt", cache, Run, 7).RefreshAsync();

                // The key of `HEAD` is the one it was before pegs.
                Assert.Null(cache.Get(SvnCache.GetKey(UUID, "trunk/a.txt", "", "log")));
                Assert.NotNull(cache.Get(SvnCache.GetKey(UUID, "trunk/a.txt", "7", "log")));

                await new SvnHistory(UUID, Root, "trunk/a.txt", cache, Run).RefreshAsync();
                Assert.NotNull(cache.Get(SvnCache.GetKey(UUID, "trunk/a.txt", "", "log")));
            }
            finally
            {
                System.IO.Directory.Delete(folder, true);
            }
        }

        private static string LogEntry(long revision, params (string Action, string Path, string From)[] changes)
        {
            var paths = new StringBuilder();
            foreach (var (action, path, from) in changes)
            {
                var copy = from == null ? "" : $" copyfrom-path=\"/{from}\" copyfrom-rev=\"{revision - 1}\"";
                paths.Append($"<path action=\"{action}\" kind=\"file\"{copy}>/{path}</path>");
            }

            return $"<logentry revision=\"{revision}\"><author>anna</author><paths>{paths}</paths><msg>m {revision}</msg></logentry>";
        }

        private static byte[] Log(params string[] entries)
        {
            return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><log>{string.Concat(entries)}</log>");
        }

        private static SvnRevision Parse(long revision, params (string Action, string Path, string From)[] changes)
        {
            return SvnLogCommand.Parse(Log(LogEntry(revision, changes)))[0];
        }

        [Fact]
        public void DirectChange()
        {
            var source = Parse(9, ("M", "trunk/src/a.txt", null), ("M", "trunk/b.txt", null));
            var change = Assert.Single(SvnFileHistory.GetFileRevision(source, "trunk/src/a.txt").Changes);

            Assert.Equal(("M", "trunk/src/a.txt", "a.txt", 9L), (change.Action, change.RepositoryPath, change.Path, change.Revision));
            Assert.Equal("src/a.txt", source.Changes.Single(x => x.RepositoryPath == "trunk/src/a.txt").Path[^9..]);
        }

        [Fact]
        public void Rename()
        {
            var source = Parse(9, ("A", "trunk/new.txt", "trunk/old.txt"), ("D", "trunk/old.txt", null));
            var change = Assert.Single(SvnFileHistory.GetFileRevision(source, "trunk/new.txt").Changes);

            Assert.Equal(ChangeState.Renamed, change.WorkTree);
            Assert.Equal("moved from /trunk/old.txt@8", change.StatusText);
        }

        [Fact]
        public void BranchCreation()
        {
            var source = Parse(9, ("A", "branches/task", "trunk"));
            var change = Assert.Single(SvnFileHistory.GetFileRevision(source, "branches/task/src/a.txt").Changes);

            Assert.Equal(("A", "file", "trunk/src/a.txt", 8L), (change.Action, change.Kind, change.CopyFromPath, change.CopyFromRevision));
            Assert.False(change.TextModified);
        }

        [Fact]
        public void ModifiedInsideFolderCopiedInTheSameRevision()
        {
            var source = Parse(9, ("A", "branches/task", "trunk"), ("M", "branches/task/a.txt", null));
            var change = Assert.Single(SvnFileHistory.GetFileRevision(source, "branches/task/a.txt").Changes);

            Assert.Equal(("M", ""), (change.Action, change.CopyFromPath));
        }

        [Fact]
        public void NoRecord()
        {
            var source = Parse(9, ("M", "trunk/b.txt", null));
            var change = Assert.Single(SvnFileHistory.GetFileRevision(source, "trunk/a.txt").Changes);

            Assert.Equal(("M", "file", "trunk/a.txt"), (change.Action, change.Kind, change.RepositoryPath));
        }

        private SvnFileHistory FromRevision(string path, long peg)
        {
            var repository = new SvnInfo { RepositoryRoot = Root, RepositoryUUID = UUID };
            return new SvnFileHistory(repository, path, peg, null, Run, null);
        }

        [Fact]
        public async Task NewestIsSelectedAndKeptByRefresh()
        {
            var first = Log(LogEntry(5, ("M", "trunk/a.txt", null)), LogEntry(3, ("A", "trunk/a.txt", null)));
            _reply = (_, _) => Task.FromResult(first);
            var window = FromRevision("trunk/a.txt", 5);
            await window.LoadAsync();

            var history = window.History;
            Assert.Equal("^/trunk/a.txt", window.Title);
            Assert.Equal(5, history.SelectedRevision.Revision);
            Assert.Equal("trunk/a.txt", history.Detail.SelectedChange.RepositoryPath);
            Assert.EndsWith("/trunk/a.txt@5", _calls[^1]);

            history.SelectedRevision = history.Revisions[1];
            await window.LoadAsync();

            Assert.Same(history, window.History);
            Assert.Equal(3, history.SelectedRevision.Revision);
            Assert.Equal("added", history.Detail.SelectedChange.StatusText);
        }

        [Fact]
        public async Task WorkingFileIsFoundAndReadAtItsRevisionWhenMissingInHead()
        {
            _reply = (args, _) =>
            {
                if (args[0] == "info")
                    return Task.FromResult(Info(Entry("trunk/a.txt"), Entry("trunk")));

                return args[^1].EndsWith("@HEAD", StringComparison.Ordinal)
                    ? Task.FromException<byte[]>(new SvnException("svn: E160013: File not found"))
                    : Task.FromResult(Log(LogEntry(5, ("M", "trunk/a.txt", null))));
            };

            var window = new SvnFileHistory("a.txt", null, Run, null);
            await window.LoadAsync();

            Assert.True(window.History.IsBranchMissing);
            Assert.True(window.History.Revisions[0].IsWorkingRevision);
            Assert.EndsWith("/trunk/a.txt@7", _calls[^1]);
        }

        [Fact]
        public async Task NewFileHasNoHistory()
        {
            _reply = (_, _) => Task.FromResult(Info(Entry("trunk/a.txt", "add"), Entry("trunk")));
            var window = new SvnFileHistory("a.txt", null, Run, null);
            await window.LoadAsync();

            Assert.True(window.HasNoHistory);
            Assert.Null(window.History);
            Assert.Single(_calls);
        }

        [Fact]
        public async Task ErrorOfInfoIsRetried()
        {
            _reply = (_, _) => Task.FromException<byte[]>(new SvnException("svn: E155007: not a working copy"));
            var window = new SvnFileHistory("a.txt", null, Run, null);
            await window.LoadAsync();
            Assert.Equal("svn: E155007: not a working copy", window.ErrorText);
            Assert.Null(window.History);

            _reply = (args, _) => Task.FromResult(args[0] == "info"
                ? Info(Entry("trunk/a.txt"))
                : Log(LogEntry(5, ("M", "trunk/a.txt", null))));
            await window.LoadAsync();

            Assert.Null(window.ErrorText);
            Assert.Equal(5, window.History.SelectedRevision.Revision);
        }

        [Fact]
        public async Task CloseCancelsTheRequest()
        {
            var started = new TaskCompletionSource<CancellationToken>();
            _reply = (_, token) =>
            {
                started.SetResult(token);
                return new TaskCompletionSource<byte[]>().Task.WaitAsync(token);
            };

            var window = FromRevision("trunk/a.txt", 5);
            var load = window.LoadAsync();
            var requested = await started.Task;
            window.Close();
            await load;

            Assert.True(requested.IsCancellationRequested);
            Assert.Null(window.History.ErrorText);
            Assert.Empty(window.History.Revisions);
        }

        private static SvnRevisionDetail Detail(SvnRevision revision, SvnRunner run)
        {
            var repository = new SvnInfo { RepositoryRoot = Root, RepositoryUUID = UUID };
            return new SvnRevisionDetail(revision, repository, "trunk", null, run, null, default, 0);
        }

        [Theory]
        [InlineData("M", "^/trunk/a.txt", "@9")]
        [InlineData("D", "^/trunk/a.txt", "@8")]
        public async Task HistoryOfChangedFile(string action, string title, string peg)
        {
            _reply = (_, _) => Task.FromResult(Log());
            var detail = Detail(Parse(9, (action, "trunk/a.txt", null)), Run);

            var window = detail.CreateFileHistory(detail.Revision.Changes[0]);
            await window.LoadAsync();

            Assert.Equal(title, window.Title);
            Assert.EndsWith(peg, Assert.Single(_calls));
        }

        [Fact]
        public async Task DeletedInsideFolderMovedInTheSameRevision()
        {
            _reply = (_, _) => Task.FromResult(Log());
            var revision = Parse(9, ("A", "trunk/new", "trunk/old"), ("D", "trunk/new/a.txt", null));
            var detail = Detail(revision, Run);

            var window = detail.CreateFileHistory(revision.Changes.Single(x => x.Action == "D"));
            await window.LoadAsync();

            Assert.Equal("^/trunk/old/a.txt", window.Title);
            Assert.EndsWith("/trunk/old/a.txt@8", Assert.Single(_calls));
        }
    }
}
