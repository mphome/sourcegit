using SourceGit.Models;

namespace SourceGit.Svn.Tests
{
    /// <summary>`CommandLog` needs the UI thread of an application.</summary>
    internal sealed class NoLog : ICommandLog
    {
        public void AppendLine(string line)
        {
        }
    }
}
