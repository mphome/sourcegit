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

        /// <summary>`relative-url` as shown to the user, without percent-encoding.</summary>
        public string Branch => Uri.UnescapeDataString(RelativeUrl);

        /// <summary>
        ///     Branch name for lists: `relative-url` without `^/` and `branches/`. Empty at the repository root.
        /// </summary>
        public string BranchName
        {
            get
            {
                var name = Branch.StartsWith("^/", StringComparison.Ordinal) ? Branch.Substring(2) : Branch;
                if (name.StartsWith("branches/", StringComparison.Ordinal))
                    name = name.Substring("branches/".Length);

                return name;
            }
        }
    }
}
