using System.Collections.Generic;
using System.Linq;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnStatusCommandTests
    {
        private static List<SvnChange> Parse(string targetEntries, string changelists = "", params string[] directories)
        {
            var xml = $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <status>
                <target path=".">
                {targetEntries}
                </target>
                {changelists}
                </status>
                """;

            return SvnStatusCommand.Parse(Encoding.UTF8.GetBytes(xml), directories.Contains);
        }

        private static string Entry(string path, string item, string props = "none", string attributes = "")
        {
            return $"""<entry path="{path}"><wc-status item="{item}" props="{props}" {attributes}></wc-status></entry>""";
        }

        [Theory]
        [InlineData("modified", ChangeState.Modified)]
        [InlineData("replaced", ChangeState.Modified)]
        [InlineData("added", ChangeState.Added)]
        [InlineData("deleted", ChangeState.Deleted)]
        [InlineData("missing", ChangeState.Deleted)]
        [InlineData("unversioned", ChangeState.Untracked)]
        [InlineData("obstructed", ChangeState.TypeChanged)]
        [InlineData("conflicted", ChangeState.Conflicted)]
        public void MapsItemStatus(string item, ChangeState expected)
        {
            var change = Assert.Single(Parse(Entry("src/app.txt", item)));

            Assert.Equal(expected, change.WorkTree);
            Assert.Equal(item, change.StatusText);
            Assert.Equal("src/app.txt", change.Path);
        }

        [Theory]
        [InlineData("ignored", "none")]
        [InlineData("external", "none")]
        [InlineData("normal", "none")]
        [InlineData("normal", "normal")]
        [InlineData("none", "none")]
        public void SkipsEntriesWithoutChanges(string item, string props)
        {
            Assert.Empty(Parse(Entry("src/app.txt", item, props)));
        }

        [Fact]
        public void SkipsUnchangedFileOfChangelist()
        {
            var changes = Parse("", $"""<changelist name="task">{Entry("src/app.txt", "normal", "normal")}</changelist>""");

            Assert.Empty(changes);
        }

        [Fact]
        public void ShowsPropertyOnlyChange()
        {
            var change = Assert.Single(Parse(Entry("src/app.txt", "normal", "modified")));

            Assert.Equal(ChangeState.Modified, change.WorkTree);
            Assert.Equal("properties only", change.StatusText);
        }

        [Fact]
        public void TreeConflictWinsOverItemStatus()
        {
            var change = Assert.Single(Parse(Entry("src/app.txt", "missing", "none", "tree-conflicted=\"true\"")));

            Assert.Equal(ChangeState.Conflicted, change.WorkTree);
            Assert.Equal("tree conflict", change.StatusText);
        }

        [Fact]
        public void TreeConflictOnNormalEntryIsKept()
        {
            var change = Assert.Single(Parse(Entry("src/app.txt", "normal", "none", "tree-conflicted=\"true\"")));

            Assert.Equal(ChangeState.Conflicted, change.WorkTree);
        }

        [Fact]
        public void PropertyConflictIsConflicted()
        {
            var change = Assert.Single(Parse(Entry("src/app.txt", "normal", "conflicted")));

            Assert.Equal(ChangeState.Conflicted, change.WorkTree);
            Assert.Equal("property conflict", change.StatusText);
        }

        [Fact]
        public void NormalizesPathsAndKeepsSpecialCharacters()
        {
            var changes = Parse(
                Entry(@"docs\read me.txt", "modified") +
                Entry(@"docs\заметки.txt", "modified") +
                Entry(@"img\icon@2x.txt", "modified"));

            Assert.Equal(["docs/read me.txt", "docs/заметки.txt", "img/icon@2x.txt"], changes.Select(x => x.Path));
        }

        [Fact]
        public void ReadsMovedFile()
        {
            var changes = Parse(
                Entry(@"src\old.txt", "deleted", "none", @"moved-to=""src\new.txt""") +
                Entry(@"src\new.txt", "added", "none", @"copied=""true"" moved-from=""src\old.txt"""));

            Assert.Equal(ChangeState.Renamed, changes[0].WorkTree);
            Assert.Equal("src/new.txt", changes[0].MovedTo);
            Assert.False(changes[0].IsDirectory);
            Assert.Equal(ChangeState.Renamed, changes[1].WorkTree);
            Assert.Equal("src/old.txt", changes[1].OriginalPath);
            Assert.Equal("added, moved from src/old.txt", changes[1].StatusText);
        }

        [Fact]
        public void RecognizesMovedFolderByDestination()
        {
            var changes = Parse(
                Entry("lib", "deleted", "none", "moved-to=\"core\"") +
                Entry("core", "added", "none", "moved-from=\"lib\""),
                "",
                "core");

            Assert.All(changes, x => Assert.True(x.IsDirectory));
            Assert.Equal("lib", changes[1].OriginalPath);
        }

        [Fact]
        public void RecognizesDeletedFolderByNestedEntries()
        {
            var changes = Parse(Entry("old", "deleted") + Entry(@"old\sub\app.txt", "deleted"));

            Assert.True(changes[0].IsDirectory);
            Assert.False(changes[1].IsDirectory);
        }

        [Fact]
        public void ReadsChangelistName()
        {
            var changes = Parse("", $"""<changelist name="task/login">{Entry("src/app.txt", "modified")}</changelist>""");

            Assert.Equal("task/login", Assert.Single(changes).Changelist);
        }

        [Fact]
        public void EmptyStatusHasNoChanges()
        {
            Assert.Empty(Parse(""));
        }

        [Theory]
        [InlineData("<status><target path=\".\"><entry path=\"a\">")]
        [InlineData("<info></info>")]
        [InlineData("")]
        public void ThrowsOnBrokenXml(string xml)
        {
            Assert.Throws<SvnException>(() => SvnStatusCommand.Parse(Encoding.UTF8.GetBytes(xml), _ => false));
        }
    }
}
