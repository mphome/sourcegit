using System.Linq;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

using static SourceGit.Svn.Tests.SvnUpdateCommandTests;

namespace SourceGit.Svn.Tests
{
    public class SvnUpdatePlanTests
    {
        private static SvnUpdatePlan Build(string entries, string lists = "")
        {
            var xml = Xml(entries, lists);
            return SvnUpdatePlan.Build(SvnUpdateCommand.ParseIncoming(xml, _ => false), SvnStatusCommand.ParseStatus(xml, _ => false));
        }

        private static string[] Rows(SvnUpdatePlan plan)
        {
            return plan.Rows.Select(x => $"{x.Change.Path}: {x.Note}").ToArray();
        }

        [Fact]
        public void CollisionsComeFirst()
        {
            var plan = Build(
                Entry("a.txt", "normal", "modified") + Entry("z.txt", "modified", "modified"),
                $"""<changelist name="task">{Entry("m.txt", "modified", "modified")}</changelist>""");

            Assert.Equal(["m.txt: changed locally", "z.txt: changed locally", "a.txt: "], Rows(plan));
            Assert.True(plan.CanUpdate);
            Assert.Equal(7, plan.HeadRevision);
        }

        [Theory]
        [InlineData("unversioned", "added", "same name exists locally")]
        [InlineData("ignored", "added", "same name exists locally")]
        [InlineData("added", "added", "same name exists locally")]
        [InlineData("unversioned", "deleted", "")]
        [InlineData("deleted", "modified", "deleted locally")]
        [InlineData("deleted", "deleted", "deleted on server, changed locally")]
        [InlineData("modified", "deleted", "deleted on server, changed locally")]
        [InlineData("modified", "replaced", "replaced on server, changed locally")]
        [InlineData("missing", "modified", "")]
        [InlineData("missing", "deleted", "")]
        [InlineData("normal", "deleted", "")]
        public void NoteOfOneFile(string local, string repos, string note)
        {
            Assert.Equal(note, Build(Entry("a.txt", local, repos)).Rows.Single().Note);
        }

        [Fact]
        public void LocalPropertiesAreAChange()
        {
            var plan = Build(Entry("a.txt", "normal", "none", "modified", "props=\"modified\""));

            Assert.Equal(("changed locally", "properties"), (plan.Rows[0].Note, plan.Rows[0].Action));
        }

        [Fact]
        public void DeletedFolderIsCheckedInside()
        {
            var plan = Build(
                Entry("gone", "normal", "deleted") + Entry("gone/g.txt", "modified") +
                Entry("free", "normal", "deleted") + Entry("free/u.txt", "unversioned") + Entry("free/m.txt", "missing") +
                Entry("goner.txt", "modified"));

            Assert.Equal(["gone: deleted on server, changed locally", "free: "], Rows(plan));
            Assert.Empty(plan.Restored);
        }

        [Fact]
        public void IncomingChangeInsideLocallyDeletedFolder()
        {
            var plan = Build(Entry("d", "deleted") + Entry("d/n.txt", "none", "added"));

            Assert.Equal(["d/n.txt: its folder is deleted locally"], Rows(plan));
        }

        [Fact]
        public void MovedSourceIsNamed()
        {
            var plan = Build(Entry("a.txt", "deleted", "modified", attributes: "props=\"none\" moved-to=\"b.txt\""));

            Assert.Equal("moved locally", plan.Rows.Single().Note);
        }

        [Fact]
        public void MissingIsRestoredUnlessTheServerRemovedIt()
        {
            var plan = Build(
                Entry("b.txt", "missing") + Entry("a.txt", "missing", "modified") + Entry("del.txt", "missing", "deleted") +
                Entry("dir", "normal", "deleted") + Entry("dir/in.txt", "missing"));

            Assert.Equal(["a.txt", "b.txt"], plan.Restored);
        }

        [Fact]
        public void ConflictsBlockTheUpdate()
        {
            var plan = Build(
                Entry("t.txt", "conflicted") + Entry("p.txt", "normal", attributes: "props=\"conflicted\""),
                $"""<changelist name="task">{Entry("d.txt", "deleted", attributes: "props=\"none\" tree-conflicted=\"true\"")}</changelist>""");

            Assert.False(plan.CanUpdate);
            Assert.Equal(
                [new SvnConflict("d.txt", "tree"), new SvnConflict("p.txt", "property"), new SvnConflict("t.txt", "text")],
                plan.Conflicts);
        }

        [Fact]
        public void UpdateWithoutIncomingChangesIsAllowed()
        {
            var plan = Build("");

            Assert.Empty(plan.Rows);
            Assert.True(plan.CanUpdate);
        }
    }
}
