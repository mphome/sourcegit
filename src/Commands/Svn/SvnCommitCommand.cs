using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SourceGit.Commands
{
    /// <summary>Arguments and output of `svn commit` with an exact list of paths, and of the update before it.</summary>
    public static partial class SvnCommitCommand
    {
        /// <summary>A target which is not committed with its folder: `svn` never commits more than it is given.</summary>
        private static readonly string[] CommitHead = ["commit", "--non-interactive", "--depth", "empty", "--encoding", "UTF-8", "--file"];
        private static readonly string[] UpdateHead = ["update", "--depth", "empty", "--non-interactive", "--accept", "postpone"];

        /// <summary>
        ///     The arguments of the commit. Without `targetsFile` the paths follow `--`, see `NeedsTargetsFile`.
        /// </summary>
        public static List<string> GetArguments(string messageFile, IReadOnlyList<string> paths, string targetsFile = null)
        {
            return AddTargets([.. CommitHead, messageFile], paths, targetsFile);
        }

        /// <summary>Updates the folder alone: its files and its depth stay.</summary>
        public static List<string> GetUpdateArguments(string folder, string targetsFile = null)
        {
            return AddTargets([.. UpdateHead], [folder], targetsFile);
        }

        /// <summary>
        ///     True when the paths do not go on the command line: it is too long, or a path is not ASCII. `svn` reads
        ///     its command line through two code pages on Windows, which may differ, and a targets file through one.
        /// </summary>
        public static bool NeedsTargetsFile(IReadOnlyList<string> paths)
        {
            return SvnChangelistCommand.Split([], paths).Count > 1 || paths.Any(x => !Ascii.IsValid(x));
        }

        /// <summary>One path per line. Throws when a path cannot be written in `encoding`.</summary>
        public static byte[] EncodeTargets(IReadOnlyList<string> paths, Encoding encoding)
        {
            var strict = (Encoding)encoding.Clone();
            strict.EncoderFallback = EncoderFallback.ExceptionFallback;

            var text = new StringBuilder();
            foreach (var path in paths)
            {
                try
                {
                    strict.GetByteCount(path);
                }
                catch (EncoderFallbackException)
                {
                    throw new SvnException($"The command line client cannot take '{path}': the name has characters outside the code page {encoding.CodePage} of the Windows user locale. Use TortoiseSVN for it.");
                }

                text.Append(SvnCommand.EscapePath(path)).Append('\n');
            }

            return strict.GetBytes(text.ToString());
        }

        /// <summary>`svn` reads a targets file in the ANSI code page of the user locale, not of the system.</summary>
        public static Encoding TargetsEncoding
        {
            get
            {
                if (!OperatingSystem.IsWindows())
                    return new UTF8Encoding(false);

                var codePage = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
                return CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? new UTF8Encoding(false);
            }
        }

        /// <summary>
        ///     The new revision, 0 when the line is not recognized, and what `svn` reported after it: a failure of
        ///     the post-commit hook. `svn` exits with 0 then.
        /// </summary>
        public static (long Revision, string Warning) ParseOutput(string output, string error)
        {
            var lines = output.ReplaceLineEndings("\n");
            var committed = CommittedLine().Match(lines);
            var revision = 0L;
            var warning = "";

            if (committed.Success)
            {
                long.TryParse(committed.Groups[1].Value, out revision);
                warning = lines.Substring(committed.Index + committed.Length).Trim();
            }
            else
            {
                var start = WarningLine().Match(lines);
                if (start.Success)
                    warning = lines.Substring(start.Index).Trim();
            }

            var reported = error.ReplaceLineEndings("\n").Trim();
            if (reported.Length > 0)
                warning = warning.Length > 0 ? $"{warning}\n{reported}" : reported;

            return (revision, warning);
        }

        /// <summary>What to do after a failed commit, or an empty string.</summary>
        public static string GetHint(string error)
        {
            if (OutOfDate().IsMatch(error))
                return "Update the working copy first with the Update button of the toolbar, then commit again.";

            if (LostConnection().IsMatch(error))
                return "The result of the commit is unknown. Check the history before committing again.";

            return "";
        }

        /// <summary>A file with `svn:eol-style` has different line endings.</summary>
        public static bool IsMixedLineEndings(string error)
        {
            return MixedLineEndings().IsMatch(error);
        }

        private static List<string> AddTargets(List<string> args, IReadOnlyList<string> paths, string targetsFile)
        {
            if (targetsFile == null)
            {
                args.Add("--");
                args.AddRange(paths.Select(SvnCommand.EscapePath));
            }
            else
            {
                args.Add("--targets");
                args.Add(targetsFile);
            }

            return args;
        }

        [GeneratedRegex(@"^Committed revision (\d+)\.$", RegexOptions.Multiline)]
        private static partial Regex CommittedLine();

        [GeneratedRegex(@"^Warning: ", RegexOptions.Multiline)]
        private static partial Regex WarningLine();

        [GeneratedRegex(@"\bE135000:")]
        private static partial Regex MixedLineEndings();

        [GeneratedRegex(@"\bE(155011|160024|160028|170004):")]
        private static partial Regex OutOfDate();

        [GeneratedRegex(@"\bE(000104|120101|120106|120171|170013|175002|175012|210002|730053|730054|730060):")]
        private static partial Regex LostConnection();
    }
}
