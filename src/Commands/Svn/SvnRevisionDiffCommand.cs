using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    /// <summary>
    ///     The second source of `SvnDiffCommand`: a file or a folder of a past revision, read from the server.
    ///     Raw outputs are cached, so whatever is shown twice is asked for once.
    /// </summary>
    public static partial class SvnDiffCommand
    {
        public static List<string> GetRevisionDiffArguments(string repositoryRoot, Models.SvnRevisionChange change, int contextLines, bool ignoreWhitespace, bool ignoreCRAtEOL)
        {
            List<string> args = ["diff", "--internal-diff", "--non-interactive", "--ignore-properties"];

            // Without the kind the path may be a folder: its diff would contain all files inside.
            if (change.Kind.Length == 0)
                args.AddRange(["--depth", "empty"]);

            args.AddRange([
                "-c", change.Revision.ToString(CultureInfo.InvariantCulture),
                "-x", GetExtensions(contextLines, ignoreWhitespace, ignoreCRAtEOL),
                "--", GetRevisionUrl(repositoryRoot, change),
            ]);
            return args;
        }

        public static List<string> GetRevisionPropertiesArguments(string repositoryRoot, Models.SvnRevisionChange change)
        {
            List<string> args = ["diff", "--internal-diff", "--non-interactive", "--properties-only"];
            if (change.Kind == "dir")
                args.AddRange(["--depth", "empty"]);

            args.AddRange(["-c", change.Revision.ToString(CultureInfo.InvariantCulture), "--", GetRevisionUrl(repositoryRoot, change)]);
            return args;
        }

        /// <summary>
        ///     Failures are returned as a message to show in place of the diff. `cache` may be null;
        ///     nothing is cached without the repository UUID.
        /// </summary>
        public static async Task<Result> GetRevisionResultAsync(SvnRunner run, Models.SvnInfo repository, Models.SvnRevisionChange change, int contextLines, bool ignoreWhitespace, bool ignoreCRAtEOL, SvnCache cache, CancellationToken token)
        {
            async Task<byte[]> ReadAsync(List<string> args, string kind)
            {
                var key = cache == null || repository.RepositoryUUID.Length == 0
                    ? null
                    : SvnCache.GetKey(repository.RepositoryUUID, change.RepositoryPath, change.Revision.ToString(CultureInfo.InvariantCulture), kind);

                if (key != null && cache.Get(key) is { } cached)
                    return cached;

                // Throws when `svn` fails or is cancelled: only complete outputs are stored.
                var output = await run(args, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (key != null)
                    cache.Put(key, output);

                return output;
            }

            async Task<string> ReadPropertiesAsync()
            {
                var args = GetRevisionPropertiesArguments(repository.RepositoryRoot, change);
                return DecodeText(await ReadAsync(args, "properties").ConfigureAwait(false));
            }

            try
            {
                var isDeleted = change.Action == "D";
                var isNew = change.Action == "A" && change.CopyFromPath.Length == 0;
                var oldMode = isDeleted ? FileMode : 0;
                var newMode = isNew ? FileMode : 0;
                var source = change.CopyFromPath.Length == 0
                    ? null
                    : $"{(change.WorkTree == Models.ChangeState.Renamed ? "Moved" : "Copied")} from /{change.CopyFromPath}@{change.CopyFromRevision}";

                if (change.Kind == "dir")
                {
                    var properties = isDeleted || change.PropertiesModified != false
                        ? await ReadPropertiesAsync().ConfigureAwait(false)
                        : null;
                    var text = source == null ? properties : properties == null ? source : $"{source}\n\n{properties}";
                    return Message($"Folder: {change.WorkTree.ToString().ToLowerInvariant()}", text);
                }

                // The server tells that the content is the same: no need to ask for the diff.
                if (!isDeleted && !isNew && change.TextModified == false)
                {
                    if (change.PropertiesModified == true && await ReadPropertiesAsync().ConfigureAwait(false) is { } changed)
                        return Message("Properties changed", source == null ? changed : $"{source}\n\n{changed}");

                    if (source != null)
                        return Message("No content changes", source);

                    return new(new Models.NoOrEOLChange(), 0, 0, GetHash([]));
                }

                var kind = $"diff {GetExtensions(contextLines, ignoreWhitespace, ignoreCRAtEOL)}";
                var args = GetRevisionDiffArguments(repository.RepositoryRoot, change, contextLines, ignoreWhitespace, ignoreCRAtEOL);
                var output = await ReadAsync(args, kind).ConfigureAwait(false);
                var parsed = SvnDiffParser.Parse(output);

                if (parsed.IsBinary || Array.IndexOf(output, (byte)0) >= 0)
                    return Binary(-1);

                if (parsed.TextDiff is { } diff)
                    return new(diff, diff.OldMode = oldMode, diff.NewMode = newMode, GetHash(output));

                if (isNew)
                    return new(new Models.EmptyFile(), oldMode, newMode, GetHash(output));

                return new(new Models.NoOrEOLChange(), oldMode, newMode, GetHash(output));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return Message("Cannot load diff", e.Message);
            }
        }

        private static string GetRevisionUrl(string repositoryRoot, Models.SvnRevisionChange change)
        {
            return Models.SvnUrl.Build(repositoryRoot, change.RepositoryPath, change.Revision.ToString(CultureInfo.InvariantCulture));
        }
    }
}
