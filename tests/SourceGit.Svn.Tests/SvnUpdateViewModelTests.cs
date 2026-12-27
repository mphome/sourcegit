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

using static SourceGit.Svn.Tests.SvnUpdateCommandTests;

namespace SourceGit.Svn.Tests
{
    public class SvnUpdateViewModelTests
    {
        private string _entries = Entry("a.txt", "normal", "modified");
        private Exception _unreachable = null;
        private readonly List<List<string>> _writes = [];
        private SvnOutput _answer = new(Encoding.UTF8.GetBytes("Updated to revision 7.\n"), "", 0);
        private string _after = null;
        private readonly SvnRepository _repository;

        public SvnUpdateViewModelTests()
        {
            _repository = new SvnRepository(Path.GetTempPath())
            {
                Run = (args, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (args.Contains("-u") && _unreachable != null)
                        throw _unreachable;

                    return Task.FromResult(args[0] == "status"
                        ? Xml(_entries)
                        : Encoding.UTF8.GetBytes($"""<info><entry revision="{(_writes.Count == 0 ? 3 : 7)}"><url>file:///repo/trunk</url></entry></info>"""));
                },
                Write = args =>
                {
                    _writes.Add(args);
                    _entries = _after ?? _entries;
                    return Task.FromResult(_answer);
                },
                OpenLog = _ => (new NoLog(), () => { }),
                Dispatch = action => action(),
            };
        }

        private async Task<(SvnUpdate Window, Func<int> Completed)> Open()
        {
            var window = new SvnUpdate(_repository);
            var completed = 0;
            window.Completed += () => completed++;
            await window.LoadAsync();
            return (window, () => completed);
        }

        [Fact]
        public async Task ShowsIncomingChangesAndRevisions()
        {
            var (window, _) = await Open();

            Assert.Equal("file:///repo/trunk", window.Url);
            Assert.Equal("Working copy at r3, HEAD is r7", window.RevisionText);
            Assert.Equal("Incoming changes (1)", window.RowsHeader);
            Assert.True(window.CanUpdate);
            Assert.Null(window.Notice);
            Assert.False(window.HasRestored);
        }

        [Fact]
        public async Task SuccessClosesTheWindow()
        {
            _entries = "";
            var (window, completed) = await Open();
            Assert.Contains("No incoming changes", window.Notice);

            await window.UpdateAsync();

            Assert.Equal(1, completed());
            Assert.False(window.IsUpdating);
            Assert.Single(_writes);
        }

        [Fact]
        public async Task ConflictsKeepTheWindowOpen()
        {
            _after = Entry("a.txt", "conflicted");
            var (window, completed) = await Open();

            await window.UpdateAsync();

            Assert.Equal(0, completed());
            Assert.Contains("a.txt (text conflict)", window.ConflictsText);
            Assert.Contains("Resolve button", window.ConflictsText);
            Assert.True(window.HasConflicts);
            Assert.Equal("Updated from revision 3 to revision 7.", window.Notice);
            Assert.False(window.CanUpdate);
        }

        [Fact]
        public async Task ExistingConflictBlocksUpdate()
        {
            _entries = Entry("a.txt", "conflicted");
            var (window, _) = await Open();

            Assert.False(window.CanUpdate);
            Assert.Contains("a.txt", window.ConflictsText);
            Assert.Null(window.Notice);
            await window.UpdateAsync();
            Assert.Empty(_writes);
        }

        [Fact]
        public async Task ConflictWhichAppearedLaterStopsTheRun()
        {
            var (window, _) = await Open();
            _entries = Entry("a.txt", "conflicted");

            await window.UpdateAsync();

            Assert.Empty(_writes);
            Assert.Contains("was not started", window.ConflictsText);
            Assert.False(window.CanUpdate);
        }

        [Fact]
        public async Task FailureKeepsItsTextAndReadsTheListAgain()
        {
            _answer = new SvnOutput([], "svn: E720005: Can't open file", 1);
            var (window, completed) = await Open();

            await window.UpdateAsync();

            Assert.Equal(0, completed());
            Assert.Contains("E720005", window.ErrorText);
            Assert.StartsWith("svn update ", window.ErrorCommand);
            Assert.Contains("marked r7, it was r3", window.Notice);
            Assert.Single(window.Rows);
            Assert.True(window.CanUpdate);
            Assert.Single(_writes);
        }

        [Fact]
        public async Task UnreachableServerBlocksUpdate()
        {
            _unreachable = new SvnException("svn: E170013: Unable to connect");

            var (window, _) = await Open();

            Assert.Equal("svn: E170013: Unable to connect", window.ErrorText);
            Assert.StartsWith("svn status -u ", window.ErrorCommand);
            Assert.False(window.CanUpdate);
            Assert.False(window.IsBusy);
        }

        [Fact]
        public async Task ClosingCancelsTheRead()
        {
            using var started = new SemaphoreSlim(0);
            var repository = new SvnRepository(Path.GetTempPath())
            {
                Run = async (_, token) =>
                {
                    started.Release();
                    await Task.Delay(Timeout.Infinite, token);
                    return [];
                },
                Dispatch = action => action(),
            };
            var window = new SvnUpdate(repository);

            var loading = window.LoadAsync();
            await started.WaitAsync();
            window.Cancel();
            await loading;

            Assert.Null(window.ErrorText);
            Assert.False(window.CanUpdate);
        }
    }
}
