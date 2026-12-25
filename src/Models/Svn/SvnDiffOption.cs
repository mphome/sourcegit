using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Models
{
    /// <summary>
    ///     Marks a diff as coming from SVN. Upstream views and view models check for this type.
    ///     It has one of two sources: a change of the working copy, or a file of a past revision.
    /// </summary>
    public class SvnDiffOption : DiffOption
    {
        /// <summary>Null for a file of a revision.</summary>
        public SvnChange Change { get; } = null;

        /// <summary>Null for a change of the working copy.</summary>
        public SvnRevisionChange RevisionChange { get; } = null;

        /// <summary>Cancelled when the file of a revision is not wanted anymore.</summary>
        public CancellationToken CancellationToken { get; } = CancellationToken.None;

        /// <summary>The previous file is still loading: its place must show the indicator at once.</summary>
        public bool ShowLoadingAtOnce { get; init; } = false;

        /// <summary>Set when the result is shown.</summary>
        public bool IsLoaded { get; set; } = false;

        public SvnDiffOption(SvnChange change) : base(change, true)
        {
            Change = change;
        }

        /// <summary>The revisions make the options of one path in different revisions differ.</summary>
        public SvnDiffOption(SvnRevisionChange change, SvnInfo repository, Commands.SvnCache cache, Commands.SvnRunner run, CancellationToken token)
            : base((change.Revision - 1).ToString(CultureInfo.InvariantCulture), change.Revision.ToString(CultureInfo.InvariantCulture), change)
        {
            RevisionChange = change;
            CancellationToken = token;
            _repository = repository;
            _cache = cache;
            _run = run;
        }

        public Task<Commands.SvnDiffCommand.Result> LoadAsync(string workingCopy, int contextLines, bool ignoreWhitespace, bool ignoreCRAtEOL, CancellationToken token)
        {
            return RevisionChange == null
                ? Commands.SvnDiffCommand.GetResultAsync(workingCopy, Change, contextLines, ignoreWhitespace, ignoreCRAtEOL, token)
                : Commands.SvnDiffCommand.GetRevisionResultAsync(_run, _repository, RevisionChange, contextLines, ignoreWhitespace, ignoreCRAtEOL, _cache, token);
        }

        private readonly SvnInfo _repository = null;
        private readonly Commands.SvnCache _cache = null;
        private readonly Commands.SvnRunner _run = null;
    }
}
