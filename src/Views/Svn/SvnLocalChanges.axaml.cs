using System;
using System.IO;
using System.Text;

using Avalonia.Controls;
using Avalonia.Input;

namespace SourceGit.Views
{
    /// <summary>Menu and hotkeys of the change list. Nothing here changes the working copy.</summary>
    public partial class SvnLocalChanges : UserControl
    {
        public SvnLocalChanges()
        {
            InitializeComponent();
        }

        private void OnChangeContextRequested(object sender, ContextRequestedEventArgs e)
        {
            if (DataContext is not ViewModels.SvnRepository { ChangeSelection: { Count: > 0 } selection } vm)
                return;

            var menu = new ContextMenu();

            if (selection is { Count: 1, HasFolder: false })
            {
                var fullPath = Native.OS.GetAbsPath(vm.FullPath, selection.Changes[0].Path);

                var explore = new MenuItem();
                explore.Header = App.Text("RevealFile");
                explore.Icon = this.CreateMenuIcon("Icons.Explore");
                explore.IsEnabled = Path.Exists(fullPath);
                explore.Click += (_, ev) =>
                {
                    Native.OS.OpenInFileManager(fullPath);
                    ev.Handled = true;
                };
                menu.Items.Add(explore);
                menu.Items.Add(CreateOpenMenuItem(fullPath));

                if (selection.Changes[0] is Models.SvnChange { IsDirectory: false } file)
                {
                    var history = new MenuItem();
                    history.Header = App.Text("FileHistory");
                    history.Icon = this.CreateMenuIcon("Icons.Histories");
                    history.IsEnabled = file.Item != "unversioned";
                    history.Click += (_, ev) =>
                    {
                        this.ShowWindow(vm.CreateFileHistory(file));
                        ev.Handled = true;
                    };
                    menu.Items.Add(history);

                    var blame = new MenuItem();
                    blame.Header = App.Text("Blame");
                    blame.Icon = this.CreateMenuIcon("Icons.Blame");
                    blame.IsEnabled = history.IsEnabled;
                    blame.Click += (_, ev) =>
                    {
                        var window = vm.CreateFileHistory(file);
                        window.IsBlameMode = true;
                        this.ShowWindow(window);
                        ev.Handled = true;
                    };
                    menu.Items.Add(blame);
                }

                menu.Items.Add(new MenuItem() { Header = "-" });
            }

            var copyPath = new MenuItem();
            copyPath.Header = App.Text("CopyPath");
            copyPath.Icon = this.CreateMenuIcon("Icons.Copy");
            copyPath.Tag = OperatingSystem.IsMacOS() ? "⌘+C" : "Ctrl+C";
            copyPath.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await this.CopyTextAsync(GetPathsText(vm.FullPath, selection, false));
            };
            menu.Items.Add(copyPath);

            var copyFullPath = new MenuItem();
            copyFullPath.Header = App.Text("CopyFullPath");
            copyFullPath.Icon = this.CreateMenuIcon("Icons.Copy");
            copyFullPath.Tag = OperatingSystem.IsMacOS() ? "⌘+⇧+C" : "Ctrl+Shift+C";
            copyFullPath.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await this.CopyTextAsync(GetPathsText(vm.FullPath, selection, true));
            };
            menu.Items.Add(copyFullPath);

            menu.Open(sender as Control);
            e.Handled = true;
        }

        private async void OnChangeKeyDown(object _, KeyEventArgs e)
        {
            if (DataContext is not ViewModels.SvnRepository { ChangeSelection: { Count: > 0 } selection } vm)
                return;

            var cmdKey = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

            if (e.Key is Key.O && e.KeyModifiers == cmdKey && selection is { Count: 1, HasFolder: false })
            {
                var fullPath = Native.OS.GetAbsPath(vm.FullPath, selection.Changes[0].Path);
                if (File.Exists(fullPath))
                    Native.OS.OpenWithDefaultEditor(fullPath);

                e.Handled = true;
            }
            else if (e.Key is Key.C && e.KeyModifiers.HasFlag(cmdKey))
            {
                e.Handled = true;
                await this.CopyTextAsync(GetPathsText(vm.FullPath, selection, e.KeyModifiers.HasFlag(KeyModifiers.Shift)));
            }
        }

        /// <summary>A selected folder is copied as its own path, as for Git.</summary>
        private static string GetPathsText(string root, ViewModels.ChangeSelection selection, bool full)
        {
            string Format(string path) => full ? Native.OS.GetAbsPath(root, path) : path;

            if (selection.IsSingleFolder)
                return Format(selection.SingleFolderPath);

            if (selection.Count == 1)
                return Format(selection.Changes[0].Path);

            var builder = new StringBuilder();
            foreach (var change in selection.Changes)
                builder.AppendLine(Format(change.Path));

            return builder.ToString();
        }

        private MenuItem CreateOpenMenuItem(string fullPath)
        {
            var open = new MenuItem();
            open.Header = App.Text("Open");
            open.Icon = this.CreateMenuIcon("Icons.OpenWith");
            open.IsEnabled = File.Exists(fullPath);
            if (!open.IsEnabled)
                return open;

            var defaultEditor = new MenuItem();
            defaultEditor.Header = App.Text("Open.SystemDefaultEditor");
            defaultEditor.Tag = OperatingSystem.IsMacOS() ? "⌘+O" : "Ctrl+O";
            defaultEditor.Click += (_, ev) =>
            {
                Native.OS.OpenWithDefaultEditor(fullPath);
                ev.Handled = true;
            };
            open.Items.Add(defaultEditor);

            var tools = Native.OS.ExternalTools;
            if (tools.Count > 0)
                open.Items.Add(new MenuItem() { Header = "-" });

            foreach (var tool in tools)
            {
                var item = new MenuItem();
                item.Header = tool.Name;
                item.Icon = new Image { Width = 16, Height = 16, Source = tool.IconImage };
                item.Click += (_, ev) =>
                {
                    tool.Launch(fullPath.Quoted());
                    ev.Handled = true;
                };
                open.Items.Add(item);
            }

            return open;
        }
    }
}
