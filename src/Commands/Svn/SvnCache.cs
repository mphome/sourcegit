using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace SourceGit.Commands
{
    /// <summary>
    ///     Outputs of `svn` about past revisions, kept on disk. A failing cache never fails the caller:
    ///     the data is then read from the server again.
    ///     A file is the SHA-256 of the content followed by the content, so a damaged one is detected.
    /// </summary>
    public class SvnCache
    {
        private const string Extension = ".cache";
        private const int HashSize = 32;

        public SvnCache(string folder, long maxSize = 512L * 1024 * 1024)
        {
            _folder = folder;
            _maxSize = maxSize;
        }

        /// <summary>
        ///     Keys use the repository UUID and the path inside the repository, not URLs: one repository may have
        ///     several addresses. `revision` is empty for a history, `kind` separates the outputs of one path.
        /// </summary>
        public static string GetKey(string repositoryUUID, string path, string revision, string kind)
        {
            return string.Join('\n', repositoryUUID, path.Trim('/'), revision, kind);
        }

        /// <summary>Null when the key is not cached.</summary>
        public byte[] Get(string key)
        {
            try
            {
                var file = GetFile(key);
                if (!File.Exists(file))
                    return null;

                byte[] data;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    using var memory = new MemoryStream();
                    stream.CopyTo(memory);
                    data = memory.ToArray();
                }

                if (data.Length < HashSize || !SHA256.HashData(data.AsSpan(HashSize)).AsSpan().SequenceEqual(data.AsSpan(0, HashSize)))
                {
                    File.Delete(file);
                    return null;
                }

                // The oldest written time is removed first, so a read counts as a use.
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
                return data[HashSize..];
            }
            catch (Exception e) when (IsDiskError(e))
            {
                return null;
            }
        }

        public void Put(string key, byte[] content)
        {
            string temp = null;
            try
            {
                Directory.CreateDirectory(_folder);
                temp = Path.Combine(_folder, $"{Guid.NewGuid():N}.tmp");
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    stream.Write(SHA256.HashData(content));
                    stream.Write(content);
                }

                File.Move(temp, GetFile(key), true);
                Trim();
            }
            catch (Exception e) when (IsDiskError(e))
            {
                // Not cached.
            }
            finally
            {
                try
                {
                    if (temp != null && File.Exists(temp))
                        File.Delete(temp);
                }
                catch (Exception e) when (IsDiskError(e))
                {
                    // Left for the user to delete with the folder.
                }
            }
        }

        /// <summary>
        ///     The history to show after a fresh first page: entries older than the last fresh one come from `saved`,
        ///     if `saved` contains that revision. Otherwise `saved` belongs to another history (a deleted and
        ///     recreated branch) or has a gap, and only the fresh page remains. All are `svn log --xml` documents.
        /// </summary>
        public static byte[] MergeHistory(byte[] fresh, byte[] saved)
        {
            var older = TryLoad(saved);
            if (older == null)
                return fresh;

            var page = SvnXml.Load(fresh, "log", "log");
            var last = page.Elements("logentry").LastOrDefault();
            if (last == null)
                return fresh;

            var lastRevision = GetRevision(last);
            if (older.Elements("logentry").All(x => GetRevision(x) != lastRevision))
                return fresh;

            page.Add(older.Elements("logentry").Where(x => GetRevision(x) < lastRevision));
            return Save(page);
        }

        /// <summary>The shown history followed by its next page.</summary>
        public static byte[] AppendHistory(byte[] shown, byte[] page)
        {
            var history = SvnXml.Load(shown, "log", "log");
            var last = history.Elements("logentry").LastOrDefault();
            var lastRevision = last == null ? long.MaxValue : GetRevision(last);

            history.Add(SvnXml.Load(page, "log", "log").Elements("logentry").Where(x => GetRevision(x) < lastRevision));
            return Save(history);
        }

        private string GetFile(string key)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            return Path.Combine(_folder, hash + Extension);
        }

        private void Trim()
        {
            var files = new DirectoryInfo(_folder).GetFiles("*" + Extension);
            var size = files.Sum(x => x.Length);
            if (size <= _maxSize)
                return;

            foreach (var file in files.OrderBy(x => x.LastWriteTimeUtc))
            {
                var length = file.Length;
                file.Delete();
                size -= length;
                if (size <= _maxSize)
                    break;
            }
        }

        private static bool IsDiskError(Exception e)
        {
            return e is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException;
        }

        private static XElement TryLoad(byte[] history)
        {
            if (history == null)
                return null;

            try
            {
                return SvnXml.Load(history, "log", "log");
            }
            catch (SvnException)
            {
                return null;
            }
        }

        private static long GetRevision(XElement entry)
        {
            return SvnXml.Number((string)entry.Attribute("revision"));
        }

        private static byte[] Save(XElement root)
        {
            using var stream = new MemoryStream();
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) }))
                root.Save(writer);

            return stream.ToArray();
        }

        private readonly string _folder;
        private readonly long _maxSize;
    }
}
