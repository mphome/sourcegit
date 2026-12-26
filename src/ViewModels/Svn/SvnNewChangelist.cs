using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    /// <summary>Moves files into a changelist with a typed name, or adds unversioned files and puts them there.</summary>
    public class SvnNewChangelist : Popup
    {
        public string CountText => _added == null ? $"Files to move: {_paths.Count}" : $"Files to add: {_added.Count}";

        [CustomValidation(typeof(SvnNewChangelist), nameof(ValidateName))]
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value, true);
        }

        public SvnNewChangelist(SvnRepository repository, List<string> paths)
        {
            _repository = repository;
            _paths = paths;
        }

        /// <summary>`files` are unversioned; folders need `SvnAddFolders`.</summary>
        public SvnNewChangelist(SvnRepository repository, List<Models.SvnChange> files)
        {
            _repository = repository;
            _added = files;
        }

        public static ValidationResult ValidateName(string name, ValidationContext context)
        {
            var popup = (SvnNewChangelist)context.ObjectInstance;
            var error = popup._repository.CheckChangelistName((name ?? "").Trim());
            return error == null ? ValidationResult.Success : new ValidationResult(error);
        }

        public override async Task<bool> Sure()
        {
            if (_repository.IsWriting)
                return false;

            if (_added == null)
            {
                ProgressDescription = "Moving files to the changelist...";
                await _repository.MoveToChangelistAsync(_paths, _name.Trim());
            }
            else
            {
                ProgressDescription = "Adding files...";
                await _repository.AddAsync(_added, false, _name.Trim());
            }

            // A failure is shown by the page.
            return true;
        }

        private readonly SvnRepository _repository;
        private readonly List<string> _paths = null;
        private readonly List<Models.SvnChange> _added = null;
        private string _name = "";
    }
}
