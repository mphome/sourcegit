namespace SourceGit.Models
{
    public enum SvnCommitState
    {
        /// <summary>Another command runs, or the tab is closed: nothing was run.</summary>
        Busy,

        /// <summary>The status is not the one which was shown: nothing was committed.</summary>
        Changed,

        Failed,
        Committed,
    }

    /// <summary>How `Commit` of the commit window ended.</summary>
    public record SvnCommitResult(SvnCommitState State)
    {
        /// <summary>The fresh status of `Changed`.</summary>
        public SvnStatus Status { get; init; } = null;

        /// <summary>The new revision, 0 when `svn` did not tell it.</summary>
        public long Revision { get; init; } = 0;

        public string Warning { get; init; } = "";
        public string Error { get; init; } = "";
        public string Command { get; init; } = null;
    }
}
