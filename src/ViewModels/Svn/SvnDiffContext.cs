using System;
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
            var token = option.CancellationToken;

            if (option.RevisionChange != null)
            {
                // A reload with other options replaces a running one.
                _svnLoad?.Cancel();
                _svnLoad = CancellationTokenSource.CreateLinkedTokenSource(option.CancellationToken);
                token = _svnLoad.Token;
                ShowSvnLoading(option, token);
            }

            Task.Run(async () =>
            {
                Commands.SvnDiffCommand.Result result;
                try
                {
                    result = await option
                        .LoadAsync(_repo, numLines, ignoreWhitespace, ignoreCRAtEOL, token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                var info = new Info(option, numLines, ignoreWhitespace, new Models.DiffResult { NewHash = result.Hash });

                Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested)
                        return;

                    option.IsLoaded = true;

                    // `_info` is set together with `Content`: the next context copies both on this thread.
                    if (_info != null && info.IsSame(_info))
                        return;

                    _info = info;

                    // No badge of file modes: SVN has none. The modes of the text diff still tell about a new file.
                    OldMode = 0;
                    NewMode = 0;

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

        /// <summary>The diff of the previous file does not stay under the name of a new one for long.</summary>
        private void ShowSvnLoading(Models.SvnDiffOption option, CancellationToken token)
        {
            // Reloads of a shown file keep it until the new result comes.
            if (option.IsLoaded)
                return;

            void Show()
            {
                if (token.IsCancellationRequested || option.IsLoaded)
                    return;

                _info = null;
                OldMode = 0;
                NewMode = 0;
                IsTextDiff = false;
                IsIgnoreWhitespaceVisible = false;
                Content = new Models.SvnDiffLoading();
            }

            if (option.ShowLoadingAtOnce)
                Show();
            else
                DispatcherTimer.RunOnce(Show, TimeSpan.FromMilliseconds(200));
        }

        private CancellationTokenSource _svnLoad = null;
    }
}
