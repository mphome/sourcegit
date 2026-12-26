using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace SourceGit.Models
{
    /// <summary>A run of `svn` as a line which can be pasted into PowerShell.</summary>
    public static partial class SvnCommandText
    {
        /// <summary>`maxPaths` limits the arguments after `--`, the others are only counted.</summary>
        public static string Format(IReadOnlyList<string> args, int maxPaths = int.MaxValue)
        {
            var builder = new StringBuilder("svn");
            var paths = -1;
            for (var i = 0; i < args.Count; i++)
            {
                if (paths >= maxPaths)
                {
                    builder.Append(" ... and ").Append(args.Count - i).Append(" more");
                    break;
                }

                builder.Append(' ').Append(Quote(args[i]));
                if (paths >= 0)
                    paths++;
                else if (args[i] == "--")
                    paths = 0;
            }

            return builder.ToString();
        }

        /// <summary>
        ///     Everything which may mean something to PowerShell is put into single quotes. Typographic quotes end such
        ///     a string too, so all of them are doubled.
        /// </summary>
        public static string Quote(string arg)
        {
            if (Bare().IsMatch(arg))
                return arg;

            var builder = new StringBuilder("'");
            foreach (var c in arg)
            {
                builder.Append(c);
                if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
                    builder.Append(c);
            }

            return builder.Append('\'').ToString();
        }

        /// <summary>
        ///     Options and plain names. A value like `-name.txt` is not bare: PowerShell splits it at the dot. So is
        ///     one which starts with a digit: it may be read as a number.
        /// </summary>
        [GeneratedRegex(@"^(--|--?[A-Za-z][A-Za-z-]*|[A-Za-z_][A-Za-z0-9_./\\-]*)\z")]
        private static partial Regex Bare();
    }
}
