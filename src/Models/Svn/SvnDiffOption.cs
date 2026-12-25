namespace SourceGit.Models
{
    /// <summary>Marks a diff as coming from SVN. Upstream views and view models check for this type.</summary>
    public class SvnDiffOption(SvnChange change) : DiffOption(change, true)
    {
        public SvnChange Change { get; } = change;
    }
}
