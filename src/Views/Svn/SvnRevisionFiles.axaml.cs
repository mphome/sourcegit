using System;

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace SourceGit.Views
{
    /// <summary>The Files tab of a revision: tree, menu and keys.</summary>
    public partial class SvnRevisionFiles : UserControl
    {
        public SvnRevisionFiles()
        {
            InitializeComponent();

            // Tunnel: the list box itself uses the arrows to move the focus.
            FileList.AddHandler(KeyDownEvent, OnFileListKeyDown, RoutingStrategies.Tunnel);
        }

        private async void OnFileListKeyDown(object sender, KeyEventArgs e)
        {
            if (DataContext is not ViewModels.SvnRevisionFiles { SelectedRow: { } file } vm)
                return;

            var cmdKey = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Key is Key.C && e.KeyModifiers.HasFlag(cmdKey))
            {
                e.Handled = true;
                await this.CopyTextAsync(vm.GetPathText(file, e.KeyModifiers.HasFlag(KeyModifiers.Shift)));
            }
            else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Left)
            {
                e.Handled = true;
                vm.Collapse(file);
            }
            else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Right)
            {
                e.Handled = true;
                await vm.ExpandAsync(file);
            }
        }

        private async void OnExpanderClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is Control { DataContext: ViewModels.SvnRevisionFile folder } &&
                DataContext is ViewModels.SvnRevisionFiles vm)
                await vm.ToggleAsync(folder);
        }

        private async void OnFileDoubleTapped(object sender, TappedEventArgs e)
        {
            e.Handled = true;

            // A fast second click of the expander is not a double click on the folder.
            if ((e.Source as Control)?.FindAncestorOfType<ToggleButton>(true) != null)
                return;

            if (sender is Control { DataContext: ViewModels.SvnRevisionFile { IsFolder: true } folder } &&
                DataContext is ViewModels.SvnRevisionFiles vm)
                await vm.ToggleAsync(folder);
        }

        private void OnFileContextRequested(object sender, ContextRequestedEventArgs e)
        {
            if (sender is not Control { DataContext: ViewModels.SvnRevisionFile file } row ||
                DataContext is not ViewModels.SvnRevisionFiles vm)
                return;

            var menu = new ContextMenu();

            if (!file.IsFolder)
            {
                var history = new MenuItem();
                history.Header = App.Text("FileHistory");
                history.Icon = this.CreateMenuIcon("Icons.Histories");
                history.Click += (_, ev) =>
                {
                    this.ShowWindow(vm.CreateFileHistory(file));
                    ev.Handled = true;
                };
                menu.Items.Add(history);

                var blame = new MenuItem();
                blame.Header = App.Text("Blame");
                blame.Icon = this.CreateMenuIcon("Icons.Blame");
                blame.Click += (_, ev) =>
                {
                    var window = vm.CreateFileHistory(file);
                    window.IsBlameMode = true;
                    this.ShowWindow(window);
                    ev.Handled = true;
                };
                menu.Items.Add(blame);
                menu.Items.Add(new MenuItem() { Header = "-" });
            }

            var copyPath = new MenuItem();
            copyPath.Header = App.Text("CopyPath");
            copyPath.Icon = this.CreateMenuIcon("Icons.Copy");
            copyPath.Tag = OperatingSystem.IsMacOS() ? "⌘+C" : "Ctrl+C";
            copyPath.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await this.CopyTextAsync(vm.GetPathText(file, false));
            };
            menu.Items.Add(copyPath);

            var copyFullPath = new MenuItem();
            copyFullPath.Header = App.Text("CopyFullPath");
            copyFullPath.Icon = this.CreateMenuIcon("Icons.Copy");
            copyFullPath.Tag = OperatingSystem.IsMacOS() ? "⌘+⇧+C" : "Ctrl+Shift+C";
            copyFullPath.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await this.CopyTextAsync(vm.GetPathText(file, true));
            };
            menu.Items.Add(copyFullPath);

            menu.Open(row);
            e.Handled = true;
        }
    }
}
