using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    /// <summary>What to show for one entry of `svn status`, and how to get it. Read-only.</summary>
    public static partial class SvnDiffCommand
    {
        /// <summary>
        ///     `Content` is a `TextDiff`, `EmptyFile`, `NoOrEOLChange` or `SvnDiffMessage`.
        ///     `Hash` changes when anything shown changes.
        /// </summary>
        public record Result(object Content, int OldMode, int NewMode, string Hash);

        public const long MaxFileSize = 5 * 1024 * 1024;
        private const int MaxListedFiles = 200;
        private const int FileMode = 100644;

        public static List<string> GetDiffArguments(string path, int contextLines, bool ignoreWhitespace, bool ignoreCRAtEOL)
        {
            var extensions = GetExtensions(contextLines, ignoreWhitespace, ignoreCRAtEOL);

            // `svn diff` takes a path with `@` as is, unlike `info` and `cat`.
            return ["diff", "--internal-diff", "--non-interactive", "--ignore-properties", "-x", extensions, "--", path];
        }

        /// <summary>The value of `-x`: all options are one argument.</summary>
        private static string GetExtensions(int contextLines, bool ignoreWhitespace, bool ignoreCRAtEOL)
        {
            var extensions = $"-U{contextLines}";
            if (ignoreWhitespace)
                extensions += " -b";
            if (ignoreCRAtEOL)
                extensions += " --ignore-eol-style";

            return extensions;
        }

        public static List<string> GetPropertiesArguments(string path, bool isDirectory)
        {
            List<string> args = ["diff", "--internal-diff", "--non-interactive", "--properties-only"];
            if (isDirectory)
                args.AddRange(["--depth", "empty"]);

            args.AddRange(["--", path]);
            return args;
        }

        public static List<string> GetBaseContentArguments(string path)
        {
            return ["cat", "--non-interactive", "-r", "BASE", "--", SvnCommand.EscapePath(path)];
        }

        /// <summary>Failures are returned as a message to show in place of the diff.</summary>
        public static async Task<Result> GetResultAsync(string root, Models.SvnChange change, int contextLines, bool ignoreWhitespace, bool ignoreCRAtEOL, CancellationToken token)
        {
            try
            {
                var fullPath = Path.Combine(root, change.Path);

                if (change.IsDirectory)
                    return await GetDirectoryAsync(root, fullPath, change, token).ConfigureAwait(false);

                if (change.Item == "unversioned")
                    return await GetUnversionedAsync(fullPath, token).ConfigureAwait(false);

                if (change.Item == "missing")
                    return await GetMissingAsync(root, change.Path, token).ConfigureAwait(false);

                if (File.Exists(fullPath) && await HasZeroByteAsync(fullPath, token).ConfigureAwait(false))
                    return Binary(new FileInfo(fullPath).Length);

                var args = GetDiffArguments(change.Path, contextLines, ignoreWhitespace, ignoreCRAtEOL);
                var output = await SvnCommand.RunAsync(root, args, token).ConfigureAwait(false);
                var parsed = SvnDiffParser.Parse(output);
                var size = File.Exists(fullPath) ? new FileInfo(fullPath).Length : -1;

                if (parsed.IsBinary || Array.IndexOf(output, (byte)0) >= 0)
                    return Binary(size);

                if (parsed.TextDiff is { } diff)
                {
                    // An added file with old lines is a copy or a move: it has both sides.
                    if (change.Item == "added" && diff.DeletedLines == 0 && diff.Lines.All(x => x.Type != Models.TextDiffLineType.Normal))
                        return new(diff, diff.OldMode = 0, diff.NewMode = FileMode, GetHash(output));

                    if (change.Item == "deleted")
                        return new(diff, diff.OldMode = FileMode, diff.NewMode = 0, GetHash(output));

                    return new(diff, 0, 0, GetHash(output));
                }

                var oldMode = change.Item == "deleted" ? FileMode : 0;
                var newMode = change.Item == "added" ? FileMode : 0;

                if (change.Item == "added" && size == 0)
                    return new(new Models.EmptyFile(), oldMode, newMode, GetHash(output));

                // An entry with unchanged content is listed because of its properties (or a conflict).
                if (change.Item == "normal")
                {
                    var properties = await GetPropertiesAsync(root, change.Path, false, token).ConfigureAwait(false);
                    if (properties != null)
                        return Message("Properties changed", properties);
                }

                return new(new Models.NoOrEOLChange(), oldMode, newMode, GetHash(output));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return Message("Cannot load diff", e.Message);
            }
        }

        private static async Task<Result> GetDirectoryAsync(string root, string fullPath, Models.SvnChange change, CancellationToken token)
        {
            if (change.Item != "unversioned")
            {
                var properties = await GetPropertiesAsync(root, change.Path, true, token).ConfigureAwait(false);
                return Message($"Folder: {change.StatusText}", properties);
            }

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };

            var files = Directory.EnumerateFiles(fullPath, "*", options)
                .Take(MaxListedFiles + 1)
                .Select(x => Path.GetRelativePath(fullPath, x).Replace('\\', '/'))
                .ToList();

            var hasMore = files.Count > MaxListedFiles;
            if (hasMore)
                files.RemoveAt(MaxListedFiles);

            files.Sort(Models.NumericSort.Compare);
            if (hasMore)
                files.Add($"… only the first {MaxListedFiles} files are listed");

            return Message($"Folder: {change.StatusText}", files.Count > 0 ? string.Join('\n', files) : null);
        }

        private static async Task<Result> GetUnversionedAsync(string fullPath, CancellationToken token)
        {
            var size = new FileInfo(fullPath).Length;
            if (size > MaxFileSize)
                return TooLarge(size);

            var content = await File.ReadAllBytesAsync(fullPath, token).ConfigureAwait(false);
            return FromContent(content, true);
        }

        private static async Task<Result> GetMissingAsync(string root, string path, CancellationToken token)
        {
            // The size of a missing file is known only from `cat`: the bytes over the limit are counted, not kept.
            var (content, size) = await SvnCommand.RunAsync(root, GetBaseContentArguments(path), MaxFileSize, token).ConfigureAwait(false);
            return content == null ? TooLarge(size) : FromContent(content, false);
        }

        private static Result FromContent(byte[] content, bool isAdded)
        {
            if (Array.IndexOf(content, (byte)0) >= 0)
                return Binary(content.LongLength, isAdded ? "Size on disk" : "Size in BASE");

            var oldMode = isAdded ? 0 : FileMode;
            var newMode = isAdded ? FileMode : 0;
            if (content.Length == 0)
                return new(new Models.EmptyFile(), oldMode, newMode, GetHash(content));

            var diff = SvnDiffParser.FromContent(content, isAdded);
            diff.OldMode = oldMode;
            diff.NewMode = newMode;
            return new(diff, oldMode, newMode, GetHash(content));
        }

        /// <summary>The property diff as text, or null when properties are unchanged.</summary>
        private static async Task<string> GetPropertiesAsync(string root, string path, bool isDirectory, CancellationToken token)
        {
            var output = await SvnCommand.RunAsync(root, GetPropertiesArguments(path, isDirectory), token).ConfigureAwait(false);
            return DecodeText(output);
        }

        private static string DecodeText(byte[] output)
        {
            var text = SvnDiffParser.DetectEncoding([output]).GetString(output).Replace("\r\n", "\n").Trim();
            return text.Length > 0 ? text : null;
        }

        private static async Task<bool> HasZeroByteAsync(string fullPath, CancellationToken token)
        {
            using var stream = new FileStream(fullPath, System.IO.FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            var buffer = new byte[64 * 1024];
            var total = 0L;
            while (total < MaxFileSize)
            {
                var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0)
                    break;

                if (Array.IndexOf(buffer, (byte)0, 0, read) >= 0)
                    return true;

                total += read;
            }

            return false;
        }

        private static Result Binary(long size, string label = "Size on disk")
        {
            return Message("Binary file", size < 0 ? null : $"{label}: {FormatSize(size)}");
        }

        private static Result TooLarge(long size)
        {
            return Message("File is too large to show", $"Size: {FormatSize(size)}");
        }

        private static string FormatSize(long size)
        {
            return $"{size:N0} bytes";
        }

        private static Result Message(string title, string text)
        {
            var hash = GetHash(Encoding.UTF8.GetBytes($"{title}\0{text}"));
            return new(new Models.SvnDiffMessage(title, text), 0, 0, hash);
        }

        private static string GetHash(byte[] data)
        {
            return Convert.ToHexString(SHA1.HashData(data));
        }
    }
}
