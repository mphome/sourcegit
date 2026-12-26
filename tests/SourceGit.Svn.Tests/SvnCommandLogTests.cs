using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using SourceGit.Commands;
using SourceGit.Models;
using SourceGit.ViewModels;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public class SvnCommandLogTests
    {
        private sealed class Log : ICommandLog
        {
            public string Name;
            public StringBuilder Text = new();
            public bool IsComplete = false;

            public void AppendLine(string line) => Text.Append(line).Append('\n');
        }

        private readonly List<Log> _logs = [];
        private SvnOutput _result = new([], "", 0);
        private SvnException _startFailure = null;
        private string _statusError = null;

        private Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            if (args[0] == "info")
                return Task.FromResult(Bytes("<info><entry revision=\"3\"><url>https://svn.example.com/repo/trunk</url><repository><root>https://svn.example.com/repo</root><uuid>1111</uuid></repository></entry></info>"));

            if (_statusError != null)
                throw new SvnException(_statusError);

            return Task.FromResult(Bytes("<status><target path=\".\"></target></status>"));
        }

        private static byte[] Bytes(string xml) => Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>{xml}");

        private async Task<SvnRepository> Open()
        {
            var repository = new SvnRepository("Z:/no-such-folder/wc")
            {
                Run = Run,
                Write = _ => _startFailure != null ? throw _startFailure : Task.FromResult(_result),
                OpenLog = name =>
                {
                    var log = new Log { Name = name };
                    _logs.Add(log);
                    return (log, () => log.IsComplete = true);
                },
                Dispatch = action => action(),
                CheckChangelistName = SvnChangelist.CheckName,
            };
            repository.Refresh();
            await repository.Loading;
            return repository;
        }

        [Theory]
        [InlineData("src/app.txt", "src/app.txt")]
        [InlineData("--non-interactive", "--non-interactive")]
        [InlineData("-x", "-x")]
        [InlineData("--", "--")]
        [InlineData("-name.txt", "'-name.txt'")]
        [InlineData("a b.txt", "'a b.txt'")]
        [InlineData("a@b.txt@", "'a@b.txt@'")]
        [InlineData("@x", "'@x'")]
        [InlineData("$a`b(c)", "'$a`b(c)'")]
        [InlineData("say \"x\"", "'say \"x\"'")]
        [InlineData("it's", "'it''s'")]
        [InlineData("a\u2019b", "'a\u2019\u2019b'")]
        [InlineData("1kb", "'1kb'")]
        [InlineData("", "''")]
        [InlineData("a;b", "'a;b'")]
        [InlineData("a,b", "'a,b'")]
        public void Quoting(string arg, string expected)
        {
            Assert.Equal(expected, SvnCommandText.Quote(arg));
        }

        [Fact]
        public void LongListOfPathsIsCutOnRequest()
        {
            List<string> args = ["changelist", "--non-interactive", "--", "task", "a", "b", "c"];

            Assert.Equal("svn changelist --non-interactive -- task a b c", SvnCommandText.Format(args));
            Assert.Equal("svn changelist --non-interactive -- task a ... and 2 more", SvnCommandText.Format(args, 2));
            Assert.Equal("svn changelist --non-interactive -- task a b c", SvnCommandText.Format(args, 4));
        }

        [Fact]
        public async Task SuccessWithWarningIsLogged()
        {
            var repository = await Open();
            _result = new SvnOutput(Encoding.ASCII.GetBytes("A [task] a.txt\r\n"), "svn: warning: W1\r\nsecond", 0);

            await repository.MoveToChangelistAsync(["a.txt"], "task");

            var log = Assert.Single(_logs);
            Assert.Equal("svn changelist", log.Name);
            Assert.Equal("$ svn changelist --non-interactive -- task a.txt\n\nA [task] a.txt\nsvn: warning: W1\nsecond\n", log.Text.ToString());
            Assert.True(log.IsComplete);
            Assert.Null(repository.CommandErrorText);
            Assert.Null(repository.FailedCommand);
        }

        [Fact]
        public async Task FailureKeepsOutputAndShowsCommand()
        {
            var repository = await Open();
            _result = new SvnOutput(Encoding.ASCII.GetBytes("A [task] a.txt\n"), "svn: E200009: b", 1);

            await repository.MoveToChangelistAsync(["a.txt", "b.txt", "c", "d", "e", "f", "g"], "task");

            Assert.EndsWith("a.txt b.txt c d e f g\n\nA [task] a.txt\nsvn: E200009: b\nexit code 1\n", _logs[0].Text.ToString());
            Assert.Equal("svn: E200009: b", repository.CommandErrorText);
            Assert.Equal("svn changelist --non-interactive -- task a.txt b.txt c d ... and 3 more", repository.FailedCommand);

            repository.DismissCommandError();
            Assert.Null(repository.FailedCommand);
        }

        [Fact]
        public async Task FailedStartIsLogged()
        {
            var repository = await Open();
            _startFailure = new SvnException("Cannot run `svn`");

            await repository.RemoveFromChangelistAsync(["a.txt"]);

            Assert.EndsWith("Cannot run `svn`\n", _logs[0].Text.ToString());
            Assert.True(_logs[0].IsComplete);
            Assert.Equal("svn changelist --remove --non-interactive -- a.txt", repository.FailedCommand);
        }

        [Fact]
        public async Task ReadsAreNotLoggedAndShowTheirCommand()
        {
            var repository = await Open();
            Assert.Empty(_logs);

            _statusError = "svn: E155004: locked";
            repository.Refresh();
            await repository.Loading;

            Assert.Equal(_statusError, repository.ErrorText);
            Assert.StartsWith("svn status --xml", repository.ErrorCommand);

            // A write which fails at its own read shows that command.
            await repository.RenameChangelistAsync("a", "b");
            Assert.StartsWith("svn status --xml", repository.FailedCommand);
            Assert.Empty(_logs);
        }
    }
}
