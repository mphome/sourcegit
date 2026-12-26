using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    public class SvnRenameChangelist : Popup
    {
        public string OldName { get; }

        [CustomValidation(typeof(SvnRenameChangelist), nameof(ValidateName))]
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value, true);
        }

        public SvnRenameChangelist(SvnRepository repository, string name)
        {
            _repository = repository;
            OldName = name;
            _name = name;
        }

        public static ValidationResult ValidateName(string name, ValidationContext context)
        {
            var popup = (SvnRenameChangelist)context.ObjectInstance;
            var trimmed = (name ?? "").Trim();
            var error = popup._repository.CheckChangelistName(trimmed);

            // Case matters, as for `svn`.
            if (error == null && popup._repository.GetChangelistNames().Contains(trimmed))
                error = "A changelist with this name already exists!";

            return error == null ? ValidationResult.Success : new ValidationResult(error);
        }

        public override async Task<bool> Sure()
        {
            if (_repository.IsWriting)
                return false;

            ProgressDescription = "Renaming the changelist...";
            await _repository.RenameChangelistAsync(OldName, _name.Trim());
            return true;
        }

        private readonly SvnRepository _repository;
        private string _name;
    }
}
