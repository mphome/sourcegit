using System;
using System.IO;
using System.Text;

using SourceGit.Commands;
using SourceGit.Models;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnInfoCommandTests
    {
        private const string Xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <info>
            <entry kind="dir" path="main-copy" revision="1234">
            <url>https://svn.example.com/repo/branches/hotfixes/1.0.1</url>
            <relative-url>^/branches/hotfixes/1.0.1</relative-url>
            <repository>
            <root>https://svn.example.com/repo</root>
            <uuid>00000000-0000-0000-0000-000000000001</uuid>
            </repository>
            </entry>
            </info>
            """;

        [Fact]
        public void ReadsEntry()
        {
            var info = SvnInfoCommand.Parse(Encoding.UTF8.GetBytes(Xml));

            Assert.Equal("1234", info.Revision);
            Assert.Equal("^/branches/hotfixes/1.0.1", info.RelativeUrl);
            Assert.Equal("hotfixes/1.0.1", info.BranchName);
            Assert.Equal("00000000-0000-0000-0000-000000000001", info.RepositoryUUID);
        }

        [Theory]
        [InlineData("^/trunk", "trunk")]
        [InlineData("^/branches/release%201", "release 1")]
        [InlineData("^/", "")]
        public void BuildsBranchName(string relativeUrl, string expected)
        {
            Assert.Equal(expected, new SvnInfo { RelativeUrl = relativeUrl }.BranchName);
        }

        [Theory]
        [InlineData("<info></info>")]
        [InlineData("<info><entry")]
        public void ThrowsOnBrokenXml(string xml)
        {
            Assert.Throws<SvnException>(() => SvnInfoCommand.Parse(Encoding.UTF8.GetBytes(xml)));
        }

        [Theory]
        [InlineData("src/app.txt", "src/app.txt")]
        [InlineData("img/icon@2x.png", "img/icon@2x.png@")]
        public void EscapesPegRevision(string path, string expected)
        {
            Assert.Equal(expected, SvnCommand.EscapePath(path));
        }

        [Fact]
        public void ReportsMissingExecutable()
        {
            var emptyDir = Directory.CreateTempSubdirectory();
            try
            {
                Assert.Null(SvnCommand.FindExecutable(emptyDir.FullName + Path.PathSeparator + "relative"));
                Assert.Null(SvnCommand.FindExecutable(null));
            }
            finally
            {
                emptyDir.Delete();
            }
        }
    }
}
