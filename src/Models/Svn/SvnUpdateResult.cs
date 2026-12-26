using System.Collections.Generic;

namespace SourceGit.Models
{
    public enum SvnUpdateState
    {
        /// <summary>Another command runs, or the tab is closed: nothing was done.</summary>
        Busy,

        /// <summary>The working copy has conflicts: `svn update` was not run.</summary>
        Refused,
        Failed,

        /// <summary>`svn update` finished, `Conflicts` tells whether it brought some.</summary>
        Updated,
    }

    /// <summary>The revisions are those of the root of the working copy, empty when unknown.</summary>
    public record SvnUpdateResult(SvnUpdateState State)
    {
        public string OldRevision { get; init; } = "";
        public string NewRevision { get; init; } = "";
        public List<SvnConflict> Conflicts { get; init; } = [];
        public string Error { get; init; } = "";

        /// <summary>The failed command, or null.</summary>
        public string Command { get; init; } = null;
    }
}
