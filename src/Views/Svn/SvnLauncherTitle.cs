using Avalonia;

namespace SourceGit.Views
{
    /// <summary>The name of this fork in the title of the main window: the taskbar and Alt+Tab show it.</summary>
    public partial class Launcher
    {
        static Launcher()
        {
            // The binding of `Launcher.axaml` still gives the first part.
            TitleProperty.OverrideMetadata<Launcher>(new StyledPropertyMetadata<string>(
                coerce: static (_, title) => string.IsNullOrEmpty(title) ? AppName : $"{title} - {AppName}"));
        }

        private const string AppName = "SourceGitSvn";
    }
}
