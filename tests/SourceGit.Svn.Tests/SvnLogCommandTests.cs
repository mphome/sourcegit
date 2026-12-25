using System;
using System.Linq;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnLogCommandTests
    {
        private const string Root = "https://svn.example.com/repo";

        private static byte[] Log(string entries)
        {
            return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<log>\n{entries}\n</log>\n");
        }

        private static string Path(string path, string action, string attributes = "kind=\"file\" text-mods=\"true\" prop-mods=\"false\"")
        {
            return $"<path action=\"{action}\" {attributes}>{path}</path>";
        }

        private static SvnRevision Single(params string[] paths)
        {
            var xml = Log($"<logentry revision=\"7\"><author>anna</author><msg>m</msg><paths>{string.Concat(paths)}</paths></logentry>");
            return Assert.Single(SvnLogCommand.Parse(xml));
        }

        [Fact]
        public void SeveralRevisions()
        {
            var revisions = SvnLogCommand.Parse(Log(
                "<logentry revision=\"12\"><author>anna</author><date>2026-05-04T10:20:30.123456Z</date><msg>Add report\n\nDetails &amp; notes</msg></logentry>" +
                "<logentry revision=\"9\"><author>boris</author><date>2026-05-03T00:00:00.000000Z</date><msg></msg></logentry>" +
                "<logentry revision=\"3\"><msg/></logentry>"));

            Assert.Equal([12L, 9L, 3L], revisions.Select(x => x.Revision));
            Assert.Equal("anna", revisions[0].Author);
            Assert.Equal("Add report\n\nDetails & notes", revisions[0].Message);
            Assert.Equal("Add report", revisions[0].Subject);
            Assert.Equal(new DateTimeOffset(2026, 5, 4, 10, 20, 30, TimeSpan.Zero).AddTicks(1234560), revisions[0].Date);
            Assert.Equal("", revisions[1].Message);
            Assert.Equal("", revisions[2].Author);
            Assert.Equal(default, revisions[2].Date);
            Assert.Empty(revisions[2].Changes);
        }

        [Fact]
        public void EmptyList()
        {
            Assert.Empty(SvnLogCommand.Parse(Log("")));
        }

        [Fact]
        public void PropertiesOnly()
        {
            var change = Assert.Single(Single(Path("/trunk/a.txt", "M", "kind=\"file\" text-mods=\"false\" prop-mods=\"true\"")).Changes);

            Assert.Equal("trunk/a.txt", change.RepositoryPath);
            Assert.Equal("a.txt", change.Path);
            Assert.Equal(7, change.Revision);
            Assert.Equal(ChangeState.Modified, change.WorkTree);
            Assert.False(change.TextModified);
            Assert.True(change.PropertiesModified);
        }

        [Fact]
        public void MoveIsOneEntry()
        {
            var change = Assert.Single(Single(
                Path("/trunk/old.txt", "D"),
                Path("/trunk/new.txt", "A", "kind=\"file\" copyfrom-path=\"/trunk/old.txt\" copyfrom-rev=\"6\"")).Changes);

            Assert.Equal(ChangeState.Renamed, change.WorkTree);
            Assert.Equal("trunk/new.txt", change.RepositoryPath);
            Assert.Equal("old.txt", change.OriginalPath);
            Assert.Equal("trunk/old.txt", change.CopyFromPath);
            Assert.Equal(6, change.CopyFromRevision);
        }

        [Fact]
        public void SourceIsMovedOnlyOnce()
        {
            var from = "kind=\"file\" copyfrom-path=\"/trunk/old.txt\" copyfrom-rev=\"6\"";
            var changes = Single(Path("/trunk/b.txt", "A", from), Path("/trunk/a.txt", "A", from), Path("/trunk/old.txt", "D")).Changes;

            Assert.Equal([ChangeState.Renamed, ChangeState.Added], changes.Select(x => x.WorkTree));
            Assert.Equal(["a.txt", "b.txt"], changes.Select(x => x.Path));
        }

        [Fact]
        public void CopyOfFolderKeepsItsSource()
        {
            var change = Assert.Single(Single(
                Path("/branches/task-1", "A", "kind=\"dir\" copyfrom-path=\"/trunk\" copyfrom-rev=\"6\"")).Changes);

            Assert.Equal(ChangeState.Added, change.WorkTree);
            Assert.Equal("dir", change.Kind);
            Assert.Equal("trunk", change.CopyFromPath);
            Assert.Equal("", change.OriginalPath);
        }

        [Fact]
        public void MissingAttributes()
        {
            var change = Assert.Single(Single(Path("/trunk/a.txt", "M", "")).Changes);

            Assert.Equal("", change.Kind);
            Assert.Null(change.TextModified);
            Assert.Null(change.PropertiesModified);
        }

        [Fact]
        public void BrokenXmlIsAnError()
        {
            Assert.Throws<SvnException>(() => SvnLogCommand.Parse("<?xml version=\"1.0\"?>\n<log>"u8.ToArray()));
        }

        [Fact]
        public void FirstPageArguments()
        {
            Assert.Equal(
                ["log", "--xml", "-v", "--non-interactive", "-l", "100", "--", Root + "/branches/task%201@HEAD"],
                SvnLogCommand.GetFirstPageArguments(Root, "branches/task 1"));
        }

        [Fact]
        public void NextPageArguments()
        {
            Assert.Equal(
                ["log", "--xml", "-v", "--non-interactive", "-l", "100", "-r", "41:1", "--", Root + "/trunk@120"],
                SvnLogCommand.GetNextPageArguments(Root, "/trunk", 120, 42));
        }
    }
}
