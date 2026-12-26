using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SourceGit.Commands
{
    /// <summary>`svn blame` of a past revision. It tells who changed each line, but not the text of the line.</summary>
    public static class SvnBlameCommand
    {
        /// <summary>
        ///     Changes older than `start` are not looked at: their lines come without a revision. `path` is the one the
        ///     file had in `revision`.
        /// </summary>
        public static List<string> GetArguments(string repositoryRoot, string path, long start, long revision)
        {
            var peg = revision.ToString(CultureInfo.InvariantCulture);
            var range = $"{start.ToString(CultureInfo.InvariantCulture)}:{peg}";
            return ["blame", "--xml", "--non-interactive", "-r", range, "--", Models.SvnUrl.Build(repositoryRoot, path, peg)];
        }

        /// <summary>One entry per line. Null for a binary file: `svn` skips it and returns no target.</summary>
        public static List<Models.SvnBlameLine> Parse(byte[] xml)
        {
            var target = SvnXml.Load(xml, "blame", "blame").Element("target");
            if (target == null)
                return null;

            var lines = new List<Models.SvnBlameLine>();
            foreach (var entry in target.Elements("entry"))
            {
                var commit = entry.Element("commit");
                lines.Add(commit == null
                    ? new Models.SvnBlameLine()
                    : new Models.SvnBlameLine
                    {
                        Revision = SvnXml.Number((string)commit.Attribute("revision")),
                        Author = (string)commit.Element("author") ?? "",
                        Date = SvnXml.Date((string)commit.Element("date")),
                    });
            }

            return lines;
        }

        /// <summary>
        ///     The data of the blame editor from the output of `svn cat` and the parsed blame of the same revision.
        ///     Lines without a revision are older than `start`, changed at `startDate` at the latest.
        /// </summary>
        public static Models.BlameData Build(string path, byte[] content, IReadOnlyList<Models.SvnBlameLine> lines, long start, DateTimeOffset startDate, Encoding ansi = null)
        {
            var bom = content.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
            var text = bom == 0 ? content : content[bom..];
            var decoded = SvnDiffParser.DetectEncoding([text], ansi).GetString(text);

            // The end of the last line would show as one more line.
            if (decoded.EndsWith("\r\n", StringComparison.Ordinal))
                decoded = decoded[..^2];
            else if (decoded.EndsWith('\n') || decoded.EndsWith('\r'))
                decoded = decoded[..^1];

            var data = new Models.BlameData { Content = decoded };
            var older = $"< r{start.ToString(CultureInfo.InvariantCulture)}";
            var last = "";
            foreach (var line in lines)
            {
                var revision = line.Revision > 0 ? $"r{line.Revision.ToString(CultureInfo.InvariantCulture)}" : older;
                var date = line.Revision > 0 ? line.Date : startDate;
                data.LineInfos.Add(new Models.BlameLineInfo
                {
                    IsFirstInGroup = revision != last,
                    CommitSHA = revision,
                    File = path,
                    Author = line.Author,
                    Timestamp = date > DateTimeOffset.UnixEpoch ? (ulong)date.ToUnixTimeSeconds() : 0,
                });
                last = revision;
            }

            return data;
        }
    }
}
