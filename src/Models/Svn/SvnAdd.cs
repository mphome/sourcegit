using System;
using System.Collections.Generic;

namespace SourceGit.Models
{
    /// <summary>Rules of `svn add`.</summary>
    public static class SvnAdd
    {
        public const int MaxShownErrors = 5;

        public static bool CanAdd(SvnChange change)
        {
            return change.Item == "unversioned" && !change.IsTreeConflicted;
        }

        /// <summary>Whether `path` is one of `files` or lies inside one of `folders`.</summary>
        public static bool IsCovered(string path, HashSet<string> files, IReadOnlyList<string> folders)
        {
            if (files.Contains(path))
                return true;

            foreach (var folder in folders)
            {
                if (path.Length > folder.Length && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>The first errors and the number of the others: a big selection may give thousands.</summary>
        public static string JoinErrors(IReadOnlyList<string> errors)
        {
            var shown = new List<string>();
            for (var i = 0; i < errors.Count && i < MaxShownErrors; i++)
                shown.Add(errors[i]);

            if (errors.Count > MaxShownErrors)
                shown.Add($"... and {errors.Count - MaxShownErrors} more errors");

            return string.Join('\n', shown);
        }
    }
}
