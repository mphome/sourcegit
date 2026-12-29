using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    /// <summary>Confirmation: the list of what goes to the Recycle Bin and of what stays.</summary>
    public class SvnDeleteUnversioned : Popup
    {
        /// <summary>A line of each path which is deleted.</summary>
        public List<string> Targets
        {
            get => _targets;
            private set => SetProperty(ref _targets, value);
        }

        /// <summary>A line of each selected path which stays, with the reason.</summary>
        public List<string> Refused
        {
            get => _refused;
            private set
            {
                if (SetProperty(ref _refused, value))
                    OnPropertyChanged(nameof(HasRefused));
            }
        }

        public bool HasRefused => _refused.Count > 0;

        public string CountText
        {
            get => _countText;
            private set => SetProperty(ref _countText, value);
        }

        /// <summary>Why nothing can be deleted, or null.</summary>
        public string Error
        {
            get => _error;
            private set => SetProperty(ref _error, value);
        }

        /// <summary>The check of the selected paths, running since the dialog is created.</summary>
        public Task Checking { get; }

        /// <summary>`items` are unversioned.</summary>
        public SvnDeleteUnversioned(SvnRepository repository, List<Models.SvnChange> items)
        {
            _repository = repository;
            Checking = CheckAsync(items.ConvertAll(x => x.Path));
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
                ProgressDescription = "Moving to the Recycle Bin...";
                await _repository.DeleteUnversionedAsync(_plan.Targets);
            }

            return true;
        }

        private async Task CheckAsync(List<string> paths)
        {
            try
            {
                var plan = await _repository.CheckDeleteAsync(paths);
                if (plan.Blocked != null)
                {
                    Error = plan.Blocked;
                    CountText = "Nothing is deleted.";
                    return;
                }

                var folders = 0;
                var lines = new List<string>();
                foreach (var target in plan.Targets)
                {
                    if (target.IsDirectory)
                    {
                        folders++;
                        lines.Add($"{target.Path}/  (folder, files inside: {target.Files})");
                    }
                    else
                    {
                        lines.Add(target.Path);
                    }
                }

                _plan = plan;
                Targets = lines;
                Refused = plan.Refused.ConvertAll(x => $"{x.Path}: {x.Reason}");
                CountText = $"Files: {plan.Targets.Count - folders}, folders: {folders}";
            }
            catch (Exception e)
            {
                Error = e.Message;
                CountText = "Nothing is deleted.";
            }
        }

        private readonly SvnRepository _repository;
        private Models.SvnDeletePlan _plan = null;
        private List<string> _targets = [];
        private List<string> _refused = [];
        private string _countText = "Checking the files...";
        private string _error = null;
    }
}
