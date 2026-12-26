using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    /// <summary>
    ///     `svn add` of a selection with unversioned folders: with their contents or alone. Also asks for the name of a
    ///     new changelist, when the added files go there.
    /// </summary>
    public class SvnAddFolders : Popup
    {
        /// <summary>The folders of the selection.</summary>
        public List<string> Folders { get; }

        /// <summary>The number of selected files besides the folders, or null.</summary>
        public string FilesText { get; }

        public bool AsksName { get; }

        /// <summary>The changelist which gets the added files, or null.</summary>
        public string Changelist { get; }

        public string ChangelistText => Changelist == null ? null : $"Added files go to the changelist '{Changelist}'.";

        [CustomValidation(typeof(SvnAddFolders), nameof(ValidateName))]
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value, true);
        }

        public bool WithContents
        {
            get => _withContents;
            set
            {
                if (SetProperty(ref _withContents, value))
                    OnPropertyChanged(nameof(FoldersOnly));
            }
        }

        public bool FoldersOnly
        {
            get => !_withContents;
            set => WithContents = !value;
        }

        public string CountText
        {
            get => _countText;
            private set => SetProperty(ref _countText, value);
        }

        /// <summary>About `.git`, `.svn` or links inside, a line for each, or null.</summary>
        public string Warning
        {
            get => _warning;
            private set => SetProperty(ref _warning, value);
        }

        /// <summary>The count of the files on disk, running since the dialog is created.</summary>
        public Task Scanning { get; }

        /// <summary>
        ///     `items` are unversioned. `asksName` for a new changelist, else `changelist` is an existing one or null.
        ///     `scan` is replaced by tests only.
        /// </summary>
        public SvnAddFolders(
            SvnRepository repository,
            List<Models.SvnChange> items,
            string changelist = null,
            bool asksName = false,
            Func<List<string>, Models.SvnFolderScan> scan = null)
        {
            _repository = repository;
            _items = items;
            Changelist = changelist;
            AsksName = asksName;
            Folders = items.Where(x => x.IsDirectory).Select(x => x.Path).ToList();

            var files = items.Count - Folders.Count;
            FilesText = files > 0 ? $"And selected files: {files}" : null;

            scan ??= folders => Models.SvnFolderScan.Run(folders.Select(x => Path.Combine(repository.FullPath, x)), CancellationToken.None);
            Scanning = ScanAsync(scan);
        }

        public static ValidationResult ValidateName(string name, ValidationContext context)
        {
            var popup = (SvnAddFolders)context.ObjectInstance;
            if (!popup.AsksName)
                return ValidationResult.Success;

            var error = popup._repository.CheckChangelistName((name ?? "").Trim());
            return error == null ? ValidationResult.Success : new ValidationResult(error);
        }

        public override async Task<bool> Sure()
        {
            if (_repository.IsWriting)
                return false;

            if (!Scanning.IsCompleted)
            {
                ProgressDescription = "Counting files...";
                await Scanning;

                // The warning came after the button was pressed: the user must see it first.
                if (Warning != null)
                    return false;
            }

            ProgressDescription = "Adding...";
            await _repository.AddAsync(_items, _withContents, AsksName ? _name.Trim() : Changelist);
            return true;
        }

        private async Task ScanAsync(Func<List<string>, Models.SvnFolderScan> scan)
        {
            try
            {
                var result = await Task.Run(() => scan(Folders));
                CountText = result.IsTruncated ? $"Files on disk: more than {result.Files}" : $"Files on disk: {result.Files}";

                var warnings = new List<string>();
                if (result.HasMetadata)
                    warnings.Add("There is a .git or .svn folder inside. 'With all contents' would add it too.");
                if (result.HasLink)
                    warnings.Add("There is a link or junction inside. SVN cannot add it: 'With all contents' would fail at it, unless it is ignored.");

                if (warnings.Count > 0)
                {
                    Warning = string.Join('\n', warnings);
                    WithContents = false;
                }
            }
            catch (Exception e)
            {
                CountText = $"Cannot count the files: {e.Message}";
            }
        }

        private readonly SvnRepository _repository;
        private readonly List<Models.SvnChange> _items;
        private string _name = "";
        private bool _withContents = true;
        private string _countText = "Counting files...";
        private string _warning = null;
    }
}
