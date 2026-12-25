using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnCommandTests
    {
        [Fact]
        public async Task MissingWorkingFolderIsReportedAsSuch()
        {
            var folder = Path.Combine(Path.GetTempPath(), "svn-missing-" + Guid.NewGuid().ToString("N"));

            var error = await Assert.ThrowsAsync<SvnException>(
                () => SvnCommand.RunAsync(folder, ["status"], CancellationToken.None));

            Assert.StartsWith($"Folder not found: {folder}", error.Message);
        }

        [Fact]
        public void BranchIsShownWithoutPercentEncoding()
        {
            var info = new SvnInfo { RelativeUrl = "^/branches/my%20%D0%B2%D0%B5%D1%82%D0%BA%D0%B0" };

            Assert.Equal("^/branches/my ветка", info.Branch);
            Assert.Equal("my ветка", info.BranchName);
        }
    }
}
