using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Linq;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.ViewModels;
using Veyora.Station6418.Wpf.Views.History;
using Veyora.Station6418.Wpf.Views.Statistics;

namespace Veyora.Station6418.Wpf
{
    /// <summary>把可用客户区作为页面约束，避免滚动容器的无限量度让星号分区塌缩。</summary>
    public sealed class PageViewport : ScrollViewer
    {
        public PageViewport()
        {
            HorizontalScrollBarVisibility = VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            ScrollChanged += OnViewportChanged;
            Loaded += ApplyGridStyle;
        }

        private void ApplyGridStyle(object sender, RoutedEventArgs e)
        {
            Loaded -= ApplyGridStyle;
            var gridStyle = new Style(typeof(DataGrid), TryFindResource(typeof(DataGrid)) as Style);
            gridStyle.Setters.Add(new EventSetter(LoadedEvent, new RoutedEventHandler(SizeColumns)));
            Resources.Add(typeof(DataGrid), gridStyle);
        }

        private void OnViewportChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.OriginalSource == this && Content is FrameworkElement page)
            {
                page.Width = ViewportWidth;
                page.Height = ViewportHeight;
            }
        }

        private static void SizeColumns(object sender, RoutedEventArgs e)
        {
            // 不依赖子页元素名或列位置，长状态和异常孔位允许横向滚动查看。
            foreach (var column in ((DataGrid)sender).Columns)
                column.Width = DataGridLength.Auto;
        }
    }

    /// <summary>产线操作端主壳：三页导航保活、独立工具窗弹出与运行中关窗四步拦截。</summary>
    public partial class MainWindow : Window
    {
        // 超过协作退出和强杀的正常回收窗口后提示等待，绝不提前放开操作或销毁宿主。
        private static readonly TimeSpan CloseNoticeDelay = TimeSpan.FromSeconds(5);
        // 关窗硬上限：即使子进程或图像解码仍未退出也强制释放并关窗，保证任何状态下关窗都有界完成。
        private static readonly TimeSpan CloseHardTimeout = TimeSpan.FromSeconds(8);
        private bool _closing;
        private bool _released;
        private readonly MainWindowViewModel _model;

        public MainWindow(MainWindowViewModel model)
        {
            InitializeComponent();
            DataContext = _model = model;

            Closing += CloseSafely;
        }

        private void OpenHistory(object sender, RoutedEventArgs e) =>
            Open("历史追溯", new HistoryView { DataContext = _model.CreateHistory() });

        private void OpenStatistics(object sender, RoutedEventArgs e) =>
            Open("生产统计", new StatisticsView { DataContext = _model.CreateStatistics() });

        private void Open(string title, FrameworkElement view)
        {
            view.MinWidth = view is HistoryView ? 1420 : 1160;
            view.MinHeight = view is HistoryView ? 1270 : 730;
            var host = new PageViewport
            {
                Content = view, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            new Window
            {
                Owner = this, Title = title, Content = host,
                Width = Math.Min(1280, SystemParameters.WorkArea.Width),
                Height = Math.Min(820, SystemParameters.WorkArea.Height),
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            }.Show();
        }

        private void CloseSafely(object sender, CancelEventArgs e)
        {
            if (_released)
                return;
            e.Cancel = true;
            if (_closing)
                return;
            _closing = true;
            IsEnabled = false;
            // 关闭事件可能由原生窗口消息触发。明确投递到普通优先级，先让取消关窗的消息返回。
            Dispatcher.InvokeAsync(CompleteCloseAsync, System.Windows.Threading.DispatcherPriority.Normal);
        }

        private async Task CompleteCloseAsync()
        {
            try
            {
                // 3A 的取消协议负责协作退出和超时强杀。未收到实退信号前不得释放任何视图。
                Task drain = _model.Live.StopAndDrainAsync();
                if (await Task.WhenAny(drain, Task.Delay(CloseNoticeDelay)) != drain)
                {
                    Title = "停止耗时较长，正在等待子进程退出并回收图像…";
                    if (await Task.WhenAny(drain, Task.Delay(CloseHardTimeout)) != drain)
                    {
                        try
                        {
                            IsolatedWorkerClient.TerminateActiveWorkers();
                        }
                        catch (Exception terminateError)
                        {
                            System.Diagnostics.Trace.TraceWarning("关窗硬超时回收检测子进程失败：" + terminateError.Message);
                        }

                        _model.Live.RecordFailure("停止并等待退出超时", new TimeoutException("停止等待超过 " + (CloseNoticeDelay + CloseHardTimeout).TotalSeconds + " 秒，已强制关闭窗口"));
                        Title = "停止等待超时，已强制关闭并回收资源";
                        ObserveDrain(drain);
                    }
                    else
                    {
                        await drain;
                    }
                }
                else
                {
                    await drain;
                }
            }
            catch (Exception ex)
            {
                _model.Live.RecordFailure("停止并等待退出", ex);
                Title = "停止失败，操作已锁定。请再次关闭窗口重试";
                _closing = false;
                return;
            }
            foreach (Window child in OwnedWindows.Cast<Window>().ToArray())
                Release(child.Close);
            Release(LiveView.Dispose);
            Release(HistoryView.Dispose);
            Release(StatisticsView.Dispose);
            Release(_model.Live.Dispose);
            _released = true;
            Close();
        }

        private static void ObserveDrain(Task drain)
        {
            if (drain == null || drain.IsCompleted)
                return;
            drain.ContinueWith(task =>
            {
                if (task.IsFaulted && task.Exception != null)
                    System.Diagnostics.Trace.TraceWarning("后台停止排空任务异常：" + task.Exception.GetBaseException());
            }, TaskContinuationOptions.OnlyOnFaulted);
        }

        private void Release(Action dispose)
        {
            try
            {
                dispose();
            }
            catch (Exception ex)
            {
                _model.Live.RecordFailure("关闭资源 " + dispose.Method.DeclaringType?.Name, ex);
            }
        }
    }
}
