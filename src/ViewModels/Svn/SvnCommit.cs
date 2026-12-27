using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>One row of the commit window.</summary>
    public class SvnCommitItem : ObservableObject
    {
        public Models.SvnChange Change => _row.Change;
        public bool CanToggle => _row.CanToggle;
        public string Note => _row.Note;

        public bool IsChecked
        {
            get => _row.IsChecked;
            set
            {
                if (value != _row.IsChecked && _row.CanToggle)
                    _setChecked(Change.Path, value);
            }
        }

        public SvnCommitItem(Models.SvnCommitRow row, Action<string, bool> setChecked)
        {
            _row = row;
            _setChecked = setChecked;
        }

        public void Update(Models.SvnCommitRow row)
        {
            _row = row;
            OnPropertyChanged(string.Empty);
        }

        private Models.SvnCommitRow _row;
        private readonly Action<string, bool> _setChecked;
    }

    /// <summary>The window of `svn commit` of a changelist or of selected files.</summary>
    public class SvnCommit : ObservableObject
    {
        /// <summary>The commit is made: the window has to close.</summary>
        public event Action Completed;

        public string Title => _scope.Changelist == null ? "Commit selected files" : $"Commit changelist '{_scope.Changelist}'";

        /// <summary>Where the commit goes.</summary>
        public string Url => _repository.Info?.Url ?? _repository.FullPath;

        public List<SvnCommitItem> Items
        {
            get => _items;
            private set => SetProperty(ref _items, value);
        }

        public SvnCommitItem SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (SetProperty(ref _selectedItem, value))
                    UpdateDiff();
            }
        }

        public DiffContext DiffContext
        {
            get => _diffContext;
            private set => SetProperty(ref _diffContext, value);
        }

        public string Message
        {
            get => _message;
            set
            {
                if (SetProperty(ref _message, value ?? string.Empty))
                {
                    _repository.CommitDrafts[DraftKey] = _message;
                    OnPropertyChanged(nameof(CanCommit));
                }
            }
        }

        /// <summary>The status is read, or the commit runs.</summary>
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(CanCommit));
                    OnPropertyChanged(nameof(IsIdle));
                }
            }
        }

        public bool IsIdle => !_isBusy;

        /// <summary>The window cannot be closed then: the commit is not cancelled.</summary>
        public bool IsCommitting
        {
            get => _isCommitting;
            private set => SetProperty(ref _isCommitting, value);
        }

        public bool CanCommit => !_isBusy && _plan is { CanCommit: true } && !string.IsNullOrWhiteSpace(_message);

        public string CommitText => $"Commit ({_plan?.CheckedCount ?? 0})";

        /// <summary>Why the commit cannot be made.</summary>
        public string BlockText => Join(_plan?.Blocks);

        public string WarningText
        {
            get
            {
                if (_plan == null)
                    return null;

                // Not a part of the plan: it does not stop the commit.
                var marked = _plan.Rows
                    .Where(x => x.IsChecked && _marked.Contains(x.Change.Path))
                    .Select(x => $"'{x.Change.Path}' still has conflict markers.");
                return Join([.. _plan.Warnings, .. marked]);
            }
        }

        public string Notice
        {
            get
            {
                var folders = _plan?.UncheckedFolders ?? 0;
                var text = folders == 0 ? null : $"{folders} folder(s) with changed properties not checked.";
                return _status == null || _plan.Rows.Count > 0 ? text : "There is nothing to commit anymore.";
            }
        }

        /// <summary>Set when the list was refreshed instead of the commit.</summary>
        public string ChangedText
        {
            get => _changedText;
            private set => SetProperty(ref _changedText, value);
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

        public SvnCommit(SvnRepository repository, Models.SvnCommitScope scope)
        {
            _repository = repository;
            _scope = scope;

            if (!repository.CommitDrafts.TryGetValue(DraftKey, out _message))
                _message = scope.Changelist ?? string.Empty;
        }

        /// <summary>Reads the status for the list. A second call keeps the checks.</summary>
        public async Task LoadAsync()
        {
            if (IsBusy)
                return;

            IsBusy = true;
            ErrorText = ErrorCommand = ChangedText = null;
            try
            {
                var status = await _repository.ReadStatusAsync();
                _marked = await _repository.FindMarkedAsync(status.Changes);
                if (_status == null)
                {
                    _selected = Models.SvnCommitPlan.GetDefaultChecked(status, _scope);
                    Apply(status);
                    SelectedItem = _items.Count > 0 ? _items[0] : null;
                }
                else
                {
                    Apply(status);
                    UpdateDiff();
                }
            }
            catch (Exception e)
            {
                var args = (e as Commands.SvnException)?.Arguments;
                ErrorText = e.Message;
                ErrorCommand = args == null ? null : Models.SvnCommandText.Format(args, 5);
            }

            IsBusy = false;
        }

        public async Task CommitAsync()
        {
            if (!CanCommit)
                return;

            IsCommitting = true;
            IsBusy = true;
            ErrorText = ErrorCommand = ChangedText = null;

            // The message as it is now: the window may still take input.
            var result = await _repository.CommitAsync(_scope, new HashSet<string>(_selected, StringComparer.Ordinal), _plan.Signature, _message);

            IsCommitting = false;
            IsBusy = false;

            switch (result.State)
            {
                case Models.SvnCommitState.Busy:
                    ErrorText = _repository.IsClosed
                        ? "The tab of this working copy is closed: nothing was committed."
                        : "Another command is running in this working copy. Try again when it is finished.";
                    break;
                case Models.SvnCommitState.Changed:
                    _marked = await _repository.FindMarkedAsync(result.Status.Changes);
                    Apply(result.Status);
                    UpdateDiff();
                    ChangedText = "The status changed, nothing was committed. The list is refreshed: check it and press Commit again.";
                    break;
                case Models.SvnCommitState.Failed:
                    ErrorText = result.Error;
                    ErrorCommand = result.Command;
                    break;
                default:
                    _repository.CommitDrafts.Remove(DraftKey);
                    Report(result);
                    Completed?.Invoke();
                    break;
            }
        }

        private string DraftKey => _scope.Changelist ?? string.Empty;

        private void Report(Models.SvnCommitResult result)
        {
            var text = result.Revision > 0 ? $"Committed revision {result.Revision}." : "Committed.";
            if (result.Warning.Length > 0)
                text = $"{text}\n\n{result.Warning}";

            Models.Notification.Send(_repository.FullPath, text, result.Warning.Length > 0);
        }

        private void SetChecked(string path, bool isChecked)
        {
            if (IsBusy)
                return;

            if (isChecked)
                _selected.Add(path);
            else
                _selected.Remove(path);

            ChangedText = null;
            Apply(_status);
        }

        private void Apply(Models.SvnStatus status)
        {
            _status = status;
            _plan = Models.SvnCommitPlan.Build(status, _scope, _selected);

            // The same rows are updated in place: the list keeps its selection and scroll position.
            var isSame = _items.Count == _plan.Rows.Count
                && _items.Zip(_plan.Rows).All(x => x.First.Change.Path == x.Second.Change.Path);
            if (isSame)
            {
                for (var i = 0; i < _items.Count; i++)
                    _items[i].Update(_plan.Rows[i]);
            }
            else
            {
                var path = _selectedItem?.Change.Path;
                Items = _plan.Rows.Select(x => new SvnCommitItem(x, SetChecked)).ToList();
                SelectedItem = _items.Find(x => x.Change.Path == path) ?? (path != null && _items.Count > 0 ? _items[0] : null);
            }

            OnPropertyChanged(nameof(CommitText));
            OnPropertyChanged(nameof(CanCommit));
            OnPropertyChanged(nameof(BlockText));
            OnPropertyChanged(nameof(WarningText));
            OnPropertyChanged(nameof(Notice));
        }

        private void UpdateDiff()
        {
            DiffContext = _selectedItem == null ? null : _repository.CreateDiff(_selectedItem.Change, _diffContext);
        }

        private static string Join(List<string> lines)
        {
            return lines is { Count: > 0 } ? string.Join('\n', lines) : null;
        }

        private readonly SvnRepository _repository;
        private readonly Models.SvnCommitScope _scope;
        private HashSet<string> _selected = new(StringComparer.Ordinal);
        private Models.SvnStatus _status = null;
        private Models.SvnCommitPlan _plan = null;
        private HashSet<string> _marked = [];
        private List<SvnCommitItem> _items = [];
        private SvnCommitItem _selectedItem = null;
        private DiffContext _diffContext = null;
        private string _message;
        private bool _isBusy = false;
        private bool _isCommitting = false;
        private string _changedText = null;
        private string _errorText = null;
        private string _errorCommand = null;
    }
}
