using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnCommitPlanTests
    {
        private static string Entry(string path, string item = "modified", string props = "none", string attributes = "")
        {
            return $"""<entry path="{path}"><wc-status item="{item}" props="{props}" {attributes}></wc-status></entry>""";
        }

        private static string List(string name, params string[] entries)
        {
            return $"""<changelist name="{name}">{string.Concat(entries)}</changelist>""";
        }

        /// <summary>A path without a dot is a folder.</summary>
        private static SvnStatus Status(string entries, params string[] changelists)
        {
            var xml = $"""<?xml version="1.0" encoding="UTF-8"?><status><target path=".">{entries}</target>{string.Concat(changelists)}</status>""";
            return SvnStatusCommand.ParseStatus(Encoding.UTF8.GetBytes(xml), x => !x.Contains('.'));
        }

        private const string Copied = "copied=\"true\"";
        private static string From(string path) => $"copied=\"true\" moved-from=\"{path}\"";
        private static string To(string path) => $"moved-to=\"{path}\"";

        private static readonly string MovedFolder = Entry("old", "deleted", "none", To("new")) + Entry("new", "added", "none", From("old"));

        private static SvnCommitPlan Changelist(SvnStatus status, params string[] uncheck)
        {
            var scope = new SvnCommitScope("task", []);
            var selected = SvnCommitPlan.GetDefaultChecked(status, scope);
            selected.ExceptWith(uncheck);
            return SvnCommitPlan.Build(status, scope, selected);
        }

        private static SvnCommitPlan Selection(SvnStatus status, params string[] paths)
        {
            var scope = new SvnCommitScope(null, paths);
            return SvnCommitPlan.Build(status, scope, SvnCommitPlan.GetDefaultChecked(status, scope));
        }

        private static string Targets(SvnCommitPlan plan) => string.Join(' ', plan.Targets);
        private static SvnCommitRow Row(SvnCommitPlan plan, string path) => plan.Rows.Single(x => x.Change.Path == path);

        [Fact]
        public void FilesOfChangelistAreChecked()
        {
            var status = Status(Entry("x.txt"), List("task", Entry("a.txt"), Entry("b.txt")), List("other", Entry("c.txt")));

            var plan = Changelist(status, "b.txt");

            Assert.Equal("a.txt", Targets(plan));
            Assert.Equal(["a.txt", "b.txt"], plan.Rows.Select(x => x.Change.Path));
            Assert.True(Row(plan, "b.txt").CanToggle);
            Assert.True(plan.CanCommit);
        }

        [Fact]
        public void SelectionWithoutChangelist()
        {
            var plan = Selection(Status(Entry("a.txt") + Entry("b.txt") + Entry("u.txt", "unversioned")), "a.txt", "u.txt");

            Assert.Equal("a.txt", Targets(plan));
            Assert.Single(plan.Rows);
        }

        [Theory]
        [InlineData("missing", "missing")]
        [InlineData("incomplete", "incomplete")]
        [InlineData("obstructed", "obstructed")]
        [InlineData("conflicted", "conflicted")]
        public void CannotBeChecked(string item, string note)
        {
            var status = Status("", List("task", Entry("a.txt", item)));

            var plan = SvnCommitPlan.Build(status, new SvnCommitScope("task", []), new HashSet<string> { "a.txt" });

            Assert.Equal((false, false, note), (Row(plan, "a.txt").IsChecked, Row(plan, "a.txt").CanToggle, Row(plan, "a.txt").Note));
            Assert.False(plan.CanCommit);
        }

        [Fact]
        public void TreeAndPropertyConflictsCannotBeChecked()
        {
            var status = Status("", List("task", Entry("a.txt", "modified", "conflicted"), Entry("b.txt", "modified", "none", "tree-conflicted=\"true\"")));

            Assert.All(Changelist(status).Rows, x => Assert.False(x.IsChecked));
        }

        [Fact]
        public void AddedParentsAreTakenAndReleased()
        {
            var status = Status(
                Entry("dir", "added") + Entry("dir/sub", "added"),
                List("task", Entry("dir/sub/a.txt", "added"), Entry("b.txt")));

            var plan = Changelist(status);
            Assert.Equal("b.txt dir dir/sub dir/sub/a.txt", Targets(plan));
            Assert.Equal((true, false, "new folder of dir/sub/a.txt"), (Row(plan, "dir").IsChecked, Row(plan, "dir").CanToggle, Row(plan, "dir").Note));

            plan = Changelist(status, "dir/sub/a.txt");
            Assert.Equal("b.txt", Targets(plan));
            Assert.Equal((false, true, ""), (Row(plan, "dir").IsChecked, Row(plan, "dir").CanToggle, Row(plan, "dir").Note));
        }

        [Fact]
        public void BothSidesOfMovedFile()
        {
            var status = Status(Entry("a.txt", "deleted", "none", To("b.txt")), List("task", Entry("b.txt", "added", "none", From("a.txt"))));

            var plan = Changelist(status);

            Assert.Equal("a.txt b.txt", Targets(plan));
            Assert.Equal("other side of the move of b.txt", Row(plan, "a.txt").Note);
            Assert.Equal("", Targets(Changelist(status, "b.txt")));
        }

        [Fact]
        public void OtherSideWhichCannotBeCommittedBlocks()
        {
            var status = Status(Entry("a.txt", "deleted", "none", To("b.txt")), List("task", Entry("b.txt", "added", "conflicted", From("a.txt"))));

            // The source is selected, the destination is conflicted.
            var plan = Selection(status, "a.txt");

            Assert.False(plan.CanCommit);
            Assert.Contains("'b.txt', which is conflicted", Assert.Single(plan.Blocks));
        }

        [Fact]
        public void DeletedFolderAboveDeletedFile()
        {
            var status = Status(Entry("dir", "deleted"), List("task", Entry("dir/a.txt", "deleted")));

            var plan = Changelist(status);

            Assert.Equal("dir", Targets(plan));
            Assert.Equal(2, plan.CheckedCount);
            Assert.Equal("deleted folder of dir/a.txt", Row(plan, "dir").Note);
        }

        [Fact]
        public void ForeignAndUncheckedDeletedFilesBlockDeletedFolder()
        {
            var status = Status(
                Entry("dir", "deleted"),
                List("task", Entry("dir/a.txt", "deleted"), Entry("dir/b.txt", "deleted")),
                List("other", Entry("dir/c.txt", "deleted")));

            var plan = Changelist(status, "dir/b.txt");

            Assert.False(plan.CanCommit);
            var block = Assert.Single(plan.Blocks);
            Assert.Contains("dir/b.txt (deleted, not checked)", block);
            Assert.Contains("dir/c.txt (changelist 'other')", block);
        }

        [Fact]
        public void SelectedDeletedFolderTakesItsFiles()
        {
            var status = Status(Entry("dir", "deleted") + Entry("dir/a.txt", "deleted"));

            var plan = Selection(status, "dir");

            Assert.Equal("dir", Targets(plan));
            Assert.Equal("goes with the folder dir", Row(plan, "dir/a.txt").Note);
            Assert.True(plan.CanCommit);

            // A file of a changelist is not taken silently.
            plan = Selection(Status(Entry("dir", "deleted"), List("other", Entry("dir/a.txt", "deleted"))), "dir");
            Assert.False(plan.CanCommit);
        }

        [Fact]
        public void MovedFolderGoesWithItsUnchangedFiles()
        {
            var status = Status(MovedFolder, List("task", Entry("new/a.txt", "normal", "normal", Copied)));

            var plan = Changelist(status);

            Assert.Equal("new old", Targets(plan));
            Assert.Equal("goes with the folder new", Row(plan, "new/a.txt").Note);
            Assert.True(plan.CanCommit);
            Assert.Empty(plan.Warnings);
        }

        [Fact]
        public void EditInMovedFolderIsWarning()
        {
            var status = Status(MovedFolder, List("task", Entry("new/a.txt", "modified", "none", Copied), Entry("new/n.txt", "added"), Entry("new/c.txt", "normal", "none", Copied)));

            var plan = Changelist(status, "new/a.txt", "new/n.txt");

            Assert.True(plan.CanCommit);
            var warning = Assert.Single(plan.Warnings);
            Assert.Contains("new/a.txt", warning);
            Assert.Contains("new/n.txt", warning);
            Assert.DoesNotContain("new/c.txt", warning);
            Assert.Equal("new old", Targets(plan));
            Assert.Equal("new new/a.txt new/n.txt old", Targets(Changelist(status)));
        }

        [Fact]
        public void UncheckedDeletionInMovedFolderBlocks()
        {
            var status = Status(MovedFolder, List("task", Entry("new/a.txt", "normal", "none", Copied), Entry("new/b.txt", "deleted", "none", Copied), Entry("old/c.txt", "deleted")));

            Assert.True(Changelist(status).CanCommit);
            Assert.Equal("new new/b.txt old", Targets(Changelist(status)));
            Assert.Contains("new/b.txt (deleted", Assert.Single(Changelist(status, "new/b.txt").Blocks));
            Assert.Contains("old/c.txt (deleted", Assert.Single(Changelist(status, "old/c.txt").Blocks));
        }

        [Fact]
        public void ForeignFileInMovedFolderBlocks()
        {
            var status = Status(MovedFolder, List("task", Entry("new/a.txt", "normal", "none", Copied)), List("other", Entry("new/b.txt", "normal", "none", Copied)));

            var plan = Changelist(status);

            Assert.False(plan.CanCommit);
            Assert.Contains("new/b.txt (changelist 'other')", Assert.Single(plan.Blocks));
        }

        [Fact]
        public void FileMovedOutOfMovedFolder()
        {
            var status = Status(
                MovedFolder + Entry("new/a.txt", "deleted", "none", "copied=\"true\" moved-to=\"out.txt\""),
                List("task", Entry("out.txt", "added", "none", From("new/a.txt"))));

            var plan = Changelist(status);

            Assert.Equal("new new/a.txt old out.txt", Targets(plan));
            Assert.True(plan.CanCommit);
        }

        [Fact]
        public void RowsCheckedByUserDoNotLockEachOther()
        {
            var status = Status(Entry("a.txt", "deleted", "none", To("b.txt")) + Entry("b.txt", "added", "none", From("a.txt")));
            var scope = new SvnCommitScope(null, ["a.txt", "b.txt"]);

            var plan = SvnCommitPlan.Build(status, scope, new HashSet<string> { "a.txt", "b.txt" });
            Assert.All(plan.Rows, x => Assert.True(x.CanToggle));

            // One side brings the other back until both are unchecked.
            plan = SvnCommitPlan.Build(status, scope, new HashSet<string> { "b.txt" });
            Assert.Equal((true, false), (Row(plan, "a.txt").IsChecked, Row(plan, "a.txt").CanToggle));
            Assert.True(Row(plan, "b.txt").CanToggle);
            Assert.Empty(SvnCommitPlan.Build(status, scope, new HashSet<string>()).Targets);
        }

        [Fact]
        public void FoldersWithPropertiesAreShownUnchecked()
        {
            var status = Status(Entry("src", "normal", "modified") + Entry("zed", "normal", "modified"), List("task", Entry("z.txt")));

            var plan = Changelist(status);

            Assert.Equal(["z.txt", "src", "zed"], plan.Rows.Select(x => x.Change.Path));
            Assert.Equal(2, plan.UncheckedFolders);
            Assert.Empty(plan.FoldersToUpdate);

            plan = SvnCommitPlan.Build(status, new SvnCommitScope("task", []), new HashSet<string> { "z.txt", "src" });
            Assert.Equal("z.txt src", Targets(plan));
            Assert.Equal(["src"], plan.FoldersToUpdate);
        }

        [Fact]
        public void NewFoldersAreNotUpdated()
        {
            var status = Status(Entry("new", "added", "modified") + Entry("new/sub", "normal", "modified", Copied));

            Assert.Empty(Selection(status, "new", "new/sub").FoldersToUpdate);
        }

        [Fact]
        public void SignatureFollowsStateAndComposition()
        {
            var before = Changelist(Status("", List("task", Entry("a.txt"))));

            Assert.Equal(before.Signature, Changelist(Status("", List("task", Entry("a.txt")))).Signature);
            Assert.NotEqual(before.Signature, Changelist(Status("", List("task", Entry("a.txt", "conflicted")))).Signature);
            Assert.NotEqual(before.Signature, Changelist(Status("", List("task", Entry("a.txt"), Entry("b.txt")))).Signature);
            Assert.NotEqual(before.Signature, Changelist(Status("")).Signature);
        }
    }
}
