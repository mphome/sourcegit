using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace SourceGit.Views
{
    public partial class SvnHistory : UserControl
    {
        public SvnHistory()
        {
            InitializeComponent();

            // Tunnel: the grid itself uses Home and End to move between the cells of a row.
            RevisionList.AddHandler(KeyDownEvent, OnRevisionListKeyDown, RoutingStrategies.Tunnel);
        }

        private void OnRevisionListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None || (e.Key != Key.Home && e.Key != Key.End))
                return;

            e.Handled = true;
            if (DataContext is ViewModels.SvnHistory { Revisions.Count: > 0 } history)
            {
                var revision = history.Revisions[e.Key == Key.Home ? 0 : history.Revisions.Count - 1];
                history.SelectedRevision = revision;
                RevisionList.ScrollIntoView(revision, null);
            }
        }

        private void OnLoadingRow(object sender, DataGridRowEventArgs e)
        {
            // Rows are created only when they become visible: the last one means the end of the list.
            if (DataContext is ViewModels.SvnHistory { Revisions.Count: > 0 } history &&
                e.Row.DataContext == history.Revisions[^1])
            {
                // Not during the layout which creates the row.
                Dispatcher.UIThread.Post(() => _ = history.LoadNextPageAsync());
            }
        }
    }
}
