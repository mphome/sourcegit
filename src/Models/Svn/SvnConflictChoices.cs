using System.Collections.Generic;

namespace SourceGit.Models
{
    /// <summary>
    ///     One `--accept` of `svn resolve`. `Confirm` is what is lost, null when nothing is asked. `Disabled` is why
    ///     the action cannot be run now, or null.
    /// </summary>
    public record SvnConflictAction(string Label, string Accept, string Effect)
    {
        public string Confirm { get; init; } = null;
        public bool NeedsNoMarkers { get; init; } = false;
        public string Disabled { get; init; } = null;

        public bool IsEnabled => Disabled == null;

        /// <summary>The line next to the button.</summary>
        public string Line => Disabled ?? Effect;
    }

    /// <summary>
    ///     What may be done with a conflict. Only the actions which were tried on a real repository: an unknown
    ///     combination has none. `markers` is the content of the file now, `exists` tells whether a file is on disk.
    /// </summary>
    public record SvnConflictChoices(string Kind, string Description, List<SvnConflictAction> Actions, string Hint)
    {
        /// <summary>A text conflict of a text file: an external program and the editor make sense.</summary>
        public bool CanMerge { get; init; } = false;

        public const string ElsewhereHint = "Resolve in TortoiseSVN.";

        public static SvnConflictChoices Build(SvnConflictInfo info, SvnConflictMarkers markers, bool fileExists, System.Func<string, bool> exists)
        {
            if (info.IsUnreachable)
                return new("conflict", "The command line client cannot take the name of this file.", [], ElsewhereHint);

            if (info.HasTree)
                return BuildTree(info);

            if (info.IsBinary)
                return BuildBinary(info, exists);

            if (info.HasText)
                return BuildText(info, markers, fileExists, exists);

            return BuildProperties(info, exists);
        }

        private static SvnConflictChoices BuildText(SvnConflictInfo info, SvnConflictMarkers markers, bool fileExists, System.Func<string, bool> exists)
        {
            var isComplete = exists(info.BaseFile) && exists(info.MineFile) && exists(info.TheirsFile)
                && (!info.HasProperties || exists(info.PropertyFile));
            var removed = isComplete ? null : "The conflict files (.mine, .rN) were removed: only `Mark as resolved` works.";
            var also = info.HasProperties ? " The properties are decided the same way." : "";

            var blocked = !fileExists
                ? "The file is missing."
                : markers.FirstLine > 0 ? $"Conflict markers are left, the first one at line {markers.FirstLine}." : null;

            List<SvnConflictAction> actions =
            [
                new("Mark as resolved", "working", "Keeps the file as it is now." + (info.HasProperties ? " Keeps my properties." : ""))
                {
                    NeedsNoMarkers = true,
                    Disabled = blocked,
                },
                new("Use mine for conflicts", "mine-conflict", "Mine in the conflicting places, the other server changes stay merged." + also)
                {
                    Confirm = "The server changes in the conflicting places are dropped, and also what you have edited in the file since the update." + also,
                    Disabled = removed,
                },
                new("Use theirs for conflicts", "theirs-conflict", "The server in the conflicting places, my other changes stay." + also)
                {
                    Confirm = "Your changes in the conflicting places are lost, and also what you have edited in the file since the update." + also,
                    Disabled = removed,
                },
                new("Use whole my file", "mine-full", "My file as it was before the update." + also)
                {
                    Confirm = "All server changes of this file are dropped, also those outside of the conflicts. The next commit removes them from the server." + also,
                    Disabled = removed,
                },
                new("Use whole server file", "theirs-full", "The file of the server." + also)
                {
                    Confirm = "All your changes of this file are lost, also those outside of the conflicts." + also,
                    Disabled = removed,
                },
            ];

            return new(info.HasProperties ? "text and properties" : "text", "The server and this working copy changed the same lines.", actions, null)
            {
                CanMerge = isComplete,
            };
        }

