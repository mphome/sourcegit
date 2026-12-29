using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using SourceGit.Commands;
using SourceGit.ViewModels;
using Xunit;

namespace SourceGit.Svn.Tests
{
    /// <summary>Revert of a tab with a fake `svn` and a fake Recycle Bin. The files exist on disk.</summary>
    public sealed class SvnRevertTests : IDisposable
    {
        private const string Root = "https://svn.example.com/repo";

        private readonly string _folder = Directory.CreateTempSubdirectory("svn-revert-test").FullName;

        /// <summary>Path to item.</summary>
        private readonly SortedDictionary<string, string> _files = new(StringComparer.Ordinal);

        private readonly List<string> _events = [];
        private readonly HashSet<string> _rejected = [];
        private readonly HashSet<string> _skipped = [];
        private readonly HashSet<string> _held = [];

        /// <summary>Entries which `status` shows with `--verbose` only.</summary>
        private readonly List<string> _hidden = [];

        public SvnRevertTests()
        {
            File("a.txt", "modified");
            File("b@1.txt", "modified");
            File("c.txt", "modified");
        }

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        private void File(string path, string item)
        {
            System.IO.File.WriteAllText(Path.Combine(_folder, path), "x");
            _files[path] = item;
        }

        private Task<byte[]> Run(List<string> args, CancellationToken token)
        {
            if (args[0] == "info")
                return Task.FromResult(Bytes($"<info><entry revision=\"3\"><url>{Root}/trunk</url><repository><root>{Root}</root><uuid>1111</uuid></repository></entry></info>"));

            if (args[0] == "status")
            {
                var entries = _files.Select(x => Entry(x.Key, x.Value));
                if (args.Contains("--verbose"))
                    entries = entries.Concat(_hidden.Select(x => Entry(x, "deleted")));

                return Task.FromResult(Bytes($"<status><target path=\".\">{string.Concat(entries)}</target></status>"));
            }

            Assert.Equal("revert", args[0]);
            var targets = args.Skip(args.IndexOf("--") + 1).Select(x => x.TrimEnd('@')).ToList();
            _events.Add($"svn {string.Join(' ', targets)}");
            foreach (var path in targets)
            {
                // As `svn`: a failed target stops the run.
                if (_rejected.Contains(path))
                    throw new SvnException($"svn: E155038: {path}");

                if (!_skipped.Contains(path))
                {
                    _files.Remove(path);
                    _hidden.Remove(path);
                }
            }

            return Task.FromResult(Array.Empty<byte>());
        }

        private static string Entry(string path, string item)
        {
            return $"<entry path=\"{path}\"><wc-status item=\"{item}\" props=\"none\" revision=\"3\"></wc-status></entry>";
        }

        private static byte[] Bytes(string xml)
        {
            return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>{xml}");
        }

        private async Task<SvnRepository> Open(bool canRecycle = true)
        {
            var repository = new SvnRepository(_folder.Replace('\\', '/'))
            {
                Run = Run,
                Write = async args => new SvnOutput(await Run(args, default), "", 0),
                CanRecycle = canRecycle,
                Recycle = path =>
                {
                    var name = Path.GetFileName(path);
                    if (_held.Contains(name))
                        return "it is open.";

                    _events.Add($"bin {name}");
                    System.IO.File.Delete(path);
                    return null;
                },
                OpenLog = _ => (new NoLog(), () => { }),
                Dispatch = action => action(),
            };
            repository.Refresh();
            await repository.Loading;
            return repository;
        }

        private static async Task Revert(SvnRepository repository, params string[] paths)
        {
            var list = paths.ToList();
            var plan = await repository.CheckRevertAsync(list);
            await repository.RevertAsync(list, plan.Signature);
        }

        [Fact]
        public async Task RecycleBinFirst()
        {
            var repository = await Open();

            await Revert(repository, "a.txt", "b@1.txt");

            Assert.Equal(["bin a.txt", "bin b@1.txt", "svn a.txt b@1.txt"], _events);
            Assert.Null(repository.CommandErrorText);
        }

