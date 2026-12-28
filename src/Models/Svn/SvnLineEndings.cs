using System.Collections.Generic;
using System.IO;

namespace SourceGit.Models
{
    /// <summary>The line endings of a file, counted in its bytes. The first lines are 0 when there are none.</summary>
    public record SvnLineEndings(int Crlf, int Lf, int Cr, int FirstCrlf, int FirstLf, int FirstCr)
    {
        public static SvnLineEndings Find(Stream stream)
        {
            int crlf = 0, lf = 0, cr = 0, firstCrlf = 0, firstLf = 0, firstCr = 0;
            var line = 1;
            var afterCr = false;
            var buffer = new byte[64 * 1024];
            int read;

            void EndCr()
            {
                cr++;
                firstCr = firstCr == 0 ? line : firstCr;
                line++;
                afterCr = false;
            }

            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (var i = 0; i < read; i++)
                {
                    if (buffer[i] == (byte)'\n')
                    {
                        if (afterCr)
                        {
                            crlf++;
                            firstCrlf = firstCrlf == 0 ? line : firstCrlf;
                        }
                        else
                        {
                            lf++;
                            firstLf = firstLf == 0 ? line : firstLf;
                        }

                        line++;
                        afterCr = false;
                        continue;
                    }

                    if (afterCr)
                        EndCr();

                    afterCr = buffer[i] == (byte)'\r';
                }
            }

            if (afterCr)
                EndCr();

            return new SvnLineEndings(crlf, lf, cr, firstCrlf, firstLf, firstCr);
        }

        /// <summary>What is wrong with the file and where, or an empty string when all its line endings are the same.</summary>
        public string Explain(string path)
        {
            var styles = new List<(string Name, int Count, int First)> { ("CRLF", Crlf, FirstCrlf), ("LF", Lf, FirstLf), ("CR", Cr, FirstCr) };
            styles.RemoveAll(x => x.Count == 0);
            if (styles.Count < 2)
                return "";

            // The most used one first: the others are the likely mistake.
            styles.Sort((a, b) => b.Count.CompareTo(a.Count));
            var counts = string.Join(", ", styles.ConvertAll(x => $"{x.Count} {x.Name}"));
            var others = string.Join(", ", styles.GetRange(1, styles.Count - 1).ConvertAll(x => $"first {x.Name} at line {x.First}"));

            return $"Mixed line endings in '{path}': {counts} ({others}).\n"
                + $"Its svn:eol-style property needs the same line ending in the whole file. Convert the file to {styles[0].Name} and commit again.";
        }
    }
}
