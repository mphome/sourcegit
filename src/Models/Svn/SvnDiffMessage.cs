namespace SourceGit.Models
{
    /// <summary>Shown in place of a text diff: a heading and an optional text.</summary>
    public class SvnDiffMessage(string title, string text = null)
    {
        public string Title { get; } = title;
        public string Text { get; } = text;
    }

    /// <summary>Shown in place of the diff while the server is asked.</summary>
    public class SvnDiffLoading
    {
    }
}
