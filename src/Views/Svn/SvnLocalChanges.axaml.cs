using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using Avalonia.Controls;
using Avalonia.Input;

namespace SourceGit.Views
{
    /// <summary>
    ///     Menus and hotkeys of the changelists and of the change list: changelists and `svn add` are run from here,
    ///     `svn revert` and deleting of
    ///     unversioned files are asked about, and the commit and the conflict windows are opened.
    /// </summary>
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

            AddResolveItem(menu, vm, selection);
            AddCommitItem(menu, vm, selection);
            AddAddItems(menu, vm, selection);
            AddChangelistItems(menu, vm, selection);
            AddRevertItem(menu, vm, selection);
            AddDeleteItem(menu, vm, selection);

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

        private void OnGroupContextRequested(object sender, ContextRequestedEventArgs e)
        {
            if (DataContext is not ViewModels.SvnRepository vm ||
                sender is not Control { DataContext: Models.SvnChangeGroup group } row)
                return;

            if (!group.IsChangelist)
            {
                // Deleted only to the Recycle Bin, which the application has on Windows alone.
                if (group.Kind == Models.SvnChangeGroupKind.Unversioned && OperatingSystem.IsWindows())
                {
                    var items = ViewModels.SvnRepository.GetAddable(new ViewModels.ChangeSelection(group.Changes));
                    var unversionedMenu = new ContextMenu();
                    unversionedMenu.Items.Add(CreateDeleteMenuItem(vm, items, "Delete all..."));
                    unversionedMenu.Open(row);
                    e.Handled = true;
                }

                return;
            }

            var copy = new MenuItem();
            copy.Header = "Copy name";
            copy.Icon = this.CreateMenuIcon("Icons.Copy");
            copy.Tag = OperatingSystem.IsMacOS() ? "⌘+C" : "Ctrl+C";
            copy.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await this.CopyTextAsync(group.Name);
            };

            var commit = CreateCommitMenuItem(vm, new Models.SvnCommitScope(group.Name, []));

            // Its own changed files: what is only shown next to them is added by the plan if needed.
            var changed = group.Changes.OfType<Models.SvnChange>().Where(x => x.Changelist == group.Name).ToList();
            var revert = CreateRevertMenuItem(vm, changed, group.Name);
            revert.IsEnabled = changed.Count > 0 && !vm.IsWriting;

            var rename = new MenuItem();
            rename.Header = "Rename...";
            rename.Icon = this.CreateMenuIcon("Icons.Rename");
            rename.IsEnabled = !vm.IsWriting;
            rename.Click += (_, ev) =>
            {
                ShowPopup(vm, new ViewModels.SvnRenameChangelist(vm, group.Name));
                ev.Handled = true;
            };

            var remove = new MenuItem();
            remove.Header = "Remove changelist";
            remove.Icon = this.CreateMenuIcon("Icons.Clear");
            remove.IsEnabled = !vm.IsWriting;
            remove.Click += (_, ev) =>
            {
                ShowPopup(vm, new ViewModels.SvnDeleteChangelist(vm, group));
                ev.Handled = true;
            };

