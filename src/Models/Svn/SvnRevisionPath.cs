using System;
using System.Collections.Generic;

namespace SourceGit.Models
{
    public static class SvnRevisionPath
    {
        /// <summary>
        ///     The path which `path` had in `revision`: a branch may have been copied or renamed later.
        ///     `history` is the loaded history of `path`, newest first; its entries newer than `revision` tell
        ///     where the path, or a parent of it, was copied from. No request to the server.
        /// </summary>
        public static string Find(string path, IEnumerable<SvnRevision> history, long revision)
        {
            foreach (var entry in history)
            {
                if (entry.Revision <= revision)
                    break;

                if (FindCopy(entry.Changes, path) is { } copy)
                    path = copy.CopyFromPath + path.Substring(copy.RepositoryPath.Length);
            }

            return path;
        }

        /// <summary>
        ///     The change which copied `path` or a parent of it, or null. The deepest one tells the most precise source.
        /// </summary>
        public static SvnRevisionChange FindCopy(IEnumerable<SvnRevisionChange> changes, string path)
        {
            SvnRevisionChange copy = null;
            foreach (var change in changes)
            {
                if (change.CopyFromPath.Length > 0 &&
                    IsSameOrParent(change.RepositoryPath, path) &&
                    (copy == null || change.RepositoryPath.Length > copy.RepositoryPath.Length))
                    copy = change;
            }

            return copy;
        }

        private static bool IsSameOrParent(string parent, string path)
        {
            return parent.Length > 0 &&
                path.StartsWith(parent, StringComparison.Ordinal) &&
                (path.Length == parent.Length || path[parent.Length] == '/');
        }
    }
}
