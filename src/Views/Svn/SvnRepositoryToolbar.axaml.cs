using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SourceGit.Views
{
    public partial class SvnRepositoryToolbar : UserControl
    {
        public SvnRepositoryToolbar()
        {
            InitializeComponent();
        }

        private void OnUpdate(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnRepository repository)
                this.ShowWindow(new ViewModels.SvnUpdate(repository));
        }

        private async void OnViewLogs(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (DataContext is ViewModels.SvnRepository repository)
                await this.ShowDialogAsync(new ViewModels.SvnViewLogs(repository));
        }
    }
}
