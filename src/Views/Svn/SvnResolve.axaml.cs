using System;

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SourceGit.Views
{
    /// <summary>The window of `svn resolve`. It stays open while the command runs.</summary>
    public partial class SvnResolve : ChromelessWindow
    {
        public SvnResolve()
        {
            CloseOnESC = true;
            InitializeComponent();

            // Back from an editor: the markers of the file may be gone.
            Activated += (_, _) => (DataContext as ViewModels.SvnResolve)?.Recheck();
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);

            if (DataContext is ViewModels.SvnResolve vm)
                _ = vm.LoadAsync();
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);

            // Neither Esc nor the close button leave a running command without its result.
            if (DataContext is ViewModels.SvnResolve { IsResolving: true })
                e.Cancel = true;
        }

        private async void OnAction(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnResolve vm && sender is Button { DataContext: Models.SvnConflictAction action })
                await vm.ChooseAsync(action);
        }

        private async void OnConfirm(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnResolve vm)
                await vm.ConfirmAsync();
        }

        private void OnCancelConfirm(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            (DataContext as ViewModels.SvnResolve)?.CancelConfirm();
        }

        private async void OnOpenMergeTool(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnResolve vm)
                await vm.OpenMergeToolAsync();
        }

        private void OnOpenFile(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnResolve { SelectedItem: { } item } vm)
                Native.OS.OpenWithDefaultEditor(vm.GetFullPath(item));
        }

        private async void OnRefresh(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnResolve vm)
                await vm.LoadAsync();
        }

        private void OnCloseButton(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            Close();
        }
    }
}
