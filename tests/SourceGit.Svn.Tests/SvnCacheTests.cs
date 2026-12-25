using System;
using System.IO;
using System.Linq;
using System.Text;

using SourceGit.Commands;
using Xunit;

namespace SourceGit.Svn.Tests
{
    public sealed class SvnCacheTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("svn-cache-test").FullName;

        public void Dispose()
        {
            Directory.Delete(_folder, true);
        }

        private static string Key(string path, string revision = "5")
        {
            return SvnCache.GetKey("11111111-2222-3333-4444-555555555555", path, revision, "diff");
        }

        [Fact]
        public void WriteAndRead()
        {
            var cache = new SvnCache(Path.Combine(_folder, "svn"));
            cache.Put(Key("trunk/a.txt"), [1, 2, 3]);
            cache.Put(Key("trunk/a.txt"), [4]);

            Assert.Equal([4], cache.Get(Key("/trunk/a.txt")));
            Assert.Null(cache.Get(Key("trunk/a.txt", "6")));
        }

        [Fact]
        public void DamagedFileIsRemoved()
        {
            var cache = new SvnCache(_folder);
            cache.Put(Key("a"), [1, 2, 3]);
            var file = Assert.Single(Directory.GetFiles(_folder));
            File.WriteAllBytes(file, File.ReadAllBytes(file)[..^1]);

            Assert.Null(cache.Get(Key("a")));
            Assert.False(File.Exists(file));
        }

        [Fact]
        public void OldestAreRemovedOverTheLimit()
        {
            // Each file takes 32 bytes of hash and 100 bytes of content.
            var cache = new SvnCache(_folder, 300);
            cache.Put(Key("a"), new byte[100]);
            var first = Assert.Single(Directory.GetFiles(_folder));
            cache.Put(Key("b"), new byte[100]);
            File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddDays(-2));
            foreach (var other in Directory.GetFiles(_folder).Where(x => x != first))
                File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-1));

            // A read makes `a` recently used, so `b` goes.
            Assert.NotNull(cache.Get(Key("a")));
            cache.Put(Key("c"), new byte[100]);

            Assert.NotNull(cache.Get(Key("a")));
            Assert.Null(cache.Get(Key("b")));
            Assert.NotNull(cache.Get(Key("c")));
        }

        [Fact]
        public void UnavailableFolderIsNotAnError()
        {
            var file = Path.Combine(_folder, "occupied");
            File.WriteAllText(file, "");
            var cache = new SvnCache(file);

            cache.Put(Key("a"), [1]);

            Assert.Null(cache.Get(Key("a")));
        }

        private static byte[] History(params (int Revision, string Message)[] entries)
        {
            var xml = string.Concat(entries.Select(x => $"<logentry revision=\"{x.Revision}\"><msg>{x.Message}</msg></logentry>"));
            return Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><log>{xml}</log>");
        }

        private static (int, string)[] Read(byte[] history)
        {
            return SvnLogCommand.Parse(history).Select(x => ((int)x.Revision, x.Message)).ToArray();
        }

        [Fact]
        public void OlderEntriesComeFromCache()
        {
            var merged = SvnCache.MergeHistory(
                History((9, "new"), (7, "fixed message\nsecond line")),
                History((7, "old message"), (4, "four"), (2, "two")));

            Assert.Equal([(9, "new"), (7, "fixed message\nsecond line"), (4, "four"), (2, "two")], Read(merged));
        }

        [Fact]
        public void WithoutCommonRevisionCacheIsReplaced()
        {
            var fresh = History((20, "recreated"), (18, "branch"));

            Assert.Equal(Read(fresh), Read(SvnCache.MergeHistory(fresh, History((12, "deleted"), (4, "four")))));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("<log>")]
        public void WithoutCacheThePageRemains(string saved)
        {
            var fresh = History((3, "c"));

            var merged = SvnCache.MergeHistory(fresh, saved == null ? null : Encoding.UTF8.GetBytes(saved));

            Assert.Equal(Read(fresh), Read(merged));
        }

        [Fact]
        public void NextPageIsAppended()
        {
            var history = SvnCache.AppendHistory(History((9, "i"), (7, "g")), History((6, "f"), (2, "b")));

            Assert.Equal([(9, "i"), (7, "g"), (6, "f"), (2, "b")], Read(history));
        }
    }
}
