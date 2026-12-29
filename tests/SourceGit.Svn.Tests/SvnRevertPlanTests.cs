using System.Collections.Generic;
using System.Linq;

using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnRevertPlanTests
    {
        private static SvnChange File(string path, string item = "modified", string props = "none") => new()
        {
            Path = path,
            Item = item,
            Props = props,
            Revision = "3",
            WorkTree = item == "conflicted" ? ChangeState.Conflicted : ChangeState.Modified,
        };

        private static SvnChange Folder(string path, string item, string props = "none")
        {
            var change = File(path, item, props);
            change.IsDirectory = true;
            return change;
        }

        private static SvnChange Copy(SvnChange change, string movedFrom = "", string movedTo = "")
        {
            change.IsCopied = change.Item != "deleted";
            change.MovedFrom = movedFrom;
            change.MovedTo = movedTo;
            return change;
        }

        private static SvnRevertPlan Build(SvnChange[] changes, params string[] paths)
        {
            return SvnRevertPlan.Build(new SvnStatus([.. changes], []), paths);
        }

        private static string Blocked(SvnRevertPlan plan) => string.Join(' ', plan.Blocked.Select(x => x.Path));
        private static string Targets(SvnRevertPlan plan) => string.Join(' ', plan.Targets);
        private static string Recycle(SvnRevertPlan plan) => string.Join(' ', plan.Recycle);

        [Theory]
        [InlineData("modified", true)]
        [InlineData("missing", true)]
        [InlineData("deleted", true)]
        [InlineData("replaced", true)]
        [InlineData("added", false)]
        public void SingleFiles(string item, bool isRecycled)
        {
            var plan = Build([File("a", item), File("b")], "a");

            Assert.Equal("a", Targets(plan));
            Assert.Equal(isRecycled ? "a" : "", Recycle(plan));
        }

        [Fact]
        public void PropertiesOnlyAreNotRecycled()
        {
            var plan = Build([Folder("dir", "normal", "modified"), File("dir/a"), File("b", "normal", "modified")], "dir", "b");

            Assert.Equal("b dir", Targets(plan));
            Assert.Empty(plan.Recycle);
        }

        [Fact]
        public void AddedFolderTakesItsEntries()
        {
            var plan = Build([Folder("new", "added"), Folder("new/sub", "added"), File("new/sub/a", "added"), File("new/u", "unversioned")], "new");

            Assert.Equal("new/sub/a new/sub new", Targets(plan));
            Assert.Empty(plan.Recycle);
            Assert.Contains("inside the added folder new", plan.Rows.Single(x => x.Change.Path == "new/sub/a").Note);
        }

        [Fact]
        public void AddedFileAloneDoesNotTakeItsFolder()
        {
            var plan = Build([Folder("new", "added"), File("new/a", "added")], "new/a");

            Assert.Equal("new/a", Targets(plan));
        }

        [Fact]
        public void MissingAddedIsAdded()
        {
            var folder = Folder("new", "missing");
            var file = File("new/a", "missing");
            folder.Revision = file.Revision = "-1";

            var plan = Build([folder, file], "new");

            Assert.Equal("new/a new", Targets(plan));
        }

        [Theory]
        [InlineData("deleted")]
        [InlineData("missing")]
        public void RemovedFolderTakesAllInside(string item)
        {
            var plan = Build([Folder("dir", item), File("dir/b", item), Folder("dir/sub", item), File("dir/sub/a", item)], "dir");

            // From the top down.
            Assert.Equal("dir dir/b dir/sub dir/sub/a", Targets(plan));
        }

        [Fact]
        public void EntryOfRemovedFolderTakesTheFoldersOnly()
        {
            var plan = Build([Folder("dir", "deleted"), Folder("dir/sub", "deleted"), File("dir/sub/a", "deleted"), File("dir/b", "deleted")], "dir/sub/a");

            Assert.Equal("dir dir/sub dir/sub/a", Targets(plan));
            Assert.Equal("folder of dir/sub/a", plan.Rows[0].Note);
        }

        [Theory]
        [InlineData("a")]
        [InlineData("b")]
        public void MoveTakesBothSides(string selected)
        {
            SvnChange[] changes = [Copy(File("a", "deleted"), movedTo: "b"), Copy(File("b", "added"), movedFrom: "a")];

            var plan = Build(changes, selected);

            // The new side first: a rename of the case leaves the file missing otherwise.
            Assert.Equal("b a", Targets(plan));
            Assert.Equal("b a", string.Join(' ', plan.Targets));
            Assert.Equal("a b", Recycle(plan));
        }

        [Fact]
        public void CopiedFileIsAllowed()
        {
            var plan = Build([Copy(File("c", "added"))], "c");

            Assert.Equal("c", Targets(plan));
            Assert.Equal("c", Recycle(plan));
        }

        [Theory]
        [InlineData("conflicted")]
        [InlineData("obstructed")]
        [InlineData("incomplete")]
        public void Refused(string item)
        {
            var plan = Build([File("a", item), File("b")], "a", "b");

            Assert.Equal("a", Blocked(plan));
            Assert.Equal("b", Targets(plan));
        }

        [Fact]
        public void TreeConflictAndReplacedFolderAreRefused()
        {
            var tree = File("t");
            tree.IsTreeConflicted = true;

            var plan = Build([tree, Folder("r", "replaced")], "t", "r");

            Assert.Equal("r t", Blocked(plan));
            Assert.Empty(plan.Targets);
        }

        [Fact]
        public void MovedFolderAndAllRelatedAreRefused()
        {
            SvnChange[] changes =
            [
                Copy(Folder("old", "deleted"), movedTo: "new"),
                Copy(Folder("new", "added"), movedFrom: "old"),
                Copy(File("new/m")),
                Copy(File("new/x", "added"), movedFrom: "out"),
                Copy(File("out", "deleted"), movedTo: "new/x"),
                File("other"),
            ];

            var plan = Build(changes, "old", "new/m", "out", "other");

            // A modified file inside is taken back apart from the folder.
            Assert.Equal("other new/m", Targets(plan));
            Assert.Equal("new new/x old out", Blocked(plan));
            Assert.Contains("needs new/x", plan.Blocked.Single(x => x.Path == "out").Reason);
        }

        [Fact]
        public void CopiedFolderIsRefused()
        {
            var plan = Build([Copy(Folder("c", "added")), Copy(File("c/p", "normal", "modified")), Copy(File("c/m"))], "c", "c/p", "c/m");

            Assert.Equal("c c/p", Blocked(plan));
            Assert.Equal("c/m", Targets(plan));
        }

        [Fact]
        public void BlockedEntryBlocksWhatNeedsIt()
        {
            var plan = Build([Folder("new", "added"), File("new/a", "added"), File("new/c", "conflicted")], "new");

            Assert.Equal("new new/c", Blocked(plan));
            Assert.Equal("new/a", Targets(plan));
        }

        [Fact]
        public void DiskBlock()
        {
            var status = new SvnStatus([File("a", "deleted"), File("b")], []);

            var plan = SvnRevertPlan.Build(status, ["a", "b"], new Dictionary<string, string> { ["a"] = "a folder lies there" });

            Assert.Equal("a", Blocked(plan));
            Assert.Equal("b", Targets(plan));
        }

        [Fact]
        public void SignatureFollowsTheState()
        {
            var one = Build([File("a"), File("b")], "a");

            Assert.Equal(one.Signature, Build([File("a"), File("b", "deleted")], "a").Signature);
            Assert.NotEqual(one.Signature, Build([File("a", "missing"), File("b")], "a").Signature);
            Assert.NotEqual(one.Signature, Build([File("b")], "a").Signature);
        }

        [Fact]
        public void Reverted()
        {
            Assert.True(SvnRevertPlan.IsReverted(File("a", "unversioned")));
            Assert.True(SvnRevertPlan.IsReverted(File("a", "normal")));
            Assert.False(SvnRevertPlan.IsReverted(File("a", "normal", "modified")));
            Assert.False(SvnRevertPlan.IsReverted(File("a", "missing")));
        }
    }
}
