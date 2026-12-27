using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>The window of `svn update`: what comes from the server, then the run and its result.</summary>
    public class SvnUpdate : ObservableObject
    {
        /// <summary>The update is made without conflicts: the window has to close.</summary>
        public event Action Completed;

        /// <summary>Where the update comes from.</summary>
        public string Url
        {
            get => _url;
            private set => SetProperty(ref _url, value);
        }

        public string RevisionText
        {
            get => _revisionText;
            private set => SetProperty(ref _revisionText, value);
        }

        public List<Models.SvnUpdateRow> Rows
        {
            get => _rows;
            private set
            {
                if (SetProperty(ref _rows, value))
                    OnPropertyChanged(nameof(RowsHeader));
            }
        }

        public string RowsHeader => $"Incoming changes ({_rows.Count})";

        /// <summary>Missing files and folders which the update brings back.</summary>
        public List<string> Restored
        {
            get => _restored;
            private set
            {
                if (SetProperty(ref _restored, value))
                {
                    OnPropertyChanged(nameof(RestoredHeader));
                    OnPropertyChanged(nameof(HasRestored));
                }
            }
        }

        public string RestoredHeader => $"Missing, will be restored ({_restored.Count})";
        public bool HasRestored => _restored.Count > 0;

        /// <summary>The server is read, or the update runs.</summary>
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsIdle));
                    OnPropertyChanged(nameof(CanUpdate));
                }
            }
        }

        public bool IsIdle => !_isBusy;

        /// <summary>The window cannot be closed then: the update is not cancelled.</summary>
        public bool IsUpdating
        {
            get => _isUpdating;
            private set => SetProperty(ref _isUpdating, value);
        }

        /// <summary>Also without incoming changes: the revision of the root may be old.</summary>
        public bool CanUpdate => !_isBusy && _canUpdate;

        public string Notice
        {
            get => _notice;
            private set => SetProperty(ref _notice, value);
        }

        /// <summary>The unresolved conflicts and what to do with them, or null.</summary>
        public string ConflictsText
        {
            get => _conflictsText;
            private set
            {
                if (SetProperty(ref _conflictsText, value))
                    OnPropertyChanged(nameof(HasConflicts));
            }
        }

        public bool HasConflicts => _conflictsText != null;

        public SvnResolve CreateResolve()
        {
            return new SvnResolve(_repository);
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

        public SvnUpdate(SvnRepository repository)
        {
            _repository = repository;
            _url = repository.Info?.Url ?? repository.FullPath;
        }

        /// <summary>Reads what is incoming. Changes nothing.</summary>
        public async Task LoadAsync()
        {
            if (IsBusy)
                return;

            IsBusy = true;
            ErrorText = ErrorCommand = Notice = null;
            try
            {
                await ReadAsync();
            }
            catch (OperationCanceledException)
            {
                // The window is closed.
            }
            catch (Exception e)
            {
                var args = (e as Commands.SvnException)?.Arguments;
                ErrorText = e.Message;
                ErrorCommand = args == null ? null : Models.SvnCommandText.Format(args, 5);
            }

            IsBusy = false;
        }

        /// <summary>Stops a running read. An update is not stopped.</summary>
        public void Cancel()
        {
            _cancellation?.Cancel();
        }

        public async Task UpdateAsync()
        {
            if (!CanUpdate)
                return;

            IsUpdating = true;
            IsBusy = true;
            ErrorText = ErrorCommand = Notice = null;

            var result = await _repository.UpdateAsync();

            switch (result.State)
            {
                case Models.SvnUpdateState.Busy:
                    ErrorText = _repository.IsClosed
                        ? "The tab of this working copy is closed: nothing was updated."
                        : "Another command is running in this working copy. Try again when it is finished.";
                    break;
                case Models.SvnUpdateState.Refused:
                    Clear();
                    ShowConflicts(result.Conflicts, "The update was not started.");
                    break;
                case Models.SvnUpdateState.Failed:
                    await ShowFailureAsync(result);
                    break;
                default:
                    var text = DescribeRevisions(result);
                    if (result.Conflicts.Count == 0)
                    {
                        Models.Notification.Send(_repository.FullPath, text, false);
                        IsUpdating = false;
                        Completed?.Invoke();
                        break;
                    }

                    Clear();
                    Notice = text;
                    ShowConflicts(result.Conflicts, "The update brought conflicts.");
                    break;
            }

            IsUpdating = false;
            IsBusy = false;
        }

        /// <summary>A part of the files may be updated: the list is read again, the error of the update stays.</summary>
        private async Task ShowFailureAsync(Models.SvnUpdateResult result)
        {
            Clear();
            IsUpdating = false;
            ErrorText = result.Error;
            ErrorCommand = result.Command;
            if (result.NewRevision.Length > 0 && result.NewRevision != result.OldRevision)
                Notice = $"The root of the working copy is marked r{result.NewRevision}, it was r{result.OldRevision}, but the update is not complete.";

            ShowConflicts(result.Conflicts, "The working copy has conflicts.");

            try
            {
                await ReadAsync();
            }
            catch
            {
                // E.g. the server is gone: `Refresh` reads it later.
            }
        }

        private async Task ReadAsync()
        {
            Clear();
            _cancellation = new CancellationTokenSource();

            var (info, plan) = await _repository.CheckUpdateAsync(_cancellation.Token);

            Url = info.Url;
            RevisionText = plan.HeadRevision > 0
                ? $"Working copy at r{info.Revision}, HEAD is r{plan.HeadRevision}"
                : $"Working copy at r{info.Revision}";
            // Without HEAD the whole folder is "deleted on server": there is nothing to choose from.
            Rows = plan.HeadRevision > 0 ? plan.Rows : [];
            Restored = plan.HeadRevision > 0 ? plan.Restored : [];
            ShowConflicts(plan.Conflicts, "Update is not possible.");

            if (plan.HeadRevision == 0)
                Notice = "The folder of this working copy is not in the repository anymore.";
            else if (plan.Rows.Count == 0 && plan.CanUpdate)
                Notice ??= "No incoming changes. Update still moves the working copy to HEAD.";

            _canUpdate = plan.CanUpdate;
            OnPropertyChanged(nameof(CanUpdate));
        }

        private void Clear()
        {
            _canUpdate = false;
            OnPropertyChanged(nameof(CanUpdate));
            Rows = [];
            Restored = [];
            RevisionText = null;
            ConflictsText = null;
        }

        private void ShowConflicts(List<Models.SvnConflict> conflicts, string head)
        {
            if (conflicts.Count == 0)
            {
                ConflictsText = null;
                return;
            }

            const int max = 100;
            var lines = string.Join('\n', conflicts.Take(max).Select(x => $"  {x.Path} ({x.Kinds} conflict)"));
            if (conflicts.Count > max)
                lines += $"\n  ... and {conflicts.Count - max} more";

            ConflictsText = $"{head} Resolve the conflicts with the Resolve button: these files cannot be committed until then.\n{lines}";
        }

        private static string DescribeRevisions(Models.SvnUpdateResult result)
        {
            // The same revision: nothing was incoming, or a failed update had already marked the root with it.
            return result.OldRevision == result.NewRevision
                ? $"Updated to revision {result.NewRevision}."
                : $"Updated from revision {result.OldRevision} to revision {result.NewRevision}.";
        }

        private readonly SvnRepository _repository;
        private CancellationTokenSource _cancellation = null;
        private string _url;
        private string _revisionText = null;
        private List<Models.SvnUpdateRow> _rows = [];
        private List<string> _restored = [];
        private bool _isBusy = false;
        private bool _isUpdating = false;
        private bool _canUpdate = false;
        private string _notice = null;
        private string _conflictsText = null;
        private string _errorText = null;
        private string _errorCommand = null;
    }
}