        private static SvnConflictChoices BuildBinary(SvnConflictInfo info, System.Func<string, bool> exists)
        {
            var removed = exists(info.BaseFile) && exists(info.TheirsFile) ? null : "The conflict files (.rN) were removed.";
            var also = info.HasProperties ? " The properties are decided the same way." : "";

            List<SvnConflictAction> actions =
            [
                new("Use my file", "mine-full", "Keeps my file, the next commit replaces the one of the server." + also) { Disabled = removed },
                new("Use server file", "theirs-full", "Takes the file of the server." + also)
                {
                    Confirm = "Your file is replaced by the one of the server: your changes are lost." + also,
                    Disabled = removed,
                },
            ];

            return new(info.HasProperties ? "binary and properties" : "binary", "The server and this working copy changed this binary file.", actions, removed == null ? null : ElsewhereHint);
        }

        private static SvnConflictChoices BuildProperties(SvnConflictInfo info, System.Func<string, bool> exists)
        {
            var removed = exists(info.PropertyFile) ? null : "The .prej file was removed.";
            List<SvnConflictAction> actions =
            [
                new("Keep my properties", "mine-full", "Keeps my values, the next commit replaces those of the server.") { Disabled = removed },
                new("Use server properties", "theirs-full", "Takes the values of the server.")
                {
                    Confirm = "Your changes of the conflicting properties are lost.",
                    Disabled = removed,
                },
            ];

            return new("properties", "The server and this working copy changed the same properties.", actions, removed == null ? null : ElsewhereHint);
        }

        private static SvnConflictChoices BuildTree(SvnConflictInfo info)
        {
            var what = info.IsDirectory ? "folder" : "file";
            var mine = info.TreeReason switch
            {
                "edit" => $"You changed this {what}",
                "delete" => $"You deleted this {what}",
                "add" => $"You added this {what}",
                "unversioned" => $"You have an unversioned {what} with this name",
                "moved-away" => info.MovedTo.Length > 0 ? $"You moved this {what} to '{info.MovedTo}'" : $"You moved this {what}",
                "missing" => $"This {what} was missing here",
                "obstructed" => $"Something else is at the place of this {what}",
                "replace" => $"You replaced this {what}",
                _ => $"This working copy: {info.TreeReason}",
            };
            var theirs = info.TreeAction switch
            {
                "edit" => "the server changed it",
                "delete" => "the server deleted or moved it",
                "add" => "the server added one too",
                "replace" => "the server replaced it",
                _ => $"the server: {info.TreeAction}",
            };

            var actions = new List<SvnConflictAction>();

            // Another conflict of the same path would be decided along: not tried.
            if (!info.HasText && !info.HasProperties)
            {
                switch (info.TreeReason, info.TreeAction)
                {
                    case ("edit", "delete"):
                        actions.Add(new("Keep my version", "working", $"The next commit adds the {what} to the server again.")
                        {
                            Confirm = $"The {what} stays as it is here. The next commit adds it to the server again, although it was deleted or moved there.",
                        });
                        break;
                    case ("delete", "edit"):
                        actions.Add(new("Keep deleted", "working", $"The next commit deletes the {what} on the server.")
                        {
                            Confirm = $"The next commit deletes the {what} on the server, together with the changes which came from there.",
                        });
                        break;
                    case ("add", "add"):
                        actions.Add(new($"Use my {what}", "working", $"The next commit replaces the {what} of the server with yours.")
                        {
                            Confirm = $"The next commit replaces the {what} of the server with yours: what the server has there is gone.",
                        });
                        break;
                    case ("moved-away", "edit"):
                        actions.Add(new($"Apply server change to the moved {what}", "mine-conflict", "Merges the change into the new place. Overlapping lines become a text conflict there."));
                        break;
                }
            }

            return new("tree", $"{mine}, {theirs}.", actions, actions.Count == 0 ? ElsewhereHint : null);
        }
    }
}
