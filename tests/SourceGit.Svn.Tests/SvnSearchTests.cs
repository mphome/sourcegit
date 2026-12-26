using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// <summary>The filter of the revisions, `Search older` and the filter of the `Repository` tree.</summary>
    public sealed class SvnSearchTests : IDisposable
    {
        private const string Root = "https://svn.example.com/repo";
        private const string UUID = "11111111-2222-3333-4444-555555555555";

        private readonly string _folder = Directory.CreateTempSubdirectory("svn-search-test").FullName;
        private readonly List<string> _calls = [];

        private long _newest = 1000;
        private long _oldest = 1;
        private string _failure = null;

        /// <summary>A request which is not answered until it is cancelled or completed, when set.</summary>
        private Func<CancellationToken, Task> _gate = null;

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        /// <summary>Every 100th revision is of `boris` and says `fix`.</summary>
        private async Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            _calls.Add(string.Join(' ', args));
            if (_gate != null)
                await _gate(token);
            if (_failure != null)
                throw new SvnException(_failure);

            var limit = int.Parse(args[args.IndexOf("-l") + 1], CultureInfo.InvariantCulture);
            var range = args.IndexOf("-r");
            var from = range < 0 ? _newest : long.Parse(args[range + 1].Split(':')[0], CultureInfo.InvariantCulture);
            if (from < _oldest)
                throw new SvnException("svn: E195012: Unable to find repository location");

            var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><log>");
            for (var i = from; i >= _oldest && i > from - limit; i--)
            {
                var author = i % 100 == 0 ? "boris" : "anna";
                var message = i % 100 == 0 ? "fix" : "work";
                xml.Append($"<logentry revision=\"{i}\"><author>{author}</author><date>2026-03-01T12:00:00.000000Z</date><msg>{message} {i}</msg></logentry>");
            }

            return Encoding.UTF8.GetBytes(xml.Append("</log>").ToString());
        }

        private SvnHistory Create(SvnCache cache = null)
        {
            return new SvnHistory(UUID, Root, "trunk", cache, Run);
        }

        private async Task<SvnHistory> Loaded(SvnCache cache = null)
        {
            var history = Create(cache);
            await history.RefreshAsync();
            _calls.Clear();
            return history;
        }

        /// <summary>Blocks the requests; the returned source lets the waiting one go.</summary>
        private TaskCompletionSource Block()
        {
            var gate = new TaskCompletionSource();
            _gate = token => gate.Task.WaitAsync(token);
            return gate;
        }

        private static async Task Until(Func<bool> condition)
        {
            for (var i = 0; !condition(); i++)
            {
                Assert.True(i < 2000, "Timed out");
                await Task.Delay(5);
            }
        }

        private static IEnumerable<long> Numbers(IEnumerable<SvnRevision> revisions)
        {
            return revisions.Select(x => x.Revision);
        }

        [Theory]
        [InlineData("login", true)]
        [InlineData("LOGIN", true)]
        [InlineData("  login  ", true)]
        [InlineData("anna", true)]
        [InlineData("ПАРОЛЬ", true)] // Cyrillic, the second line.
        [InlineData("1234", true)]
        [InlineData("r1234", true)]
        [InlineData("R1234", true)]
        [InlineData("r123", false)]
        [InlineData("123", false)]
        [InlineData("boris", false)]
        [InlineData("", true)]
        [InlineData("   ", true)]
        public void Condition(string query, bool expected)
        {
            var revision = new SvnRevision { Revision = 1234, Author = "Anna", Message = "Fix Login\nНовый пароль" };

            Assert.Equal(expected, SvnHistory.Matches(revision, query));
        }

        [Fact]
        public void NumberInTheMessageIsFoundToo()
        {
            var revision = new SvnRevision { Revision = 5, Message = "see 1234" };

            Assert.True(SvnHistory.Matches(revision, "1234"));
        }

        [Fact]
        public async Task HiddenSelectionIsKept()
        {
            var history = await Loaded();
            Assert.Equal(Numbers(history.Revisions), Numbers(history.VisibleRevisions));

            history.SelectedRevision = history.Revisions[5];
            var selected = history.SelectedRevision;
            var detail = history.Detail;
            history.Filter = "boris";
            history.SelectedRevision = null; // What the grid sends.

            Assert.Equal([1000L], Numbers(history.VisibleRevisions));
            Assert.Same(selected, history.SelectedRevision);
            Assert.Same(detail, history.Detail);
            Assert.Equal(100, history.Revisions.Count);
            Assert.Equal("1 found in 100 revisions, back to 2026-03-01", history.SearchSummary);

            history.Filter = "";
            Assert.Equal(Numbers(history.Revisions), Numbers(history.VisibleRevisions));
            Assert.Same(selected, history.SelectedRevision);
        }

        [Fact]
        public async Task NewListGetsTheSelectionAgain()
        {
            var history = await Loaded();
            history.SelectedRevision = history.Revisions[0];
            var sent = new List<SvnRevision>();
            history.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SvnHistory.SelectedRevision))
                    sent.Add(history.SelectedRevision);
            };

            history.Filter = "anna";

            // A binding does not set the same object twice.
            Assert.Equal([null, history.Revisions[0]], sent);
        }

        [Fact]
        public async Task RefreshKeepsTheFilter()
        {
            var history = await Loaded();
            history.Filter = "fix";
            var visible = history.VisibleRevisions;

            _newest = 1099;
            await history.RefreshAsync();
            Assert.Equal([1000L], Numbers(history.VisibleRevisions));

            _newest = 1100;
            await history.RefreshAsync();
            Assert.Equal([1100L, 1000L], Numbers(history.VisibleRevisions));
            Assert.Same(visible, history.VisibleRevisions);
            Assert.Equal("fix", history.Filter);
        }

        [Fact]
        public async Task ScrollDoesNotAskWhileFiltered()
        {
            var history = await Loaded();
            history.Filter = "boris";
            await history.LoadNextPageAsync();
            Assert.Empty(_calls);

            history.Filter = "";
            await history.LoadNextPageAsync();
            Assert.Contains("-l 100 -r 900:1", Assert.Single(_calls));
        }

        [Fact]
        public async Task SearchReadsPagesUpToTheLimitAndContinues()
        {
            _newest = 12000;
            var cache = new SvnCache(_folder);
            var history = await Loaded(cache);
            history.Filter = "boris";

            await history.SearchOlderAsync();

            Assert.Equal(10, _calls.Count);
            Assert.Equal("log --xml -v --non-interactive -l 500 -r 11900:1 -- " + Root + "/trunk@12000", _calls[0]);
            Assert.Equal(5100, history.Revisions.Count);
            Assert.Equal(51, history.VisibleRevisions.Count);
            Assert.False(history.IsSearching);
            Assert.False(history.IsEndReached);

            _calls.Clear();
            await history.SearchOlderAsync();
            Assert.Contains("-r 6900:1", _calls[0]);
            Assert.Equal(10100, history.Revisions.Count);

            // All of them are in the cache, and the next search goes on from the last one.
            Assert.Equal(10100, SvnLogCommand.Parse(cache.Get(SvnCache.GetKey(UUID, "trunk", "", "log"))).Count);
        }

        [Fact]
        public async Task ShortPageIsTheEnd()
        {
            _newest = 700;
            var history = await Loaded();
            history.Filter = "boris";

            await history.SearchOlderAsync();

            Assert.Equal(2, _calls.Count);
            Assert.Equal(700, history.Revisions.Count);
            Assert.True(history.IsEndReached);
        }

        [Fact]
        public async Task ErrorAfterTheStartIsTheEnd()
        {
            // The path starts at r401, and a full page ends there.
            _oldest = 401;
            var history = await Loaded();
            history.Filter = "boris";

            await history.SearchOlderAsync();

            Assert.Equal(2, _calls.Count);
            Assert.True(history.IsEndReached);
            Assert.Null(history.ErrorText);
            Assert.False(history.IsLoadingNext);
        }

        [Fact]
        public async Task StopKeepsTheLoadedPages()
        {
            _newest = 5000;
            var history = await Loaded();
            history.Filter = "boris";
            var requested = CancellationToken.None;
            _gate = token =>
            {
                requested = token;
                return _calls.Count < 3 ? Task.CompletedTask : new TaskCompletionSource().Task.WaitAsync(token);
            };

            var search = history.SearchOlderAsync();
            await Until(() => _calls.Count == 3);
            history.StopSearch();
            await search;

            Assert.True(requested.IsCancellationRequested);
            Assert.False(history.IsSearching);
            Assert.False(history.IsLoadingNext);
            Assert.Null(history.ErrorText);
            Assert.Equal(1100, history.Revisions.Count);

            _gate = null;
            _calls.Clear();
            await history.SearchOlderAsync();
            Assert.Contains("-r 3900:1", _calls[0]);
        }

        [Fact]
        public async Task StopBetweenPages()
        {
            _newest = 5000;
            var history = await Loaded();
            history.Filter = "boris";
            history.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SvnHistory.SearchSummary) && history.Revisions.Count == 600)
                    history.StopSearch();
            };

            await history.SearchOlderAsync();

            Assert.Single(_calls);
            Assert.Equal(600, history.Revisions.Count);
            Assert.False(history.IsSearching);
        }

        [Fact]
        public async Task RetryContinuesTheSearch()
        {
            var history = await Loaded();
            history.Filter = "boris";
            _failure = "svn: E170013: Unable to connect";

            await history.SearchOlderAsync();
            Assert.Equal(_failure, history.ErrorText);
            Assert.False(history.IsSearching);
            Assert.False(history.IsLoadingNext);

            _failure = null;
            _calls.Clear();
            await history.RetryAsync();

            Assert.Null(history.ErrorText);
            Assert.Contains("-l 500", _calls[0]);
            Assert.Equal(1000, history.Revisions.Count);
            Assert.True(history.IsEndReached);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task RefreshAndCloseStopTheSearch(bool close)
        {
            var history = await Loaded();
            history.Filter = "boris";
            var gate = Block();
            var search = history.SearchOlderAsync();
            await Until(() => _calls.Count == 1);

            _gate = null;
            if (close)
                history.Close();
            else
                await history.RefreshAsync();
            await search;
            gate.TrySetResult();

            Assert.False(history.IsSearching);
            Assert.False(history.IsLoadingNext);
            Assert.Null(history.ErrorText);
            Assert.Equal(100, history.Revisions.Count);
            Assert.Equal(close ? 1 : 2, _calls.Count);
        }

        [Fact]
        public async Task SearchWaitsForTheFirstPage()
        {
            var history = Create();
            var gate = Block();
            var refresh = history.RefreshAsync();
            history.Filter = "boris";
            var search = history.SearchOlderAsync();
            await Until(() => _calls.Count == 1);
            Assert.True(history.IsSearching);

            _gate = null;
            gate.SetResult();
            await refresh;
            await search;

            Assert.Equal(3, _calls.Count);
            Assert.Contains("-l 500", _calls[1]);
            Assert.Equal(1000, history.Revisions.Count);
        }

        [Fact]
        public async Task SearchWaitsForARunningPage()
        {
            var history = await Loaded();
            var gate = Block();
            var next = history.LoadNextPageAsync();
            history.Filter = "boris";
            var search = history.SearchOlderAsync();
            await Until(() => _calls.Count == 1);

            _gate = null;
            gate.SetResult();
            await next;
            await search;

            Assert.Contains("-l 500 -r 800:1", _calls[1]);
            Assert.Equal(1000, history.Revisions.Count);
        }

        [Fact]
        public async Task ClearedFilterStopsTheSearch()
        {
            var history = await Loaded();
            history.Filter = "boris";
            Block();
            var search = history.SearchOlderAsync();
            await Until(() => _calls.Count == 1);

            history.Filter = " ";
            await search;

            Assert.False(history.IsSearching);
            Assert.False(history.IsLoadingNext);
        }

        /// <summary>A tree over folders written as `parent` and its children.</summary>
        private readonly Dictionary<string, string[]> _server = new()
        {
            [""] = ["trunk", "branches"],
            ["trunk"] = ["src", "docs"],
            ["branches"] = ["app-1", "other"],
            ["branches/other"] = ["app-2"],
        };

        private readonly List<string> _lists = [];
        private readonly List<SvnRepositoryFolder> _selected = [];
        private int _removed = 0;

        private Task<byte[]> List(List<string> args, CancellationToken token)
        {
            var url = args[^1];
            var path = url.Substring(Root.Length, url.LastIndexOf('@') - Root.Length).Trim('/');
            lock (_lists)
                _lists.Add(path);

            var entries = string.Concat((_server.TryGetValue(path, out var names) ? names : [])
                .Select(x => $"<entry kind=\"dir\"><name>{x}</name><commit revision=\"3\"/></entry>"));
            return Task.FromResult(Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><lists><list>{entries}</list></lists>"));
        }

        private async Task<SvnRepositoryTree> Tree()
        {
            var tree = new SvnRepositoryTree(Root, List)
            {
                FolderSelected = _selected.Add,
                SelectionRemoved = () => _removed++,
            };
            await tree.RefreshAsync();
            return tree;
        }

        private static SvnRepositoryFolder Row(SvnRepositoryTree tree, string path)
        {
            return tree.Rows.Single(x => x.Path == path);
        }

        private static IEnumerable<string> Paths(SvnRepositoryTree tree)
        {
            return tree.Rows.Select(x => x.Path);
        }

        /// <summary>`branches` and `other` are loaded and collapsed again.</summary>
        private async Task<SvnRepositoryTree> LoadedTree()
        {
            var tree = await Tree();
            var branches = Row(tree, "branches");
            await tree.ExpandAsync(branches);
            var other = Row(tree, "branches/other");
            await tree.ExpandAsync(other);
            await tree.CollapseAsync(other);
            await tree.CollapseAsync(branches);
            _lists.Clear();
            return tree;
        }

        [Fact]
        public async Task FilterShowsFoundFoldersWithParents()
        {
            var tree = await LoadedTree();

            tree.Filter = " APP ";

            Assert.Equal(["branches", "branches/app-1", "branches/other", "branches/other/app-2"], Paths(tree));
            Assert.False(Row(tree, "branches").IsExpanded);
            Assert.False(tree.IsNothingFound);

            tree.Filter = "src";
            Assert.Empty(tree.Rows);
            Assert.True(tree.IsNothingFound);

            tree.Filter = "";
            Assert.Equal(["trunk", "branches"], Paths(tree));
            Assert.False(tree.IsNothingFound);
            Assert.Empty(_lists);
        }

        [Fact]
        public async Task HiddenFolderStaysSelected()
        {
            var tree = await LoadedTree();
            tree.Filter = "app";
            var found = Row(tree, "branches/other/app-2");
            tree.SelectedRow = found;

            tree.Filter = "trunk";
            Assert.Same(found, tree.SelectedRow);
            tree.Filter = "";
            Assert.Equal(["trunk", "branches"], Paths(tree));
            Assert.Same(found, tree.SelectedRow);

            // F5 lists the collapsed folders which hold it.
            await tree.RefreshAsync();
            Assert.Same(found, tree.SelectedRow);
            Assert.Equal(0, _removed);
            Assert.Single(_selected);

            _server["branches/other"] = [];
            await tree.RefreshAsync();
            Assert.Null(tree.SelectedRow);
            Assert.Equal(1, _removed);
        }

        [Fact]
        public async Task RowWhichComesBackIsSelectedAgain()
        {
            var tree = await LoadedTree();
            tree.Filter = "app";
            var found = Row(tree, "branches/app-1");
            tree.SelectedRow = found;
            tree.Filter = "";
            var sent = new List<SvnRepositoryFolder>();
            tree.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SvnRepositoryTree.SelectedRow))
                    sent.Add(tree.SelectedRow);
            };

            await tree.ExpandAsync(Row(tree, "branches"));

            Assert.Equal([null, found], sent);
        }

        [Fact]
        public async Task ExpandUnderFilterLoadsTheFolder()
        {
            var tree = await Tree();
            tree.Filter = "r";

            await tree.ExpandAsync(Row(tree, "trunk"));
            await tree.ExpandAsync(Row(tree, "branches"));

            Assert.Equal(["trunk", "trunk/src", "branches", "branches/other"], Paths(tree));
        }

        [Fact]
        public async Task RefreshKeepsTheTreeFilter()
        {
            var tree = await LoadedTree();
            tree.Filter = "app";

            await tree.RefreshAsync();

            Assert.Equal("app", tree.Filter);
            Assert.Equal(["branches", "branches/app-1", "branches/other", "branches/other/app-2"], Paths(tree));
        }
    }
}
