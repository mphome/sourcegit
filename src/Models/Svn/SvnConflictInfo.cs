namespace SourceGit.Models
{
    /// <summary>
    ///     The unresolved conflicts of one path, from `svn info --xml`. `TreeReason` (what was done here) and
    ///     `TreeAction` (what the server did) are empty without a tree conflict. The files are full paths, empty
    ///     when `svn` names none. A record: two readings are equal when nothing has changed.
    /// </summary>
    public record SvnConflictInfo(string Path)
    {
        public bool IsDirectory { get; init; } = false;
        public bool HasText { get; init; } = false;
        public bool HasProperties { get; init; } = false;
        public string TreeReason { get; init; } = "";
        public string TreeAction { get; init; } = "";

        /// <summary>The name cannot be given to `svn`: nothing else is known about the conflict.</summary>
        public bool IsUnreachable { get; init; } = false;

        /// <summary>`prev-base-file`: the common ancestor.</summary>
        public string BaseFile { get; init; } = "";

        /// <summary>`prev-wc-file`. A binary file has none: the file itself is mine.</summary>
        public string MineFile { get; init; } = "";

        /// <summary>`cur-base-file`: the version of the server.</summary>
        public string TheirsFile { get; init; } = "";

        /// <summary>The `.prej` file of a property conflict.</summary>
        public string PropertyFile { get; init; } = "";

        /// <summary>Where this path was moved to here, relative to the root.</summary>
        public string MovedTo { get; init; } = "";

        public bool HasTree => TreeReason.Length > 0;
        public bool IsBinary => HasText && MineFile.Length == 0;
    }
}
