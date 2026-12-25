using Avalonia.Controls;
using Avalonia.Input;

namespace SourceGit.Views
{
    public partial class SvnDashboard : UserControl
    {
        public SvnDashboard()
        {
            InitializeComponent();
        }

        private void OnWorkingCopyDoubleTapped(object sender, TappedEventArgs e)
        {
            if (sender is Control { DataContext: ViewModels.SvnWorkingCopyItem { IsCurrent: false } item })
                App.GetLauncher().OpenSvnWorkingCopy(item.FullPath);

            e.Handled = true;
        }
    }
}
