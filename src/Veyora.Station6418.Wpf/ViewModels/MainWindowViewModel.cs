using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Domain.Statistics;
using Veyora.Station6418.Wpf.Services;
using Veyora.Station6418.Wpf.ViewModels.History;
using Veyora.Station6418.Wpf.ViewModels.LiveRun;
using Veyora.Station6418.Wpf.ViewModels.Statistics;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Station6418.Wpf.ViewModels
{
    /// <summary>主壳视图模型：持有三页视图模型、页面切换与浅/深主题切换。</summary>
    public sealed class MainWindowViewModel : ObservableObject
    {
        private readonly string _root;
        private readonly ThemeManager _theme;
        private readonly IStatisticsExportDialogAdapter _export;
        private int _page;

        public MainWindowViewModel(StationSessionController session, string root, ThemeManager theme, IStatisticsExportDialogAdapter export = null)
        {
            _root = root;
            _theme = theme;
            _export = export ?? new SystemStatisticsExportDialogAdapter();
            Live = new LiveRunViewModel(session, root);
            History = CreateHistory();
            Statistics = CreateStatistics();
            ThemeCommand = new RelayCommand(() =>
            {
                _theme.ToggleTheme();
                OnPropertyChanged(nameof(ThemeLabel));
            });
        }

        public LiveRunViewModel Live { get; }
        public HistoryViewModel History { get; }
        public StatisticsViewModel Statistics { get; }
        public IRelayCommand ThemeCommand { get; }
        public string ThemeLabel => _theme.CurrentTheme == VeyoraThemeMode.Light ? "切换深色" : "切换浅色";

        public int Page
        {
            get => _page;
            set => SetProperty(ref _page, value);
        }

        public HistoryViewModel CreateHistory() => new HistoryViewModel(new TraceArchiveService(_root), new SystemHistoryShellAdapter(), archiveRoot: _root);

        public StatisticsViewModel CreateStatistics() => new StatisticsViewModel(new ProductionStatisticsService(_root), _export);
    }
}
