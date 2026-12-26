using System;

using Avalonia.Controls;
using Avalonia.Input;

namespace SourceGit.Views
{
    /// <summary>Menu and hotkeys of the files of a revision.</summary>
    public partial class SvnRevisionDetail : UserControl
    {
        public SvnRevisionDetail()
        {
            InitializeComponent();
        }

        private void OnChangeContextRequested(object sender, ContextRequestedEventArgs e)
        {
            if (DataContext is not ViewModels.SvnRevisionDetail { ChangeSelection: { Count: > 0 } selection } vm)
                return;

            var menu = new ContextMenu();

            if (selection is { Count: 1, HasFolder: false } &&
                selection.Changes[0] is Models.SvnRevisionChange file && file.Kind != "dir")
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
                await this.CopyTextAsync(vm.GetPathsText(selection, false));
            };
            menu.Items.Add(copyPath);

            var copyFullPath = new MenuItem();
            copyFullPath.Header = App.Text("CopyFullPath");
            copyFullPath.Icon = this.CreateMenuIcon("Icons.Copy");
            copyFullPath.Tag = OperatingSystem.IsMacOS() ? "⌘+⇧+C" : "Ctrl+Shift+C";
            copyFullPath.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await this.CopyTextAsync(vm.GetPathsText(selection, true));
            };
            menu.Items.Add(copyFullPath);

            menu.Open(sender as Control);
            e.Handled = true;
        }

        private async void OnChangeKeyDown(object _, KeyEventArgs e)
        {
            if (DataContext is not ViewModels.SvnRevisionDetail { ChangeSelection: { Count: > 0 } selection } vm)
                return;

            var cmdKey = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Key is Key.C && e.KeyModifiers.HasFlag(cmdKey))
            {
                e.Handled = true;
                await this.CopyTextAsync(vm.GetPathsText(selection, e.KeyModifiers.HasFlag(KeyModifiers.Shift)));
            }
        }
    }
}
