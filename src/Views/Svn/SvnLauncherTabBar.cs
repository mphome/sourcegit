using System;
using System.IO;

using Avalonia.Controls;

namespace SourceGit.Views
{
    /// <summary>Menu items of an SVN tab. `LauncherTabBar.axaml.cs` only calls into this file.</summary>
    public partial class LauncherTabBar
    {
        /// <summary>As for a Git tab, the items are about the active page.</summary>
        private void AddSvnTabMenuItems(ContextMenu menu, ViewModels.LauncherPage page, ViewModels.Launcher vm)
        {
            if (vm.ActivePage != page || page.Data is not ViewModels.SvnRepository svn)
                return;

            var explore = new MenuItem();
            explore.Header = App.Text("Repository.Explore");
            explore.Icon = this.CreateMenuIcon("Icons.Explore");
            explore.Tag = OperatingSystem.IsMacOS() ? "⌘+E" : "Ctrl+E";
            explore.Click += (_, ev) =>
            {
                svn.OpenInFileManager();
                ev.Handled = true;
            };
            menu.Items.Add(explore);

            var refresh = new MenuItem();
            refresh.Header = App.Text("PageTabBar.Tab.Refresh");
            refresh.Icon = this.CreateMenuIcon("Icons.Loading");
            refresh.Tag = "F5";
            refresh.Click += (_, ev) =>
            {
                svn.Refresh();
                ev.Handled = true;
            };
            menu.Items.Add(refresh);

            var copyPath = new MenuItem();
            copyPath.Header = App.Text("PageTabBar.Tab.CopyPath");
            copyPath.Icon = this.CreateMenuIcon("Icons.Copy");
            copyPath.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await this.CopyTextAsync(new DirectoryInfo(svn.FullPath).FullName);
            };
            menu.Items.Add(copyPath);
            menu.Items.Add(new MenuItem() { Header = "-" });

            var edit = new MenuItem();
            edit.Header = App.Text("PageTabBar.Tab.Edit");
            edit.Icon = this.CreateMenuIcon("Icons.Edit");
            edit.Click += (_, ev) =>
            {
                page.Node.Edit();
                ev.Handled = true;
            };
            menu.Items.Add(edit);

            var workspaces = ViewModels.Preferences.Instance.Workspaces;
            if (workspaces.Count > 1)
            {
                var moveTo = new MenuItem();
                moveTo.Header = App.Text("PageTabBar.Tab.MoveToWorkspace");
                moveTo.Icon = this.CreateMenuIcon("Icons.MoveTo");

                foreach (var ws in workspaces)
                {
                    var dupWs = ws;
                    var isCurrent = dupWs == vm.ActiveWorkspace;
                    var icon = this.CreateMenuIcon(isCurrent ? "Icons.Check" : "Icons.Workspace");
                    icon.Fill = dupWs.Brush;

                    var target = new MenuItem();
                    target.Header = ws.Name;
                    target.Icon = icon;
                    target.Click += (_, ev) =>
                    {
                        if (!isCurrent)
                        {
                            vm.CloseTab(page);
                            dupWs.Repositories.Add(svn.FullPath);
                        }

                        ev.Handled = true;
                    };
                    moveTo.Items.Add(target);
                }

                menu.Items.Add(moveTo);
            }

            menu.Items.Add(new MenuItem() { Header = "-" });
        }
    }
}
