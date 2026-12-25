using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// <summary>The `Repository` section and the selection it shares with the working copies.</summary>
    public sealed class SvnRepositoryTreeTests : IDisposable
    {
        private const string Root = "https://svn.example.com/repo";
        private const string UUID = "11111111-2222-3333-4444-555555555555";
        private const string Current = "C:/work/main-copy";

        private readonly string _folder = Directory.CreateTempSubdirectory("svn-tree-test").FullName;

        /// <summary>Folder path to the lines of its listing: a name, or `name|date`. Files end with `.txt`.</summary>
        private readonly Dictionary<string, string[]> _server = new()
        {
            [""] = ["tags", "branches", "trunk", "readme.txt"],
            ["branches"] = ["old|2024-01-01", "new|2026-01-01", "hotfixes|2025-01-01"],
            ["branches/hotfixes"] = ["1.0|2025-01-01"],
            ["trunk"] = ["src|2026-02-02"],
            ["tags"] = [],
        };

        private readonly Dictionary<string, string> _failures = [];
        private readonly List<string> _lists = [];
        private readonly List<string> _logs = [];

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        private Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            var url = args[^1];
            var path = Uri.UnescapeDataString(url.Substring(Root.Length, url.LastIndexOf('@') - Root.Length)).Trim('/');
            var calls = args[0] == "list" ? _lists : _logs;
            lock (calls)
                calls.Add(path);

            if (_failures.TryGetValue(path, out var error))
                return Task.FromException<byte[]>(new SvnException(error));

            var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            if (args[0] == "list")
            {
                xml.Append("<lists><list>");
                foreach (var line in _server[path])
                {
                    var parts = line.Split('|');
                    var kind = parts[0].EndsWith(".txt", StringComparison.Ordinal) ? "file" : "dir";
                    var date = parts.Length > 1 ? $"<date>{parts[1]}T10:00:00.000000Z</date>" : "";
                    xml.Append($"<entry kind=\"{kind}\"><name>{parts[0]}</name><commit revision=\"3\"><author>anna</author>{date}</commit></entry>");
                }

                xml.Append("</list></lists>");
            }
            else
            {
                xml.Append("<log>");
                for (var i = 10; i > 0; i--)
                    xml.Append($"<logentry revision=\"{i}\"><msg>m {i}</msg></logentry>");
                xml.Append("</log>");
            }

            return Task.FromResult(Encoding.UTF8.GetBytes(xml.ToString()));
        }

        private static SvnInfo Info(string branch = "trunk", string revision = "7")
        {
            var relative = "^/" + string.Join('/', branch.Split('/').Select(Uri.EscapeDataString));
            return new SvnInfo
            {
                Url = Root + relative.Substring(1),
                RelativeUrl = relative,
                RepositoryRoot = Root,
                RepositoryUUID = UUID,
                Revision = revision,
            };
        }

        private static SvnWorkingCopyItem Copy(string path, string branch, string revision, bool current = false)
        {
            return new SvnWorkingCopyItem(path, Info(branch, revision), current);
        }

        private SvnRepositoryTree CreateTree()
        {
            return new SvnRepositoryTree(Root, Run);
        }

        /// <summary>A tab with the dashboard opened and the root of the tree loaded.</summary>
        private async Task<SvnRepository> OpenDashboard(string branch = "trunk", params SvnWorkingCopyItem[] others)
        {
            var repository = new SvnRepository(Current)
            {
                Run = Run,
                Cache = new SvnCache(_folder),
                InitialDetailTab = 0,
                SelectionPause = TimeSpan.FromMilliseconds(100),
            };
            repository.SelectedViewIndex = 0;
            repository.ApplyInfo(Info(branch));
            repository.ApplyWorkingCopies([Copy(Current, branch, "7", true), .. others]);
            await Loaded(repository);
            return repository;
        }

        private static async Task Until(Func<bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "Timed out");
                await Task.Delay(5);
            }
        }

        private static Task Loaded(SvnRepository repository)
        {
            return Until(() => !repository.Tree.IsLoading && repository.History is { IsLoading: false });
        }

        private static SvnRepositoryFolder Row(SvnRepositoryTree tree, string path)
        {
            return tree.Rows.Single(x => x.Path == path);
        }

        private static IEnumerable<string> Paths(SvnRepositoryTree tree)
        {
            return tree.Rows.Select(x => x.Path);
        }

        private static long[] Marked(SvnRepository repository)
        {
            return repository.History.Revisions.Where(x => x.IsWorkingRevision).Select(x => x.Revision).ToArray();
        }

        /// <summary>The number of selected rows of both lists.</summary>
        private static int Selected(SvnRepository repository)
        {
            return (repository.SelectedWorkingCopy == null ? 0 : 1) + (repository.Tree.SelectedRow == null ? 0 : 1);
        }

        /// <summary>Continuations run one at a time, as on the UI thread.</summary>
        private static void OnOneThread(Func<Task> test)
        {
            var old = SynchronizationContext.Current;
            var context = new Context();
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var task = test();
                task.ContinueWith(_ => context.Queue.CompleteAdding(), TaskScheduler.Default);
                foreach (var (callback, state) in context.Queue.GetConsumingEnumerable())
                    callback(state);

                task.GetAwaiter().GetResult();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(old);
            }
        }

        private sealed class Context : SynchronizationContext
        {
            public BlockingCollection<(SendOrPostCallback, object)> Queue { get; } = [];

            public override void Post(SendOrPostCallback d, object state)
            {
                if (!Queue.IsAddingCompleted)
                    Queue.Add((d, state));
            }
        }

        [Theory]
        [InlineData(true, new[] { "trunk", "branches", "tags" })]
        [InlineData(false, new[] { "branches", "tags", "vendor" })]
        public void TopLevelByNameWithTrunkFirst(bool hasTrunk, string[] expected)
        {
            var entries = new List<SvnListEntry>
            {
                new() { Name = "tags", IsDirectory = true },
                new() { Name = "branches", IsDirectory = true, Date = DateTimeOffset.Now },
                new() { Name = hasTrunk ? "trunk" : "vendor", IsDirectory = true },
                new() { Name = "a.txt" },
            };

            Assert.Equal(expected, SvnRepositoryTree.Sort(entries, true).Select(x => x.Name));
        }

        [Fact]
        public void DeeperByDateThenNameAndWithoutDateLast()
        {
            var date = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var entries = new List<SvnListEntry>
            {
                new() { Name = "none", IsDirectory = true },
                new() { Name = "v10", IsDirectory = true, Date = date },
                new() { Name = "trunk", IsDirectory = true, Date = date.AddDays(-1) },
                new() { Name = "v9", IsDirectory = true, Date = date },
                new() { Name = "latest", IsDirectory = true, Date = date.AddDays(1) },
            };

            Assert.Equal(["latest", "v9", "v10", "trunk", "none"], SvnRepositoryTree.Sort(entries, false).Select(x => x.Name));
        }

        [Fact]
        public void NestedFoldersAreShownUnderTheirParent()
        {
            OnOneThread(async () =>
            {
                var tree = CreateTree();
                await tree.RefreshAsync();
                await tree.ExpandAsync(Row(tree, "branches"));
                await tree.ExpandAsync(Row(tree, "branches/hotfixes"));

                Assert.Equal(["trunk", "branches", "branches/new", "branches/hotfixes", "branches/hotfixes/1.0", "branches/old", "tags"], Paths(tree));
                Assert.Equal([0, 0, 1, 1, 2, 1, 0], tree.Rows.Select(x => x.Depth));
            });
        }

        [Fact]
        public void FolderIsListedOnce()
        {
            OnOneThread(async () =>
            {
                var tree = CreateTree();
                await tree.RefreshAsync();

                var branches = Row(tree, "branches");
                var first = tree.ExpandAsync(branches);
                await tree.CollapseAsync(branches);
                await tree.ExpandAsync(branches);
                await first;
                await tree.CollapseAsync(branches);
                await tree.ExpandAsync(branches);

                Assert.Equal(["", "branches"], _lists);
                Assert.Equal(6, tree.Rows.Count);
            });
        }

        [Fact]
        public void EmptyFolderCannotBeExpandedAgain()
        {
            OnOneThread(async () =>
            {
                var tree = CreateTree();
                await tree.RefreshAsync();
                await tree.ExpandAsync(Row(tree, "tags"));

                Assert.False(Row(tree, "tags").CanExpand);
            });
        }

        [Fact]
        public void CollapsedFolderTakesTheSelectionOfItsContent()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard();
                var tree = repository.Tree;
                await tree.ExpandAsync(Row(tree, "branches"));
                tree.SelectedRow = Row(tree, "branches/old");

                await tree.CollapseAsync(Row(tree, "branches"));

                Assert.Equal("branches", tree.SelectedRow.Path);
                Assert.Equal("branches", repository.History.Path);
                Assert.Equal(1, Selected(repository));
            });
        }

        [Fact]
        public void RefreshKeepsExpandedFoldersAndSelection()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard();
                var tree = repository.Tree;
                await tree.ExpandAsync(Row(tree, "branches"));
                await tree.ExpandAsync(Row(tree, "branches/hotfixes"));
                var selected = Row(tree, "branches/hotfixes/1.0");
                tree.SelectedRow = selected;

                _server["branches"] = [.. _server["branches"], "added|2027-01-01"];
                _lists.Clear();
                await tree.RefreshAsync();

                Assert.Equal(["", "branches", "branches/hotfixes"], _lists.Order(StringComparer.Ordinal));
                Assert.Equal(["trunk", "branches", "branches/added", "branches/new", "branches/hotfixes", "branches/hotfixes/1.0", "branches/old", "tags"], Paths(tree));
                Assert.Same(selected, tree.SelectedRow);
            });
        }

        [Fact]
        public void DeletedFolderPassesItsSelectionToTheOpenCopy()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard();
                var tree = repository.Tree;
                await tree.ExpandAsync(Row(tree, "branches"));
                tree.SelectedRow = Row(tree, "branches/old");

                _server["branches"] = ["new|2026-01-01"];
                await tree.RefreshAsync();
                await Loaded(repository);

                Assert.DoesNotContain("branches/old", Paths(tree));
                Assert.Null(tree.SelectedRow);
                Assert.Equal(Current, repository.SelectedWorkingCopy.FullPath);
                Assert.Equal("trunk", repository.History.Path);
                Assert.Equal(1, Selected(repository));
            });
        }

        [Fact]
        public void RootErrorAndRetry()
        {
            OnOneThread(async () =>
            {
                var tree = CreateTree();
                _failures[""] = "svn: E170013: Unable to connect";
                await tree.RefreshAsync();

                Assert.Equal(_failures[""], tree.ErrorText);
                Assert.Empty(tree.Rows);
                Assert.False(tree.IsLoading);

                _failures.Clear();
                await tree.RefreshAsync();

                Assert.Null(tree.ErrorText);
                Assert.Equal(3, tree.Rows.Count);

                // A failed refresh keeps the rows.
                _failures[""] = "svn: E170013: Unable to connect";
                await tree.RefreshAsync();
                Assert.Equal(3, tree.Rows.Count);
            });
        }

        [Fact]
        public void FolderErrorAndRetry()
        {
            OnOneThread(async () =>
            {
                var tree = CreateTree();
                await tree.RefreshAsync();
                _failures["branches"] = "svn: E175013: Access forbidden";
                await tree.ExpandAsync(Row(tree, "branches"));

                Assert.True(Row(tree, "branches").HasError);
                Assert.Equal("^/branches: svn: E175013: Access forbidden", tree.ErrorText);
                Assert.Equal(3, tree.Rows.Count);

                _failures.Clear();
                await tree.RefreshAsync();

                Assert.Null(tree.ErrorText);
                Assert.False(Row(tree, "branches").HasError);
                Assert.Contains("branches/new", Paths(tree));
            });
        }

        [Fact]
        public void CancelledListingIsDropped()
        {
            OnOneThread(async () =>
            {
                var reply = new TaskCompletionSource<byte[]>();
                var tree = new SvnRepositoryTree(Root, (_, token) => reply.Task.WaitAsync(token));
                var load = tree.RefreshAsync();

                tree.Close();
                await load;

                Assert.Empty(tree.Rows);
                Assert.Null(tree.ErrorText);
            });
        }

        [Fact]
        public void OneRowOfBothListsIsSelected()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard("trunk", Copy("C:/work/fix", "branches/old", "4"));
                var tree = repository.Tree;
                Assert.Equal(Current, repository.SelectedWorkingCopy.FullPath);
                Assert.Equal(1, Selected(repository));
                Assert.False(repository.History.IsOtherPath);

                tree.SelectedRow = Row(tree, "branches");
                await Loaded(repository);
                Assert.Null(repository.SelectedWorkingCopy);
                Assert.Equal(1, Selected(repository));
                Assert.Equal("^/branches", repository.History.Title);
                Assert.True(repository.History.IsOtherPath);

                repository.SelectedWorkingCopy = repository.WorkingCopies[1];
                await Loaded(repository);
                Assert.Null(tree.SelectedRow);
                Assert.Equal(1, Selected(repository));
                Assert.Equal("^/branches/old", repository.History.Title);
                Assert.True(repository.History.IsOtherPath);

                repository.SelectedWorkingCopy = repository.WorkingCopies[0];
                await Loaded(repository);
                Assert.Equal("^/trunk", repository.History.Title);
                Assert.False(repository.History.IsOtherPath);
                Assert.Equal(1, Selected(repository));
            });
        }

        [Fact]
        public void MarkIsOfTheSelectedCopyOrTheBranchOfTheOpenOne()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard("trunk", Copy("C:/work/old-trunk", "trunk", "4"));
                var tree = repository.Tree;
                var history = repository.History;
                Assert.Equal([7L], Marked(repository));

                // The same branch is the same history, only the mark moves.
                repository.SelectedWorkingCopy = repository.WorkingCopies[1];
                Assert.Same(history, repository.History);
                Assert.Equal([4L], Marked(repository));

                tree.SelectedRow = Row(tree, "trunk");
                Assert.Same(history, repository.History);
                Assert.Equal([7L], Marked(repository));

                tree.SelectedRow = Row(tree, "tags");
                await Loaded(repository);
                Assert.Empty(Marked(repository));
            });
        }

        [Fact]
        public void OnlyTheLastOfFastSelectionsIsRead()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard();
                var tree = repository.Tree;
                await tree.ExpandAsync(Row(tree, "branches"));
                _logs.Clear();

                tree.SelectedRow = Row(tree, "branches");
                tree.SelectedRow = Row(tree, "branches/new");
                tree.SelectedRow = Row(tree, "branches/old");
                await Loaded(repository);

                Assert.Equal(["branches/old"], _logs);
            });
        }

        [Fact]
        public void CacheIsShownBeforeThePause()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard();
                var tree = repository.Tree;
                tree.SelectedRow = Row(tree, "tags");
                await Loaded(repository);
                repository.SelectedWorkingCopy = repository.WorkingCopies[0];
                await Loaded(repository);
                _logs.Clear();

                tree.SelectedRow = Row(tree, "tags");
                await Until(() => repository.History.Revisions.Count > 0);

                Assert.Empty(_logs);
                await Loaded(repository);
                Assert.Equal(["tags"], _logs);
            });
        }

        [Fact]
        public void DetailTabIsKeptFromHistoryToHistory()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard();
                var tree = repository.Tree;
                repository.History.SelectedRevision = repository.History.Revisions[0];
                repository.History.Detail.ActiveTabIndex = 1;

                tree.SelectedRow = Row(tree, "tags");
                await Loaded(repository);

                Assert.Equal(1, repository.History.DetailTabIndex);
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SwitchOfTheOpenCopy(bool folderIsSelected)
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard();
                var tree = repository.Tree;
                if (folderIsSelected)
                    tree.SelectedRow = Row(tree, "tags");

                // `svn switch` outside of the application, then F5.
                repository.ApplyInfo(Info("branches/new", "9"));
                await Loaded(repository);

                Assert.Equal(folderIsSelected ? "tags" : "branches/new", repository.History.Path);
                Assert.Equal(folderIsSelected, repository.History.IsOtherPath);
                Assert.Equal(folderIsSelected ? [] : new long[] { 9 }, Marked(repository));
                Assert.Equal(1, Selected(repository));
            });
        }

        [Fact]
        public void RemovedWorkingCopyPassesItsSelectionToTheOpenCopy()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard("trunk", Copy("C:/work/fix", "branches/old", "4"));
                repository.SelectedWorkingCopy = repository.WorkingCopies[1];

                repository.ApplyWorkingCopies([Copy(Current, "trunk", "7", true)]);
                await Loaded(repository);

                Assert.Equal(Current, repository.SelectedWorkingCopy.FullPath);
                Assert.Equal("trunk", repository.History.Path);
            });
        }

        [Fact]
        public void NothingIsReadOutsideOfTheDashboard()
        {
            var repository = new SvnRepository(Current) { Run = Run, InitialDetailTab = 0 };
            repository.ApplyInfo(Info());

            Assert.Null(repository.History);
            Assert.Null(repository.Tree);
            Assert.Empty(_lists);
            Assert.Empty(_logs);
        }

        [Fact]
        public void NamesWithSpecialCharacters()
        {
            _server[""] = ["ветки 100%"];
            _server["ветки 100%"] = ["a b@2|2026-01-01"];

            OnOneThread(async () =>
            {
                var repository = await OpenDashboard("ветки 100%/a b@2", Copy("C:/work/fix", "ветки 100%/a b@2", "4"));
                var tree = repository.Tree;
                await tree.ExpandAsync(Row(tree, "ветки 100%"));
                var row = Row(tree, "ветки 100%/a b@2");

                Assert.Equal(2, row.WorkingCopies.Count);
                Assert.Equal(Current, SvnRepositoryTree.GetWorkingCopy(row).FullPath);
                Assert.Equal(Root + "/%D0%B2%D0%B5%D1%82%D0%BA%D0%B8%20100%25/a%20b%402", tree.GetUrl(row));

                tree.SelectedRow = row;
                Assert.False(repository.History.IsOtherPath);
                Assert.Equal([7L], Marked(repository));
            });
        }

        [Fact]
        public void FirstOfSeveralCopiesOfAnotherBranchIsOpened()
        {
            OnOneThread(async () =>
            {
                var repository = await OpenDashboard("trunk", Copy("C:/work/a", "tags", "4"), Copy("C:/work/b", "tags", "5"));
                var tags = Row(repository.Tree, "tags");

                Assert.True(tags.HasWorkingCopy);
                Assert.Equal("C:/work/a", SvnRepositoryTree.GetWorkingCopy(tags).FullPath);
                Assert.Null(SvnRepositoryTree.GetWorkingCopy(Row(repository.Tree, "branches")));
            });
        }
    }
}
