using System;

namespace SourceGit.Models
{
    public class SvnInfo
    {
        public string Url { get; set; } = "";
        public string RelativeUrl { get; set; } = "";
        public string RepositoryRoot { get; set; } = "";
        public string RepositoryUUID { get; set; } = "";
        public string Revision { get; set; } = "";

        /// <summary>
        ///     Branch name for lists: `relative-url` without `^/` and `branches/`. Empty at the repository root.
        /// </summary>
        public string BranchName
        {
            get
            {
                var name = RelativeUrl.StartsWith("^/", StringComparison.Ordinal) ? RelativeUrl.Substring(2) : RelativeUrl;
                if (name.StartsWith("branches/", StringComparison.Ordinal))
                    name = name.Substring("branches/".Length);

                return Uri.UnescapeDataString(name);
            }
        }
    }
}
