using System;
using System.Collections.Generic;

namespace SourceGit.Models
{
    /// <summary>One `entry` of `svn info` of a path of a working copy.</summary>
    public class SvnNodeInfo
    {
        public string Url { get; set; } = "";
        public string RepositoryRoot { get; set; } = "";
        public string RepositoryUUID { get; set; } = "";
        public string WorkingCopyRoot { get; set; } = "";

        /// <summary>`normal`, `add`, `delete` or `replace`.</summary>
        public string Schedule { get; set; } = "";

        /// <summary>0 when the node has none, e.g. an added one.</summary>
        public long Revision { get; set; } = 0;

        public string CopyFromUrl { get; set; } = "";
        public long CopyFromRevision { get; set; } = 0;
    }

    /// <summary>Where the history of a file of a working copy is read.</summary>
    public class SvnFileAddress
    {
        public string RepositoryRoot { get; init; } = "";
        public string RepositoryUUID { get; init; } = "";

        /// <summary>Path inside the repository, not encoded, without slashes around.</summary>
        public string Path { get; init; } = "";

        public long Revision { get; init; } = 0;

        /// <summary>
        ///     `nodes` are the file and then its folders up to the root of the working copy, the nearest first.
        ///     Null when the file has no history yet.
        /// </summary>
        public static SvnFileAddress Find(IReadOnlyList<SvnNodeInfo> nodes)
        {
            var file = nodes[0];
            var source = file.CopyFromUrl.Length > 0 ? 0 : -1;

            if (source < 0 && file.Schedule == "add")
                return null;

            for (var i = 1; source < 0 && i < nodes.Count; i++)
            {
                // A folder of another working copy, e.g. around an external, tells nothing about the file.
                if (nodes[i].CopyFromUrl.Length > 0 && nodes[i].WorkingCopyRoot == file.WorkingCopyRoot)
                    source = i;
            }

            if (source < 0)
                return Create(file, GetPath(file.RepositoryRoot, file.Url), file.Revision);

            // The rest of the path below the copied folder.
            var folder = nodes[source];
            var rest = file.Url.Substring(folder.Url.Length);
            return Create(file, GetPath(file.RepositoryRoot, folder.CopyFromUrl + rest), folder.CopyFromRevision);
        }

        private static string GetPath(string repositoryRoot, string url)
        {
            return Uri.UnescapeDataString(url.Substring(repositoryRoot.TrimEnd('/').Length)).Trim('/');
        }

        private static SvnFileAddress Create(SvnNodeInfo file, string path, long revision)
        {
            return new SvnFileAddress
            {
                RepositoryRoot = file.RepositoryRoot,
                RepositoryUUID = file.RepositoryUUID,
                Path = path,
                Revision = revision,
            };
        }
    }
}
