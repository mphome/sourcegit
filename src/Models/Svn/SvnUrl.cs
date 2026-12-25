using System;
using System.Text;

namespace SourceGit.Models
{
    public static class SvnUrl
    {
        /// <summary>
        ///     URL of a path inside a repository. `repositoryRoot` is already encoded, as `svn info` returns it.
        ///     `path` is not encoded, as `svn log` returns it. Encoded URLs do not depend on the Windows code pages.
        /// </summary>
        public static string Build(string repositoryRoot, string path, string peg)
        {
            // Appended last: `@` of the path is encoded, so this one is the only peg separator.
            return $"{Encode(repositoryRoot, path)}@{peg}";
        }

        /// <summary>The URL without a peg revision, as given to the user.</summary>
        public static string Encode(string repositoryRoot, string path)
        {
            var builder = new StringBuilder(repositoryRoot.TrimEnd('/'));
            foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
                builder.Append('/').Append(Uri.EscapeDataString(segment));

            return builder.ToString();
        }
    }
}
