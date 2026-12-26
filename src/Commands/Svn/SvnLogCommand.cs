using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;

namespace SourceGit.Commands
{
    /// <summary>
    ///     History of a folder or a file, newest first. The raw output is returned so that it can be cached,
    ///     `Parse` reads both the output and the cache.
    /// </summary>
    public static class SvnLogCommand
    {
        public const int PageSize = 100;

        /// <summary>`peg` is `HEAD`, or a revision for a path which no longer exists in `HEAD`.</summary>
        public static List<string> GetFirstPageArguments(string repositoryRoot, string path, string peg = "HEAD")
        {
            return ["log", "--xml", "-v", "--non-interactive", "-l", Invariant(PageSize), "--", Models.SvnUrl.Build(repositoryRoot, path, peg)];
        }

        /// <summary>The page after `lastRevision`. `firstRevision` is the newest one of the shown list.</summary>
        public static List<string> GetNextPageArguments(string repositoryRoot, string path, long firstRevision, long lastRevision, int limit = PageSize)
        {
            var url = Models.SvnUrl.Build(repositoryRoot, path, Invariant(firstRevision));
            return ["log", "--xml", "-v", "--non-interactive", "-l", Invariant(limit), "-r", $"{Invariant(lastRevision - 1)}:1", "--", url];
        }

        public static List<Models.SvnRevision> Parse(byte[] xml)
        {
            var revisions = new List<Models.SvnRevision>();
            foreach (var entry in SvnXml.Load(xml, "log", "log").Elements("logentry"))
            {
                var revision = new Models.SvnRevision
                {
                    Revision = SvnXml.Number((string)entry.Attribute("revision")),
                    Author = (string)entry.Element("author") ?? "",
                    Date = SvnXml.Date((string)entry.Element("date")),
                    Message = (string)entry.Element("msg") ?? "",
                };

                if (entry.Element("paths") is { } paths)
                {
                    revision.Changes = ParseChanges(paths, revision.Revision);
                    revision.SetDisplayPaths();
                }

                revisions.Add(revision);
            }

            return revisions;
        }

        private static List<Models.SvnRevisionChange> ParseChanges(XElement paths, long revision)
        {
            var changes = new List<Models.SvnRevisionChange>();
            var deleted = new Dictionary<string, Models.SvnRevisionChange>(StringComparer.Ordinal);

            foreach (var element in paths.Elements("path"))
            {
                var change = new Models.SvnRevisionChange
                {
                    RepositoryPath = element.Value.TrimStart('/'),
                    Revision = revision,
                    Action = (string)element.Attribute("action") ?? "",
                    Kind = (string)element.Attribute("kind") ?? "",
                    CopyFromPath = ((string)element.Attribute("copyfrom-path") ?? "").TrimStart('/'),
                    CopyFromRevision = SvnXml.Number((string)element.Attribute("copyfrom-rev")),
                    TextModified = Flag(element.Attribute("text-mods")),
                    PropertiesModified = Flag(element.Attribute("prop-mods")),
                };

                change.WorkTree = change.Action switch
                {
                    "A" => Models.ChangeState.Added,
                    "D" => Models.ChangeState.Deleted,
                    _ => Models.ChangeState.Modified,
                };

                changes.Add(change);
                if (change.Action == "D")
                    deleted[change.RepositoryPath] = change;
            }

            // A copy whose source is deleted in the same revision is a move. A source is moved only once.
            changes.Sort((l, r) => Models.NumericSort.Compare(l.RepositoryPath, r.RepositoryPath));
            var moved = new HashSet<Models.SvnRevisionChange>();
            foreach (var change in changes)
            {
                if (change.Action == "A" && change.CopyFromPath.Length > 0 &&
                    deleted.Remove(change.CopyFromPath, out var source))
                {
                    change.WorkTree = Models.ChangeState.Renamed;
                    moved.Add(source);
                }
            }

            changes.RemoveAll(moved.Contains);
            return changes;
        }

        private static bool? Flag(XAttribute attribute)
        {
            return attribute?.Value switch
            {
                "true" => true,
                "false" => false,
                _ => null,
            };
        }

        private static string Invariant(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
