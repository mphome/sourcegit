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
    public sealed class SvnHistoryTests : IDisposable
    {
        private const string Root = "https://svn.example.com/repo";
        private const string UUID = "11111111-2222-3333-4444-555555555555";

        private readonly string _folder = Directory.CreateTempSubdirectory("svn-history-test").FullName;
        private readonly List<string> _calls = [];
        private Func<List<string>, CancellationToken, Task<byte[]>> _reply = null;

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        private SvnHistory Create(SvnCache cache = null)
        {
            return new SvnHistory(UUID, Root, "trunk", cache, (args, token) =>
            {
                _calls.Add(string.Join(' ', args));
                return _reply(args, token);
            });
        }

        /// <summary>A `svn log` output with the revisions `first`, `first - 1`, ..., `last`.</summary>
        private static byte[] Page(int first, int last, string message = "m")
        {
            var entries = new StringBuilder();
            for (var i = first; i >= last; i--)
                entries.Append($"<logentry revision=\"{i}\"><author>anna</author><msg>{message} {i}</msg></logentry>");

            return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><log>{entries}</log>");
        }

        private void Reply(byte[] output)
        {
            _reply = (_, _) => Task.FromResult(output);
        }

        private void Fail(string error)
        {
            _reply = (_, _) => Task.FromException<byte[]>(new SvnException(error));
        }

        private static List<SvnRevision> Revisions(params long[] numbers)
        {
            return numbers.Select(x => new SvnRevision { Revision = x }).ToList();
        }

        [Theory]
        [InlineData(7, 7)] // Exact.
        [InlineData(8, 7)] // Between two entries.
        [InlineData(12, 9)] // Newer than everything.
        [InlineData(3, null)] // Not loaded yet.
        [InlineData(0, null)] // No working copy.
        public void WorkingRevisionMark(long workingRevision, int? expected)
        {
            var found = SvnHistory.FindWorkingRevision(Revisions(9, 7, 5), workingRevision);

            Assert.Equal(expected, (int?)found?.Revision);
        }

        [Fact]
        public void NoMarkInEmptyList()
        {
            Assert.Null(SvnHistory.FindWorkingRevision([], 5));
        }

        [Fact]
        public async Task MarkFollowsWorkingRevision()
        {
            var history = Create();
            history.WorkingRevision = 4;
            Reply(Page(5, 1));
            await history.RefreshAsync();

            Assert.Equal([4L], history.Revisions.Where(x => x.IsWorkingRevision).Select(x => x.Revision));

            history.WorkingRevision = 5;
            Assert.Equal([5L], history.Revisions.Where(x => x.IsWorkingRevision).Select(x => x.Revision));
        }

        [Theory]
        [InlineData(99, 50, true)] // Short page.
        [InlineData(0, 0, true)] // Empty page.
        [InlineData(100, 1, true)] // Revision 1.
        [InlineData(100, 2, false)]
        public void EndOfHistory(int pageCount, long lastRevision, bool expected)
        {
            Assert.Equal(expected, SvnHistory.IsEnd(pageCount, lastRevision));
        }

        [Fact]
        public async Task EmptyNextPageEndsHistory()
        {
            var history = Create();
            Reply(Page(200, 101));
            await history.RefreshAsync();
            Assert.False(history.IsEndReached);

            Reply(Page(0, 1));
            await history.LoadNextPageAsync();

            Assert.True(history.IsEndReached);
            Assert.Equal(100, history.Revisions.Count);
            Assert.Contains("-r 100:1 -- " + Root + "/trunk@200", _calls[^1]);
        }

        [Fact]
        public async Task PageBeforeHistoryIsNotAnError()
        {
            var history = Create();
            Reply(Page(200, 101));
            await history.RefreshAsync();

            Fail("svn: E195012: Unable to find repository location");
            await history.LoadNextPageAsync();
            await history.LoadNextPageAsync();

            Assert.True(history.IsEndReached);
            Assert.Null(history.ErrorText);
            Assert.Equal(2, _calls.Count);
        }

        [Fact]
        public async Task MissingBranchIsReadAtWorkingRevision()
        {
            var history = Create();
            history.WorkingRevision = 5;
            _reply = (args, _) => args[^1].EndsWith("@HEAD", StringComparison.Ordinal)
                ? Task.FromException<byte[]>(new SvnException("svn: E160013: File not found"))
                : Task.FromResult(Page(5, 1));

            await history.RefreshAsync();

            Assert.True(history.IsBranchMissing);
            Assert.Null(history.ErrorText);
            Assert.Equal(5, history.Revisions.Count);
            Assert.EndsWith("/trunk@5", _calls[^1]);
        }

        [Fact]
        public async Task RefreshKeepsPagesAndSelection()
        {
            var history = Create();
            Reply(Page(200, 101));
            await history.RefreshAsync();
            Reply(Page(100, 1));
            await history.LoadNextPageAsync();
            var selected = history.Revisions.Single(x => x.Revision == 50);
            var unchanged = history.Revisions[5];
            history.SelectedRevision = selected;

            Reply(Page(202, 103));
            await history.RefreshAsync();

            Assert.Equal(Enumerable.Range(1, 202).Reverse().Select(x => (long)x), history.Revisions.Select(x => x.Revision));
            Assert.Same(selected, history.SelectedRevision);
            Assert.Same(unchanged, history.Revisions[7]);
            Assert.True(history.IsEndReached);
        }

        [Fact]
        public async Task SelectedChangedMessageIsSelectedAgain()
        {
            var history = Create();
            Reply(Page(3, 1));
            await history.RefreshAsync();
            history.SelectedRevision = history.Revisions[1];

            Reply(Page(3, 1, "fixed"));
            await history.RefreshAsync();

            Assert.Same(history.Revisions[1], history.SelectedRevision);
            Assert.Equal("fixed 2", history.SelectedRevision.Message);
        }

        [Fact]
        public async Task CancelledRequestDoesNotChangeTheList()
        {
            var history = Create();
            var first = new TaskCompletionSource<byte[]>();
            var started = new TaskCompletionSource();
            _reply = (_, _) =>
            {
                started.SetResult();
                return first.Task;
            };
            var running = history.RefreshAsync();
            await started.Task;

            Reply(Page(3, 1));
            await history.RefreshAsync();
            first.SetResult(Page(9, 1));
            await running;

            Assert.Equal(3, history.Revisions.Count);
            Assert.False(history.IsLoading);
        }

        [Fact]
        public async Task ClosedHistoryIgnoresTheResult()
        {
            var history = Create();
            var output = new TaskCompletionSource<byte[]>();
            _reply = (_, _) => output.Task;
            var running = history.RefreshAsync();

            history.Close();
            output.SetResult(Page(3, 1));
            await running;

            Assert.Empty(history.Revisions);
        }

        [Fact]
        public async Task NextPageErrorWaitsForRetry()
        {
            var history = Create();
            Reply(Page(200, 101));
            await history.RefreshAsync();

            Fail("svn: E170013: Unable to connect");
            await history.LoadNextPageAsync();
            await history.LoadNextPageAsync();

            Assert.Equal(2, _calls.Count);
            Assert.NotNull(history.ErrorText);
            Assert.Equal(100, history.Revisions.Count);

            Reply(Page(100, 1));
            await history.RetryAsync();

            Assert.Null(history.ErrorText);
            Assert.Equal(200, history.Revisions.Count);
            Assert.Contains("-r 100:1", _calls[^1]);
        }

        [Fact]
        public async Task NextPageWaitsForTheFirst()
        {
            var history = Create(new SvnCache(_folder));
            Reply(Page(200, 101));
            await history.RefreshAsync();

            var first = new TaskCompletionSource<byte[]>();
            _reply = (args, _) => args.Contains("-r") ? Task.FromResult(Page(100, 1)) : first.Task;
            var running = history.RefreshAsync();
            await history.LoadNextPageAsync();
            Assert.Equal(100, history.Revisions.Count);

            first.SetResult(Page(200, 101));
            await running;

            Assert.Equal(200, history.Revisions.Count);
        }

        [Fact]
        public async Task CacheIsShownWhenServerFails()
        {
            var history = Create(new SvnCache(_folder));
            Reply(Page(200, 101));
            await history.RefreshAsync();
            Reply(Page(100, 1));
            await history.LoadNextPageAsync();

            var offline = Create(new SvnCache(_folder));
            Fail("svn: E170013: Unable to connect");
            await offline.RefreshAsync();

            Assert.Equal(200, offline.Revisions.Count);
            Assert.True(offline.IsEndReached);
            Assert.NotNull(offline.ErrorText);
        }

        [Theory]
        [InlineData("^/trunk", "trunk")]
        [InlineData("^/branches/my%20%D0%B2%D0%B5%D1%82%D0%BA%D0%B0", "branches/my ветка")]
        [InlineData("^/", "")]
        public void PathFromInfo(string relativeUrl, string expected)
        {
            Assert.Equal(expected, SvnHistory.GetPath(new SvnInfo { RelativeUrl = relativeUrl }));
        }

        [Fact]
        public void EntryWithoutDateAndAuthor()
        {
            var xml = "<?xml version=\"1.0\"?><log><logentry revision=\"3\"><msg>m</msg></logentry></log>"u8.ToArray();

            var revision = Assert.Single(SvnLogCommand.Parse(xml));

            Assert.False(revision.HasDate);
            Assert.Equal(0UL, revision.Timestamp);
            Assert.Equal("", revision.Author);
        }
    }
}
