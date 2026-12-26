using System.Linq;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnUpdateCommandTests
    {
        internal static string Entry(string path, string local, string repos = null, string reposProps = "none", string attributes = "props=\"none\" revision=\"2\"")
        {
            var server = repos == null ? "" : $"""<repos-status item="{repos}" props="{reposProps}"></repos-status>""";
            return $"""<entry path="{path}"><wc-status item="{local}" {attributes}></wc-status>{server}</entry>""";
        }

        internal static byte[] Xml(string entries, string lists = "", string against = """<against revision="7"/>""")
        {
            return Encoding.UTF8.GetBytes($"""<?xml version="1.0" encoding="UTF-8"?><status><target path=".">{entries}{against}</target>{lists}</status>""");
        }

        private static SvnIncoming Parse(string entries, string lists = "", string against = """<against revision="7"/>""")
        {
            return SvnUpdateCommand.ParseIncoming(Xml(entries, lists, against), path => path == "dir");
        }

        [Fact]
        public void ReadsIncomingChangesOfAllLists()
        {
            var incoming = Parse(
                Entry("src\\new.txt", "none", "added") + Entry("old.txt", "normal", "deleted") + Entry("prop.txt", "normal", "none", "modified"),
                $"""<changelist name="task">{Entry("src\\app.txt", "modified", "modified")}</changelist>""");

            Assert.Equal(7, incoming.HeadRevision);
            Assert.Empty(incoming.Missing);
            Assert.Equal(
                [
                    new SvnIncomingChange("src/new.txt", "added", "none", "none", false),
                    new SvnIncomingChange("old.txt", "deleted", "none", "normal", false),
                    new SvnIncomingChange("prop.txt", "none", "modified", "normal", false),
                    new SvnIncomingChange("src/app.txt", "modified", "none", "modified", false),
                ],
                incoming.Changes);
        }

        [Fact]
        public void FolderModifiedOnlyByItsContentIsSkipped()
        {
            var incoming = Parse(
                Entry(".", "normal", "modified") +
                Entry("dir", "normal", "modified") +
                Entry("gone", "deleted", "modified") + Entry("gone/n.txt", "none", "added") +
                Entry("props", "normal", "modified", "modified") + Entry("props/a.txt", "normal", "modified"));

            Assert.Equal(["gone/n.txt", "props", "props/a.txt"], incoming.Changes.Select(x => x.Path));
        }

        [Fact]
        public void RootPropertiesAndNewFolderAreListed()
        {
            var incoming = Parse(Entry(".", "normal", "modified", "modified") + Entry("lib/a.txt", "none", "added") + Entry("lib", "none", "added"));

            Assert.Equal([(".", true), ("lib/a.txt", false), ("lib", true)], incoming.Changes.Select(x => (x.Path, x.IsDirectory)));
        }

        [Fact]
        public void LockAloneIsNotAChange()
        {
            var incoming = Parse("""<entry path="a.txt"><wc-status item="normal" props="none" revision="2"></wc-status><repos-status item="none" props="none"><lock><owner>anna</owner></lock></repos-status></entry>""");

            Assert.Empty(incoming.Changes);
        }

        [Fact]
        public void MissingIsReadWithoutServerChange()
        {
            var incoming = Parse(
                Entry("a.txt", "missing") +
                Entry("never.txt", "missing", attributes: "props=\"none\" revision=\"-1\""));

            Assert.Equal(["a.txt"], incoming.Missing);
            Assert.Empty(incoming.Changes);
        }

        [Fact]
        public void NoHeadRevisionWhenTheFolderIsGoneFromTheRepository()
        {
            Assert.Equal(0, Parse(Entry("a.txt", "normal", "deleted"), against: "").HeadRevision);
        }

        [Fact]
        public void BrokenOutputIsRejected()
        {
            Assert.Throws<SvnException>(() => SvnUpdateCommand.ParseIncoming(Encoding.UTF8.GetBytes("<status><target"), _ => false));
        }

        [Fact]
        public void Arguments()
        {
            Assert.Equal("status -u --xml --non-interactive --ignore-externals", string.Join(' ', SvnUpdateCommand.GetStatusArguments()));
            Assert.Equal("update --non-interactive --accept postpone --ignore-externals -- .", string.Join(' ', SvnUpdateCommand.GetArguments()));
        }

        [Theory]
        [InlineData("svn: E720005: Can't open file", "open in another program")]
        [InlineData("svn: E720032: Can't move", "open in another program")]
        [InlineData("svn: E155004: Working copy locked", "Cleanup in TortoiseSVN")]
        [InlineData("svn: E155037: Previous operation has not finished", "Cleanup in TortoiseSVN")]
        [InlineData("svn: E160005: Target path does not exist", "not in the repository anymore")]
        public void Hints(string error, string expected)
        {
            Assert.Contains(expected, SvnUpdateCommand.GetHint(error));
        }

        [Fact]
        public void NoHintForOtherErrors()
        {
            Assert.Equal("", SvnUpdateCommand.GetHint("svn: E170013: Unable to connect"));
        }
    }
}
