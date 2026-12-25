using System.IO;

namespace SourceGit.Models
{
    /// <summary>
    ///     Finds SVN working copies on disk without running `svn`, so it is safe to use on the UI thread.
    /// </summary>
    public static class SvnWorkingCopy
    {
        public static bool HasMetadata(string dir)
        {
            return File.Exists(Path.Combine(dir, ".svn", "wc.db"));
        }

        /// <summary>A folder which is opened as SVN: it has `.svn/wc.db` and no `.git`.</summary>
        public static bool IsRoot(string dir)
        {
            var git = Path.Combine(dir, ".git");
            return HasMetadata(dir) && !Directory.Exists(git) && !File.Exists(git);
        }

        /// <summary>
        ///     The nearest folder upwards which has `.svn/wc.db`, with `/` separators. Null when there is
        ///     none or that folder is a Git repository too.
        /// </summary>
        public static string FindRoot(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                return null;

            for (var dir = new DirectoryInfo(Path.GetFullPath(path)); dir != null; dir = dir.Parent)
            {
                if (HasMetadata(dir.FullName))
                    return IsRoot(dir.FullName) ? dir.FullName.Replace('\\', '/').TrimEnd('/') : null;
            }

            return null;
        }
    }
}
