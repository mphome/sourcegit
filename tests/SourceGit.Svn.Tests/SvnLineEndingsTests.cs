using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

using SourceGit.Commands;
using SourceGit.Models;
using SourceGit.ViewModels;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnLineEndingsTests
    {
        private static SvnLineEndings Find(string text)
        {
            return SvnLineEndings.Find(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        }

        [Theory]
        [InlineData("", 0, 0, 0, 0, 0, 0)]
        [InlineData("a\r\nb\r\n", 2, 0, 0, 1, 0, 0)]
        [InlineData("a\r\nb\nc\r\n", 2, 1, 0, 1, 2, 0)]
        [InlineData("a\r\rb\n\r\nc\r", 1, 1, 3, 4, 3, 1)]
        public void CountsAndFirstLines(string text, int crlf, int lf, int cr, int firstCrlf, int firstLf, int firstCr)
        {
            Assert.Equal(new SvnLineEndings(crlf, lf, cr, firstCrlf, firstLf, firstCr), Find(text));
        }

        [Fact]
        public void CrlfAcrossReadBuffers()
        {
            Assert.Equal(new SvnLineEndings(1, 0, 0, 1, 0, 0), Find(new string('x', 64 * 1024 - 1) + "\r\n"));
        }

        [Fact]
        public void ExplainsOnlyMixedLineEndings()
        {
            Assert.Equal("", Find("a\nb\n").Explain("a.txt"));

            var text = Find("a\r\nb\nc\r\n").Explain("a.txt");
            Assert.StartsWith("Mixed line endings in 'a.txt': 2 CRLF, 1 LF (first LF at line 2).", text);
            Assert.Contains("Convert the file to CRLF", text);
        }

        [Theory]
        [InlineData("a\r\nb\nc\r\n", true)]
        [InlineData("a\r\nb\r\n", false)]
        public async Task FailedCommitNamesFileAndLine(string content, bool isExplained)
        {
            var root = Directory.CreateTempSubdirectory("sourcegit-svn-tests-").FullName;
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "src"));
                File.WriteAllText(Path.Combine(root, "src", "a.cs"), "x\n");
                File.WriteAllText(Path.Combine(root, "src", "a.cshtml"), content);

                var error = $"svn: E135000: Commit failed (details follow):\nsvn: E135000: While preparing '{Path.Combine(root, "src", "a.cshtml")}' for commit\nsvn: E135000: Inconsistent line ending style";
                var status = Encoding.UTF8.GetBytes("""
                    <status><target path=".">
                    <entry path="src/a.cs"><wc-status item="modified" props="none" revision="1"/></entry>
                    <entry path="src/a.cshtml"><wc-status item="modified" props="none" revision="1"/></entry>
                    </target></status>
                    """);
                var repository = new SvnRepository(root)
                {
                    Run = (args, _) => Task.FromResult(args[0] == "status" ? status : throw new SvnException("not a test")),
                    Write = _ => Task.FromResult(new SvnOutput([], error, 1)),
                    OpenLog = _ => (new NoLog(), () => { }),
                    Dispatch = action => action(),
                };

                var scope = new SvnCommitScope(null, ["src/a.cs", "src/a.cshtml"]);
                var selected = new HashSet<string> { "src/a.cs", "src/a.cshtml" };
                var signature = SvnCommitPlan.Build(SvnStatusCommand.ParseStatus(status, _ => false), scope, selected).Signature;
                var result = await repository.CommitAsync(scope, selected, signature, "m");

                Assert.Equal(SvnCommitState.Failed, result.State);
                Assert.Equal(isExplained, result.Error.StartsWith("Mixed line endings in 'src/a.cshtml'", StringComparison.Ordinal));
                Assert.EndsWith(error, result.Error);
                Assert.Equal(result.Error, repository.CommandErrorText);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}
