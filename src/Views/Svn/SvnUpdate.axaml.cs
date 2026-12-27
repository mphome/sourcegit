using System;

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SourceGit.Views
{
    /// <summary>The window of `svn update`. It stays open while the update runs.</summary>
    public partial class SvnUpdate : ChromelessWindow
    {
        public SvnUpdate()
        {
            CloseOnESC = true;
            InitializeComponent();
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);

            if (DataContext is ViewModels.SvnUpdate vm)
            {
                vm.Completed += Close;
                _ = vm.LoadAsync();
            }
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);

            // Neither Esc nor the close button leave a running update without its result.
            if (DataContext is ViewModels.SvnUpdate { IsUpdating: true })
                e.Cancel = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);

            if (DataContext is ViewModels.SvnUpdate vm)
            {
                vm.Completed -= Close;
                vm.Cancel();
            }
        }

        private async void OnUpdate(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnUpdate vm)
                await vm.UpdateAsync();
        }

        private void OnResolve(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnUpdate vm)
                this.ShowWindow(vm.CreateResolve());
        }

        private async void OnRefresh(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnUpdate vm)
                await vm.LoadAsync();
        }

        private void OnCancel(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            Close();
        }
    }
}
