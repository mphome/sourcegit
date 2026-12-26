using System.Collections.Generic;
using System.Globalization;

namespace SourceGit.Commands
{
    public static class SvnCatCommand
    {
        /// <summary>Content of a file of a past revision. `path` is the one the file had in that revision.</summary>
        public static List<string> GetArguments(string repositoryRoot, string path, long revision)
        {
            var url = Models.SvnUrl.Build(repositoryRoot, path, revision.ToString(CultureInfo.InvariantCulture));
            return ["cat", "--non-interactive", "--", url];
        }
    }
}
