using System;

namespace SourceGit.Models
{
    /// <summary>One entry of `svn list`. Author, date and revision are of its last change.</summary>
    public class SvnListEntry
    {
        public string Name { get; set; } = "";
        public bool IsDirectory { get; set; } = false;
        public long Size { get; set; } = 0;
        public long Revision { get; set; } = 0;
        public string Author { get; set; } = "";
        public DateTimeOffset Date { get; set; } = default;
    }
}
