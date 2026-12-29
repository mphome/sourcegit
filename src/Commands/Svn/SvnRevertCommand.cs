using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SourceGit.Commands
{
    /// <summary>`svn revert` of single entries, and the status of what deleted folders hide.</summary>
    public static class SvnRevertCommand
    {
        /// <summary>One list of arguments per run of `svn`. The order of the paths is kept.</summary>
        public static List<List<string>> GetArguments(IReadOnlyList<string> paths, int maxLength = SvnChangelistCommand.MaxArgumentsLength)
        {
            return SvnChangelistCommand.Split(["revert", "--depth", "empty", "--non-interactive", "--"], paths, maxLength);
        }

        /// <summary>For paths which do not go on the command line, see `SvnCommitCommand.NeedsTargetsFile`.</summary>
        public static List<string> GetTargetsArguments(string targetsFile)
        {
            return ["revert", "--depth", "empty", "--non-interactive", "--targets", targetsFile];
        }

        /// <summary>
        ///     `status --verbose` of the folders. It takes no targets file, so for a path which is not ASCII the nearest
        ///     ASCII folder above it is listed, or the whole working copy.
        /// </summary>
        public static List<List<string>> GetHiddenArguments(IReadOnlyList<string> paths, int maxLength = SvnChangelistCommand.MaxArgumentsLength)
        {
            var targets = paths.Select(GetAsciiPath).Distinct(StringComparer.Ordinal).ToList();
            if (targets.Contains("."))
                targets = ["."];

            return SvnChangelistCommand.Split(["status", "--xml", "--verbose", "--non-interactive", "--ignore-externals", "--"], targets, maxLength);
        }

        private static string GetAsciiPath(string path)
        {
            while (!Ascii.IsValid(path))
            {
                var sep = path.LastIndexOf('/');
                path = sep < 0 ? "." : path.Substring(0, sep);
            }

            return path;
        }
    }
}
