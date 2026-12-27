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

using static SourceGit.Svn.Tests.SvnConflictCommandTests;

namespace SourceGit.Svn.Tests
{
    public sealed class SvnResolveTests : IDisposable
    {
        /// <summary>A working copy with real files and a fake `svn`: `resolve` takes the path out of `Entries`.</summary>
        private readonly string _root = Directory.CreateTempSubdirectory("sg-resolve-").FullName;
        private readonly Dictionary<string, string> _entries = [];
        private readonly List<List<string>> _writes = [];
        private SvnOutput _answer = new([], "", 0);
        private bool _resolves = true;
        private readonly SvnRepository _repository;

        public SvnResolveTests()
        {
            _repository = new SvnRepository(_root)
            {
                Run = (args, _) => Task.FromResult(args[0] switch
                {
                    "status" => Status(),
                    "info" when args.Contains("-r") => throw new SvnException("not a test"),
                    "info" => args[^1] == _root ? Encoding.UTF8.GetBytes("""<info><entry revision="3"></entry></info>""") : Info([.. _entries.Values]),
                    _ => throw new SvnException("not a test"),
                }),
                Write = args =>
                {
                    _writes.Add(args);
                    if (_resolves)
                        _entries.Remove(args[^1]);

                    return Task.FromResult(_answer);
                },
                OpenLog = _ => (new NoLog(), () => { }),
                Dispatch = action => action(),
            };
        }

