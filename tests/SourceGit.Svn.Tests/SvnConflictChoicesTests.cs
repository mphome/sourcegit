using System.IO;
using System.Linq;
using System.Text;

using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnConflictChoicesTests
    {
        private static readonly SvnConflictMarkers Clean = new(0, false);

        private static SvnConflictChoices Build(SvnConflictInfo info, SvnConflictMarkers markers = null, bool hasFiles = true)
        {
            return SvnConflictChoices.Build(info, markers ?? Clean, true, _ => hasFiles);
        }

        private static SvnConflictInfo Text(bool properties = false)
        {
            return new("a.txt") { HasText = true, HasProperties = properties, MineFile = "m", BaseFile = "b", TheirsFile = "t" };
        }

        private static string Accepts(SvnConflictChoices choices)
        {
            return string.Join(' ', choices.Actions.Select(x => x.Accept + (x.Confirm == null ? "" : "?") + (x.IsEnabled ? "" : "-")));
        }

        [Fact]
        public void Text_()
        {
            var choices = Build(Text());

            Assert.Equal("working mine-conflict? theirs-conflict? mine-full? theirs-full?", Accepts(choices));
            Assert.True(choices.CanMerge);
            Assert.Null(choices.Hint);
        }

        [Fact]
        public void MarkersBlockMarkAsResolved()
        {
            var choices = Build(Text(), new SvnConflictMarkers(12, true));

            Assert.Equal("working- mine-conflict? theirs-conflict? mine-full? theirs-full?", Accepts(choices));
            Assert.Contains("line 12", choices.Actions[0].Line);
        }

        [Fact]
        public void RemovedConflictFilesLeaveOnlyMarkAsResolved()
        {
            var choices = Build(Text(), hasFiles: false);

            Assert.Equal("working mine-conflict?- theirs-conflict?- mine-full?- theirs-full?-", Accepts(choices));
            Assert.False(choices.CanMerge);
        }

        [Fact]
        public void TextWithPropertiesSaysThatBothAreDecided()
        {
            var choices = Build(Text(properties: true));

            Assert.Equal("text and properties", choices.Kind);
            Assert.All(choices.Actions.Skip(1), x => Assert.Contains("properties", x.Effect));
        }

        [Fact]
        public void BinaryAndProperties()
        {
            var binary = Build(new("a.dat") { HasText = true, BaseFile = "b", TheirsFile = "t" });
            var properties = Build(new("a.txt") { HasProperties = true, PropertyFile = "p" });

            Assert.Equal("mine-full theirs-full?", Accepts(binary));
            Assert.False(binary.CanMerge);
            Assert.Equal("mine-full theirs-full?", Accepts(properties));
        }

        [Theory]
        [InlineData("edit", "delete", "working?")]
        [InlineData("delete", "edit", "working?")]
        [InlineData("add", "add", "working?")]
        [InlineData("moved-away", "edit", "mine-conflict")]
        [InlineData("unversioned", "add", "")]
        [InlineData("moved-away", "delete", "")]
        [InlineData("delete", "delete", "")]
        [InlineData("edit", "replace", "")]
        [InlineData("obstructed", "edit", "")]
        [InlineData("something", "new", "")]
        public void TreeActions(string reason, string action, string expected)
        {
            var choices = Build(new("a") { TreeReason = reason, TreeAction = action });

            Assert.Equal(expected, Accepts(choices));
            Assert.Equal(expected.Length == 0 ? SvnConflictChoices.ElsewhereHint : null, choices.Hint);
        }

        [Fact]
        public void TreeWithAnotherConflictHasNoActions()
        {
            Assert.Empty(Build(new("a") { TreeReason = "edit", TreeAction = "delete", HasProperties = true }).Actions);
        }

        private static SvnConflictMarkers Markers(string text)
        {
            return SvnConflictMarkers.Find(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        }

        [Theory]
        [InlineData("a\nb\n", 0, false)]
        [InlineData("a\n=======\nb\n", 0, false)]
        [InlineData("Title\n=======\n||||||| x\n", 0, false)]
        [InlineData("a\n<<<<<<< .mine\n", 2, false)]
        [InlineData("a\r\n>>>>>>> .r3\r\n", 2, false)]
        [InlineData("<<<<<<< .mine\nm\n||||||| .r2\nb\n=======\nt\n>>>>>>> .r3\n", 1, true)]
        [InlineData("<<<<<<< .mine\r\n=======\r\n>>>>>>> .r3", 1, true)]
        [InlineData("=======\n<<<<<<< .mine\n>>>>>>> .r3\n", 1, true)]
        [InlineData("<<<<<<<< eight\n========\n>>>>>>>no space\n", 0, false)]
        [InlineData(" <<<<<<< indented\n", 0, false)]
        public void MarkerLines(string text, int line, bool isComplete)
        {
            Assert.Equal(new SvnConflictMarkers(line, isComplete), Markers(text));
        }

        [Fact]
        public void MarkersAcrossReadBuffers()
        {
            var text = new string('x', 64 * 1024 - 3) + "\n<<<<<<< .mine\n";

            Assert.Equal(2, Markers(text).FirstLine);
        }
    }
}
