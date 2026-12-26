using System.Collections.Generic;

namespace SourceGit.Models
{
    /// <summary>
    ///     The result of `svn status`. `Unchanged` are the files of changelists which have no changes: they are not
    ///     listed or counted as changes.
    /// </summary>
    public record SvnStatus(List<SvnChange> Changes, List<SvnChange> Unchanged);

    /// <summary>
    ///     One entry of `svn status`. The state shared with the display controls is kept in `WorkTree`,
    ///     the exact SVN status is kept here.
    /// </summary>
    public class SvnChange : Change
    {
        /// <summary>Value of `wc-status/@item`.</summary>
        public string Item { get; set; } = "";

        /// <summary>Changelist name, or null when the entry belongs to none.</summary>
        public string Changelist { get; set; } = null;

        /// <summary>Value of `wc-status/@props`.</summary>
        public string Props { get; set; } = "";

        /// <summary>Value of `wc-status/@revision`, or empty: an update changes it.</summary>
        public string Revision { get; set; } = "";

        /// <summary>Added with history: a copy, a move, or a part of one of them.</summary>
        public bool IsCopied { get; set; } = false;

        public bool IsDirectory { get; set; } = false;
        public bool IsTreeConflicted { get; set; } = false;

        /// <summary>Destination of a moved source, or empty.</summary>
        public string MovedTo { get; set; } = "";

        /// <summary>Source of a moved destination, or empty.</summary>
        public string MovedFrom { get; set; } = "";

        /// <summary>Exact SVN status shown to the user.</summary>
        public string StatusText { get; set; } = "";

        public bool IsStructural => IsTreeConflicted || Item is "added" or "deleted" or "replaced" or "missing";
    }
}
