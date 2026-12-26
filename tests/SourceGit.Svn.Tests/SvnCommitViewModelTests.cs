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
    public class SvnCommitViewModelTests
    {
        private string _entries = Changelist("task", "a.txt", "b.txt");
        private readonly List<List<string>> _writes = [];
        private SvnOutput _answer = new(Encoding.UTF8.GetBytes("Committed revision 2.\n"), "", 0);
        private readonly SvnRepository _repository;

        public SvnCommitViewModelTests()
        {
            _repository = new SvnRepository(Path.GetTempPath())
            {
                Run = (args, _) => args[0] == "status"
                    ? Task.FromResult(Encoding.UTF8.GetBytes($"""<?xml version="1.0" encoding="UTF-8"?><status><target path="."></target>{_entries}</status>"""))
                    : throw new SvnException("not a test"),
                Write = args =>
                {
                    _writes.Add(args);
                    return Task.FromResult(_answer);
                },
                OpenLog = _ => (new NoLog(), () => { }),
                Dispatch = action => action(),
            };
        }

        private static string Changelist(string name, params string[] paths)
        {
            var entries = paths.Select(x => $"""<entry path="{x}"><wc-status item="modified" props="none"></wc-status></entry>""");
            return $"""<changelist name="{name}">{string.Concat(entries)}</changelist>""";
        }

        private async Task<SvnCommit> Open()
        {
            var window = new SvnCommit(_repository, new SvnCommitScope("task", []));

            // The diff needs the application: nothing is selected here.
            await window.LoadAsync();
            return window;
        }

        [Fact]
        public async Task ChangelistNameIsFirstLineAndCommentIsKept()
        {
            var window = await Open();
            Assert.Equal("task", window.Message);
            Assert.Equal(("Commit (2)", true), (window.CommitText, window.CanCommit));

            window.Message = "task\n\ndetails";
            Assert.Equal("task\n\ndetails", (await Open()).Message);

            window.Message = " \n";
            Assert.False(window.CanCommit);
            Assert.Equal("", new SvnCommit(_repository, new SvnCommitScope(null, [])).Message);
        }

        [Fact]
        public async Task UncheckedRowIsNotSent()
        {
            var window = await Open();
            var completed = 0;
            window.Completed += () => completed++;

            window.Items[1].IsChecked = false;
            Assert.Equal("Commit (1)", window.CommitText);
            await window.CommitAsync();

            Assert.Equal("a.txt", _writes.Single()[^1]);
            Assert.Equal(1, completed);
            Assert.False(_repository.CommitDrafts.ContainsKey("task"));
        }

        [Fact]
        public async Task ErrorKeepsCommentAndChecks()
        {
            _answer = new SvnOutput([], "svn: E165001: blocked", 1);
            var window = await Open();
            var completed = 0;
            window.Completed += () => completed++;
            window.Message = "mine";
            window.Items[1].IsChecked = false;

            await window.CommitAsync();

            Assert.Equal(0, completed);
            Assert.Equal("svn: E165001: blocked", window.ErrorText);
            Assert.StartsWith("svn commit ", window.ErrorCommand);
            Assert.Equal(("mine", false, true), (window.Message, window.Items[1].IsChecked, window.CanCommit));
            Assert.Single(_writes);
        }

        [Fact]
        public async Task ChangedStatusRefreshesList()
        {
            var window = await Open();
            window.Message = "mine";
            window.Items[1].IsChecked = false;

            _entries = Changelist("task", "a.txt", "b.txt", "c.txt");
            await window.CommitAsync();

            Assert.Empty(_writes);
            Assert.NotNull(window.ChangedText);
            Assert.Equal([true, false, false], window.Items.Select(x => x.IsChecked));
            Assert.Equal("mine", window.Message);

            await window.CommitAsync();
            Assert.Equal("a.txt", _writes.Single()[^1]);
        }
    }
}
