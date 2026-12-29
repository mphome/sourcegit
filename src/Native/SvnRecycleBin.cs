using System;
using System.IO;
using System.Runtime.InteropServices;

namespace SourceGit.Native
{
    /// <summary>
    ///     Moves a file or a folder to the Recycle Bin of Windows. Nothing is ever removed by another way: when the
    ///     Recycle Bin cannot take it, Windows asks or the call fails. Not for the UI thread.
    /// </summary>
    public static class SvnRecycleBin
    {
        /// <summary>`path` is a full path. Null when it is in the Recycle Bin now, else why it is not.</summary>
        public static string Delete(string path)
        {
            if (!OperatingSystem.IsWindows())
                return "there is no Recycle Bin on this system.";

            // Windows drops a trailing dot or space: the call would remove another file.
            foreach (var part in path.Split('\\', '/'))
            {
                if (part.EndsWith('.') || part.EndsWith(' '))
                    return "a name which ends with a dot or a space cannot be moved to the Recycle Bin.";
            }

            var full = Path.GetFullPath(path);
            if (full.Length >= MaxPath)
                return $"the path is longer than {MaxPath - 1} characters, the Recycle Bin of Windows cannot take it.";

            if (!Path.Exists(full))
                return "it is not found on disk.";

            // The list of paths ends with two nulls, the second one is added by the marshaller.
            var from = Marshal.StringToHGlobalUni(full + '\0');
            try
            {
                var operation = new FileOperation
                {
                    Function = DeleteFunction,
                    From = from,
                    Flags = AllowUndo | NoConfirmation | Silent | NoErrorUI | WantNukeWarning | NoConnectedElements,
                };

                var code = SHFileOperationW(ref operation);
                if (code != 0)
                    return $"Windows could not move it to the Recycle Bin (error 0x{code:X}). It may be open in another program.";

                if (operation.AnyOperationsAborted != 0)
                    return "moving it to the Recycle Bin was cancelled.";

                return Path.Exists(full) ? "it is still on disk. It may be open in another program." : null;
            }
            finally
            {
                Marshal.FreeHGlobal(from);
            }
        }

        /// <summary>A path of this length or longer is not taken.</summary>
        public const int MaxPath = 260;

        private const uint DeleteFunction = 3;

        private const ushort Silent = 0x0004;
        private const ushort NoConfirmation = 0x0010;
        private const ushort AllowUndo = 0x0040;
        private const ushort NoErrorUI = 0x0400;
        private const ushort NoConnectedElements = 0x2000;
        private const ushort WantNukeWarning = 0x4000;

        /// <summary>`SHFILEOPSTRUCTW` of 64-bit Windows.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct FileOperation
        {
            public IntPtr Window;
            public uint Function;
            public IntPtr From;
            public IntPtr To;
            public ushort Flags;
            public int AnyOperationsAborted;
            public IntPtr NameMappings;
            public IntPtr ProgressTitle;
        }

        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHFileOperationW(ref FileOperation operation);
    }
}
