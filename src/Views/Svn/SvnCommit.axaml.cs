using System;

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace SourceGit.Views
{
    /// <summary>The window of `svn commit`. It stays open while the commit runs.</summary>
    public partial class SvnCommit : ChromelessWindow
    {
        public SvnCommit()
        {
            CloseOnESC = true;
            InitializeComponent();
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);

            if (DataContext is ViewModels.SvnCommit vm)
            {
                vm.Completed += Close;
                _ = vm.LoadAsync();
            }
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);

            // Neither Esc nor the close button leave a running commit without its result.
            if (DataContext is ViewModels.SvnCommit { IsCommitting: true })
                e.Cancel = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);

            if (DataContext is ViewModels.SvnCommit vm)
                vm.Completed -= Close;
        }

        private async void OnCommit(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnCommit vm)
                await vm.CommitAsync();
        }

        private async void OnRefresh(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnCommit vm)
                await vm.LoadAsync();
        }

        private void OnCancel(object _, RoutedEventArgs e)
        {
            e.Handled = true;
            Close();
        }

        /// <summary>
        ///     The row may refuse the click: the commit runs, or another row needs it. The binding does not bring the
        ///     value back then, and the box would show another list than the one which is committed.
        /// </summary>
        private void OnRowCheckedChanged(object sender, RoutedEventArgs _)
        {
            // Later: the binding has to give the new value to the row first.
            Dispatcher.UIThread.Post(() =>
            {
                if (sender is CheckBox { DataContext: ViewModels.SvnCommitItem item } box)
                    box.SetCurrentValue(CheckBox.IsCheckedProperty, item.IsChecked);
            });
        }

        private void OnRowKeyDown(object _, KeyEventArgs e)
        {
            if (e.Key == Key.Space && DataContext is ViewModels.SvnCommit { IsIdle: true, SelectedItem: { } item })
            {
                item.IsChecked = !item.IsChecked;
                e.Handled = true;
            }
        }
    }
}
