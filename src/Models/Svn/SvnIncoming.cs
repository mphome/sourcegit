using System.Collections.Generic;

namespace SourceGit.Models
{
    /// <summary>
    ///     One `repos-status` of `svn status -u`: what an update brings to `Path`. `LocalItem` is the `wc-status`
    ///     of the same entry, kept here because the status of the working copy does not list ignored files.
    /// </summary>
    public record SvnIncomingChange(string Path, string Item, string Props, string LocalItem, bool IsDirectory);

    /// <summary>
    ///     What `svn status -u` tells about the server. `HeadRevision` is 0 when it is not given: the folder of the
    ///     working copy is not in the repository anymore. `Missing` are the files and folders of the repository
    ///     which are gone from disk.
    /// </summary>
    public record SvnIncoming(long HeadRevision, List<SvnIncomingChange> Changes, List<string> Missing);
}
