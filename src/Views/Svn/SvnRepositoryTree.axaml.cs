using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SourceGit.Views
{
    /// <summary>The `Repository` section: folders of the repository with their menu and keys.</summary>
    public partial class SvnRepositoryTree : UserControl
    {
        public SvnRepositoryTree()
        {
            InitializeComponent();

            // Tunnel: the list box itself uses the arrows to move the focus.
            FolderList.AddHandler(KeyDownEvent, OnFolderListKeyDown, RoutingStrategies.Tunnel);
        }

        private async void OnFolderListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None || (e.Key != Key.Left && e.Key != Key.Right))
                return;

            e.Handled = true;
            if (DataContext is not ViewModels.SvnRepositoryTree { SelectedRow: { } folder } tree)
                return;

            if (e.Key == Key.Left)
                await tree.CollapseAsync(folder);
            else
                await tree.ExpandAsync(folder);
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Ctrl+Click unselects the row, but one row of the sidebar is always selected. A row which is filtered
            // out or inside a collapsed folder cannot be selected in the list.
            if (sender is ListBox { SelectedItem: null } list && DataContext is ViewModels.SvnRepositoryTree { SelectedRow: { } row } tree &&
                tree.Rows.Contains(row))
                Dispatcher.UIThread.Post(() => list.SelectedItem = tree.SelectedRow);
        }

        private void OnFilterKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None)
                return;

            e.Handled = true;
            if (DataContext is ViewModels.SvnRepositoryTree tree)
                tree.Filter = "";

            // The list box itself takes no focus, its rows do. They are created by the layout.
            FolderList.UpdateLayout();
            var row = (DataContext as ViewModels.SvnRepositoryTree)?.SelectedRow;
            var target = (row == null ? null : FolderList.ContainerFromItem(row)) ?? FolderList.ContainerFromIndex(0);
            target?.Focus(NavigationMethod.Directional);
        }

        private void OnClearFilter(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnRepositoryTree tree)
                tree.Filter = "";
        }

        private async void OnExpanderClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is Control { DataContext: ViewModels.SvnRepositoryFolder folder } &&
                DataContext is ViewModels.SvnRepositoryTree tree)
                await tree.ToggleAsync(folder);
        }

        private async void OnFolderDoubleTapped(object sender, TappedEventArgs e)
        {
            e.Handled = true;

            // A fast second click of the expander is not a double click on the folder.
            if ((e.Source as Control)?.FindAncestorOfType<ToggleButton>(true) != null)
                return;

            if (sender is not Control { DataContext: ViewModels.SvnRepositoryFolder folder } ||
                DataContext is not ViewModels.SvnRepositoryTree tree)
                return;

            var copy = ViewModels.SvnRepositoryTree.GetWorkingCopy(folder);
            if (copy == null)
                await tree.ToggleAsync(folder);
            else if (!copy.IsCurrent)
                App.GetLauncher().OpenSvnWorkingCopy(copy.FullPath);
        }

        private void OnFolderContextRequested(object sender, ContextRequestedEventArgs e)
        {
            if (sender is not Control { DataContext: ViewModels.SvnRepositoryFolder folder } row ||
                DataContext is not ViewModels.SvnRepositoryTree tree)
                return;

            var menu = new ContextMenu();

            var copy = ViewModels.SvnRepositoryTree.GetWorkingCopy(folder);
            if (copy is { IsCurrent: false })
            {
                var open = new MenuItem();
                open.Header = "Open working copy";
                open.Icon = this.CreateMenuIcon("Icons.Worktrees");
                open.Click += (_, ev) =>
                {
                    App.GetLauncher().OpenSvnWorkingCopy(copy.FullPath);
                    ev.Handled = true;
                };
                menu.Items.Add(open);
                menu.Items.Add(new MenuItem() { Header = "-" });
            }

            var copyPath = new MenuItem();
            copyPath.Header = App.Text("CopyPath");
            copyPath.Icon = this.CreateMenuIcon("Icons.Copy");
            copyPath.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await this.CopyTextAsync(folder.Path);
            };
            menu.Items.Add(copyPath);

            var copyFullPath = new MenuItem();
            copyFullPath.Header = App.Text("CopyFullPath");
            copyFullPath.Icon = this.CreateMenuIcon("Icons.Copy");
            copyFullPath.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await this.CopyTextAsync(tree.GetUrl(folder));
            };
            menu.Items.Add(copyFullPath);

            menu.Open(row);
            e.Handled = true;
        }
    }
}
