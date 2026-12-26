using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SourceGit.Models
{
    /// <summary>Rules of changelists.</summary>
    public static class SvnChangelist
    {
        /// <summary>Folders are skipped by `svn`, unversioned files are refused.</summary>
        public static bool CanMove(SvnChange change)
        {
            return !change.IsDirectory && change.Item is not ("unversioned" or "obstructed");
        }

        /// <summary>Why `name` cannot be given to a changelist, or null. The name is expected to be trimmed.</summary>
        public static string CheckName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Changelist name is required!";

            if (name.AsSpan().IndexOfAny('\r', '\n') >= 0)
                return "Changelist name must be one line!";

            if (OperatingSystem.IsWindows() && !Ascii.IsValid(name) && !CanPass(name, GetSystemEncoding(), GetLocaleEncoding()))
                return "svn would damage this name: the code page of the system differs from the one of the regional format, or lacks a character. Use Latin letters.";

            return null;
        }

        /// <summary>
        ///     Whether a name survives the way to `svn.exe` on Windows: it gets its arguments in the code page of the
        ///     system, and reads them as the one of the regional format. A wrong pair damages the name silently.
        /// </summary>
        public static bool CanPass(string name, Encoding system, Encoding locale)
        {
            if (Ascii.IsValid(name))
                return true;

            if (system == null || locale == null)
                return false;

            try
            {
                var strict = Encoding.GetEncoding(system.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                return locale.GetString(strict.GetBytes(name)) == name;
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                return false;
            }
        }

        private static Encoding GetSystemEncoding()
        {
            return GetEncoding((int)GetACP());
        }

        private static Encoding GetLocaleEncoding()
        {
            const uint localeDefaultAnsiCodePage = 0x1004;
            const uint localeReturnNumber = 0x20000000;

            var found = GetLocaleInfoEx(null, localeDefaultAnsiCodePage | localeReturnNumber, out var codePage, sizeof(uint) / sizeof(char));
            return found > 0 && codePage > 0 ? GetEncoding((int)codePage) : null;
        }

        private static Encoding GetEncoding(int codePage)
        {
            return codePage == Encoding.UTF8.CodePage ? Encoding.UTF8 : CodePagesEncodingProvider.Instance.GetEncoding(codePage);
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetACP();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetLocaleInfoEx(string localeName, uint type, out uint data, int length);
    }
}
