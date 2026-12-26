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
    /// <summary>The `Files` tab of a revision.</summary>
    public sealed class SvnRevisionFilesTests : IDisposable
    {
        private const string Root = "https://svn.example.com/repo";
        private const string UUID = "11111111-2222-3333-4444-555555555555";

        private readonly string _folder = Directory.CreateTempSubdirectory("svn-files-test").FullName;

        /// <summary>Folder path to its entries: a name, a size, or -1 for a folder.</summary>
        private readonly Dictionary<string, (string Name, long Size)[]> _server = new()
        {
            ["trunk"] = [("b.txt", 3), ("src", -1), ("a10.txt", 3), ("a9.txt", 3), ("docs", -1), ("empty.txt", 0), ("huge.bin", SvnDiffCommand.MaxFileSize + 1)],
            ["trunk/src"] = [("app.txt", 3), ("sub", -1)],
            ["trunk/src/sub"] = [("deep.txt", 3)],
            ["trunk/docs"] = [],
        };

        private readonly List<string> _calls = [];
        private Func<List<string>, CancellationToken, Task<byte[]>> _cat = (_, _) => Task.FromResult(Encoding.UTF8.GetBytes("text"));
        private string _failure = null;

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        private Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            lock (_calls)
                _calls.Add(string.Join(' ', args));

            if (_failure != null)
                return Task.FromException<byte[]>(new SvnException(_failure));

            if (args[0] == "cat")
                return _cat(args, token);

            var url = args[^1];
            var path = Uri.UnescapeDataString(url.Substring(Root.Length, url.LastIndexOf('@') - Root.Length)).Trim('/');
            var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><lists><list>");
            foreach (var (name, size) in _server[path])
            {
                var kind = size < 0 ? "dir" : "file";
                var sizeElement = size < 0 ? "" : $"<size>{size}</size>";
                xml.Append($"<entry kind=\"{kind}\"><name>{name}</name>{sizeElement}<commit revision=\"3\"><author>anna</author></commit></entry>");
            }

            xml.Append("</list></lists>");
            return Task.FromResult(Encoding.UTF8.GetBytes(xml.ToString()));
        }

        private SvnRevisionFiles Create(TimeSpan pause = default, bool cached = true)
        {
            var repository = new SvnInfo { RepositoryRoot = Root, RepositoryUUID = UUID };
            return new SvnRevisionFiles(repository, "trunk", 5, cached ? new SvnCache(_folder) : null, Run, pause);
        }

        private static SvnRevisionFile Row(SvnRevisionFiles files, string path)
        {
            return files.Rows.Single(x => x.Path == path);
        }

        private static IEnumerable<string> Paths(SvnRevisionFiles files)
        {
            return files.Rows.Select(x => x.Path);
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

        private static Task Loaded(SvnRevisionFiles files)
        {
            return Until(() => files.Content is RevisionTextFile or SvnDiffMessage);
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

        private static List<SvnRevision> History(params (long Revision, string Path, string From)[] changes)
        {
            return changes.GroupBy(x => x.Revision)
                .OrderByDescending(x => x.Key)
                .Select(group => new SvnRevision
                {
                    Revision = group.Key,
                    Changes = group.Select(x => new SvnRevisionChange
                    {
                        RepositoryPath = x.Path,
                        Action = "A",
                        CopyFromPath = x.From,
                    }).ToList(),
                })
                .ToList();
        }

        [Fact]
        public void PathWithoutCopies()
        {
            Assert.Equal("trunk", SvnRevisionPath.Find("trunk", History((9, "trunk/a.txt", "")), 5));
        }

        [Fact]
        public void PathOfBranchBeforeItWasCreated()
        {
            var history = History((8, "branches/task", "trunk"));

            Assert.Equal("trunk", SvnRevisionPath.Find("branches/task", history, 7));
            Assert.Equal("branches/task", SvnRevisionPath.Find("branches/task", history, 9));
        }

        [Fact]
        public void PathThroughRenameOfBranchOfTrunk()
        {
            var history = History((12, "branches/new", "branches/old"), (8, "branches/old", "trunk"));

            Assert.Equal("branches/old", SvnRevisionPath.Find("branches/new", history, 10));
            Assert.Equal("trunk", SvnRevisionPath.Find("branches/new", history, 5));
        }

        [Fact]
        public void PathWhoseParentWasCopied()
        {
            var history = History((8, "branches/task", "trunk"));

            Assert.Equal("trunk/src/app", SvnRevisionPath.Find("branches/task/src/app", history, 5));
        }

        [Fact]
        public void SimilarNameIsNotAParent()
        {
            var history = History((8, "branches/task", "trunk"));

            Assert.Equal("branches/task-2", SvnRevisionPath.Find("branches/task-2", history, 5));
        }

        [Fact]
        public void CopyInTheRevisionItselfDoesNotCount()
        {
            var history = History((8, "branches/task", "trunk"));

            Assert.Equal("branches/task", SvnRevisionPath.Find("branches/task", history, 8));
        }

        [Fact]
        public void LongestCopyWins()
        {
            var history = History((8, "branches", "old-branches"), (8, "branches/task", "trunk"));

            Assert.Equal("trunk/src", SvnRevisionPath.Find("branches/task/src", history, 5));
        }

        [Fact]
        public void PathOfRootStays()
        {
            Assert.Equal("", SvnRevisionPath.Find("", History((8, "branches/task", "trunk")), 5));
        }

        [Fact]
        public void ArgumentsWithSpecialCharacters()
        {
            const string path = "ветки 100%/a b@2.txt";
            var url = Root + "/%D0%B2%D0%B5%D1%82%D0%BA%D0%B8%20100%25/a%20b%402.txt@5";

            Assert.Equal(["cat", "--non-interactive", "--", url], SvnCatCommand.GetArguments(Root, path, 5));
            Assert.Equal(["list", "--xml", "--non-interactive", "--", url], SvnListCommand.GetArguments(Root, path, "5"));
        }

        [Fact]
        public void FoldersFirstThenFilesByName()
        {
            OnOneThread(async () =>
            {
                var files = Create();
                await files.LoadAsync();

                Assert.Equal("^/trunk@r5", files.Title);
                Assert.Equal(["docs", "src", "a9.txt", "a10.txt", "b.txt", "empty.txt", "huge.bin"], Paths(files));
                Assert.Equal("r3 · anna", files.Rows[0].Details);
            });
        }

        [Fact]
        public void ExpandCollapseAndExpandWithoutRequest()
        {
            OnOneThread(async () =>
            {
                var files = Create(cached: false);
                await files.LoadAsync();
                var src = Row(files, "src");
                await files.ExpandAsync(src);
                await files.ExpandAsync(Row(files, "src/sub"));
                Assert.Equal(["docs", "src", "src/sub", "src/sub/deep.txt", "src/app.txt", "a9.txt"], Paths(files).Take(6));

                files.SelectedRow = Row(files, "src/sub/deep.txt");
                await Loaded(files);
                _calls.Clear();

                files.Collapse(src);
                Assert.Equal(["docs", "src", "a9.txt"], Paths(files).Take(3));
                Assert.Same(src, files.SelectedRow);
                Assert.Equal("src/sub/deep.txt", files.FilePath);

                await files.ExpandAsync(src);
                Assert.Equal(["src/sub", "src/sub/deep.txt", "src/app.txt"], Paths(files).Skip(2).Take(3));
                Assert.Empty(_calls);
            });
        }

        [Fact]
        public void CachedIsShownWithoutRequest()
        {
            OnOneThread(async () =>
            {
                var first = Create();
                await first.LoadAsync();
                first.SelectedRow = Row(first, "b.txt");
                await Loaded(first);
                _calls.Clear();

                var second = Create(TimeSpan.FromMinutes(1));
                await second.LoadAsync();
                second.SelectedRow = Row(second, "b.txt");
                await Loaded(second);

                Assert.Equal("text", ((RevisionTextFile)second.Content).Content);
                Assert.Empty(_calls);
            });
        }

        [Fact]
        public void ErrorsAreNotCachedAndRetry()
        {
            OnOneThread(async () =>
            {
                var files = Create();
                _failure = "svn: E170013: Unable to connect";
                await files.LoadAsync();
                Assert.Equal(_failure, files.ErrorText);
                Assert.Empty(files.Rows);

                _failure = null;
                await files.RetryAsync();
                Assert.Null(files.ErrorText);
                Assert.Equal(2, _calls.Count);

                _failure = "svn: E175013: Forbidden";
                await files.ExpandAsync(Row(files, "src"));
                Assert.Equal("src: " + _failure, files.ErrorText);

                files.SelectedRow = Row(files, "b.txt");
                await Loaded(files);
                Assert.Equal("Cannot load file", ((SvnDiffMessage)files.Content).Title);

                _failure = null;
                await files.RetryAsync();
                Assert.Null(files.ErrorText);
                Assert.Contains("src/app.txt", Paths(files));

                // Selected again, the failed file is asked for again.
                files.SelectedRow = Row(files, "a9.txt");
                await Loaded(files);
                files.SelectedRow = Row(files, "b.txt");
                await Until(() => files.Content is RevisionTextFile && files.FilePath == "b.txt");
            });
        }

        [Fact]
        public void FastChangeOfFileAsksOnce()
        {
            OnOneThread(async () =>
            {
                var files = Create(TimeSpan.FromMilliseconds(100));
                await files.LoadAsync();
                _calls.Clear();

                files.SelectedRow = Row(files, "a9.txt");
                files.SelectedRow = Row(files, "a10.txt");
                files.SelectedRow = Row(files, "b.txt");
                await Loaded(files);

                Assert.Equal("cat --non-interactive -- " + Root + "/trunk/b.txt@5", Assert.Single(_calls));
                Assert.Equal("b.txt", files.FilePath);
            });
        }

        [Fact]
        public void LateOutputIsDropped()
        {
            OnOneThread(async () =>
            {
                var files = Create();
                await files.LoadAsync();

                // Ignores the cancellation, as a process which has already finished.
                var late = new TaskCompletionSource<byte[]>();
                _cat = (_, _) => late.Task;
                files.SelectedRow = Row(files, "a9.txt");
                await Until(() => _calls.Count == 2);
                Assert.IsType<SvnDiffLoading>(files.Content);

                files.SelectedRow = Row(files, "empty.txt");
                late.SetResult(Encoding.UTF8.GetBytes("old"));
                await Task.Delay(50);

                Assert.Equal("empty.txt", files.FilePath);
                Assert.Equal("Empty file", ((SvnDiffMessage)files.Content).Title);
                Assert.Null(new SvnCache(_folder).Get(SvnCache.GetKey(UUID, "trunk/a9.txt", "5", "cat")));
            });
        }

        [Fact]
        public void CloseCancels()
        {
            OnOneThread(async () =>
            {
                var files = Create();
                await files.LoadAsync();
                var token = CancellationToken.None;
                _cat = (_, t) =>
                {
                    token = t;
                    return new TaskCompletionSource<byte[]>().Task.WaitAsync(t);
                };
                files.SelectedRow = Row(files, "a9.txt");
                await Until(() => token.CanBeCanceled);

                files.Close();
                await Task.Delay(50);

                Assert.True(token.IsCancellationRequested);
                Assert.IsType<SvnDiffLoading>(files.Content);
            });
        }

        [Fact]
        public void EmptyAndTooLargeWithoutRequest()
        {
            OnOneThread(async () =>
            {
                var files = Create();
                await files.LoadAsync();
                _calls.Clear();

                files.SelectedRow = Row(files, "huge.bin");
                Assert.Equal("File is too large to show", ((SvnDiffMessage)files.Content).Title);
                files.SelectedRow = Row(files, "empty.txt");
                Assert.Equal("Empty file", ((SvnDiffMessage)files.Content).Title);

                // A folder keeps the shown file.
                files.SelectedRow = Row(files, "src");
                Assert.Equal("empty.txt", files.FilePath);
                Assert.Empty(_calls);
            });
        }

        [Fact]
        public void PathsForClipboard()
        {
            OnOneThread(async () =>
            {
                var files = Create();
                await files.LoadAsync();
                await files.ExpandAsync(Row(files, "src"));

                Assert.Equal("src/app.txt", files.GetPathText(Row(files, "src/app.txt"), false));
                Assert.Equal(Root + "/trunk/src/app.txt", files.GetPathText(Row(files, "src/app.txt"), true));
            });
        }

        [Theory]
        [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0xD0, 0xB0 }, "а")]
        [InlineData(new byte[] { 0xD0, 0xB0 }, "а")]
        [InlineData(new byte[] { 0xE0, 0x21 }, "à!")]
        public void TextEncodings(byte[] data, string expected)
        {
            var file = Assert.IsType<RevisionTextFile>(SvnRevisionFiles.Decode("a.txt", data, Encoding.Latin1));

            Assert.Equal(expected, file.Content);
            Assert.Equal("a.txt", file.FileName);
        }

        [Fact]
        public void ZeroByteIsBinary()
        {
            var message = Assert.IsType<SvnDiffMessage>(SvnRevisionFiles.Decode("a.bin", [1, 0, 2]));

            Assert.Equal("Binary file", message.Title);
            Assert.Equal("Size: 3 bytes", message.Text);
        }

        [Fact]
        public void NoRequestsUntilTheTabIsOpened()
        {
            OnOneThread(async () =>
            {
                var revision = new SvnRevision { Revision = 5 };
                var repository = new SvnInfo { RepositoryRoot = Root, RepositoryUUID = UUID };
                var detail = new SvnRevisionDetail(revision, repository, "branches/task", null, Run, null, default, 0, "trunk");
                detail.ActiveTabIndex = SvnRevisionDetail.ChangesTab;
                Assert.Null(detail.Files);
                Assert.Empty(_calls);

                detail.ActiveTabIndex = SvnRevisionDetail.FilesTab;
                var files = detail.Files;
                await Until(() => files.Rows.Count > 0);
                Assert.Equal("^/trunk@r5", files.Title);

                detail.ActiveTabIndex = 0;
                detail.ActiveTabIndex = SvnRevisionDetail.FilesTab;
                Assert.Same(files, detail.Files);
                Assert.Single(_calls);
                detail.Close();
            });
        }
    }
}
