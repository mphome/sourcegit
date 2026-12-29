using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace SourceGit.Models
{
    /// <summary>What lies on disk in folders which are going to be added.</summary>
    public record SvnFolderScan(int Files, bool IsTruncated, bool HasMetadata, bool HasLink = false, bool HasLongPath = false)
    {
        public const int MaxFiles = 10_000;

        /// <summary>
        ///     Counts the files, hidden ones too: the defaults of the enumeration would skip `.git`. Links and
        ///     junctions are not entered and not counted. `HasLink` tells that there is one inside, only on Windows,
        ///     see `SvnLink`. `HasLongPath` tells that a path inside is too long for
        ///     the Recycle Bin. A folder which cannot be read is not an error. `HasMetadata` tells that one of
        ///     the folders, or an entry inside, is `.git` or `.svn`: `svn add` would take it as any other content.
        /// </summary>
        public static SvnFolderScan Run(IEnumerable<string> folders, CancellationToken token, int maxFiles = MaxFiles)
        {
            var options = new EnumerationOptions() { AttributesToSkip = 0, IgnoreInaccessible = true };
            var files = 0;
            var hasMetadata = false;
            var hasLink = false;
            var hasLongPath = false;

            // By levels: a `.git` near the top is seen before the limit.
            var pending = new Queue<DirectoryInfo>();
            foreach (var folder in folders)
            {
                var info = new DirectoryInfo(folder);
                hasMetadata |= IsMetadata(info.Name);
                pending.Enqueue(info);
            }

            while (pending.Count > 0)
            {
                var folder = pending.Dequeue();
                try
                {
                    // A selected link is refused by `svn add` of the application: nothing of it is looked at.
                    if (SvnLink.IsLink(folder))
                        continue;

                    foreach (var entry in folder.EnumerateFileSystemInfos("*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        hasLongPath |= entry.FullName.Length >= Native.SvnRecycleBin.MaxPath;
                        if (SvnLink.IsLink(entry))
                        {
                            hasLink |= OperatingSystem.IsWindows();
                            continue;
                        }

                        if (entry is DirectoryInfo child)
                        {
                            hasMetadata |= IsMetadata(child.Name);
                            pending.Enqueue(child);
                        }
                        else
                        {
                            // A worktree or a submodule of Git has a file `.git`.
                            hasMetadata |= IsMetadata(entry.Name);
                            if (++files > maxFiles)
                                return new SvnFolderScan(maxFiles, true, hasMetadata, hasLink, hasLongPath);
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // Removed meanwhile or closed to us.
                }
            }

            return new SvnFolderScan(files, false, hasMetadata, hasLink, hasLongPath);
        }

        private static bool IsMetadata(string name)
        {
            return name is ".git" or ".svn";
        }
    }
}
