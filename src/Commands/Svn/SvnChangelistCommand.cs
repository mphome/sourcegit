using System.Collections.Generic;

namespace SourceGit.Commands
{
    /// <summary>`svn changelist`: changes only which changelist a file belongs to, not its content.</summary>
    public static class SvnChangelistCommand
    {
        /// <summary>A command line of Windows holds 32767 characters, the executable included.</summary>
        public const int MaxArgumentsLength = 30000;

        /// <summary>
        ///     Moves the files into a changelist, one list of arguments per run of `svn`. The name is not a path: it
        ///     comes after `--`, so a leading `-` is allowed, and it is not escaped.
        /// </summary>
        public static List<List<string>> GetAssignArguments(string name, IReadOnlyList<string> paths, int maxLength = MaxArgumentsLength)
        {
            return Split(["changelist", "--non-interactive", "--", name], paths, maxLength);
        }

        public static List<List<string>> GetRemoveArguments(IReadOnlyList<string> paths, int maxLength = MaxArgumentsLength)
        {
            return Split(["changelist", "--remove", "--non-interactive", "--"], paths, maxLength);
        }

        /// <summary>
        ///     Appends the paths, escaped, to copies of `head`: as many to each as its command line holds. Also for
        ///     other commands which take many paths.
        /// </summary>
        public static List<List<string>> Split(string[] head, IReadOnlyList<string> paths, int maxLength = MaxArgumentsLength)
        {
            var batches = new List<List<string>>();
            List<string> batch = null;
            var length = 0;

            foreach (var path in paths)
            {
                var target = SvnCommand.EscapePath(path);
                if (batch == null || length + GetLength(target) > maxLength)
                {
                    batch = [.. head];
                    batches.Add(batch);
                    length = 0;
                    foreach (var arg in head)
                        length += GetLength(arg);
                }

                batch.Add(target);
                length += GetLength(target);
            }

            return batches;
        }

        /// <summary>With the space and the quotes around it.</summary>
        private static int GetLength(string arg)
        {
            return arg.Length + 3;
        }
    }
}
