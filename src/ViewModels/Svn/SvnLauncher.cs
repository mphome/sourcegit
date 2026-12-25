using System;

namespace SourceGit.ViewModels
{
    /// <summary>SVN tabs of the launcher. `Launcher.cs` only calls into this file.</summary>
    public partial class Launcher
    {
        public void OpenSvnWorkingCopy(string path)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var one in Pages)
            {
                if (one.Node.Id.Equals(path, comparison))
                {
                    ActivePage = one;
                    return;
                }
            }

            OpenRepositoryInTab(path, null);
        }

        private bool TryOpenSvnFromPath(string path)
        {
            var root = Models.SvnWorkingCopy.FindRoot(path);
            if (root == null)
                return false;

            var node = Preferences.Instance.FindOrAddNodeByRepositoryPath(root, null, false);
            Welcome.Instance.Refresh();
            OpenRepositoryInTab(node, null);
            return true;
        }

        private void OpenSvnInTab(RepositoryNode node, LauncherPage page)
        {
            var svn = new SvnRepository(node.Id);

            // Same page selection as for a Git repository.
            if (page == null && _activePage is { Node.IsRepository: false })
                page = _activePage;

            if (page == null)
            {
                page = new LauncherPage { Node = node, Data = svn };
                Pages.Add(page);
            }
            else
            {
                page.Node = node;
                page.Data = svn;
            }

            _activeWorkspace.Repositories.Clear();
            foreach (var p in Pages)
            {
                if (p.Data is Repository r)
                    _activeWorkspace.Repositories.Add(r.FullPath);
                else if (p.Data is SvnRepository s)
                    _activeWorkspace.Repositories.Add(s.FullPath);
            }

            if (_activePage == page)
                PostActivePageChanged();
            else
                ActivePage = page;

            svn.Refresh();
        }

        /// <summary>Closing the only tab turns it into the welcome page instead of quitting.</summary>
        private bool TryResetLastSvnTab(LauncherPage last)
        {
            if (last.Data is not SvnRepository svn)
                return false;

            _activeWorkspace.Repositories.Clear();
            _activeWorkspace.ActiveIdx = 0;
            svn.Close();

            Welcome.Instance.ClearSearchFilter();
            last.Node = new RepositoryNode() { Id = Guid.NewGuid().ToString() };
            last.Data = Welcome.Instance;
            last.Popup?.Cleanup();
            last.Popup = null;

            PostActivePageChanged();
            GC.Collect();
            return true;
        }

        private void CloseSvnInTab(LauncherPage page, bool removeFromWorkspace)
        {
            if (page.Data is not SvnRepository svn)
                return;

            if (removeFromWorkspace)
                _activeWorkspace.Repositories.Remove(svn.FullPath);

            svn.Close();
        }
    }
}