            var menu = new ContextMenu();
            menu.Items.Add(commit);
            menu.Items.Add(revert);
            menu.Items.Add(new MenuItem() { Header = "-" });
            menu.Items.Add(copy);
            menu.Items.Add(new MenuItem() { Header = "-" });
            menu.Items.Add(rename);
            menu.Items.Add(remove);
            menu.Open(row);
            e.Handled = true;
        }

        private async void OnGroupKeyDown(object _, KeyEventArgs e)
        {
            var cmdKey = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Key == Key.C && e.KeyModifiers == cmdKey &&
                DataContext is ViewModels.SvnRepository { SelectedGroup: { IsChangelist: true } group })
            {
                e.Handled = true;
                await this.CopyTextAsync(group.Name);
            }
        }

        private void AddChangelistItems(ContextMenu menu, ViewModels.SvnRepository vm, ViewModels.ChangeSelection selection)
        {
            var files = ViewModels.SvnRepository.GetMovable(selection);
            var paths = files.ConvertAll(x => x.Path);
            var listed = files.FindAll(x => x.Changelist != null).ConvertAll(x => x.Path);

            var move = new MenuItem();
            move.Header = "Move to changelist";
            move.Icon = this.CreateMenuIcon("Icons.List");
            move.IsEnabled = files.Count > 0 && !vm.IsWriting;

            foreach (var name in vm.GetChangelistNames())
            {
                if (files.TrueForAll(x => x.Changelist == name))
                    continue;

                // A `TextBlock`, so that `_` of a name is not taken as an access key.
                var target = new MenuItem();
                target.Header = new TextBlock() { Text = name };
                target.IsEnabled = vm.CheckChangelistName(name) == null;
                target.Click += async (_, ev) =>
                {
                    ev.Handled = true;
                    await vm.MoveToChangelistAsync(paths, name);
                };
                move.Items.Add(target);
            }

            if (move.Items.Count > 0)
                move.Items.Add(new MenuItem() { Header = "-" });

            var create = new MenuItem();
            create.Header = "New changelist...";
            create.Click += (_, ev) =>
            {
                ShowPopup(vm, new ViewModels.SvnNewChangelist(vm, paths));
                ev.Handled = true;
            };
            move.Items.Add(create);
            menu.Items.Add(move);

            var remove = new MenuItem();
            remove.Header = "Remove from changelist";
            remove.Icon = this.CreateMenuIcon("Icons.Clear");
            remove.IsEnabled = listed.Count > 0 && !vm.IsWriting;
            remove.Click += async (_, ev) =>
            {
                ev.Handled = true;
                await vm.RemoveFromChangelistAsync(listed);
            };
            menu.Items.Add(remove);
            menu.Items.Add(new MenuItem() { Header = "-" });
        }

        /// <summary>For one conflicted entry.</summary>
        private void AddResolveItem(ContextMenu menu, ViewModels.SvnRepository vm, ViewModels.ChangeSelection selection)
        {
            if (selection is not { Count: 1, HasFolder: false } || selection.Changes[0] is not Models.SvnChange { IsConflicted: true } change)
                return;

            var resolve = new MenuItem();
            resolve.Header = "Resolve conflict...";
            resolve.Icon = this.CreateMenuIcon("Icons.Conflict");
            resolve.IsEnabled = !vm.IsWriting;
            resolve.Click += (_, ev) =>
            {
                ev.Handled = true;
                this.ShowWindow(new ViewModels.SvnResolve(vm, change.Path));
            };
            menu.Items.Add(resolve);
            menu.Items.Add(new MenuItem() { Header = "-" });
        }

        /// <summary>Not for unversioned files: they are added first.</summary>
        private void AddCommitItem(ContextMenu menu, ViewModels.SvnRepository vm, ViewModels.ChangeSelection selection)
        {
            var paths = new List<string>();
            foreach (var change in selection.Changes)
            {
                if (change is Models.SvnChange { Item: not "unversioned" })
                    paths.Add(change.Path);
            }

            if (paths.Count == 0)
                return;

            menu.Items.Add(CreateCommitMenuItem(vm, new Models.SvnCommitScope(null, paths)));
            menu.Items.Add(new MenuItem() { Header = "-" });
        }

        private MenuItem CreateCommitMenuItem(ViewModels.SvnRepository vm, Models.SvnCommitScope scope)
        {
            var commit = new MenuItem();
            commit.Header = "Commit...";
            commit.Icon = this.CreateMenuIcon("Icons.Commit");
            commit.IsEnabled = !vm.IsWriting;
            commit.Click += (_, ev) =>
            {
                ev.Handled = true;
                this.ShowWindow(new ViewModels.SvnCommit(vm, scope));
            };
            return commit;
        }

        /// <summary>Items of unversioned files and folders only.</summary>
        private void AddAddItems(ContextMenu menu, ViewModels.SvnRepository vm, ViewModels.ChangeSelection selection)
        {
            var items = ViewModels.SvnRepository.GetAddable(selection);
            if (items.Count == 0)
                return;

            // Folders are asked about first: with their contents or alone.
            var hasFolders = items.Exists(x => x.IsDirectory);

            var add = new MenuItem();
            add.Header = "Add";
            add.Icon = this.CreateMenuIcon("Icons.File.Add");
            add.IsEnabled = !vm.IsWriting;
            add.Click += async (_, ev) =>
            {
                ev.Handled = true;
                if (hasFolders)
                    ShowPopup(vm, new ViewModels.SvnAddFolders(vm, items));
                else
                    await vm.AddAsync(items, false);
            };
            menu.Items.Add(add);

            var addTo = new MenuItem();
            addTo.Header = "Add to changelist";
            addTo.Icon = this.CreateMenuIcon("Icons.List");
            addTo.IsEnabled = !vm.IsWriting;

            foreach (var name in vm.GetChangelistNames())
            {
                // A `TextBlock`, so that `_` of a name is not taken as an access key.
                var target = new MenuItem();
                target.Header = new TextBlock() { Text = name };
                target.IsEnabled = vm.CheckChangelistName(name) == null;
                target.Click += async (_, ev) =>
                {
                    ev.Handled = true;
                    if (hasFolders)
                        ShowPopup(vm, new ViewModels.SvnAddFolders(vm, items, name));
                    else
                        await vm.AddAsync(items, false, name);
                };
                addTo.Items.Add(target);
            }

            if (addTo.Items.Count > 0)
                addTo.Items.Add(new MenuItem() { Header = "-" });

            var create = new MenuItem();
            create.Header = "New changelist...";
            create.Click += (_, ev) =>
            {
                ShowPopup(vm, hasFolders
                    ? new ViewModels.SvnAddFolders(vm, items, asksName: true)
                    : new ViewModels.SvnNewChangelist(vm, items));
                ev.Handled = true;
            };
            addTo.Items.Add(create);
            menu.Items.Add(addTo);
        }

        /// <summary>For the versioned changes of the selection, conflicted ones too: the dialog tells why they stay.</summary>
        private void AddRevertItem(ContextMenu menu, ViewModels.SvnRepository vm, ViewModels.ChangeSelection selection)
        {
            var items = ViewModels.SvnRepository.GetRevertable(selection);
            if (items.Count == 0)
                return;

            menu.Items.Add(CreateRevertMenuItem(vm, items, null));
            menu.Items.Add(new MenuItem() { Header = "-" });
        }

        private MenuItem CreateRevertMenuItem(ViewModels.SvnRepository vm, List<Models.SvnChange> items, string changelist)
        {
            var revert = new MenuItem();
            revert.Header = "Revert...";
            revert.Icon = this.CreateMenuIcon("Icons.Undo");
            revert.IsEnabled = !vm.IsWriting;
            revert.Click += (_, ev) =>
            {
                ev.Handled = true;
                ShowPopup(vm, new ViewModels.SvnRevert(vm, items, changelist));
            };
            return revert;
        }

        /// <summary>For the unversioned entries of the selection.</summary>
        private void AddDeleteItem(ContextMenu menu, ViewModels.SvnRepository vm, ViewModels.ChangeSelection selection)
        {
            var items = ViewModels.SvnRepository.GetAddable(selection);
            if (items.Count == 0 || !OperatingSystem.IsWindows())
                return;

            menu.Items.Add(CreateDeleteMenuItem(vm, items, "Delete..."));
            menu.Items.Add(new MenuItem() { Header = "-" });
        }

        private MenuItem CreateDeleteMenuItem(ViewModels.SvnRepository vm, List<Models.SvnChange> items, string header)
        {
            var delete = new MenuItem();
            delete.Header = header;
            delete.Icon = this.CreateMenuIcon("Icons.Clear");
            delete.IsEnabled = !vm.IsWriting;
            delete.Click += (_, ev) =>
            {
                ev.Handled = true;
                ShowPopup(vm, new ViewModels.SvnDeleteUnversioned(vm, items));
            };
            return delete;
        }

        /// <summary>Over the page of this tab, as the dialogs of a Git repository.</summary>
        private void ShowPopup(ViewModels.SvnRepository vm, ViewModels.Popup popup)
        {
            if (TopLevel.GetTopLevel(this) is { DataContext: ViewModels.Launcher { ActivePage: { } page } } &&
                page.Data == vm && page.CanCreatePopup())
                page.Popup = popup;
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
            else if (e.Key is Key.Delete && e.KeyModifiers == KeyModifiers.None && !vm.IsWriting)
            {
                // Delete when all is unversioned, revert when nothing is. A mixed selection is chosen in the menu.
                var addable = ViewModels.SvnRepository.GetAddable(selection);
                var revertable = ViewModels.SvnRepository.GetRevertable(selection);
                if (addable.Count == selection.Count && OperatingSystem.IsWindows())
                {
                    e.Handled = true;
                    ShowPopup(vm, new ViewModels.SvnDeleteUnversioned(vm, addable));
                }
                else if (revertable.Count == selection.Count)
                {
                    e.Handled = true;
                    ShowPopup(vm, new ViewModels.SvnRevert(vm, revertable));
                }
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
