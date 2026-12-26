using System;
using System.Collections.Generic;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>A file or a folder of the tree of a past revision, see `SvnRevisionFiles`.</summary>
    public class SvnRevisionFile : ObservableObject
    {
        public string Name { get; }

        /// <summary>From the root of the tree, without slashes around. Empty for the root.</summary>
        public string Path { get; }

        /// <summary>0 for the entries of the root, -1 for the root itself, which has no row.</summary>
        public int Depth { get; }

        public bool IsFolder { get; }

        public long Size { get; }

        /// <summary>Revision, author and date of the last change.</summary>
        public string Details { get; }

        /// <summary>Folders first, null until the folder is loaded.</summary>
        public List<SvnRevisionFile> Children
        {
            get => _children;
            set
            {
                if (SetProperty(ref _children, value))
                    OnPropertyChanged(nameof(CanExpand));
            }
        }

        public bool CanExpand => IsFolder && (_children == null || _children.Count > 0);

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

        /// <summary>The root of the tree.</summary>
        public SvnRevisionFile()
        {
            Name = "";
            Path = "";
            Depth = -1;
            IsFolder = true;
            _isExpanded = true;
        }

        public SvnRevisionFile(SvnRevisionFile parent, Models.SvnListEntry entry)
        {
            Name = entry.Name;
            Path = parent.Path.Length == 0 ? entry.Name : $"{parent.Path}/{entry.Name}";
            Depth = parent.Depth + 1;
            IsFolder = entry.IsDirectory;
            Size = entry.Size;

            Details = $"r{entry.Revision}";
            if (entry.Author.Length > 0)
                Details += $" · {entry.Author}";
            if (entry.Date > DateTimeOffset.UnixEpoch)
                Details += $" · {Models.DateTimeFormat.Format(entry.Date.LocalDateTime)}";
        }

        private List<SvnRevisionFile> _children = null;
        private bool _isExpanded = false;
        private bool _isLoading = false;
        private string _errorText = null;
    }
}
