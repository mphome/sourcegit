using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnDiffCommandTests
    {
        [Fact]
        public void DiffTakesPathWithAtAsIs()
        {
            Assert.Equal(
                ["diff", "--internal-diff", "--non-interactive", "--ignore-properties", "-x", "-U4", "--", "img/icon@2x.txt"],
                SvnDiffCommand.GetDiffArguments("img/icon@2x.txt", 4, false, false));
        }

        [Fact]
        public void DiffOptionsAreOneArgument()
        {
            var args = SvnDiffCommand.GetDiffArguments("src/app.txt", 999999999, true, true);

            Assert.Equal("-U999999999 -b --ignore-eol-style", args[5]);
        }

        [Fact]
        public void CatEscapesPathWithAt()
        {
            Assert.Equal(
                ["cat", "--non-interactive", "-r", "BASE", "--", "img/icon@2x.txt@"],
                SvnDiffCommand.GetBaseContentArguments("img/icon@2x.txt"));
        }

        [Fact]
        public void PropertiesOfFolderAreNotRecursive()
        {
            Assert.Equal(
                ["diff", "--internal-diff", "--non-interactive", "--properties-only", "--depth", "empty", "--", "a@b"],
                SvnDiffCommand.GetPropertiesArguments("a@b", true));
        }

        // The cases below read the disk only, `svn` is not started.

        [Theory]
        [InlineData(new byte[0], typeof(EmptyFile))]
        [InlineData(new byte[] { 1, 0, 2 }, typeof(SvnDiffMessage))]
        [InlineData(new byte[] { 97, 10 }, typeof(TextDiff))]
        public async Task UnversionedFile(byte[] content, Type expected)
        {
            var result = await LoadUnversionedAsync(content);

            Assert.IsType(expected, result.Content);
        }

        [Fact]
        public async Task UnversionedFileOverTheLimitIsNotShown()
        {
            var result = await LoadUnversionedAsync(new byte[SvnDiffCommand.MaxFileSize + 1]);

            Assert.Equal("File is too large to show", Assert.IsType<SvnDiffMessage>(result.Content).Title);
        }

        private static async Task<SvnDiffCommand.Result> LoadUnversionedAsync(byte[] content)
        {
            var root = Directory.CreateTempSubdirectory("svn-diff-test").FullName;
            try
            {
                File.WriteAllBytes(Path.Combine(root, "new.txt"), content);
                var change = new SvnChange { Path = "new.txt", Item = "unversioned" };
                return await SvnDiffCommand.GetResultAsync(root, change, 4, false, false, CancellationToken.None);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}
