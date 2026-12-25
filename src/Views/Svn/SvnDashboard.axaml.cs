using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace SourceGit.Views
{
    public partial class SvnDashboard : UserControl
    {
        public SvnDashboard()
        {
            InitializeComponent();
        }

        private void OnWorkingCopySelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Ctrl+Click unselects the row, but one row of the sidebar is always selected.
            if (sender is ListBox { SelectedItem: null } list && DataContext is ViewModels.SvnRepository vm)
                Dispatcher.UIThread.Post(() => list.SelectedItem = vm.SelectedWorkingCopy);
        }

        private void OnWorkingCopyDoubleTapped(object sender, TappedEventArgs e)
        {
            if (sender is Control { DataContext: ViewModels.SvnWorkingCopyItem { IsCurrent: false } item })
                App.GetLauncher().OpenSvnWorkingCopy(item.FullPath);

            e.Handled = true;
        }
    }
}
