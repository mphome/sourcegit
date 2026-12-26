using System.Linq;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using SourceGit.ViewModels;
using Xunit;

namespace SourceGit.Svn.Tests
{
    /// <summary>Moves and copies in `svn status`, and the groups they are shown in.</summary>
    public class SvnMoveTests
    {
        private static string Entry(string path, string item, string attributes = "")
        {
            return $"""<entry path="{path}"><wc-status item="{item}" props="none" {attributes}></wc-status></entry>""";
        }

        private static string List(string name, params string[] entries)
        {
            return $"""<changelist name="{name}">{string.Concat(entries)}</changelist>""";
        }

        /// <summary>`new` and `copy` are the folders which exist on disk.</summary>
        private static SvnStatus Parse(string entries, params string[] changelists)
        {
            var xml = $"""<?xml version="1.0" encoding="UTF-8"?><status><target path=".">{entries}</target>{string.Concat(changelists)}</status>""";
            return SvnStatusCommand.ParseStatus(Encoding.UTF8.GetBytes(xml), x => x is "new" or "copy");
        }

        private static SvnChange Find(SvnStatus status, string path) => Assert.Single(status.Changes, x => x.Path == path);

        private static readonly string OldFolder = Entry("old", "deleted", "moved-to=\"new\"");
        private static readonly string NewFolder = Entry("new", "added", "copied=\"true\" moved-from=\"old\"");
        private static readonly string OldFile = Entry("old/a.txt", "deleted");
        private static readonly string NewFile = Entry("new/a.txt", "normal", "copied=\"true\"");

        private static string[] Groups(SvnStatus status)
        {
            return SvnChangeGroup.Build(status.Changes, status.Unchanged)
                .Select(x => $"{x.Name}: {string.Join(' ', x.Changes.Select(c => c.Path))}")
                .ToArray();
        }

        [Fact]
        public void BothSidesOfMoveAreRenamed()
        {
            var status = Parse(Entry("a.txt", "deleted", "moved-to=\"b.txt\"") + Entry("b.txt", "added", "copied=\"true\" moved-from=\"a.txt\""));

            Assert.All(status.Changes, x => Assert.Equal(ChangeState.Renamed, x.WorkTree));
            Assert.Equal(["deleted", "added"], status.Changes.Select(x => x.Item));
            Assert.Equal("deleted, moved to b.txt", Find(status, "a.txt").StatusText);
            Assert.Equal("added, moved from a.txt", Find(status, "b.txt").StatusText);
            Assert.Equal("a.txt", Find(status, "b.txt").OriginalPath);
            Assert.Equal("", Find(status, "a.txt").OriginalPath);
        }

        [Fact]
        public void FilesOfMovedFolder()
        {
            var status = Parse(OldFolder + NewFolder, List("task", OldFile, NewFile));

            var old = Find(status, "old/a.txt");
            Assert.Equal((ChangeState.Renamed, "deleted", "deleted, its folder moved to new"), (old.WorkTree, old.Item, old.StatusText));

            var moved = Find(status, "new/a.txt");
            Assert.Equal((ChangeState.Renamed, "normal", "moved with its folder from old"), (moved.WorkTree, moved.Item, moved.StatusText));
            Assert.Equal("old/a.txt", moved.OriginalPath);
            Assert.Empty(status.Unchanged);
        }

        [Fact]
        public void NearestMovedFolderAndOwnMoveOfFile()
        {
            var status = Parse(
                Entry("old", "deleted", "moved-to=\"new\"") +
                Entry("old/sub", "deleted", "moved-to=\"other\"") +
                Entry("old/sub/a.txt", "deleted") +
                Entry("old/b.txt", "deleted", "moved-to=\"b.txt\""));

            Assert.Equal("deleted, its folder moved to other", Find(status, "old/sub/a.txt").StatusText);
            Assert.Equal("deleted, moved to b.txt", Find(status, "old/b.txt").StatusText);
        }

        [Fact]
        public void ModifiedFileOfMovedFolderStaysModified()
        {
            var status = Parse(OldFolder + NewFolder + Entry("new/a.txt", "modified", "copied=\"true\""));

            Assert.Equal(ChangeState.Modified, Find(status, "new/a.txt").WorkTree);
        }

