using System;
using System.Linq;
using System.Text;

using SourceGit.Commands;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnBlameCommandTests
    {
        private const string Root = "https://svn.example.com/repo";

        private static byte[] Xml(string body)
        {
            return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><blame>{body}</blame>");
        }

        private static string Entry(int line, long revision = 0, string author = "anna")
        {
            var commit = revision == 0 ? "" : $"<commit revision=\"{revision}\"><author>{author}</author><date>2026-03-02T10:00:00.000000Z</date></commit>";
            return $"<entry line-number=\"{line}\">{commit}</entry>";
        }

        private static byte[] Target(params string[] entries)
        {
            return Xml($"<target path=\"{Root}/a.txt\">{string.Concat(entries)}</target>");
        }

        [Fact]
        public void Arguments()
        {
            Assert.Equal(
                ["blame", "--xml", "--non-interactive", "-r", "5:9", "--", Root + "/trunk/a%20b%401.txt@9"],
                SvnBlameCommand.GetArguments(Root, "trunk/a b@1.txt", 5, 9));
        }

        [Fact]
        public void Lines()
        {
            var lines = SvnBlameCommand.Parse(Target(Entry(1), Entry(2, 7)));

            Assert.Equal([0L, 7L], lines.Select(x => x.Revision));
            Assert.Equal(["", "anna"], lines.Select(x => x.Author));
            Assert.Equal(new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero), lines[1].Date);
        }

        [Fact]
        public void EmptyFileAndBinaryFile()
        {
            Assert.Empty(SvnBlameCommand.Parse(Target()));
            Assert.Null(SvnBlameCommand.Parse(Xml("")));
            Assert.Throws<SvnException>(() => SvnBlameCommand.Parse(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><blame>")));
        }

        [Fact]
        public void LinesWithAndWithoutRevision()
        {
            var lines = SvnBlameCommand.Parse(Target(Entry(1), Entry(2), Entry(3, 7), Entry(4, 7), Entry(5)));
            var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

            var data = SvnBlameCommand.Build("a.txt", Encoding.UTF8.GetBytes("1\n2\n3\n4\n5\n"), lines, 5, start);

            Assert.Equal("1\n2\n3\n4\n5", data.Content);
            Assert.Equal(["< r5", "< r5", "r7", "r7", "< r5"], data.LineInfos.Select(x => x.CommitSHA));
            Assert.Equal([true, false, true, false, true], data.LineInfos.Select(x => x.IsFirstInGroup));
            Assert.Equal((ulong)start.ToUnixTimeSeconds(), data.LineInfos[0].Timestamp);
            Assert.Equal("", data.LineInfos[0].Author);
            Assert.NotEqual(0UL, data.LineInfos[2].Timestamp);
        }

        [Theory]
        [InlineData("a\r\nb\r\n", "a\r\nb")]
        [InlineData("a\rb\r", "a\rb")]
        [InlineData("a\nb", "a\nb")]
        [InlineData("a\n\n\n", "a\n\n")]
        [InlineData("\uFEFFa\n", "a")]
        public void LineEnds(string content, string expected)
        {
            var data = SvnBlameCommand.Build("a.txt", Encoding.UTF8.GetBytes(content), [], 1, default);

            Assert.Equal(expected, data.Content);
        }

        [Fact]
        public void AnsiContent()
        {
            var data = SvnBlameCommand.Build("a.txt", [0xE0, (byte)'\n'], [], 1, default, Encoding.Latin1);

            Assert.Equal("à", data.Content);
        }
    }
}
