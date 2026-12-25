using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public class SvnException : Exception
    {
        public SvnException(string message, Exception inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>
    ///     Runs the `svn` command line client. Only read-only commands are used.
    /// </summary>
    public static class SvnCommand
    {
        /// <summary>Returns stdout as raw bytes. Throws `SvnException` when `svn` fails.</summary>
        public static async Task<byte[]> RunAsync(string workingDirectory, IReadOnlyList<string> args, CancellationToken token)
        {
            var executable = FindExecutable(Environment.GetEnvironmentVariable("PATH"));
            if (executable == null)
                throw new SvnException("Cannot find `svn` in PATH. Please install the Subversion command line client.");

            var start = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            foreach (var arg in args)
                start.ArgumentList.Add(arg);

            using var proc = new Process { StartInfo = start };

            try
            {
                proc.Start();
            }
            catch (Exception e)
            {
                throw new SvnException($"Cannot run `{executable}`: {e.Message}", e);
            }

            try
            {
                using var stdout = new MemoryStream();
                var readOut = proc.StandardOutput.BaseStream.CopyToAsync(stdout, token);
                var readErr = proc.StandardError.ReadToEndAsync(token);

                await Task.WhenAll(readOut, readErr).ConfigureAwait(false);
                await proc.WaitForExitAsync(token).ConfigureAwait(false);

                if (proc.ExitCode != 0)
                {
                    var error = (await readErr.ConfigureAwait(false)).Trim();
                    throw new SvnException(error.Length > 0 ? error : $"`svn` exited with code {proc.ExitCode}.");
                }

                return stdout.ToArray();
            }
            catch (OperationCanceledException)
            {
                try
                {
                    proc.Kill(true);
                }
                catch
                {
                    // The process may have already exited.
                }

                throw;
            }
        }

        /// <summary>The first `svn` found in the given PATH value, or null.</summary>
        public static string FindExecutable(string pathVariable)
        {
            var name = OperatingSystem.IsWindows() ? "svn.exe" : "svn";
            foreach (var entry in (pathVariable ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = entry.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(dir))
                    continue;

                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                    return candidate;
            }

            return null;
        }

        /// <summary>A path containing `@` must end with `@`, otherwise `svn` reads the rest as a revision.</summary>
        public static string EscapePath(string path)
        {
            return path.Contains('@') ? path + "@" : path;
        }
    }
}
