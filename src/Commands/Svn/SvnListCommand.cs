using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace SourceGit.Commands
{
    public static class SvnListCommand
    {
        /// <summary>
        ///     Without `revision` the folder is listed as it is at `peg`, e.g. `HEAD` for the folders of the repository.
        /// </summary>
        public static List<string> GetArguments(string repositoryRoot, string path, string peg, long? revision = null)
        {
            List<string> args = ["list", "--xml", "--non-interactive"];
            if (revision is { } r)
                args.AddRange(["-r", r.ToString(CultureInfo.InvariantCulture)]);

            args.AddRange(["--", Models.SvnUrl.Build(repositoryRoot, path, peg)]);
            return args;
        }

        /// <summary>The raw output, see `Parse`.</summary>
        public static Task<byte[]> ReadAsync(string workingDirectory, string repositoryRoot, string path, string peg, long? revision, CancellationToken token)
        {
            return SvnCommand.RunAsync(workingDirectory, GetArguments(repositoryRoot, path, peg, revision), token);
        }

        public static List<Models.SvnListEntry> Parse(byte[] xml)
        {
            var entries = new List<Models.SvnListEntry>();
            foreach (var entry in SvnXml.Load(xml, "lists", "list").Elements("list").Elements("entry"))
            {
                var commit = entry.Element("commit");
                entries.Add(new Models.SvnListEntry
                {
                    Name = (string)entry.Element("name") ?? "",
                    IsDirectory = (string)entry.Attribute("kind") == "dir",
                    Size = SvnXml.Number((string)entry.Element("size")),
                    Revision = SvnXml.Number((string)commit?.Attribute("revision")),
                    Author = (string)commit?.Element("author") ?? "",
                    Date = SvnXml.Date((string)commit?.Element("date")),
                });
            }

            return entries;
        }
    }
}
