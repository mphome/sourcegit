using System;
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
