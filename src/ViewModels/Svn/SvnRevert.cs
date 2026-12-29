using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    /// <summary>Confirmation: what `svn revert` will do with each entry, and what stays.</summary>
    public class SvnRevert : Popup
    {
        /// <summary>A line of each entry which is reverted.</summary>
        public List<string> Rows
        {
            get => _rows;
            private set => SetProperty(ref _rows, value);
        }

        /// <summary>A line of each entry which stays, with the reason.</summary>
        public List<string> Blocked
        {
            get => _blocked;
            private set
            {
                if (SetProperty(ref _blocked, value))
                    OnPropertyChanged(nameof(HasBlocked));
            }
        }

        public bool HasBlocked => _blocked.Count > 0;

        public string CountText
        {
            get => _countText;
            private set => SetProperty(ref _countText, value);
        }

        public string RestoreText => _repository.CanRecycle
            ? "The content of changed files goes to the Recycle Bin. Property changes cannot be restored."
            : "There is no Recycle Bin on this system: nothing can be restored.";

        /// <summary>Why the list could not be built, or null.</summary>
        public string Error
        {
            get => _error;
            private set => SetProperty(ref _error, value);
        }

        /// <summary>The check of the selected paths, running since the dialog is created.</summary>
        public Task Checking { get; }

        /// <summary>`changelist` of the reverted files, or null.</summary>
        public SvnRevert(SvnRepository repository, List<Models.SvnChange> items, string changelist = null)
        {
            _repository = repository;
            _changelist = changelist;
            _paths = items.ConvertAll(x => x.Path);
            Checking = CheckAsync();
        }

        public override async Task<bool> Sure()
        {
            if (_repository.IsWriting)
                return false;

            if (!Checking.IsCompleted)
            {
                // The button was pressed before the list was shown: the user must see it first.
                ProgressDescription = "Checking the files...";
                await Checking;
                return false;
            }

            if (_plan is { Targets.Count: > 0 })
            {
                ProgressDescription = "Reverting...";
                await _repository.RevertAsync(_paths, _plan.Signature, _changelist);
            }

            return true;
        }

        private async Task CheckAsync()
        {
            try
            {
                var plan = await _repository.CheckRevertAsync(_paths);
                _plan = plan;
                Rows = plan.Rows.ConvertAll(x => x.Note.Length > 0
                    ? $"{x.Change.Path}: {x.Effect}  ({x.Note})"
                    : $"{x.Change.Path}: {x.Effect}");
                Blocked = plan.Blocked.ConvertAll(x => $"{x.Path}: {x.Reason}");
                CountText = plan.Rows.Count > 0 ? $"To revert: {plan.Rows.Count}" : "Nothing can be reverted.";
            }
            catch (Exception e)
            {
                Error = e.Message;
                CountText = "Nothing is reverted.";
            }
        }

        private readonly SvnRepository _repository;
        private readonly string _changelist;
        private readonly List<string> _paths;
        private Models.SvnRevertPlan _plan = null;
        private List<string> _rows = [];
        private List<string> _blocked = [];
        private string _countText = "Checking the files...";
        private string _error = null;
    }
}
