using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public class SvnException : Exception
    {
        /// <summary>The arguments of the failed run of `svn`, or null.</summary>
        public IReadOnlyList<string> Arguments { get; set; } = null;

        public SvnException(string message, Exception inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>A finished run of `svn`. `Error` is what it wrote to stderr: warnings when `ExitCode` is 0.</summary>
    public record SvnOutput(byte[] Output, string Error, int ExitCode)
    {
        /// <summary>The message of the failure, or null.</summary>
        public string Failure => ExitCode == 0 ? null : Error.Length > 0 ? Error : $"`svn` exited with code {ExitCode}.";
    }

    /// <summary>Runs `svn` with the given arguments and returns its output.</summary>
    public delegate Task<byte[]> SvnRunner(List<string> args, CancellationToken token);

    /// <summary>
    ///     Runs `svn` which changes the working copy: it is not cancelled, and a failure of `svn` is returned with
    ///     its output, not thrown.
    /// </summary>
    public delegate Task<SvnOutput> SvnWriter(List<string> args);

    /// <summary>
    ///     Runs the `svn` command line client.
    /// </summary>
    public static class SvnCommand
    {
        /// <summary>Returns stdout as raw bytes. Throws `SvnException` when `svn` fails.</summary>
        public static async Task<byte[]> RunAsync(string workingDirectory, IReadOnlyList<string> args, CancellationToken token)
        {
            var (output, _) = await RunAsync(workingDirectory, args, long.MaxValue, token).ConfigureAwait(false);
            return output;
        }

        /// <summary>
        ///     Like the above, but an output longer than `maxBytes` is not kept: `Output` is then null
        ///     and `Length` still tells its full size.
        /// </summary>
        public static async Task<(byte[] Output, long Length)> RunAsync(string workingDirectory, IReadOnlyList<string> args, long maxBytes, CancellationToken token)
        {
            var (result, length) = await ExecuteAsync(workingDirectory, args, maxBytes, token).ConfigureAwait(false);
            if (result.Failure is { } failure)
                throw new SvnException(failure) { Arguments = args };

            return (length > maxBytes ? null : result.Output, length);
        }

        /// <summary>For the commands which change the working copy, see `SvnWriter`.</summary>
        public static async Task<SvnOutput> RunWriteAsync(string workingDirectory, IReadOnlyList<string> args)
        {
            var (result, _) = await ExecuteAsync(workingDirectory, args, long.MaxValue, CancellationToken.None).ConfigureAwait(false);
            return result;
        }

        /// <summary>Messages of `svn` are in the ANSI code page on Windows.</summary>
        public static Encoding MessageEncoding => CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.UTF8;

        private static async Task<(SvnOutput Result, long Length)> ExecuteAsync(string workingDirectory, IReadOnlyList<string> args, long maxBytes, CancellationToken token)
        {
            // Checked first: a missing folder makes the process fail to start, which looks like a broken `svn`.
            if (!Directory.Exists(workingDirectory))
                throw new SvnException($"Folder not found: {workingDirectory}\nIt was deleted or renamed, or its drive is disconnected.");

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
                StandardErrorEncoding = MessageEncoding,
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

            // A pending read of a pipe does not watch the token: killing the process is what ends it.
            using var cancelling = token.Register(() => Kill(proc));

            try
            {
                using var stdout = new MemoryStream();
                var readOut = CopyAsync(proc.StandardOutput.BaseStream, stdout, maxBytes, token);
                var readErr = proc.StandardError.ReadToEndAsync(token);

                await Task.WhenAll(readOut, readErr).ConfigureAwait(false);
                await proc.WaitForExitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                var length = await readOut.ConfigureAwait(false);
                var error = (await readErr.ConfigureAwait(false)).Trim();
                return (new SvnOutput(stdout.ToArray(), error, proc.ExitCode), length);
            }
            catch (OperationCanceledException)
            {
                Kill(proc);
                throw;
            }
        }

        private static void Kill(Process proc)
        {
            try
            {
                proc.Kill(true);
            }
            catch
            {
                // The process may have already exited.
            }
        }

        private static async Task<long> CopyAsync(Stream source, Stream target, long maxBytes, CancellationToken token)
        {
            var buffer = new byte[64 * 1024];
            var total = 0L;
            int read;
            while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total <= maxBytes)
                    target.Write(buffer, 0, read);
            }

            return total;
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
