using System;
using System.Collections.Generic;
using System.Linq;

namespace SourceGit.Models
{
    /// <summary>An unresolved conflict: `Kinds` is some of `text`, `property` and `tree`.</summary>
    public record SvnConflict(string Path, string Kinds)
    {
        public static List<SvnConflict> Find(IEnumerable<SvnChange> changes)
        {
            var found = new List<SvnConflict>();
            foreach (var change in changes)
            {
                var kinds = new List<string>();
                if (change.Item == "conflicted")
                    kinds.Add("text");
                if (change.Props == "conflicted")
                    kinds.Add("property");
                if (change.IsTreeConflicted)
                    kinds.Add("tree");

                if (kinds.Count > 0)
                    found.Add(new SvnConflict(change.Path, string.Join(", ", kinds)));
            }

            found.Sort((l, r) => NumericSort.Compare(l.Path, r.Path));
            return found;
        }
    }

    /// <summary>One incoming change. `Note` tells how it may collide with the working copy, or is empty.</summary>
    public record SvnUpdateRow(Change Change, string Action, string Note);

    /// <summary>What an update would meet, built from a status with `-u`. Nothing is read from disk.</summary>
    public class SvnUpdatePlan
    {
        /// <summary>The rows with a possible collision first.</summary>
        public List<SvnUpdateRow> Rows { get; } = [];

        /// <summary>Missing files and folders which the update brings back.</summary>
        public List<string> Restored { get; } = [];

        public List<SvnConflict> Conflicts { get; private set; } = [];

        public long HeadRevision { get; private set; } = 0;

        public bool CanUpdate => Conflicts.Count == 0 && HeadRevision > 0;

        public static SvnUpdatePlan Build(SvnIncoming incoming, SvnStatus status)
        {
            var plan = new SvnUpdatePlan
            {
                Conflicts = SvnConflict.Find(status.Changes),
                HeadRevision = incoming.HeadRevision,
            };

            var local = new Dictionary<string, SvnChange>(StringComparer.Ordinal);
            foreach (var change in status.Changes)
                local[change.Path] = change;

            // What is changed here: an update cannot just replace or remove it.
            var changed = status.Changes.Where(IsLocalChange).Select(x => x.Path).ToList();
            foreach (var change in incoming.Changes)
            {
                plan.Rows.Add(new SvnUpdateRow(
                    new Change { Path = change.Path, WorkTree = GetState(change) },
                    change.Item is "none" or "normal" ? "properties" : change.Item,
                    GetNote(change, local, changed)));
            }

            plan.Rows.Sort((l, r) => (l.Note.Length == 0) != (r.Note.Length == 0)
                ? (l.Note.Length == 0).CompareTo(r.Note.Length == 0)
                : NumericSort.Compare(l.Change.Path, r.Change.Path));

            // A missing file which the server has deleted or replaced is not restored.
            var removed = incoming.Changes.Where(x => x.Item is "deleted" or "replaced").Select(x => x.Path).ToList();
            plan.Restored.AddRange(incoming.Missing.Where(x => !removed.Exists(folder => x == folder || IsInside(x, folder))));
            plan.Restored.Sort(NumericSort.Compare);
            return plan;
        }

        private static string GetNote(SvnIncomingChange change, Dictionary<string, SvnChange> local, List<string> changed)
        {
            if (change.LocalItem is "unversioned" or "ignored")
                return change.Item is "added" or "replaced" ? "same name exists locally" : "";

            if (change.LocalItem is "added" && change.Item == "added")
                return "same name exists locally";

            local.TryGetValue(change.Path, out var own);
            if (change.Item is "deleted" or "replaced")
            {
                var isChanged = own != null && IsLocalChange(own) || changed.Exists(x => IsInside(x, change.Path));
                return isChanged ? $"{change.Item} on server, changed locally" : "";
            }

            if (own != null && IsLocalChange(own))
            {
                if (own.Item == "deleted")
                    return own.MovedTo.Length > 0 ? "moved locally" : "deleted locally";

                return "changed locally";
            }

            var path = change.Path;
            for (var sep = path.LastIndexOf('/'); sep > 0; sep = path.LastIndexOf('/', sep - 1))
            {
                if (local.TryGetValue(path.Substring(0, sep), out var parent) && parent.Item is "deleted" or "replaced")
                    return parent.MovedTo.Length > 0 ? "its folder is moved locally" : "its folder is deleted locally";
            }

            return "";
        }

        /// <summary>Not a missing or an unversioned entry: an update restores the first and leaves the second.</summary>
        private static bool IsLocalChange(SvnChange change)
        {
            if (change.IsTreeConflicted || change.Props is "modified" or "conflicted")
                return true;

            return change.Item is not ("normal" or "none" or "" or "missing" or "incomplete" or "unversioned");
        }

        private static ChangeState GetState(SvnIncomingChange change)
        {
            return change.Item switch
            {
                "added" => ChangeState.Added,
                "deleted" => ChangeState.Deleted,
                _ => ChangeState.Modified,
            };
        }

        private static bool IsInside(string path, string folder)
        {
            // The root contains everything.
            if (folder == ".")
                return path != ".";

            return path.Length > folder.Length && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.Ordinal);
        }
    }
}
