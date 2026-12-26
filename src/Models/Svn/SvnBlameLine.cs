using System;

namespace SourceGit.Models
{
    /// <summary>One line of `svn blame`.</summary>
    public class SvnBlameLine
    {
        /// <summary>0 when the line is older than the blamed range.</summary>
        public long Revision { get; init; } = 0;

        public string Author { get; init; } = "";
        public DateTimeOffset Date { get; init; } = default;
    }
}
