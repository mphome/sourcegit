using System;
using System.Collections.Generic;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.Models
{
    /// <summary>One entry of `svn log`.</summary>
    public class SvnRevision : ObservableObject
    {
        public long Revision { get; set; } = 0;

        /// <summary>Empty when the revision has no author.</summary>
        public string Author { get; set; } = "";

        public DateTimeOffset Date { get; set; } = default;
        public string Message { get; set; } = "";
        public List<SvnRevisionChange> Changes { get; set; } = [];

        /// <summary>The folder which contains all changed paths, without slashes around. Empty for the root.</summary>
        public string CommonFolder { get; private set; } = "";

        /// <summary>Unix time for the date controls, which cannot show a missing date: see `HasDate`.</summary>
        public ulong Timestamp => HasDate ? (ulong)Date.ToUnixTimeSeconds() : 0;

        public bool HasDate => Date > DateTimeOffset.UnixEpoch;

        /// <summary>Set by the history which shows this entry.</summary>
        public bool IsWorkingRevision
        {
            get => _isWorkingRevision;
            set => SetProperty(ref _isWorkingRevision, value);
        }

        /// <summary>First line of the message.</summary>
        public string Subject
        {
            get
            {
                var message = Message.TrimStart('\r', '\n');
                var end = message.IndexOfAny(['\r', '\n']);
                return end < 0 ? message : message.Substring(0, end);
            }
        }

        /// <summary>Finds `CommonFolder` and sets the display paths of the changes relative to it.</summary>
        public void SetDisplayPaths()
        {
            string[] common = null;
            var length = 0;
            foreach (var change in Changes)
            {
                // The folders of the path: for a changed folder, the ones it is in.
                var segments = change.RepositoryPath.Split('/');
                var folders = segments.Length - 1;
                if (common == null)
                {
                    common = segments;
                    length = folders;
                    continue;
                }

                var same = 0;
                while (same < length && same < folders && string.Equals(common[same], segments[same], StringComparison.Ordinal))
                    same++;

                length = same;
            }

            CommonFolder = common == null ? "" : string.Join('/', common, 0, length);
            var prefix = CommonFolder.Length == 0 ? "" : CommonFolder + "/";

            foreach (var change in Changes)
            {
                var path = change.RepositoryPath.Substring(prefix.Length);
                change.Path = path.Length == 0 ? "." : path;

                if (change.WorkTree == ChangeState.Renamed)
                {
                    change.OriginalPath = change.CopyFromPath.StartsWith(prefix, StringComparison.Ordinal)
                        ? change.CopyFromPath.Substring(prefix.Length)
                        : "/" + change.CopyFromPath;
                }
            }
        }

        private bool _isWorkingRevision = false;
    }
}
