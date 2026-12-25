using System.Linq;

using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnChangeGroupTests
    {
        private static SvnChange Change(string path, string item = "modified", string changelist = null, bool isDirectory = false, string movedTo = "")
        {
            return new SvnChange { Path = path, Item = item, Changelist = changelist, IsDirectory = isDirectory, MovedTo = movedTo };
        }

        private static string[] Paths(SvnChangeGroup group)
        {
            return group.Changes.Select(x => x.Path).ToArray();
        }

        [Fact]
        public void OrdersChangelistsThenNoChangelistThenUnversioned()
        {
            var groups = SvnChangeGroup.Build(
            [
                Change("u.txt", "unversioned"),
                Change("n.txt"),
                Change("b.txt", changelist: "task10"),
                Change("a.txt", changelist: "task2"),
            ]);

            Assert.Equal(["task2", "task10", "No changelist", "Unversioned"], groups.Select(x => x.Name));
            Assert.Equal(2, groups.Count(x => x.IsChangelist));
        }

        [Fact]
        public void OmitsEmptyGroups()
        {
            var group = Assert.Single(SvnChangeGroup.Build([Change("a.txt", changelist: "task")]));

            Assert.Equal("task", group.Name);
        }

        [Fact]
        public void ShowsStructuralFolderInChangelistsOfItsFiles()
        {
            var groups = SvnChangeGroup.Build(
            [
                Change("new", "added", isDirectory: true),
                Change("new/a.txt", "added", "first"),
                Change("new/b.txt", "added", "second"),
                Change("newer.txt"),
            ]);

            Assert.Equal(["new", "new/a.txt"], Paths(groups[0]));
            Assert.Equal(["new", "new/b.txt"], Paths(groups[1]));
            Assert.Equal(["newer.txt"], Paths(groups[2]));
        }

        [Fact]
        public void ShowsMovedFolderWithFilesAtDestination()
        {
            var groups = SvnChangeGroup.Build(
            [
                Change("lib", "deleted", isDirectory: true, movedTo: "core"),
                Change("core/app.txt", "added", "task"),
            ]);

            Assert.Equal(["core/app.txt", "lib"], Paths(Assert.Single(groups)));
        }

        [Fact]
        public void KeepsNonStructuralFolderInNoChangelist()
        {
            var groups = SvnChangeGroup.Build(
            [
                Change("src", "normal", isDirectory: true),
                Change("src/app.txt", "modified", "task"),
            ]);

            Assert.Equal(["src"], Paths(groups[1]));
        }
    }
}