        [Fact]
        public async Task WithoutRecycleBin()
        {
            var repository = await Open(false);

            await Revert(repository, "a.txt");

            Assert.Equal(["svn a.txt"], _events);
        }

        [Fact]
        public async Task ChangedStateDoesNothing()
        {
            var repository = await Open();
            var plan = await repository.CheckRevertAsync(["a.txt"]);
            _files["a.txt"] = "deleted";

            await repository.RevertAsync(["a.txt"], plan.Signature);

            Assert.Empty(_events);
            Assert.StartsWith("Nothing was reverted", repository.CommandErrorText);
        }

        [Fact]
        public async Task FileWhichStaysStopsAll()
        {
            var repository = await Open();
            _held.Add("b@1.txt");

            await Revert(repository, "a.txt", "b@1.txt", "c.txt");

            Assert.Equal(["bin a.txt"], _events);
            Assert.Contains("'b@1.txt' was not moved", repository.CommandErrorText);
            Assert.Contains("Already in the Recycle Bin, shown as missing:\n  a.txt", repository.CommandErrorText);
        }

        [Fact]
        public async Task FailedBatchGoesOneByOne()
        {
            var repository = await Open();
            _rejected.Add("a.txt");

            await Revert(repository, "a.txt", "b@1.txt", "c.txt");

            Assert.Equal(["svn a.txt b@1.txt c.txt", "svn a.txt", "svn b@1.txt", "svn c.txt"], _events.Skip(3));
            Assert.Equal(["a.txt"], _files.Keys);
            Assert.Contains("E155038: a.txt", repository.CommandErrorText);
            Assert.Contains("'a.txt' was not reverted.", repository.CommandErrorText);
            Assert.Contains("in the Recycle Bin", repository.CommandErrorText);
        }

        [Fact]
        public async Task SuccessWithoutResultIsAnError()
        {
            var repository = await Open();
            _skipped.Add("a.txt");

            await Revert(repository, "a.txt");

            Assert.StartsWith("'a.txt' was not reverted.", repository.CommandErrorText);
        }

        [Fact]
        public async Task EntriesOfDeletedFolderAreRead()
        {
            _files["gone"] = "deleted";
            _hidden.Add("gone/one.txt");
            _hidden.Add("gone/two.txt");
            var repository = await Open();

            var plan = await repository.CheckRevertAsync(["gone"]);
            Assert.Equal(["gone", "gone/one.txt", "gone/two.txt"], plan.Targets);

            await repository.RevertAsync(["gone"], plan.Signature);
            Assert.Null(repository.CommandErrorText);
        }

        [Fact]
        public void LongListsAreSplit()
        {
            var batches = SvnRevertCommand.GetArguments(["aaaa", "b@b", "cccc"], 62);

            Assert.True(batches.Count > 1);
            Assert.Equal(["aaaa", "b@b@", "cccc"], batches.SelectMany(x => x.Skip(5)));
        }

        [Fact]
        public void NotAsciiFoldersAreListedFromAbove()
        {
            var args = Assert.Single(SvnRevertCommand.GetHiddenArguments(["a/\u043f/b", "a/c"]));
            Assert.Equal(["a", "a/c"], args.Skip(args.IndexOf("--") + 1));

            args = Assert.Single(SvnRevertCommand.GetHiddenArguments(["\u043f", "a"]));
            Assert.Equal(["."], args.Skip(args.IndexOf("--") + 1));
        }

        [Fact]
        public async Task DialogShowsBeforeItReverts()
        {
            var repository = await Open();
            var popup = new SvnRevert(repository, [new() { Path = "a.txt", Item = "modified" }]);
            await popup.Checking;

            Assert.Equal(["a.txt: the changes will be lost"], popup.Rows);
            Assert.False(popup.HasBlocked);
            Assert.Empty(_events);

            Assert.True(await popup.Sure());
            Assert.Equal(["bin a.txt", "svn a.txt"], _events);
        }
    }
}
