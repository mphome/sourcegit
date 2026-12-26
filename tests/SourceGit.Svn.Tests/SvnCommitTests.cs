using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using SourceGit.Commands;
using SourceGit.Models;
using SourceGit.ViewModels;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnCommitTests
    {
        /// <summary>A fake working copy: `status` is answered from `Entries`, write commands are recorded.</summary>
        private sealed class Copy
        {
            public string Entries = Entry("a.txt");
            public List<List<string>> Commands { get; } = [];
            public Dictionary<string, byte[]> Files { get; } = [];
            public Func<List<string>, SvnOutput> Answer = args => Output("Sending        a.txt\nCommitted revision 12.\n");

            public SvnRepository Repository { get; }

            public Copy(Encoding targets = null)
            {
                Repository = new SvnRepository(Path.GetTempPath())
                {
                    Run = (args, _) => Task.FromResult(args[0] == "status" ? Status(Entries) : throw new SvnException("not a test")),
                    Write = args =>
                    {
                        Commands.Add(args);
                        foreach (var option in new[] { "--file", "--targets" })
                        {
                            var at = args.IndexOf(option);
                            if (at >= 0)
                                Files[option] = File.ReadAllBytes(args[at + 1]);
                        }

                        return Task.FromResult(Answer(args));
                    },
                    OpenLog = _ => (new NoLog(), () => { }),
                    Dispatch = action => action(),
                    TargetsEncoding = targets ?? Encoding.UTF8,
                };
            }

            public Task<SvnCommitResult> Commit(string message = "text", params string[] paths)
            {
                if (paths.Length == 0)
                    paths = ["a.txt"];

                var scope = new SvnCommitScope(null, paths);
                var status = SvnStatusCommand.ParseStatus(Status(Entries), IsDirectory);
                var selected = SvnCommitPlan.GetDefaultChecked(status, scope);
                var signature = SvnCommitPlan.Build(status, scope, selected).Signature;
                return Repository.CommitAsync(scope, selected, signature, message);
            }
        }

        private static string Entry(string path, string item = "modified", string props = "none")
        {
            return $"""<entry path="{path}"><wc-status item="{item}" props="{props}"></wc-status></entry>""";
        }

        private static byte[] Status(string entries)
        {
            return Encoding.UTF8.GetBytes($"""<?xml version="1.0" encoding="UTF-8"?><status><target path=".">{entries}</target></status>""");
        }

        /// <summary>The tab asks the disk, which has none of these paths: they are all files to it.</summary>
        private static bool IsDirectory(string path) => false;

        private static SvnOutput Output(string text, string error = "", int code = 0) => new(Encoding.UTF8.GetBytes(text), error, code);

        [Fact]
        public async Task CommitsExactPathsWithMessageFile()
        {
            var copy = new Copy { Entries = Entry("a.txt") + Entry("-b@.txt") + Entry("c.txt") };

            var result = await copy.Commit("Заголовок\r\n\r\nтекст\r\n\r\n", "a.txt", "-b@.txt");

            Assert.Equal((SvnCommitState.Committed, 12L, ""), (result.State, result.Revision, result.Warning));
            var args = Assert.Single(copy.Commands);
            Assert.Equal("commit --non-interactive --depth empty --encoding UTF-8 --file", string.Join(' ', args.Take(7)));
            Assert.Equal(["--", "-b@.txt@", "a.txt"], args.Skip(8));
            Assert.Equal(Encoding.UTF8.GetBytes("Заголовок\n\nтекст\n"), copy.Files["--file"]);
            Assert.False(File.Exists(args[7]));
        }

        [Fact]
        public async Task LongOrNonAsciiListGoesThroughTargetsFile()
        {
            var copy = new Copy { Entries = Entry("é@.txt") };
            await copy.Commit("m", "é@.txt");

            var args = Assert.Single(copy.Commands);
            Assert.Equal("--targets", args[^2]);
            Assert.DoesNotContain("--", args);
            Assert.Equal(Encoding.UTF8.GetBytes("é@.txt@\n"), copy.Files["--targets"]);
            Assert.False(File.Exists(args[^1]));

            var paths = Enumerable.Range(0, 3000).Select(x => $"dir/file-{x}.txt").ToArray();
            copy = new Copy { Entries = string.Concat(paths.Select(x => Entry(x))) };
            await copy.Commit("m", paths);

            Assert.Single(copy.Commands);
            Assert.Equal(3000, Encoding.UTF8.GetString(copy.Files["--targets"]).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        }

        [Fact]
        public async Task NameOutsideOfCodePageIsNotSent()
        {
            var latin = CodePagesEncodingProvider.Instance.GetEncoding(1252);
            var copy = new Copy(latin) { Entries = Entry("файл.txt") };

            var result = await copy.Commit("m", "файл.txt");

            Assert.Equal(SvnCommitState.Failed, result.State);
            Assert.Contains("code page 1252", result.Error);
            Assert.Empty(copy.Commands);
        }

        [Fact]
        public async Task ChangedStatusStopsCommit()
        {
            var copy = new Copy();
            var scope = new SvnCommitScope(null, ["a.txt"]);
            var selected = new HashSet<string> { "a.txt" };
            var shown = SvnCommitPlan.Build(SvnStatusCommand.ParseStatus(Status(copy.Entries), IsDirectory), scope, selected);

            copy.Entries = Entry("a.txt", "conflicted");
            var result = await copy.Repository.CommitAsync(scope, selected, shown.Signature, "m");

            Assert.Equal(SvnCommitState.Changed, result.State);
            Assert.Equal("conflicted", Assert.Single(result.Status.Changes).Item);
            Assert.Empty(copy.Commands);
            Assert.Null(copy.Repository.CommandErrorText);
        }

        [Theory]
        [InlineData("svn: E155011: File is out of date", "Update button")]
        [InlineData("svn: E170013: Unable to connect to a repository", "unknown")]
        [InlineData("svn: E165001: Commit blocked by pre-commit hook", "pre-commit")]
        public async Task FailureKeepsTextAndCommand(string error, string expected)
        {
            var copy = new Copy { Answer = _ => Output("", error, 1) };

            var result = await copy.Commit();

            Assert.Equal(SvnCommitState.Failed, result.State);
            Assert.StartsWith(error, result.Error);
            Assert.Contains(expected, result.Error);
            Assert.StartsWith("svn commit ", result.Command);
            Assert.Equal(result.Error, copy.Repository.CommandErrorText);
            Assert.False(File.Exists(copy.Commands[0][7]));
            Assert.Single(copy.Commands);
        }

        [Fact]
        public async Task EmptyOutputWithCodeZeroIsFailure()
        {
            var copy = new Copy { Answer = _ => Output("") };

            var result = await copy.Commit();

            Assert.Equal(SvnCommitState.Failed, result.State);
            Assert.StartsWith("Nothing was committed", result.Error);
        }

        [Fact]
        public async Task UnknownOutputIsSuccess()
        {
            var copy = new Copy { Answer = _ => Output("Версия 5 отправлена.\n") };

            var result = await copy.Commit();

            Assert.Equal((SvnCommitState.Committed, 0L, ""), (result.State, result.Revision, result.Warning));
        }

        [Fact]
        public void PostCommitHookIsWarning()
        {
            var (revision, warning) = SvnCommitCommand.ParseOutput("Sending        k.txt\r\nCommitted revision 8.\r\n\r\nWarning: post-commit hook failed (exit code 1) with output:\r\nboom\r\n", "");

            Assert.Equal(8, revision);
            Assert.StartsWith("Warning: post-commit hook failed", warning);
            Assert.EndsWith("boom", warning);
        }

        [Fact]
        public async Task FoldersWithPropertiesAreUpdatedFirst()
        {
            // The root folder: the only one the fake working copy knows to be a folder.
            var copy = new Copy { Entries = Entry(".", "normal", "modified") + Entry("a.txt") };
            var result = await copy.Commit("m", ".", "a.txt");

            Assert.Equal(SvnCommitState.Committed, result.State);
            Assert.Equal("update --depth empty --non-interactive --accept postpone -- .", string.Join(' ', copy.Commands[0]));
            Assert.Equal("commit", copy.Commands[1][0]);
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(0, true)]
        public async Task FailedOrConflictingUpdateStopsCommit(int code, bool conflicts)
        {
            var copy = new Copy { Entries = Entry(".", "normal", "modified") + Entry("a.txt") };
            copy.Answer = _ =>
            {
                if (conflicts)
                    copy.Entries = Entry(".", "normal", "conflicted") + Entry("a.txt");

                return Output("", code == 0 ? "" : "svn: E170013: no", code);
            };

            var result = await copy.Commit("m", ".", "a.txt");

            Assert.Equal(SvnCommitState.Failed, result.State);
            Assert.DoesNotContain("unknown", result.Error);
            Assert.Equal("update", Assert.Single(copy.Commands)[0]);
        }

        [Fact]
        public async Task OneWriteCommandAtATime()
        {
            var release = new TaskCompletionSource<SvnOutput>();
            var copy = new Copy();
            var writing = new SvnRepository(Path.GetTempPath())
            {
                Run = (_, _) => Task.FromResult(Status(copy.Entries)),
                Write = _ => release.Task,
                OpenLog = _ => (new NoLog(), () => { }),
                Dispatch = action => action(),
            };

            var scope = new SvnCommitScope(null, ["a.txt"]);
            var selected = new HashSet<string> { "a.txt" };
            var signature = SvnCommitPlan.Build(SvnStatusCommand.ParseStatus(Status(copy.Entries), IsDirectory), scope, selected).Signature;

            var first = writing.CommitAsync(scope, selected, signature, "m");
            var second = await writing.CommitAsync(scope, selected, signature, "m");

            Assert.Equal(SvnCommitState.Busy, second.State);

            // Closing the tab does not stop the command.
            writing.Close();
            release.SetResult(Output("Committed revision 3.\n"));
            Assert.Equal((SvnCommitState.Committed, 3L), ((await first).State, (await first).Revision));
        }
    }
}
