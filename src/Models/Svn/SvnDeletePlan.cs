using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SourceGit.Models
{
    /// <summary>An unversioned file or folder which goes to the Recycle Bin. `Files` are the files of a folder.</summary>
    public record SvnDeleteTarget(string Path, bool IsDirectory, int Files);

    /// <summary>Why a selected path stays. `IsGone`: it is not unversioned anymore, nothing is lost by skipping it.</summary>
    public record SvnDeleteRefusal(string Path, string Reason, bool IsGone = false);

    /// <summary>What of the selected paths may be deleted. `Blocked`: why nothing at all may be, or null.</summary>
    public record SvnDeletePlan(List<SvnDeleteTarget> Targets, List<SvnDeleteRefusal> Refused, string Blocked = null)
    {
        /// <summary>
        ///     `paths` are relative to `root`, `status` and `conflicts` are fresh. Reads the disk: not for the UI
        ///     thread. The folders are read to their end: a repository deep inside must be seen.
        /// </summary>
        public static SvnDeletePlan Build(string root, IReadOnlyList<string> paths, IReadOnlyList<SvnChange> status, IReadOnlyList<SvnConflictInfo> conflicts)
        {
            var unreachable = conflicts.Where(x => x.IsUnreachable).Select(x => x.Path).ToList();
            if (unreachable.Count > 0)
            {
                return new([], [], "Nothing can be deleted: `svn` cannot be asked about the conflict of\n  " +
                    $"{string.Join("\n  ", unreachable)}\nso the names of its conflict files are unknown. Resolve it first, e.g. in TortoiseSVN.");
            }

            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var conflictFiles = GetConflictFiles(conflicts, comparer);
            var unversioned = status.Where(SvnAdd.CanAdd).ToDictionary(x => x.Path, StringComparer.Ordinal);
            var targets = new List<SvnDeleteTarget>();
            var refused = new List<SvnDeleteRefusal>();

            foreach (var path in paths)
            {
                if (!unversioned.ContainsKey(path))
                {
                    refused.Add(new(path, "not unversioned anymore", true));
                    continue;
                }

                var full = System.IO.Path.Combine(root, path);
                var isDirectory = Directory.Exists(full);
                var name = System.IO.Path.GetFileName(path);

                if (conflictFiles.Contains(path) || conflictFiles.Any(x => IsInside(x, path, comparer)))
                {
                    refused.Add(new(path, "a file of an unresolved conflict: `svn resolve` needs it"));
                }
                else if (SvnLink.IsLink(isDirectory ? new DirectoryInfo(full) : new FileInfo(full)))
                {
                    refused.Add(new(path, "a link or junction"));
                }
                else if (!isDirectory)
                {
                    if (name is ".git" or ".svn")
                        refused.Add(new(path, "belongs to another repository"));
                    else
                        targets.Add(new(path, false, 0));
                }
                else
                {
                    var scan = SvnFolderScan.Run([full], CancellationToken.None, int.MaxValue);
                    if (scan.HasMetadata)
                        refused.Add(new(path, "there is a .git or .svn inside: it is another repository"));
                    else if (scan.HasLongPath)
                        refused.Add(new(path, "there are paths inside which are too long for the Recycle Bin"));
                    else
                        targets.Add(new(path, true, scan.Files));
                }
            }

            return new(targets, refused);
        }

        /// <summary>
        ///     The conflict files relative to the root. They lie next to the conflicted file, the `.prej` of a folder
        ///     inside of it. Only their names are taken: `svn` may write another form of the path of the root.
        /// </summary>
        private static HashSet<string> GetConflictFiles(IReadOnlyList<SvnConflictInfo> conflicts, StringComparer comparer)
        {
            var files = new HashSet<string>(comparer);
            foreach (var conflict in conflicts)
            {
                var folder = conflict.IsDirectory ? conflict.Path : conflict.Path[..Math.Max(0, conflict.Path.LastIndexOf('/'))];
                if (folder == ".")
                    folder = "";

                foreach (var file in new[] { conflict.BaseFile, conflict.MineFile, conflict.TheirsFile, conflict.PropertyFile })
                {
                    if (file.Length == 0)
                        continue;

                    var name = System.IO.Path.GetFileName(file.Replace('\\', '/'));
                    files.Add(folder.Length == 0 ? name : $"{folder}/{name}");
                }
            }

            return files;
        }

        private static bool IsInside(string path, string parent, StringComparer comparer)
        {
            return path.Length > parent.Length && path[parent.Length] == '/' && comparer.Equals(path[..parent.Length], parent);
        }
    }
}