        public void Dispose()
        {
            // The diff of the window is read in the background: its `svn` may still hold the folder.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    Directory.Delete(_root, true);
                    return;
                }
                catch (IOException) when (attempt < 50)
                {
                    Thread.Sleep(100);
                }
            }
        }

        private byte[] Status()
        {
            var entries = _entries.Keys.Select(x => $"""<entry path="{x}"><wc-status item="conflicted" props="none"></wc-status></entry>""");
            return Encoding.UTF8.GetBytes($"""<status><target path=".">{string.Concat(entries)}</target></status>""");
        }

        private string Put(string name, string content)
        {
            var path = Path.Combine(_root, name);
            File.WriteAllText(path, content);
            return path.Replace('\\', '/');
        }

        /// <summary>A text conflict with its three files.</summary>
        private void Conflict(string name, string content)
        {
            Put(name, content);
            var mine = Put(name + ".mine", "m");
            var older = Put(name + ".r2", "b");
            var theirs = Put(name + ".r3", "t");
            _entries[name] = $"""<entry kind="file" path="{name}"><conflict type="text"><prev-base-file>{older}</prev-base-file><prev-wc-file>{mine}</prev-wc-file><cur-base-file>{theirs}</cur-base-file></conflict></entry>""";
        }

        [Fact]
        public async Task ResolvesOnePathAndReadsTheRest()
        {
            Conflict("a.txt", "merged\n");
            Conflict("b.txt", "<<<<<<< .mine\n");
            var conflicts = await _repository.ReadConflictsAsync();

            var result = await _repository.ResolveAsync(conflicts[0], "working");

            Assert.Equal(SvnResolveState.Resolved, result.State);
            Assert.Equal("b.txt", Assert.Single(result.Conflicts).Path);
            Assert.Equal("resolve --non-interactive --accept working -- a.txt", string.Join(' ', _writes.Single()));
            Assert.False(_repository.IsWriting);
        }

        [Fact]
        public async Task MarkersAreLookedForRightBeforeTheRun()
        {
            Conflict("a.txt", "merged\n");
            var shown = (await _repository.ReadConflictsAsync()).Single();
            Assert.True(_repository.GetConflictChoices(shown).Actions[0].IsEnabled);

            Put("a.txt", "x\n<<<<<<< .mine\n");
            var result = await _repository.ResolveAsync(shown, "working");

            Assert.Equal(SvnResolveState.Changed, result.State);
            Assert.Empty(_writes);
        }

        [Fact]
        public async Task ChangedConflictIsNotResolved()
        {
            Conflict("a.txt", "x");
            var shown = (await _repository.ReadConflictsAsync()).Single();

            // Another kind now.
            _entries["a.txt"] = Tree("a.txt", "unversioned", "add");
            var changed = await _repository.ResolveAsync(shown, "mine-full");

            // And gone.
            _entries.Clear();
            var gone = await _repository.ResolveAsync(shown, "mine-full");

            Assert.Equal((SvnResolveState.Changed, SvnResolveState.Changed), (changed.State, gone.State));
            Assert.Empty(gone.Conflicts);
            Assert.Empty(_writes);
        }

        [Fact]
        public async Task UnversionedAddIsNeverResolved()
        {
            _entries["u.txt"] = Tree("u.txt", "unversioned", "add");
            var shown = (await _repository.ReadConflictsAsync()).Single();

            foreach (var accept in new[] { "working", "mine-full", "theirs-full", "mine-conflict" })
                Assert.Equal(SvnResolveState.Changed, (await _repository.ResolveAsync(shown, accept)).State);

            Assert.Empty(_writes);
        }

        [Fact]
        public async Task StatusTellsTheResultNotTheExitCode()
        {
            Conflict("a.txt", "x");
            Conflict("b.txt", "x");
            var conflicts = await _repository.ReadConflictsAsync();

            _answer = new SvnOutput([], "svn: warning: something", 1);
            Assert.Equal(SvnResolveState.Resolved, (await _repository.ResolveAsync(conflicts[0], "working")).State);

            _answer = new SvnOutput([], "", 0);
            _resolves = false;
            var kept = await _repository.ResolveAsync(conflicts[1], "working");

            Assert.Equal(SvnResolveState.Failed, kept.State);
            Assert.Contains("still there", kept.Error);
            Assert.Equal(kept.Error, _repository.CommandErrorText);
        }

        [Fact]
        public async Task WindowConfirmsAndSelectsTheNextOne()
        {
            Conflict("a.txt", "x");
            Conflict("b.txt", "x");
            var window = new SvnResolve(_repository, "a.txt");
            await window.LoadAsync();

            await window.ChooseAsync(window.Actions.Find(x => x.Accept == "theirs-full"));
            Assert.True(window.IsConfirming);
            Assert.Empty(_writes);

            await window.ConfirmAsync();
            Assert.Equal("b.txt", window.SelectedItem.Path);
            Assert.Contains("Resolved 'a.txt'", window.Notice);
            Assert.False(window.IsResolving);

            await window.ChooseAsync(window.Actions[0]);
            Assert.Empty(window.Items);
            Assert.Null(window.SelectedItem);
            Assert.Empty(window.Actions);
            Assert.Contains("can be closed", window.Notice);
        }

        [Fact]
        public async Task WindowRechecksTheMarkers()
        {
            Conflict("a.txt", "<<<<<<< .mine\n");
            var window = new SvnResolve(_repository);
            await window.LoadAsync();
            Assert.False(window.Actions[0].IsEnabled);

            Put("a.txt", "done\n");
            window.Recheck();

            Assert.True(window.Actions[0].IsEnabled);
        }

        [Fact]
        public async Task MergeToolProblemIsShown()
        {
            Conflict("a.txt", "x");
            var repository = new SvnRepository(_root)
            {
                Run = _repository.Run,
                Write = _repository.Write,
                OpenLog = _repository.OpenLog,
                Dispatch = _repository.Dispatch,
                MergeTool = () => throw new SvnException("no tool"),
            };
            var window = new SvnResolve(repository);
            await window.LoadAsync();

            await window.OpenMergeToolAsync();

            Assert.Equal("no tool", window.ErrorText);
            Assert.True(window.CanRunMergeTool);
        }

        [Fact]
        public async Task FindsTextFilesWithMarkers()
        {
            Put("a.txt", "<<<<<<< .mine\nm\n=======\nt\n>>>>>>> .r3\n");
            Put("half.txt", "<<<<<<< .mine\n");
            Put("zero.dat", "\0<<<<<<< x\n=======\n>>>>>>> y\n");
            var changes = new[] { "a.txt", "half.txt", "zero.dat", "gone.txt" }
                .Select(x => new SvnChange { Path = x, WorkTree = ChangeState.Modified })
                .ToList();

            Assert.Equal(["a.txt"], await _repository.FindMarkedAsync(changes));
        }

        [Fact]
        public async Task NameWhichSvnCannotTakeDoesNotHideTheOthers()
        {
            Conflict("a.txt", "x");
            _entries["\u4e2d.txt"] = "";
            var repository = new SvnRepository(_root)
            {
                Run = _repository.Run,
                TargetsEncoding = Encoding.Latin1,
                OpenLog = _repository.OpenLog,
                Dispatch = _repository.Dispatch,
            };

            var conflicts = await repository.ReadConflictsAsync();

            Assert.Equal(["a.txt", "\u4e2d.txt"], conflicts.Select(x => x.Path));
            Assert.Empty(repository.GetConflictChoices(conflicts[1]).Actions);
        }

        [Theory]
        [InlineData("-base:\"$BASE\" -merged:\"$MERGED\"", "-base:\"C:\\w c\\b\" -merged:\"C:\\w c\\m\"")]
        [InlineData("$LOCAL $REMOTE", "\"C:\\w c\\l\" C:\\r")]
        [InlineData("-n --wait \"$MERGED\"", "-n --wait \"C:\\w c\\m\"")]
        public void MergeToolArguments(string setting, string expected)
        {
            var actual = SvnMergeTool.FormatArguments(setting, "C:\\w c\\b", "C:\\w c\\l", "C:\\r", "C:\\w c\\m");

            Assert.Equal(expected, actual);
        }

        [Fact]
        public void NamesInsideAPathAreNotReplaced()
        {
            Assert.Equal("\"a$LOCAL\" x", SvnMergeTool.FormatArguments("\"$BASE\" $LOCAL", "a$LOCAL", "x", "", ""));
        }
    }
}
