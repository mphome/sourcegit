using Avalonia.Input;

namespace SourceGit.Views
{
    /// <summary>Hotkeys of an SVN tab, the same keys as for a Git one. `Launcher.axaml.cs` only calls into this file.</summary>
    public partial class Launcher
    {
        /// <summary>The caller has already checked that the command key is pressed.</summary>
        private static bool HandleSvnHotkey(ViewModels.Launcher vm, KeyEventArgs e)
        {
            if (vm.ActivePage.Data is not ViewModels.SvnRepository svn)
                return false;

            switch (e.Key)
            {
                case Key.D1 or Key.NumPad1:
                    svn.SelectedViewIndex = 0;
                    break;
                case Key.D2 or Key.NumPad2:
                    svn.SelectedViewIndex = 1;
                    break;
                case Key.E:
                    svn.OpenInFileManager();
                    break;
                default:
                    return false;
            }

            e.Handled = true;
            return true;
        }
    }
}
