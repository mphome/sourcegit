using System.Collections.Generic;

namespace SourceGit.Models
{
    public enum SvnResolveState
    {
        /// <summary>Another command runs, or the tab is closed: nothing was done.</summary>
        Busy,

        /// <summary>The conflict or its file is not what was shown: `svn resolve` was not run.</summary>
        Changed,
        Failed,

        /// <summary>The path has no conflict anymore. `Conflicts` may have new ones elsewhere.</summary>
        Resolved,
    }

    /// <summary>`Conflicts` are the ones of the working copy now, null when they could not be read.</summary>
    public record SvnResolveResult(SvnResolveState State)
    {
        public List<SvnConflictInfo> Conflicts { get; init; } = null;
        public string Error { get; init; } = "";

        /// <summary>The failed command, or null.</summary>
        public string Command { get; init; } = null;
    }
}
