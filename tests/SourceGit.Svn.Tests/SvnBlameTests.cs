using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// <summary>The blame mode of the history of a file.</summary>
    public sealed class SvnBlameTests : IDisposable
    {
        private const string Root = "https://svn.example.com/repo";
        private const string UUID = "11111111-2222-3333-4444-555555555555";

        private readonly string _folder = System.IO.Directory.CreateTempSubdirectory("svn-blame-test").FullName;
        private readonly List<List<string>> _calls = [];

        private long _newest = 150;
        private byte[] _content = Encoding.UTF8.GetBytes("one\ntwo\n");
        private long[] _lines = [0, 120];
        private bool _isBinary = false;
        private string _error = null;
        private string _nextPageError = null;
        private TaskCompletionSource<bool> _blameGate = null;

        public void Dispose()
        {
            System.IO.Directory.Delete(_folder, true);
        }

        private static byte[] Bytes(string xml)
        {
            return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>{xml}");
        }

        private static byte[] Log(long from, int count)
        {
            var builder = new StringBuilder("<log>");
            for (var i = from; i > 0 && i > from - count; i--)
            {
                builder.Append($"<logentry revision=\"{i}\"><author>anna</author><date>2026-03-01T10:00:00.000000Z</date>");
                builder.Append($"<paths><path action=\"{(i == 1 ? "A" : "M")}\" kind=\"file\">/trunk/a.txt</path></paths><msg>m {i}</msg></logentry>");
            }

            return Bytes(builder.Append("</log>").ToString());
        }

        private async Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            _calls.Add(args);
            if (args[0] == "log")
            {
                var range = args.IndexOf("-r");
                if (range >= 0 && _nextPageError != null)
                    throw new SvnException(_nextPageError);

                var from = range < 0 ? _newest : long.Parse(args[range + 1].Split(':')[0], CultureInfo.InvariantCulture);
                return Log(from, int.Parse(args[args.IndexOf("-l") + 1], CultureInfo.InvariantCulture));
            }

            if (args[0] == "diff")
                return [];

            if (_error != null)
                throw new SvnException(_error);

            if (args[0] == "cat")
                return _content;

            var content = BlameXml();
            if (_blameGate != null)
                await _blameGate.Task.WaitAsync(token);

            return content;
        }

        private byte[] BlameXml()
        {
            if (_isBinary)
                return Bytes("<blame></blame>");

            var entries = _lines.Select((x, i) => x == 0
                ? $"<entry line-number=\"{i + 1}\"></entry>"
                : $"<entry line-number=\"{i + 1}\"><commit revision=\"{x}\"><author>boris</author><date>2026-03-02T10:00:00.000000Z</date></commit></entry>");
            return Bytes($"<blame><target path=\"a.txt\">{string.Concat(entries)}</target></blame>");
        }

        private string[] Ranges() => [.. _calls.Where(x => x[0] == "blame").Select(x => x[x.IndexOf("-r") + 1])];
        private int Count(string command) => _calls.Count(x => x[0] == command);

        private async Task<SvnFileHistory> Open(bool isBlame = true, TimeSpan pause = default)
        {
            var repository = new SvnInfo { RepositoryRoot = Root, RepositoryUUID = UUID };
            var window = new SvnFileHistory(repository, "trunk/a.txt", _newest, new SvnCache(_folder), Run, null)
            {
                DiffPause = pause,
                IsBlameMode = isBlame,
            };
            await window.LoadAsync();
            return window;
        }

        private static async Task Wait(Func<bool> done)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "Timed out");
                await Task.Delay(5);
            }
        }

        private static async Task<SvnBlame> Shown(SvnFileHistory window)
        {
            await Wait(() => window.Blame is { IsLoading: false, IsFullRunning: false });
            return window.Blame;
        }

        [Fact]
        public async Task StartsAtHundredthChange()
        {
            var window = await Open();
            var blame = await Shown(window);

            Assert.Equal(["51:150"], Ranges());
            Assert.Equal("Changes since r51", blame.RangeText);
            Assert.True(blame.CanRunFull);
            Assert.Equal(["< r51", "r120"], blame.Data.LineInfos.Select(x => x.CommitSHA));
            Assert.Equal("one\ntwo", blame.Data.Content);
            Assert.Equal("trunk/a.txt", blame.FilePath);
            Assert.Equal(1, Count("log"));
        }

        [Fact]
        public async Task OlderSelectionLoadsNextPage()
        {
            var window = await Open(false);
            window.History.SelectedRevision = window.History.Revisions[1];

            window.IsBlameMode = true;
            await Shown(window);

            Assert.Equal(["50:149"], Ranges());
            Assert.Equal(150, window.History.Revisions.Count);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(100)]
        public async Task ShortHistoryIsFullAtOnce(int count)
        {
            _newest = count;
            var blame = await Shown(await Open());

            Assert.Equal([$"1:{count}"], Ranges());
            Assert.Equal("Whole history", blame.RangeText);
            Assert.False(blame.CanRunFull);
        }

        [Fact]
        public async Task FullBlameOnRequestAndBothAreCached()
        {
            var window = await Open();
            var blame = await Shown(window);

            _lines = [3, 120];
            await blame.RunFullAsync();

            Assert.Equal(["51:150", "1:150"], Ranges());
            Assert.Equal(["r3", "r120"], blame.Data.LineInfos.Select(x => x.CommitSHA));
            Assert.False(blame.CanRunFull);

            var other = await Shown(await Open());
            await other.RunFullAsync();
            Assert.Equal(2, Count("blame"));
            Assert.Equal(1, Count("cat"));
            Assert.Equal("r3", other.Data.LineInfos[0].CommitSHA);
        }

        [Fact]
        public async Task CancelledFullBlameKeepsShortOne()
        {
            var window = await Open();
            var blame = await Shown(window);
            _blameGate = new TaskCompletionSource<bool>();
            _lines = [3, 120];

            var full = blame.RunFullAsync();
            await Wait(() => Count("blame") == 2);
            Assert.True(blame.IsFullRunning);
            Assert.False(blame.CanRunFull);
            blame.CancelFull();
            await full;

            Assert.False(blame.IsFullRunning);
            Assert.Null(blame.ErrorText);
            Assert.Equal("< r51", blame.Data.LineInfos[0].CommitSHA);
            Assert.True(blame.CanRunFull);
        }

        [Fact]
        public async Task AnotherRevisionDropsRunningResult()
        {
            _blameGate = new TaskCompletionSource<bool>();
            var window = await Open();
            var blame = window.Blame;
            await Wait(() => Count("blame") == 1);

            _lines = [0];
            _content = Encoding.UTF8.GetBytes("x\n");
            window.History.SelectedRevision = window.History.Revisions[2];
            Assert.False(blame.HasData);
            await Wait(() => Count("blame") == 2);
            _blameGate.SetResult(true);
            await Shown(window);

            Assert.EndsWith(":148", Ranges()[^1]);
            Assert.Equal("x", blame.Data.Content);
        }

        [Fact]
        public async Task PauseBeforeServer()
        {
            var window = await Open(true, TimeSpan.FromMinutes(1));

            await Task.Delay(50);
            Assert.True(window.Blame.IsLoading);
            Assert.Equal(0, Count("cat"));
            window.Close();
        }

        [Fact]
        public async Task ServerErrorAndRetry()
        {
            _error = "svn: E170013: Unable to connect";
            var window = await Open();
            var blame = await Shown(window);
            Assert.Equal(_error, blame.ErrorText);
            Assert.False(blame.HasData);

            _error = null;
            await blame.RetryAsync();

            Assert.Null(blame.ErrorText);
            Assert.True(blame.HasData);
        }

        [Fact]
        public async Task FailedFullBlameKeepsShortOneAndIsRepeated()
        {
            var window = await Open();
            var blame = await Shown(window);
            _error = "svn: E175012: Connection timed out";
            await blame.RunFullAsync();
            Assert.Equal(_error, blame.ErrorText);
            Assert.True(blame.HasData);

            _error = null;
            await window.LoadAsync();

            Assert.Null(blame.ErrorText);
            Assert.Equal("1:150", Ranges()[^1]);
        }

        [Fact]
        public async Task RetryLoadsFailedPageOfHistory()
        {
            var window = await Open(false);
            window.History.SelectedRevision = window.History.Revisions[1];
            _nextPageError = "svn: E170013: Unable to connect";
            window.IsBlameMode = true;
            var blame = await Shown(window);
            Assert.Equal(_nextPageError, blame.ErrorText);
            Assert.Equal(0, Count("blame"));

            _nextPageError = null;
            await blame.RetryAsync();

            Assert.Null(blame.ErrorText);
            Assert.Null(window.History.ErrorText);
            Assert.Equal(["50:149"], Ranges());
        }

        [Fact]
        public async Task RefreshKeepsBlame()
        {
            var window = await Open();
            var blame = await Shown(window);
            var data = blame.Data;

            await window.LoadAsync();

            Assert.Same(data, blame.Data);
            Assert.Equal(1, Count("blame"));
        }

        [Fact]
        public async Task BinaryByServer()
        {
            _isBinary = true;
            var blame = await Shown(await Open());

            Assert.Equal("Binary file.", blame.Message);
            Assert.False(blame.HasData);
            Assert.False(blame.CanRunFull);
        }

        [Fact]
        public async Task BinaryByContentAsksNoBlame()
        {
            _content = [1, 0, 2];
            var blame = await Shown(await Open());

            Assert.Equal("Binary file.", blame.Message);
            Assert.Equal(0, Count("blame"));
        }

        [Fact]
        public async Task EmptyFile()
        {
            _content = [];
            _lines = [];
            var blame = await Shown(await Open());

            Assert.Equal("The file is empty.", blame.Message);
            Assert.False(blame.HasData);
        }

        [Fact]
        public async Task SelectedLine()
        {
            var window = await Open();
            var blame = await Shown(window);

            blame.SelectLine(2);
            Assert.Equal(("r120", "boris", "m 120", true), (blame.LineRevision, blame.LineAuthor, blame.LineMessage, blame.CanGoToRevision));

            blame.SelectLine(1);
            Assert.Equal(("< r51", "", "", false), (blame.LineRevision, blame.LineAuthor, blame.LineMessage, blame.CanGoToRevision));

            blame.SelectLine(3);
            Assert.Null(blame.LineRevision);

            blame.SelectLine(2);
            await blame.GoToRevisionAsync();
            Assert.Equal(120, window.History.SelectedRevision.Revision);

            // The blame of the new revision writes into the cache folder, which `Dispose` removes.
            await Shown(window);
        }

        [Fact]
        public async Task GoToRevisionLoadsOlderPages()
        {
            var window = await Open();
            var blame = await Shown(window);
            _lines = [3];
            _content = Encoding.UTF8.GetBytes("a\n");
            await blame.RunFullAsync();

            blame.SelectLine(1);
            Assert.Equal("", blame.LineMessage);
            await blame.GoToRevisionAsync();

            Assert.Equal(3, window.History.SelectedRevision.Revision);
            await Shown(window);
        }

        [Fact]
        public async Task NoDiffInBlameMode()
        {
            var window = await Open();
            await Shown(window);
            Assert.Equal(0, window.History.Detail.ActiveTabIndex);

            window.History.SelectedRevision = window.History.Revisions[1];
            Assert.Equal(0, window.History.Detail.ActiveTabIndex);

            await Shown(window);

            window.IsChangeMode = true;
            Assert.False(window.IsBlameMode);
            Assert.Equal(SvnRevisionDetail.ChangesTab, window.History.Detail.ActiveTabIndex);
        }

        [Fact]
        public async Task ChangeModeAsksNoBlame()
        {
            var window = await Open(false);

            Assert.Null(window.Blame);
            Assert.Equal(0, Count("cat"));
        }
    }
}
