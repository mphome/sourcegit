using System;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace SourceGit.Commands
{
    /// <summary>Reading of `--xml` outputs.</summary>
    public static class SvnXml
    {
        public static XElement Load(byte[] xml, string root, string command)
        {
            XDocument doc;
            try
            {
                using var stream = new MemoryStream(xml);
                doc = XDocument.Load(stream);
            }
            catch (XmlException e)
            {
                throw new SvnException($"Invalid XML from `svn {command}`: {e.Message}", e);
            }

            if (doc.Root?.Name != root)
                throw new SvnException($"Unexpected XML from `svn {command}`.");

            return doc.Root;
        }

        public static long Number(string value)
        {
            return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;
        }

        public static DateTimeOffset Date(string value)
        {
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : default;
        }
    }
}
