using System;

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace SourceGit.Views
{
    /// <summary>History of one file in its own window.</summary>
    public partial class SvnFileHistory : ChromelessWindow
    {
        public SvnFileHistory()
        {
            InitializeComponent();
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);

            if (DataContext is ViewModels.SvnFileHistory vm)
                _ = vm.LoadAsync();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);

            if (DataContext is ViewModels.SvnFileHistory vm)
                vm.Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            if (!e.Handled && e.Key == Key.F5 && DataContext is ViewModels.SvnFileHistory vm)
            {
                e.Handled = true;
                _ = vm.LoadAsync();
            }
        }

        private void OnRevisionSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Ctrl+Click unselects the row, but one revision is always shown.
            if (sender is ListBox { SelectedItem: null } list &&
                DataContext is ViewModels.SvnFileHistory { History: { SelectedRevision: not null } history })
                Dispatcher.UIThread.Post(() => list.SelectedItem = history.SelectedRevision);
        }

        private void OnRevisionPrepared(object sender, ContainerPreparedEventArgs e)
        {
            // Rows are created only when they become visible: the last one means the end of the list.
            if (DataContext is ViewModels.SvnFileHistory { History: { } history } && e.Index == history.Revisions.Count - 1)
            {
                // Not during the layout which creates the row.
                Dispatcher.UIThread.Post(() => _ = history.LoadNextPageAsync());
            }
        }
    }
}
