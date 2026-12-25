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
        public bool ShowFolder => !Name.Equals(Folder, StringComparison.Ordinal);

        public SvnWorkingCopyItem(string fullPath, string branchName, bool isCurrent)
        {
            FullPath = fullPath;
            Folder = Path.GetFileName(fullPath);
            Name = branchName.Length > 0 ? branchName : Folder;
            IsCurrent = isCurrent;
        }
    }
}
