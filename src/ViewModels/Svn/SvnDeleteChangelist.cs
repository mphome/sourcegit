using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    /// <summary>Confirmation: the files of the changelist cannot be put back by one click.</summary>
    public class SvnDeleteChangelist : Popup
    {
        public string Name { get; }
        public string Text { get; }

        public SvnDeleteChangelist(SvnRepository repository, Models.SvnChangeGroup group)
        {
            _repository = repository;
            Name = group.Name;

            // Folders and sides of moves may be only shown in the group, without belonging to the changelist.
            var files = group.Changes.FindAll(x => x is Models.SvnChange { IsDirectory: false } file && file.Changelist == group.Name);
            var count = files.Count + group.Unchanged.Count;
            Text = $"Files to move to 'No changelist': {count}. Their content is not changed.";
        }

        public override async Task<bool> Sure()
        {
            if (_repository.IsWriting)
                return false;

            ProgressDescription = "Removing the changelist...";
            await _repository.RemoveChangelistAsync(Name);
            return true;
        }

        private readonly SvnRepository _repository;
    }
}
