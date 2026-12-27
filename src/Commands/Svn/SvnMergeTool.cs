using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    /// <summary>
    ///     The external merge tool of Preferences for a text conflict of SVN. It is started directly, without Git,
    ///     with the arguments of the setting.
    /// </summary>
    public static class SvnMergeTool
    {
        public record Settings(string Executable, string Arguments);

        /// <summary>The tool chosen in Preferences. Throws `SvnException` when it cannot be used.</summary>
        public static Settings GetSettings()
        {
            if (Native.OS.ExternalMergerType == 0)
                throw new SvnException("Choose a merge tool in Preferences: `Use Git Settings` does not work for SVN.");

            var tool = Native.OS.GetDiffMergeTool(false);
            if (tool == null || string.IsNullOrEmpty(tool.Exec) || string.IsNullOrEmpty(tool.Cmd))
                throw new SvnException("The merge tool of Preferences is not found or has no arguments for a merge.");

            return new Settings(tool.Exec, tool.Cmd);
        }

        /// <summary>
        ///     Puts the files in place of `$BASE`, `$LOCAL`, `$REMOTE` and `$MERGED`. A file with a space gets quotes
        ///     when the setting has none around its variable.
        /// </summary>
        public static string FormatArguments(string arguments, string baseFile, string localFile, string remoteFile, string mergedFile)
        {
            var values = new Dictionary<string, string>
            {
                ["$BASE"] = baseFile,
                ["$LOCAL"] = localFile,
                ["$REMOTE"] = remoteFile,
                ["$MERGED"] = mergedFile,
            };

            var result = new StringBuilder();
            var isQuoted = false;
            for (var i = 0; i < arguments.Length; i++)
            {
                var found = false;
                foreach (var (name, value) in values)
                {
                    if (string.CompareOrdinal(arguments, i, name, 0, name.Length) != 0)
                        continue;

                    var path = Path.DirectorySeparatorChar == '\\' ? value.Replace('/', '\\') : value;
                    result.Append(!isQuoted && path.Contains(' ') ? $"\"{path}\"" : path);
                    i += name.Length - 1;
                    found = true;
                    break;
                }

                if (found)
                    continue;

                // `\"` is a quote of the value itself.
                if (arguments[i] == '"' && (i == 0 || arguments[i - 1] != '\\'))
                    isQuoted = !isQuoted;

                result.Append(arguments[i]);
            }

            return result.ToString();
        }

        /// <summary>Returns when the tool is closed. Its exit code is not looked at: the file tells the result.</summary>
        public static async Task RunAsync(string workingDirectory, string executable, string arguments)
        {
            var start = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
            };

            Process process;
            try
            {
                process = Process.Start(start);
            }
            catch (Exception e)
            {
                throw new SvnException($"Cannot run `{executable}`: {e.Message}", e);
            }

            using (process)
                await process.WaitForExitAsync().ConfigureAwait(false);
        }
    }
}
