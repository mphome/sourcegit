namespace SourceGit.Models
{
    /// <summary>
    ///     One changed path of a revision. The state shared with the display controls is kept in `WorkTree`.
    ///     `Path` is for display: relative to the common folder of the revision. `OriginalPath` is set for moves only,
    ///     relative too, or from `/` when it is outside of that folder. `svn` and the cache use `RepositoryPath`.
    /// </summary>
    public class SvnRevisionChange : Change
    {
        public long Revision { get; set; } = 0;

        /// <summary>Full path inside the repository, without the leading `/`.</summary>
        public string RepositoryPath { get; set; } = "";

        /// <summary>`A`, `D`, `M` or `R`. A move is its `A` half, `WorkTree` is then `Renamed`.</summary>
        public string Action { get; set; } = "";

        /// <summary>`file`, `dir`, or empty when the server does not tell.</summary>
        public string Kind { get; set; } = "";

        /// <summary>Source of a copy or a move, or empty.</summary>
        public string CopyFromPath { get; set; } = "";

        public long CopyFromRevision { get; set; } = 0;

        /// <summary>Null when the server does not tell. Meaningless for a deleted path.</summary>
        public bool? TextModified { get; set; } = null;

        public bool? PropertiesModified { get; set; } = null;

        /// <summary>The action and the source of a copy, shown above the diff.</summary>
        public string StatusText
        {
            get
            {
                var action = Action switch
                {
                    "A" => "added",
                    "D" => "deleted",
                    "R" => "replaced",
                    _ => "modified",
                };

                if (Action == "M" && PropertiesModified == true)
                    action = TextModified == false ? "properties modified" : "modified, properties modified";

                if (CopyFromPath.Length == 0)
                    return action;

                var source = $"from /{CopyFromPath}@{CopyFromRevision}";
                return WorkTree == ChangeState.Renamed ? $"moved {source}" : $"{action}, copied {source}";
            }
        }
    }
}
