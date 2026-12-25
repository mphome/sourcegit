using System;
using System.IO;

namespace SourceGit.ViewModels
{
    /// <summary>One row of the `Working copies` list.</summary>
    public class SvnWorkingCopyItem
    {
        public string FullPath { get; }
        public string Name { get; }
        public string Folder { get; }
        public bool IsCurrent { get; }

        /// <summary>Path of the branch inside the repository, see `SvnHistory.GetPath`.</summary>
        public string BranchPath { get; }

        /// <summary>Revision of the root of the working copy, or 0 when unknown.</summary>
        public long Revision { get; }
        public bool ShowFolder => !Name.Equals(Folder, StringComparison.Ordinal);

        public SvnWorkingCopyItem(string fullPath, Models.SvnInfo info, bool isCurrent)
        {
            FullPath = fullPath;
            Folder = Path.GetFileName(fullPath);
            Name = info.BranchName.Length > 0 ? info.BranchName : Folder;
            IsCurrent = isCurrent;
            BranchPath = SvnHistory.GetPath(info);
            Revision = long.TryParse(info.Revision, out var revision) ? revision : 0;
        }
    }
}
