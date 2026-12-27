using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>One conflicted path of the list.</summary>
    public record SvnResolveItem(Models.SvnConflictInfo Conflict, Models.SvnChange Change, string Kind)
    {
        public string Path => Conflict.Path;
    }

    /// <summary>The window which resolves the conflicts of a working copy, one path at a time.</summary>
    public class SvnResolve : ObservableObject
    {
        public List<SvnResolveItem> Items
        {
            get => _items;
            private set
            {
                if (SetProperty(ref _items, value))
                    OnPropertyChanged(nameof(ListHeader));
            }
        }

        public string ListHeader => $"Conflicts ({_items.Count})";

        public SvnResolveItem SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (SetProperty(ref _selectedItem, value))
                    ShowSelected();
            }
        }

        public DiffContext DiffContext
        {
            get => _diffContext;
            private set => SetProperty(ref _diffContext, value);
        }

        /// <summary>What happened to the selected path, in words.</summary>
        public string Description
        {
            get => _description;
            private set => SetProperty(ref _description, value);
        }

        public List<Models.SvnConflictAction> Actions
        {
            get => _actions;
            private set => SetProperty(ref _actions, value);
        }

        /// <summary>Why there are no actions, or null.</summary>
        public string Hint
        {
            get => _hint;
            private set => SetProperty(ref _hint, value);
        }

        /// <summary>The content of the `.prej` file, or null.</summary>
        public string PropertyText
        {
            get => _propertyText;
            private set => SetProperty(ref _propertyText, value);
        }

        /// <summary>A text conflict: the merge tool may be opened, also while another one is open.</summary>
        public bool CanMerge
        {
            get => _canMerge;
            private set
            {
                if (SetProperty(ref _canMerge, value))
                    OnPropertyChanged(nameof(CanRunMergeTool));
            }
        }

        public bool CanRunMergeTool => _canMerge && !_isMergeToolRunning && !_isBusy;

        public bool CanOpenFile
        {
            get => _canOpenFile;
            private set => SetProperty(ref _canOpenFile, value);
        }

        /// <summary>The conflicts are read, or `svn resolve` runs.</summary>
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsIdle));
                    OnPropertyChanged(nameof(CanRunMergeTool));
                }
            }
        }

        public bool IsIdle => !_isBusy;

        /// <summary>The window cannot be closed then: the command is not cancelled.</summary>
        public bool IsResolving
        {
            get => _isResolving;
            private set => SetProperty(ref _isResolving, value);
        }

        /// <summary>The action which waits for a confirmation, or null.</summary>
        public Models.SvnConflictAction Pending
        {
            get => _pending;
            private set
            {
                if (SetProperty(ref _pending, value))
                    OnPropertyChanged(nameof(IsConfirming));
            }
        }

        public bool IsConfirming => _pending != null;

        public string Notice
        {
            get => _notice;
            private set => SetProperty(ref _notice, value);
        }

        public string ErrorText
        {
            get => _errorText;
            private set => SetProperty(ref _errorText, value);
        }

        public string ErrorCommand
        {
            get => _errorCommand;
            private set => SetProperty(ref _errorCommand, value);
        }

        /// <summary>`path` is selected when the window opens, if it has a conflict.</summary>
        public SvnResolve(SvnRepository repository, string path = null)
        {
            _repository = repository;
            _preferred = path;
        }

        /// <summary>The path of the file on disk.</summary>
        public string GetFullPath(SvnResolveItem item)
        {
            return Path.GetFullPath(Path.Combine(_repository.FullPath, item.Path));
        }

        /// <summary>Reads the conflicts. A second call keeps the selection.</summary>
        public async Task LoadAsync()
        {
            if (IsBusy)
                return;

            IsBusy = true;
            Pending = null;
            ErrorText = ErrorCommand = Notice = null;
            try
            {
                await ApplyAsync(await _repository.ReadConflictsAsync());
            }
            catch (Exception e)
            {
                Fail(e);
            }

            IsBusy = false;
        }

        /// <summary>Reads the selected file again: it may have been edited.</summary>
        public void Recheck()
        {
            if (IsBusy || IsConfirming || _selectedItem == null)
                return;

            ShowChoices();
        }

        /// <summary>Runs the action, or asks for a confirmation first.</summary>
        public async Task ChooseAsync(Models.SvnConflictAction action)
        {
            if (IsBusy || IsConfirming || action is not { IsEnabled: true } || _selectedItem == null)
                return;

            if (action.Confirm != null)
            {
                Pending = action;
                return;
            }

            await ResolveAsync(action);
        }

        public async Task ConfirmAsync()
        {
            if (IsBusy || _pending == null)
                return;

            var action = _pending;
            Pending = null;
            await ResolveAsync(action);
        }

        public void CancelConfirm()
        {
            Pending = null;
        }

        /// <summary>Returns when the tool is closed; then the list and the markers are read again.</summary>
        public async Task OpenMergeToolAsync()
        {
            if (!CanRunMergeTool || _selectedItem == null)
                return;

            ErrorText = ErrorCommand = Notice = null;
            SetMergeToolRunning(true);
            try
            {
                await _repository.RunMergeToolAsync(_selectedItem.Conflict);
            }
            catch (Exception e)
            {
                SetMergeToolRunning(false);
                Fail(e);
                return;
            }

            SetMergeToolRunning(false);
            await LoadAsync();
        }

        private void SetMergeToolRunning(bool value)
        {
            _isMergeToolRunning = value;
            OnPropertyChanged(nameof(CanRunMergeTool));
        }

        private async Task ResolveAsync(Models.SvnConflictAction action)
        {
            var item = _selectedItem;
            var known = _items.Select(x => x.Path).ToHashSet(StringComparer.Ordinal);

            IsResolving = true;
            IsBusy = true;
            ErrorText = ErrorCommand = Notice = null;

            var result = await _repository.ResolveAsync(item.Conflict, action.Accept);
            try
            {
                if (result.Conflicts != null)
                    await ApplyAsync(result.Conflicts);

                switch (result.State)
                {
                    case Models.SvnResolveState.Busy:
                        ErrorText = _repository.IsClosed
                            ? "The tab of this working copy is closed: nothing was done."
                            : "Another command is running in this working copy. Try again when it is finished.";
                        break;
                    case Models.SvnResolveState.Changed:
                        ShowSelected();
                        Notice = "The conflict or its file changed, nothing was done. Check it and choose again.";
                        break;
                    case Models.SvnResolveState.Failed:
                        ErrorText = result.Error;
                        ErrorCommand = result.Command;
                        break;
                    default:
                        var appeared = result.Conflicts.Where(x => !known.Contains(x.Path)).Select(x => x.Path).ToList();
                        Notice = appeared.Count == 0
                            ? $"Resolved '{item.Path}'."
                            : $"Resolved '{item.Path}'. New conflict: {string.Join(", ", appeared)}.";
                        if (result.Conflicts.Count == 0)
                            Notice += " No conflicts left, the window can be closed.";
                        break;
                }
            }
            catch (Exception e)
            {
                Fail(e);
            }

            IsResolving = false;
            IsBusy = false;
        }

        private async Task ApplyAsync(List<Models.SvnConflictInfo> conflicts)
        {
            var changes = new Dictionary<string, Models.SvnChange>(StringComparer.Ordinal);
            if (conflicts.Count > 0)
            {
                foreach (var change in (await _repository.ReadStatusAsync()).Changes)
                    changes[change.Path] = change;
            }

            var path = _selectedItem?.Path ?? _preferred;
            var index = Math.Max(0, _items.IndexOf(_selectedItem));
            var items = conflicts
                .Select(x => new SvnResolveItem(x, changes.GetValueOrDefault(x.Path), _repository.GetConflictChoices(x).Kind))
                .ToList();

            // The next one of the list when the selected path is done.
            var selected = items.Find(x => x.Path == path) ?? (items.Count > 0 ? items[Math.Min(index, items.Count - 1)] : null);

            _selectedItem = null;
            Items = items;
            _selectedItem = selected;
            OnPropertyChanged(nameof(SelectedItem));
            ShowSelected();

            if (items.Count == 0)
                Notice = "No conflicts left. The window can be closed.";
        }

        private void ShowSelected()
        {
            Pending = null;
            ShowChoices();

            var change = _selectedItem?.Change;
            DiffContext = change == null ? null : _repository.CreateDiff(change, _diffContext);
            PropertyText = ReadText(_selectedItem?.Conflict.PropertyFile);
        }

        private void ShowChoices()
        {
            if (_selectedItem == null)
            {
                Description = Hint = null;
                Actions = [];
                CanMerge = CanOpenFile = false;
                return;
            }

            var choices = _repository.GetConflictChoices(_selectedItem.Conflict);
            Description = choices.Description;
            Actions = choices.Actions;
            Hint = choices.Hint;
            CanMerge = choices.CanMerge;
            CanOpenFile = File.Exists(GetFullPath(_selectedItem));
        }

        private void Fail(Exception e)
        {
            var args = (e as Commands.SvnException)?.Arguments;
            ErrorText = e.Message;
            ErrorCommand = args == null ? null : Models.SvnCommandText.Format(args, 5);
        }

        private static string ReadText(string file)
        {
            const int max = 64 * 1024;
            if (string.IsNullOrEmpty(file))
                return null;

            try
            {
                using var stream = File.OpenRead(file);
                var buffer = new byte[Math.Min(stream.Length, max)];
                stream.ReadExactly(buffer);
                return Commands.SvnDiffParser.DetectEncoding([buffer]).GetString(buffer).Replace("\r\n", "\n").Trim();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private readonly SvnRepository _repository;
        private readonly string _preferred;
        private List<SvnResolveItem> _items = [];
        private SvnResolveItem _selectedItem = null;
        private DiffContext _diffContext = null;
        private string _description = null;
        private List<Models.SvnConflictAction> _actions = [];
        private string _hint = null;
        private string _propertyText = null;
        private bool _canMerge = false;
        private bool _canOpenFile = false;
        private bool _isMergeToolRunning = false;
        private bool _isBusy = false;
        private bool _isResolving = false;
        private Models.SvnConflictAction _pending = null;
        private string _notice = null;
        private string _errorText = null;
        private string _errorCommand = null;
    }
}
