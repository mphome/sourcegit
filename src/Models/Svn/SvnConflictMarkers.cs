using System;
using System.IO;

namespace SourceGit.Models
{
    /// <summary>
    ///     The conflict markers of a file, looked for in its bytes: the encoding does not matter. `FirstLine` is 0
    ///     without markers. `IsComplete` when the opening, the middle and the closing one are all there.
    /// </summary>
    public record SvnConflictMarkers(int FirstLine, bool IsComplete)
    {
        public static SvnConflictMarkers Find(Stream stream)
        {
            var opening = 0;
            var closing = 0;
            var middle = 0;
            var ancestor = 0;

            // Enough of a line to recognize its start and to tell `=======` from a longer row of `=`.
            Span<byte> head = stackalloc byte[9];
            var buffer = new byte[64 * 1024];
            var length = 0;
            var line = 1;
            int read;

            do
            {
                read = stream.Read(buffer, 0, buffer.Length);
                for (var i = 0; i <= read; i++)
                {
                    // The end of the file ends its last line.
                    if (i == read && read > 0)
                        break;

                    if (read > 0 && buffer[i] != (byte)'\n')
                    {
                        if (length < head.Length)
                            head[length++] = buffer[i];
                        continue;
                    }

                    var text = head[..length];
                    if (opening == 0 && text.StartsWith("<<<<<<< "u8))
                        opening = line;
                    else if (closing == 0 && text.StartsWith(">>>>>>> "u8))
                        closing = line;
                    else if (middle == 0 && (text.SequenceEqual("======="u8) || text.SequenceEqual("=======\r"u8)))
                        middle = line;
                    else if (ancestor == 0 && text.StartsWith("||||||| "u8))
                        ancestor = line;

                    length = 0;
                    line++;
                }
            }
            while (read > 0);

            var first = Min(opening, closing);

            // A row of `=` alone is ordinary text: it counts only next to both outer markers.
            if (opening > 0 && closing > 0)
                first = Min(first, Min(middle, ancestor));

            return new SvnConflictMarkers(first, opening > 0 && middle > 0 && closing > 0);
        }

        private static int Min(int a, int b)
        {
            return a == 0 ? b : b == 0 ? a : Math.Min(a, b);
        }
    }
}