        [Fact]
        public void FileDeletedAfterTheMoveStaysDeleted()
        {
            var status = Parse(OldFolder + NewFolder + Entry("new/a.txt", "deleted", "copied=\"true\""));

            var change = Find(status, "new/a.txt");
            Assert.Equal((ChangeState.Deleted, "deleted"), (change.WorkTree, change.StatusText));
        }

        [Fact]
        public void FileOfCopiedFolderIsAdded()
        {
            var status = Parse(Entry("copy", "added", "copied=\"true\""), List("task", Entry("copy/a.txt", "normal", "copied=\"true\"")));

            var change = Find(status, "copy/a.txt");
            Assert.Equal((ChangeState.Added, "added with its copied folder"), (change.WorkTree, change.StatusText));
            Assert.Equal("", change.OriginalPath);
            Assert.Empty(status.Unchanged);
        }

        [Fact]
        public void UnchangedFilesStayUnchanged()
        {
            var status = Parse("", List("task", Entry("a.txt", "normal")));

            Assert.Empty(status.Changes);
            Assert.Equal("a.txt", Assert.Single(status.Unchanged).Path);
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void BothFoldersAreInTheSameChangelists(bool hasOld, bool hasNew)
        {
            var status = Parse(
                OldFolder + NewFolder,
                List("task", hasOld ? OldFile : "", hasNew ? NewFile : ""));

            var files = string.Join(' ', new[] { hasNew ? "new/a.txt" : null, "old", hasOld ? "old/a.txt" : null }.Where(x => x != null));
            Assert.Equal([$"task: new {files}"], Groups(status));
        }

        [Fact]
        public void FoldersWithoutFilesInChangelists()
        {
            var status = Parse(OldFolder + NewFolder, List("task", Entry("x.txt", "modified")));

            Assert.Equal(["task: x.txt", "No changelist: new old"], Groups(status));
        }

        [Fact]
        public void OtherSideIsShownInTheChangelist()
        {
            var status = Parse(
                Entry("a.txt", "deleted", "moved-to=\"b.txt\""),
                List("task", Entry("b.txt", "added", "copied=\"true\" moved-from=\"a.txt\"")));

            Assert.Equal(["task: a.txt b.txt"], Groups(status));
            Assert.Null(Find(status, "a.txt").Changelist);
            Assert.Equal("deleted, moved to b.txt", Find(status, "a.txt").StatusText);
        }

        [Fact]
        public void SidesInTwoChangelistsTellAboutEachOther()
        {
            var status = Parse(
                "",
                List("one", Entry("a.txt", "deleted", "moved-to=\"b.txt\"")),
                List("two", Entry("b.txt", "added", "copied=\"true\" moved-from=\"a.txt\"")));

            Assert.Equal(["one: a.txt", "two: b.txt"], Groups(status));
            Assert.Equal("deleted, moved to b.txt (the other side is in changelist 'two')", Find(status, "a.txt").StatusText);
            Assert.Equal("added, moved from a.txt (the other side is in changelist 'one')", Find(status, "b.txt").StatusText);
        }

        [Fact]
        public void ShownSideDoesNotPullTheFolders()
        {
            // `new/b.txt` moved out of the folder into a changelist: only that side is listed there.
            var status = Parse(
                OldFolder + NewFolder + Entry("new/b.txt", "deleted", "copied=\"true\" moved-to=\"out.txt\""),
                List("task", Entry("out.txt", "added", "copied=\"true\" moved-from=\"new/b.txt\"")));

            Assert.Equal(["task: new/b.txt out.txt", "No changelist: new old"], Groups(status));
        }

        [Fact]
        public void ConfirmationCountsOwnFilesOnly()
        {
            var status = Parse(
                Entry("a.txt", "deleted", "moved-to=\"b.txt\""),
                List("task", Entry("b.txt", "added", "copied=\"true\" moved-from=\"a.txt\"")));
            var group = Assert.Single(SvnChangeGroup.Build(status.Changes, status.Unchanged));

            var dialog = new SvnDeleteChangelist(new SvnRepository("C:/wc"), group);

            Assert.StartsWith("Files to move to 'No changelist': 1.", dialog.Text);
        }
    }
}
