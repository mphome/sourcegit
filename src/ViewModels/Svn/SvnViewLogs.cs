using Avalonia.Collections;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    /// <summary>The window of the command log of an SVN tab. `ViewLogs` of the upstream is tied to `Repository`.</summary>
    public class SvnViewLogs : ObservableObject
    {
        public AvaloniaList<CommandLog> Logs { get; }

        public CommandLog SelectedLog
        {
            get => _selectedLog;
            set => SetProperty(ref _selectedLog, value);
        }

        public SvnViewLogs(SvnRepository repository)
        {
            Logs = repository.Logs;
        }

        public void ClearAll()
        {
            SelectedLog = null;
            Logs.Clear();
        }

        private CommandLog _selectedLog = null;
    }
}
