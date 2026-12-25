using System.Linq;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnUrlAndListTests
    {
        private const string Root = "https://svn.example.com/repo";

        [Theory]
        [InlineData("trunk/read me.txt", "/trunk/read%20me.txt")]
        [InlineData("trunk/файл.txt", "/trunk/%D1%84%D0%B0%D0%B9%D0%BB.txt")]
        [InlineData("/trunk/icon@2x.txt", "/trunk/icon%402x.txt")]
        [InlineData("trunk/100%.txt", "/trunk/100%25.txt")]
        [InlineData("trunk/a#1.txt", "/trunk/a%231.txt")]
        [InlineData("", "")]
        [InlineData("/", "")]
        public void UrlIsEncodedBySegments(string path, string expected)
        {
            Assert.Equal(Root + expected + "@5", SvnUrl.Build(Root + "/", path, "5"));
        }

        [Fact]
        public void ListArguments()
        {
            Assert.Equal(
                ["list", "--xml", "--non-interactive", "--", Root + "@HEAD"],
                SvnListCommand.GetArguments(Root, "", "HEAD"));
            Assert.Equal(
                ["list", "--xml", "--non-interactive", "-r", "7", "--", Root + "/trunk@9"],
                SvnListCommand.GetArguments(Root, "trunk", "9", 7));
        }

        [Fact]
        public void ListEntries()
        {
            var entries = SvnListCommand.Parse(Encoding.UTF8.GetBytes(
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<lists><list path=\"https://svn.example.com/repo/trunk\">" +
                "<entry kind=\"dir\"><name>src</name><commit revision=\"8\"><author>anna</author><date>2026-05-04T10:00:00.000000Z</date></commit></entry>" +
                "<entry kind=\"file\"><name>отчёт.txt</name><size>1234</size><commit revision=\"3\"/></entry>" +
                "</list></lists>"));

            Assert.Equal(["src", "отчёт.txt"], entries.Select(x => x.Name));
            Assert.True(entries[0].IsDirectory);
            Assert.Equal("anna", entries[0].Author);
            Assert.Equal(8, entries[0].Revision);
            Assert.Equal(2026, entries[0].Date.Year);
            Assert.False(entries[1].IsDirectory);
            Assert.Equal(1234, entries[1].Size);
            Assert.Equal("", entries[1].Author);
        }

        [Fact]
        public void RevisionDiffArguments()
        {
            var change = new SvnRevisionChange { RepositoryPath = "trunk/a b.txt", Revision = 12, Kind = "file" };

            Assert.Equal(
                ["diff", "--internal-diff", "--non-interactive", "--ignore-properties", "-c", "12", "-x", "-U4 -b", "--", Root + "/trunk/a%20b.txt@12"],
                SvnDiffCommand.GetRevisionDiffArguments(Root, change, 4, true, false));
            Assert.Equal(
                ["diff", "--internal-diff", "--non-interactive", "--properties-only", "-c", "12", "--", Root + "/trunk/a%20b.txt@12"],
                SvnDiffCommand.GetRevisionPropertiesArguments(Root, change));
        }

        [Fact]
        public void FolderAndUnknownKindAreNotRecursive()
        {
            var folder = new SvnRevisionChange { RepositoryPath = "trunk", Revision = 2, Kind = "dir" };
            var unknown = new SvnRevisionChange { RepositoryPath = "trunk", Revision = 2 };

            Assert.Contains("empty", SvnDiffCommand.GetRevisionPropertiesArguments(Root, folder));
            Assert.Contains("empty", SvnDiffCommand.GetRevisionDiffArguments(Root, unknown, 4, false, false));
        }
    }
}
