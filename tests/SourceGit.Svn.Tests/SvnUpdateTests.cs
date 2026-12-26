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

using static SourceGit.Svn.Tests.SvnUpdateCommandTests;

namespace SourceGit.Svn.Tests
{
    public class SvnUpdateTests
    {
        /// <summary>A fake working copy: `status` and `info` are answered from fields, `update` changes them.</summary>
        private sealed class Copy
        {
            public string Entries = Entry("a.txt", "modified");
            public long Revision = 3;
            public List<List<string>> Writes { get; } = [];
            public List<string> Reads { get; } = [];
            public Func<SvnOutput> Update;
            public SvnRepository Repository { get; }

            public Copy()
            {
                Update = () =>
                {
                    Revision = 7;
                    return new SvnOutput(Encoding.UTF8.GetBytes("Updated to revision 7.\n"), "", 0);
                };

                Repository = new SvnRepository(Path.GetTempPath())
                {
                    Run = (args, _) =>
                    {
                        Reads.Add(string.Join(' ', args));
                        return Task.FromResult(args[0] switch
                        {
                            "status" => Xml(Entries),
                            "info" => Encoding.UTF8.GetBytes($"""<info><entry revision="{Revision}"><url>file:///repo/trunk</url></entry></info>"""),
                            _ => throw new SvnException("not a test"),
                        });
                    },
                    Write = args =>
                    {
                        Writes.Add(args);
                        return Task.FromResult(Update());
                    },
                    OpenLog = _ => (new NoLog(), () => { }),
                    Dispatch = action => action(),
                };
            }
        }

        [Fact]
        public async Task UpdatesToHeadAndReadsTheRevisions()
        {
            var copy = new Copy();

            var result = await copy.Repository.UpdateAsync();

            Assert.Equal((SvnUpdateState.Updated, "3", "7"), (result.State, result.OldRevision, result.NewRevision));
            Assert.Empty(result.Conflicts);
            Assert.Equal(SvnUpdateCommand.GetArguments(), Assert.Single(copy.Writes));
            Assert.False(copy.Repository.IsWriting);
            Assert.Null(copy.Repository.CommandErrorText);
        }

        [Fact]
        public async Task ConflictsAreReadFromTheStatusNotFromTheExitCode()
        {
            var copy = new Copy();
            var update = copy.Update;
            copy.Update = () =>
            {
                copy.Entries = Entry("a.txt", "conflicted");
                return update();
            };

            var result = await copy.Repository.UpdateAsync();

            Assert.Equal(SvnUpdateState.Updated, result.State);
            Assert.Equal([new SvnConflict("a.txt", "text")], result.Conflicts);
        }

        [Fact]
        public async Task ConflictStopsBeforeTheRun()
        {
            var copy = new Copy { Entries = Entry("a.txt", "conflicted") };

            var result = await copy.Repository.UpdateAsync();

            Assert.Equal(SvnUpdateState.Refused, result.State);
            Assert.Equal("a.txt", Assert.Single(result.Conflicts).Path);
            Assert.Empty(copy.Writes);
        }

        [Fact]
        public async Task FailureIsReportedWithWhatWasUpdated()
        {
            var copy = new Copy();
            copy.Update = () =>
            {
                copy.Revision = 5;
                copy.Entries = Entry("b.txt", "conflicted");
                return new SvnOutput([], "svn: E720005: Can't open file", 1);
            };

            var result = await copy.Repository.UpdateAsync();

            Assert.Equal((SvnUpdateState.Failed, "3", "5"), (result.State, result.OldRevision, result.NewRevision));
            Assert.Equal("b.txt", Assert.Single(result.Conflicts).Path);
            Assert.Contains("E720005", result.Error);
            Assert.Contains("some files may already be updated", result.Error);
            Assert.Contains("open in another program", result.Error);
            Assert.StartsWith("svn update ", result.Command);
            Assert.Equal(result.Error, copy.Repository.CommandErrorText);
            Assert.Single(copy.Writes);
        }

        [Fact]
        public async Task SecondWriteIsRefusedWhileTheUpdateRuns()
        {
            var copy = new Copy();
            var update = copy.Update;
            using var release = new System.Threading.ManualResetEventSlim();
            copy.Update = () =>
            {
                release.Wait();
                return update();
            };

            var running = copy.Repository.UpdateAsync();
            Assert.True(copy.Repository.IsWriting);

            Assert.Equal(SvnUpdateState.Busy, (await copy.Repository.UpdateAsync()).State);
            await copy.Repository.RemoveFromChangelistAsync(["a.txt"]);

            // The tab is closed: the update goes on and its result is still read.
            copy.Repository.Close();
            release.Set();
            var result = await running;

            Assert.Equal((SvnUpdateState.Updated, "7"), (result.State, result.NewRevision));
            Assert.Single(copy.Writes);
        }

        [Fact]
        public async Task CheckReadsOnlyAndBuildsThePlan()
        {
            var copy = new Copy { Entries = Entry("a.txt", "modified", "modified") };

            var (info, plan) = await copy.Repository.CheckUpdateAsync(default);

            Assert.Equal("3", info.Revision);
            Assert.Equal("changed locally", Assert.Single(plan.Rows).Note);
            Assert.Contains("status -u --xml --non-interactive --ignore-externals", copy.Reads);
            Assert.Empty(copy.Writes);
        }

        [Fact]
        public void CommitSeesAnUpdateWhichOnlyMerged()
        {
            var scope = new SvnCommitScope(null, ["a.txt"]);
            string Signature(string revision)
            {
                var status = SvnStatusCommand.ParseStatus(Xml(Entry("a.txt", "modified", attributes: $"props=\"none\" revision=\"{revision}\"")), _ => false);
                return SvnCommitPlan.Build(status, scope, new HashSet<string> { "a.txt" }).Signature;
            }

            Assert.Equal(Signature("3"), Signature("3"));
            Assert.NotEqual(Signature("3"), Signature("7"));
        }
    }
}
