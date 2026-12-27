using System.Collections.Generic;

namespace SourceGit.Commands
{
    /// <summary>What `svn` tells about conflicts, and `svn resolve` of one path.</summary>
    public static class SvnConflictCommand
    {
        /// <summary>The paths follow `--`, or `targetsFile` holds them: see `SvnCommitCommand.NeedsTargetsFile`.</summary>
        public static List<string> GetInfoArguments(IReadOnlyList<string> paths, string targetsFile = null)
        {
            return AddTargets(["info", "--xml", "--non-interactive"], paths, targetsFile);
        }

        /// <summary>The path alone, a folder without its content.</summary>
        public static List<string> GetResolveArguments(string path, string accept, string targetsFile = null)
        {
            return AddTargets(["resolve", "--non-interactive", "--accept", accept], [path], targetsFile);
        }

        /// <summary>The entries of `svn info --xml` which have a conflict, in the order of the output.</summary>
        public static List<Models.SvnConflictInfo> Parse(byte[] xml)
        {
            var found = new List<Models.SvnConflictInfo>();
            foreach (var entry in SvnXml.Load(xml, "info", "info").Elements("entry"))
            {
                var tree = entry.Element("tree-conflict");
                var info = new Models.SvnConflictInfo(Normalize(entry.Attribute("path")?.Value))
                {
                    IsDirectory = (tree?.Attribute("kind")?.Value ?? entry.Attribute("kind")?.Value) == "dir",
                    TreeReason = tree?.Attribute("reason")?.Value ?? "",
                    TreeAction = tree?.Attribute("action")?.Value ?? "",
                    MovedTo = Normalize(entry.Element("wc-info")?.Element("moved-to")?.Value),
                };

                // `svn` 1.15 lists the conflicts of a file with both kinds twice.
                foreach (var conflict in entry.Elements("conflict"))
                {
                    var type = conflict.Attribute("type")?.Value;
                    if (type == "text")
                    {
                        info = info with
                        {
                            HasText = true,
                            BaseFile = (string)conflict.Element("prev-base-file") ?? "",
                            MineFile = (string)conflict.Element("prev-wc-file") ?? "",
                            TheirsFile = (string)conflict.Element("cur-base-file") ?? "",
                        };
                    }
                    else if (type == "property")
                    {
                        info = info with { HasProperties = true, PropertyFile = (string)conflict.Element("prop-file") ?? "" };
                    }
                }

                if (info.HasText || info.HasProperties || info.HasTree)
                    found.Add(info);
            }

            return found;
        }

        private static List<string> AddTargets(List<string> args, IReadOnlyList<string> paths, string targetsFile)
        {
            if (targetsFile != null)
            {
                args.Add("--targets");
                args.Add(targetsFile);
                return args;
            }

            args.Add("--");
            foreach (var path in paths)
                args.Add(SvnCommand.EscapePath(path));

            return args;
        }

        private static string Normalize(string path)
        {
            return string.IsNullOrEmpty(path) ? "" : path.Replace('\\', '/').TrimEnd('/');
        }
    }
}
