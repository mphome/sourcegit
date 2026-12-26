using System;
using System.Linq;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnChangelistCommandTests
    {
        static SvnChangelistCommandTests()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        [Fact]
        public void AssignArguments()
        {
            var args = Assert.Single(SvnChangelistCommand.GetAssignArguments("-my task@1", ["src/a b.txt", "-x.txt", "a@b.txt"]));

            Assert.Equal(["changelist", "--non-interactive", "--", "-my task@1", "src/a b.txt", "-x.txt", "a@b.txt@"], args);
        }

        [Fact]
        public void RemoveArguments()
        {
            var args = Assert.Single(SvnChangelistCommand.GetRemoveArguments(["a@b.txt", "c.txt"]));

            Assert.Equal(["changelist", "--remove", "--non-interactive", "--", "a@b.txt@", "c.txt"], args);
        }

        [Fact]
        public void ManyFilesAreSplit()
        {
            var paths = Enumerable.Range(0, 3000).Select(x => $"src/some/folder/file{x}.txt").ToArray();

            var batches = SvnChangelistCommand.GetAssignArguments("task", paths);

            Assert.True(batches.Count > 1);
            Assert.All(batches, x => Assert.True(x.Sum(y => y.Length + 3) <= SvnChangelistCommand.MaxArgumentsLength));
            Assert.All(batches, x => Assert.Equal("task", x[3]));
            Assert.Equal(paths, batches.SelectMany(x => x.Skip(4)));
        }

        [Fact]
        public void TooLongPathGoesAlone()
        {
            var batches = SvnChangelistCommand.GetRemoveArguments([new string('a', 100), "b"], 20);

            Assert.Equal(2, batches.Count);
        }

        [Theory]
        [InlineData("task", null, true)]
        [InlineData("-x", null, true)]
        [InlineData("", null, false)]
        [InlineData("  ", null, false)]
        [InlineData("a\nb", null, false)]
        [InlineData("a\rb", null, false)]
        public void Names(string name, object _, bool valid)
        {
            Assert.Equal(valid, SvnChangelist.CheckName(name) == null);
        }

        [Theory]
        [InlineData("fix 1", 1251, 1252, true)]
        [InlineData("задача", 1251, 1251, true)]
        [InlineData("задача", 1251, 1252, false)]
        [InlineData("tâche", 1252, 1252, true)]
        [InlineData("tâche", 1251, 1251, false)]
        [InlineData("задача", 1252, 1252, false)]
        [InlineData("任务", 1251, 1251, false)]
        public void CodePages(string name, int system, int locale, bool survives)
        {
            Assert.Equal(survives, SvnChangelist.CanPass(name, Encoding.GetEncoding(system), Encoding.GetEncoding(locale)));
        }

        [Theory]
        [InlineData("modified", false, true)]
        [InlineData("added", false, true)]
        [InlineData("deleted", false, true)]
        [InlineData("missing", false, true)]
        [InlineData("normal", false, true)]
        [InlineData("unversioned", false, false)]
        [InlineData("obstructed", false, false)]
        [InlineData("added", true, false)]
        public void WhatCanBeMoved(string item, bool isDirectory, bool expected)
        {
            Assert.Equal(expected, SvnChangelist.CanMove(new SvnChange { Item = item, IsDirectory = isDirectory }));
        }

        [Fact]
        public void UnchangedFilesOfChangelists()
        {
            const string xml = """
                <?xml version="1.0" encoding="UTF-8"?>
                <status>
                <target path=".">
                <entry path="n.txt"><wc-status item="normal" props="none"></wc-status></entry>
                </target>
                <changelist name="old">
                <entry path="src\b.txt"><wc-status item="normal" props="normal"></wc-status></entry>
                <entry path="a.txt"><wc-status item="normal" props="none"></wc-status></entry>
                </changelist>
                <changelist name="task">
                <entry path="c.txt"><wc-status item="modified" props="none"></wc-status></entry>
                <entry path="d.txt"><wc-status item="normal" props="none"></wc-status></entry>
                </changelist>
                </status>
                """;

            var status = SvnStatusCommand.ParseStatus(Encoding.UTF8.GetBytes(xml), _ => false);
            var groups = SvnChangeGroup.Build(status.Changes, status.Unchanged);

            Assert.Equal("c.txt", Assert.Single(status.Changes).Path);
            Assert.Equal(["old", "task"], groups.Select(x => x.Name));
            Assert.Empty(groups[0].Changes);
            Assert.Equal(["a.txt", "src/b.txt"], groups[0].Unchanged);
            Assert.Equal("c.txt", Assert.Single(groups[1].Changes).Path);
            Assert.Equal(["d.txt"], groups[1].Unchanged);
        }
    }
}
