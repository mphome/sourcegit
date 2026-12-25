using System.Threading;
using System.Threading.Tasks;

using Avalonia.Threading;

namespace SourceGit.ViewModels
{
    /// <summary>The SVN part of `DiffContext`: only the data source differs, the display is shared with Git.</summary>
    public partial class DiffContext
    {
        public bool IsSvn => _option is Models.SvnDiffOption;

        private void LoadSvnContent(Models.SvnDiffOption option)
        {
            var pref = Preferences.Instance;
            var numLines = pref.UseFullTextDiff ? _entireFileLines : _unifiedLines;
            var ignoreWhitespace = pref.IgnoreWhitespaceChangesInDiff;
            var ignoreCRAtEOL = pref.IgnoreCRAtEOLInDiff;

            Task.Run(async () =>
            {
                var result = await Commands.SvnDiffCommand
                    .GetResultAsync(_repo, option.Change, numLines, ignoreWhitespace, ignoreCRAtEOL, CancellationToken.None)
                    .ConfigureAwait(false);

                var info = new Info(option, numLines, ignoreWhitespace, new Models.DiffResult { NewHash = result.Hash });

                Dispatcher.UIThread.Post(() =>
                {
                    // `_info` is set together with `Content`: the next context copies both on this thread.
                    if (_info != null && info.IsSame(_info))
                        return;

                    _info = info;
                    OldMode = result.OldMode;
                    NewMode = result.NewMode;

                    if (result.Content is Models.TextDiff diff)
                    {
                        IsTextDiff = true;
                        IsIgnoreWhitespaceVisible = true;

                        if (Preferences.Instance.UseSideBySideDiff && !diff.IsNewOrDeletedFile)
                            Content = new TwoSideTextDiff(option, diff, _content as TextDiffContext);
                        else
                            Content = new CombinedTextDiff(option, diff, _content as TextDiffContext);
                    }
                    else
                    {
                        IsTextDiff = false;
                        IsIgnoreWhitespaceVisible = result.Content is Models.NoOrEOLChange;
                        Content = result.Content;
                    }
                });
            });
        }
    }
}
