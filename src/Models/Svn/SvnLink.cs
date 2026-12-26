using System;
using System.IO;

namespace SourceGit.Models
{
    /// <summary>
    ///     Symbolic links and junctions. Recognized by their target: the `ReparsePoint` attribute is also set on
    ///     ordinary files, e.g. of OneDrive. Reads the disk: not for the UI thread.
    /// </summary>
    public static class SvnLink
    {
        public static bool IsLink(FileSystemInfo entry)
        {
            try
            {
                // Only an entry with the attribute can have a target; asking each file of a big folder is slow.
                return entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget != null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        ///     Whether `svn add` of `path` must be refused. Only on Windows: a junction becomes obstructed there, on
        ///     other systems SVN keeps a symbolic link as a link.
        /// </summary>
        public static bool IsRejected(string path)
        {
            if (!OperatingSystem.IsWindows())
                return false;

            FileSystemInfo entry = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return entry.Exists && IsLink(entry);
        }
    }
}
