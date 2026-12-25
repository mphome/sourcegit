using System.Linq;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnDiffParserTests
    {
        private const string Header =
            "Index: src/app.txt\r\n" +
            "===================================================================\r\n" +
            "--- src/app.txt\t(revision 1)\r\n" +
            "+++ src/app.txt\t(working copy)\r\n";

        private static Encoding Cyrillic => CodePagesEncodingProvider.Instance.GetEncoding(1251);

        private static TextDiff Parse(string body)
        {
            return SvnDiffParser.Parse(Encoding.UTF8.GetBytes(Header + body)).TextDiff;
        }

        private static (TextDiffLineType, string, int, int)[] Rows(TextDiff diff)
        {
            return diff.Lines.Select(x => (x.Type, x.Content, x.OldLineNumber, x.NewLineNumber)).ToArray();
        }

        [Fact]
        public void SeveralHunks()
        {
            var diff = Parse(
                "@@ -1,3 +1,4 @@\r\n one\n-two\n+TWO\n+two and a half\n three\n" +
                "@@ -10,2 +11,1 @@\r\n ten\n-eleven\n");

            Assert.Equal(
                [
                    (TextDiffLineType.Indicator, "@@ -1,3 +1,4 @@", 0, 0),
                    (TextDiffLineType.Normal, "one", 1, 1),
                    (TextDiffLineType.Deleted, "two", 2, 0),
                    (TextDiffLineType.Added, "TWO", 0, 2),
                    (TextDiffLineType.Added, "two and a half", 0, 3),
                    (TextDiffLineType.Normal, "three", 3, 4),
                    (TextDiffLineType.Indicator, "@@ -10,2 +11,1 @@", 0, 0),
                    (TextDiffLineType.Normal, "ten", 10, 11),
                    (TextDiffLineType.Deleted, "eleven", 11, 0),
                ],
                Rows(diff));
            Assert.Equal(2, diff.AddedLines);
            Assert.Equal(2, diff.DeletedLines);
            Assert.Equal(12, diff.MaxLineNumber);
        }

        [Fact]
        public void HunkWithoutCounts()
        {
            var diff = Parse("@@ -1 +1 @@\r\n-old value\n+new value\n");

            Assert.Equal(3, diff.Lines.Count);
            Assert.Equal(1, diff.AddedLines);
            Assert.Equal(1, diff.DeletedLines);
            Assert.NotEmpty(diff.Lines[1].Highlights);
            Assert.NotEmpty(diff.Lines[2].Highlights);
        }

        [Fact]
        public void LinesLookingLikeHeaders()
        {
            var diff = Parse("@@ -1,2 +1,2 @@\r\n--- y\n+++ y\n same\n");

            Assert.Equal((TextDiffLineType.Deleted, "-- y", 1, 0), Rows(diff)[1]);
            Assert.Equal((TextDiffLineType.Added, "++ y", 0, 1), Rows(diff)[2]);
            Assert.Equal((TextDiffLineType.Normal, "same", 2, 2), Rows(diff)[3]);
        }

        [Fact]
        public void LineEndingsOfTheFileAreKept()
        {
            var diff = Parse("@@ -1,2 +1,2 @@\r\n-a\n-b\n+a\r\n+b\r\n");

            Assert.Equal("@@ -1,2 +1,2 @@", diff.Lines[0].Content);
            Assert.Equal(["a", "b", "a\r", "b\r"], diff.Lines.Skip(1).Select(x => x.Content));
            Assert.Equal("a\r"u8.ToArray(), diff.Lines[3].RawContent);
        }

        [Fact]
        public void NoNewLineAtEndWithTranslatedMarker()
        {
            var diff = Parse(
                "@@ -1 +1 @@\r\n-a\n\\ No newline at end of file\r\n+b\n\\ Нет новой строки в конце файла\r\n");

            Assert.Equal(3, diff.Lines.Count);
            Assert.True(diff.Lines[1].NoNewLineEndOfFile);
            Assert.True(diff.Lines[2].NoNewLineEndOfFile);
        }

        [Fact]
        public void Utf8()
        {
            var diff = Parse("@@ -0,0 +1 @@\r\n+привет\n");

            Assert.Equal("привет", diff.Lines[1].Content);
        }

        [Fact]
        public void AnsiContentKeepsItsBytes()
        {
            var bytes = Encoding.ASCII.GetBytes(Header + "@@ -0,0 +1 @@\r\n+")
                .Concat(Cyrillic.GetBytes("привет\n"))
                .ToArray();

            var line = SvnDiffParser.Parse(bytes, Cyrillic).TextDiff.Lines[1];

            Assert.Equal("привет", line.Content);
            Assert.Equal(Cyrillic.GetBytes("привет"), line.RawContent);
        }

        [Fact]
        public void HeaderEncodingDoesNotAffectContent()
        {
            var bytes = Cyrillic.GetBytes("Index: файл.txt\r\n@@ -0,0 +1 @@\r\n+")
                .Concat(Encoding.UTF8.GetBytes("привет\n"))
                .ToArray();

            var line = SvnDiffParser.Parse(bytes, Cyrillic).TextDiff.Lines[1];

            Assert.Equal("привет", line.Content);
        }

        [Fact]
        public void BinaryByMimeType()
        {
            var result = SvnDiffParser.Parse(Encoding.UTF8.GetBytes(
                "Index: logo.bin\r\n" +
                "===================================================================\r\n" +
                "Cannot display: file marked as a binary type.\r\n" +
                "svn:mime-type = application/octet-stream\r\n"));

            Assert.True(result.IsBinary);
            Assert.Null(result.TextDiff);
        }

        [Fact]
        public void EmptyOutput()
        {
            var result = SvnDiffParser.Parse([]);

            Assert.False(result.IsBinary);
            Assert.Null(result.TextDiff);
        }

        [Theory]
        [InlineData(true, TextDiffLineType.Added, "@@ -0,0 +1,2 @@")]
        [InlineData(false, TextDiffLineType.Deleted, "@@ -1,2 +0,0 @@")]
        public void WholeFile(bool isAdded, TextDiffLineType type, string header)
        {
            var diff = SvnDiffParser.FromContent("one\r\ntwo\n"u8.ToArray(), isAdded);

            Assert.Equal(header, diff.Lines[0].Content);
            Assert.Equal(["one\r", "two"], diff.Lines.Skip(1).Select(x => x.Content));
            Assert.All(diff.Lines.Skip(1), x => Assert.Equal(type, x.Type));
            Assert.Equal(isAdded ? 2 : 0, diff.AddedLines);
            Assert.Equal(isAdded ? 0 : 2, diff.DeletedLines);
            Assert.Equal(2, diff.MaxLineNumber);
            Assert.False(diff.Lines[^1].NoNewLineEndOfFile);
        }

        [Fact]
        public void WholeFileWithoutLastNewLine()
        {
            var diff = SvnDiffParser.FromContent("one\ntwo"u8.ToArray(), true);

            Assert.False(diff.Lines[1].NoNewLineEndOfFile);
            Assert.True(diff.Lines[2].NoNewLineEndOfFile);
        }
    }
}
