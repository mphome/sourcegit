using System.Linq;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnConflictCommandTests
    {
        internal static byte[] Info(params string[] entries)
        {
            return Encoding.UTF8.GetBytes($"""<?xml version="1.0" encoding="UTF-8"?><info>{string.Concat(entries)}</info>""");
        }

        internal static string Text(string path, string mine = "C:/wc/a.mine")
        {
            var prevWc = mine.Length > 0 ? $"<prev-wc-file>{mine}</prev-wc-file>" : "";
            return $"""<entry kind="file" path="{path}"><conflict operation="update" type="text"><prev-base-file>C:/wc/a.r2</prev-base-file>{prevWc}<cur-base-file>C:/wc/a.r3</cur-base-file></conflict></entry>""";
        }

        internal static string Tree(string path, string reason, string action, string kind = "file", string movedTo = null)
        {
            var moved = movedTo == null ? "" : $"<wc-info><moved-to>{movedTo}</moved-to></wc-info>";
            return $"""<entry kind="{kind}" path="{path}">{moved}<tree-conflict kind="{kind}" reason="{reason}" action="{action}" operation="update"></tree-conflict></entry>""";
        }

        [Fact]
        public void ReadsTextConflict()
        {
            var info = SvnConflictCommand.Parse(Info(Text("src\\a b.txt"))).Single();

            Assert.Equal(("src/a b.txt", true, false, false), (info.Path, info.HasText, info.HasProperties, info.HasTree));
            Assert.Equal(("C:/wc/a.r2", "C:/wc/a.mine", "C:/wc/a.r3"), (info.BaseFile, info.MineFile, info.TheirsFile));
            Assert.False(info.IsBinary);
        }

        [Fact]
        public void BinaryHasNoFileOfMine()
        {
            Assert.True(SvnConflictCommand.Parse(Info(Text("a.dat", ""))).Single().IsBinary);
        }

        [Fact]
        public void TextAndPropertiesOfOneFileAreOneEntry()
        {
            const string text = """<conflict type="text"><prev-base-file>b</prev-base-file><prev-wc-file>m</prev-wc-file><cur-base-file>t</cur-base-file></conflict>""";
            const string property = """<conflict type="property"><prop-file>C:/wc/a.prej</prop-file></conflict>""";

            // As `svn` 1.15 prints it: each conflict twice.
            var info = SvnConflictCommand.Parse(Info($"""<entry kind="file" path="a">{text}{property}{text}{property}</entry>""")).Single();

            Assert.Equal((true, true, "C:/wc/a.prej", "m"), (info.HasText, info.HasProperties, info.PropertyFile, info.MineFile));
        }

        [Fact]
        public void ReadsTreeConflicts()
        {
            var found = SvnConflictCommand.Parse(Info(
                Tree("d", "moved-away", "edit", "dir", "d2"),
                Tree("u.txt", "unversioned", "add"),
                """<entry kind="file" path="clean.txt"></entry>"""));

            Assert.Equal(
                [
                    new SvnConflictInfo("d") { IsDirectory = true, TreeReason = "moved-away", TreeAction = "edit", MovedTo = "d2" },
                    new SvnConflictInfo("u.txt") { TreeReason = "unversioned", TreeAction = "add" },
                ],
                found);
        }

        [Fact]
        public void Arguments()
        {
            Assert.Equal(
                "info --xml --non-interactive -- -a.txt p@1.txt@",
                string.Join(' ', SvnConflictCommand.GetInfoArguments(["-a.txt", "p@1.txt"])));
            Assert.Equal(
                "resolve --non-interactive --accept mine-full -- p@1.txt@",
                string.Join(' ', SvnConflictCommand.GetResolveArguments("p@1.txt", "mine-full")));
            Assert.Equal(
                "resolve --non-interactive --accept working --targets t.txt",
                string.Join(' ', SvnConflictCommand.GetResolveArguments("é.txt", "working", "t.txt")));
        }
    }
}
