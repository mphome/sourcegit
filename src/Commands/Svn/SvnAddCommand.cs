using System.Collections.Generic;

namespace SourceGit.Commands
{
    /// <summary>`svn add`, without `--force` and `--parents`. The content on disk is not touched.</summary>
    public static class SvnAddCommand
    {
        private static readonly string[] FileHead = ["add", "--depth", "empty", "--non-interactive", "--"];

        /// <summary>One list of arguments per run of `svn`. A rejected file stops the run it is in.</summary>
        public static List<List<string>> GetFileArguments(IReadOnlyList<string> paths, int maxLength = SvnChangelistCommand.MaxArgumentsLength)
        {
            return SvnChangelistCommand.Split(FileHead, paths, maxLength);
        }

        /// <summary>One folder per run: after a failure inside it the folder may be added already.</summary>
        public static List<string> GetFolderArguments(string path, bool withContents)
        {
            return ["add", "--depth", withContents ? "infinity" : "empty", "--non-interactive", "--", SvnCommand.EscapePath(path)];
        }
    }
}
