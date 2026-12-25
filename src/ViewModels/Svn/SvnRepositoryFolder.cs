using System;
using System.Collections.Generic;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>One folder of the `Repository` tree, see `SvnRepositoryTree`.</summary>
    public class SvnRepositoryFolder : ObservableObject
    {
        public string Name { get; }

        /// <summary>Path inside the repository, without slashes around. Empty for the root.</summary>
        public string Path { get; }

        /// <summary>0 for the folders of the root, -1 for the root itself, which has no row.</summary>
        public int Depth { get; }

        /// <summary>Of the last change.</summary>
        public long Revision { get; private set; } = 0;
        public string Author { get; private set; } = "";
        public DateTimeOffset Date { get; private set; } = default;

        public string Details
        {
            get
            {
                var text = $"^/{Path}\nr{Revision}";
                if (Author.Length > 0)
                    text += $" · {Author}";
                if (Date > DateTimeOffset.UnixEpoch)
                    text += $" · {Models.DateTimeFormat.Format(Date.LocalDateTime)}";

                return text;
            }
        }

        /// <summary>Null until the folder is loaded.</summary>
        public List<SvnRepositoryFolder> Children
        {
            get => _children;
            set
            {
                if (SetProperty(ref _children, value))
                    OnPropertyChanged(nameof(CanExpand));
            }
        }

        public bool CanExpand => _children == null || _children.Count > 0;

        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }

        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        public string ErrorText
        {
            get => _errorText;
            set
            {
                if (SetProperty(ref _errorText, value))
                    OnPropertyChanged(nameof(HasError));
            }
        }

        public bool HasError => _errorText != null;

        /// <summary>Working copies of this folder next to the open one.</summary>
        public List<SvnWorkingCopyItem> WorkingCopies
        {
            get => _workingCopies;
            set
            {
                if (SetProperty(ref _workingCopies, value))
                {
                    OnPropertyChanged(nameof(HasWorkingCopy));
                    OnPropertyChanged(nameof(WorkingCopiesText));
                }
            }
        }

        public bool HasWorkingCopy => _workingCopies.Count > 0;

        public string WorkingCopiesText => string.Join('\n', _workingCopies.ConvertAll(x => x.FullPath));

        public SvnRepositoryFolder(string name, string path, int depth)
        {
            Name = name;
            Path = path;
            Depth = depth;
        }

        public void SetLastChange(Models.SvnListEntry entry)
        {
            if (Revision == entry.Revision && Author == entry.Author && Date == entry.Date)
                return;

            Revision = entry.Revision;
            Author = entry.Author;
            Date = entry.Date;
            OnPropertyChanged(nameof(Details));
        }

        private List<SvnRepositoryFolder> _children = null;
        private List<SvnWorkingCopyItem> _workingCopies = [];
        private bool _isExpanded = false;
        private bool _isLoading = false;
        private string _errorText = null;
    }
}
