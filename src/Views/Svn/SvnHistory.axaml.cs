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

        public void FocusSearch()
        {
            SearchBox.Focus(NavigationMethod.Directional);
            SearchBox.SelectAll();
        }

        private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (DataContext is not ViewModels.SvnHistory history || e.KeyModifiers != KeyModifiers.None)
                return;

            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (history.IsFiltering && !history.IsEndReached)
                    history.SearchOlder();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                history.Filter = "";
                RevisionList.Focus(NavigationMethod.Directional);
            }
        }

        private void OnSearchBoxTextChanged(object sender, TextChangedEventArgs e)
        {
            // The selected revision may be far down the whole list.
            if (string.IsNullOrWhiteSpace(SearchBox.Text))
                Dispatcher.UIThread.Post(ScrollToSelected, DispatcherPriority.Background);
        }

        private void OnClearSearch(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnHistory history)
                history.Filter = "";
        }

        private void OnStopSearch(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnHistory history)
                history.StopSearch();
        }

        private void ScrollToSelected()
        {
            if (DataContext is ViewModels.SvnHistory { IsFiltering: false, SelectedRevision: { } selected })
                RevisionList.ScrollIntoView(selected, null);
        }

        private void OnRevisionListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None || (e.Key != Key.Home && e.Key != Key.End))
                return;

            e.Handled = true;
            if (DataContext is ViewModels.SvnHistory { VisibleRevisions.Count: > 0 } history)
            {
                var revision = history.VisibleRevisions[e.Key == Key.Home ? 0 : history.VisibleRevisions.Count - 1];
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
