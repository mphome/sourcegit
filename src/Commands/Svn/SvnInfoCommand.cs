using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace SourceGit.Commands
{
    public static class SvnInfoCommand
    {
        public static async Task<Models.SvnInfo> GetResultAsync(string path, CancellationToken token)
        {
            string[] args = ["info", "--xml", "--non-interactive", "--", SvnCommand.EscapePath(path)];
            var output = await SvnCommand.RunAsync(path, args, token).ConfigureAwait(false);
            return Parse(output);
        }

        public static async Task<Models.SvnInfo> GetResultAsync(SvnRunner run, string path, CancellationToken token)
        {
            List<string> args = ["info", "--xml", "--non-interactive", "--", SvnCommand.EscapePath(path)];
            return Parse(await run(args, token).ConfigureAwait(false));
        }

        /// <summary>
        ///     `path` of a working copy and its folders up to the root, the nearest first. Paths are relative to the root.
        /// </summary>
        public static List<string> GetNodeArguments(string path)
        {
            List<string> args = ["info", "--xml", "--non-interactive", "--"];
            for (var target = path.Replace('\\', '/').TrimEnd('/'); target.Length > 0;)
            {
                args.Add(SvnCommand.EscapePath(target));

                var slash = target.LastIndexOf('/');
                target = slash < 0 ? "" : target.Substring(0, slash);
            }

            args.Add(".");
            return args;
        }

        /// <summary>All entries, in the order of the asked paths.</summary>
        public static List<Models.SvnNodeInfo> ParseNodes(byte[] xml)
        {
            var nodes = new List<Models.SvnNodeInfo>();
            foreach (var entry in SvnXml.Load(xml, "info", "info").Elements("entry"))
            {
                var repository = entry.Element("repository");
                var copy = entry.Element("wc-info");
                nodes.Add(new Models.SvnNodeInfo
                {
                    Url = (string)entry.Element("url") ?? "",
                    RepositoryRoot = (string)repository?.Element("root") ?? "",
                    RepositoryUUID = (string)repository?.Element("uuid") ?? "",
                    Revision = SvnXml.Number((string)entry.Attribute("revision")),
                    WorkingCopyRoot = (string)copy?.Element("wcroot-abspath") ?? "",
                    Schedule = (string)copy?.Element("schedule") ?? "",
                    CopyFromUrl = (string)copy?.Element("copy-from-url") ?? "",
                    CopyFromRevision = SvnXml.Number((string)copy?.Element("copy-from-rev")),
                });
            }

            if (nodes.Count == 0)
                throw new SvnException("`svn info` returned no entry.");

            return nodes;
        }

        public static Models.SvnInfo Parse(byte[] xml)
        {
            XDocument doc;
            try
            {
                using var stream = new MemoryStream(xml);
                doc = XDocument.Load(stream);
            }
            catch (XmlException e)
            {
                throw new SvnException($"Invalid XML from `svn info`: {e.Message}", e);
            }

            var entry = doc.Root?.Name == "info" ? doc.Root.Element("entry") : null;
            if (entry == null)
                throw new SvnException("`svn info` returned no entry.");

            var repository = entry.Element("repository");
            var info = new Models.SvnInfo
            {
                Url = (string)entry.Element("url") ?? "",
                RelativeUrl = (string)entry.Element("relative-url") ?? "",
                RepositoryRoot = (string)repository?.Element("root") ?? "",
                RepositoryUUID = (string)repository?.Element("uuid") ?? "",
                Revision = (string)entry.Attribute("revision") ?? "",
            };

            // `relative-url` is missing in output of old clients.
            if (info.RelativeUrl.Length == 0 && info.RepositoryRoot.Length > 0 &&
                info.Url.StartsWith(info.RepositoryRoot, StringComparison.Ordinal))
                info.RelativeUrl = "^/" + info.Url.Substring(info.RepositoryRoot.Length).TrimStart('/');

            return info;
        }
    }
}
