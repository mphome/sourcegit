using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace SourceGit.Commands
{
    /// <summary>
    ///     Turns `svn diff` output (or a whole file) into the display model of the upstream diff viewer.
    ///     Messages of `svn` are localized, so only hunk headers, line prefixes and property names are used.
    ///     Header lines are in the ANSI code page, file lines in the encoding of the file.
    /// </summary>
    public static partial class SvnDiffParser
    {
        [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
        private static partial Regex REG_HUNK();

        private const int MAX_INLINE_CONTENT_LENGTH = 1024;
        private const int MAX_INLINE_CHUNKS_PER_LINE = 16;

        private record struct Line(Models.TextDiffLineType Type, byte[] Raw, string Header, int OldLine, int NewLine)
        {
            public bool NoNewLine { get; set; }
        }

        /// <summary>`ansi` replaces the Windows ANSI code page in tests.</summary>
        public static Models.DiffResult Parse(byte[] output, Encoding ansi = null)
        {
            var lines = new List<Line>();
            var isBinaryType = false;
            int oldLine = 0, newLine = 0, oldLeft = 0, newLeft = 0;

            var start = 0;
            while (start < output.Length)
            {
                var end = Array.IndexOf(output, (byte)'\n', start);
                if (end < 0)
                    end = output.Length;

                var line = output.AsSpan(start, end - start);
                start = end + 1;

                if (line.Length == 0)
                    continue;

                // "\ No newline at end of file" (translated) follows the line it belongs to.
                if (line[0] == '\\')
                {
                    if (lines.Count > 0)
                    {
                        var last = lines[^1];
                        last.NoNewLine = true;
                        lines[^1] = last;
                    }

                    continue;
                }

                // Lines of a hunk are counted: a deleted "-- y" looks like the header "--- y".
                if (oldLeft > 0 || newLeft > 0)
                {
                    var raw = line[1..].ToArray();
                    if (line[0] == '-')
                    {
                        lines.Add(new(Models.TextDiffLineType.Deleted, raw, null, oldLine++, 0));
                        oldLeft--;
                    }
                    else if (line[0] == '+')
                    {
                        lines.Add(new(Models.TextDiffLineType.Added, raw, null, 0, newLine++));
                        newLeft--;
                    }
                    else
                    {
                        lines.Add(new(Models.TextDiffLineType.Normal, raw, null, oldLine++, newLine++));
                        oldLeft--;
                        newLeft--;
                    }

                    continue;
                }

                if (line.StartsWith("@@ -"u8))
                {
                    var header = Encoding.Latin1.GetString(line).TrimEnd('\r');
                    var match = REG_HUNK().Match(header);
                    if (match.Success)
                    {
                        oldLine = int.Parse(match.Groups[1].Value);
                        oldLeft = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 1;
                        newLine = int.Parse(match.Groups[3].Value);
                        newLeft = match.Groups[4].Success ? int.Parse(match.Groups[4].Value) : 1;
                        lines.Add(new(Models.TextDiffLineType.Indicator, null, header, 0, 0));
                    }
                }
                else if (line.StartsWith("svn:mime-type = "u8))
                {
                    isBinaryType = true;
                }
            }

            var result = new Models.DiffResult();
            if (lines.Count == 0)
                result.IsBinary = isBinaryType;
            else
                result.TextDiff = Build(lines, Math.Max(oldLine, newLine), ansi);

            return result;
        }

        /// <summary>A whole file shown as added (`isAdded`) or as deleted. The content must not be empty.</summary>
        public static Models.TextDiff FromContent(byte[] content, bool isAdded, Encoding ansi = null)
        {
            var lines = new List<Line>();
            var type = isAdded ? Models.TextDiffLineType.Added : Models.TextDiffLineType.Deleted;
            var number = 0;

            var start = 0;
            while (start < content.Length)
            {
                var end = Array.IndexOf(content, (byte)'\n', start);
                var hasNewLine = end >= 0;
                if (!hasNewLine)
                    end = content.Length;

                number++;
                var line = new Line(type, content[start..end], null, isAdded ? 0 : number, isAdded ? number : 0);
                line.NoNewLine = !hasNewLine;
                lines.Add(line);
                start = end + 1;
            }

            var header = isAdded ? $"@@ -0,0 +1,{number} @@" : $"@@ -1,{number} +0,0 @@";
            lines.Insert(0, new(Models.TextDiffLineType.Indicator, null, header, 0, 0));
            return Build(lines, number, ansi);
        }

        /// <summary>UTF-8 when all given chunks are valid UTF-8, else the ANSI code page, else Latin1.</summary>
        public static Encoding DetectEncoding(IEnumerable<byte[]> chunks, Encoding ansi = null)
        {
            foreach (var chunk in chunks)
            {
                if (chunk != null && !System.Text.Unicode.Utf8.IsValid(chunk))
                    return ansi ?? CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.Latin1;
            }

            return Encoding.UTF8;
        }

        private static Models.TextDiff Build(List<Line> lines, int maxLineNumber, Encoding ansi)
        {
            var encoding = DetectEncoding(lines.ConvertAll(x => x.Raw), ansi);
            var diff = new Models.TextDiff { MaxLineNumber = maxLineNumber };
            var deleted = new List<Models.TextDiffLine>();
            var added = new List<Models.TextDiffLine>();

            foreach (var line in lines)
            {
                var content = line.Raw == null ? line.Header : encoding.GetString(line.Raw);
                var item = new Models.TextDiffLine(line.Type, content, line.Raw, line.OldLine, line.NewLine);
                item.NoNewLineEndOfFile = line.NoNewLine;

                if (line.Type == Models.TextDiffLineType.Deleted)
                {
                    diff.DeletedLines++;
                    deleted.Add(item);
                }
                else if (line.Type == Models.TextDiffLineType.Added)
                {
                    diff.AddedLines++;
                    added.Add(item);
                }
                else
                {
                    Flush(diff, deleted, added);
                    diff.Lines.Add(item);
                }
            }

            Flush(diff, deleted, added);
            return diff;
        }

        /// <summary>Same inline highlighting rules as the Git parser.</summary>
        private static void Flush(Models.TextDiff diff, List<Models.TextDiffLine> deleted, List<Models.TextDiffLine> added)
        {
            if (deleted.Count > 0 && deleted.Count == added.Count)
            {
                for (var i = 0; i < added.Count; i++)
                {
                    var left = deleted[i];
                    var right = added[i];
                    if (left.Content.Length > MAX_INLINE_CONTENT_LENGTH || right.Content.Length > MAX_INLINE_CONTENT_LENGTH)
                        continue;

                    var chunks = Models.TextInlineChange.Compare(left.Content, right.Content);
                    if (chunks.Count > MAX_INLINE_CHUNKS_PER_LINE)
                        continue;

                    foreach (var chunk in chunks)
                    {
                        if (chunk.DeletedCount > 0)
                            left.Highlights.Add(new Models.TextRange(chunk.DeletedStart, chunk.DeletedCount));

                        if (chunk.AddedCount > 0)
                            right.Highlights.Add(new Models.TextRange(chunk.AddedStart, chunk.AddedCount));
                    }
                }
            }

            diff.Lines.AddRange(deleted);
            diff.Lines.AddRange(added);
            deleted.Clear();
            added.Clear();
        }
    }
}
