using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.Services;
using Veyora.Station6418.Wpf.ViewModels;
using Veyora.Station6418.Wpf.ViewModels.Dialogs;
using Veyora.Station6418.Wpf.Views.Dialogs;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Station6418.Wpf
{
    /// <summary>产线操作端组合根：校验归档盘符、预热 HALCON、装配主窗口与命令行离线装载。</summary>
    public partial class App : Application
    {
        // 项目 E 盘纪律（AGENTS.md §4.4）：归档与诊断产物只能落在 E 盘，其他盘符在启动前显式拒止。
        private const string RequiredTraceDriveRoot = @"E:\";
        private readonly string[] _args;

        public App(string[] args) => _args = args;

        private string Option(string name)
        {
            int index = Array.IndexOf(_args, name);
            return index >= 0 && index + 1 < _args.Length ? _args[index + 1] : null;
        }

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                string root = Path.GetFullPath(Option("--trace-root") ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "trace"));
                if (!string.Equals(Path.GetPathRoot(root), RequiredTraceDriveRoot, StringComparison.OrdinalIgnoreCase))
                {
                    StartupFailure("归档目录必须位于 E 盘，请检查 --trace-root 参数。", 2);
                    return;
                }
                // HALCON 18 首次调用若同时来自锁前、锁后两个解码线程，可能在 CreateProcedure 中崩溃。
                // 窗口创建前只用内存图初始化一次，不访问设备，也不改变检测子进程入口。
                var warmup = new Veyora.Halcon.HalconImageService().CreateFromMono8Buffer(new byte[1], 1, 1);
                if (!warmup.IsSuccess)
                    throw new InvalidOperationException(warmup.Message);
                warmup.Value.Dispose();
                var theme = new ThemeManager(Resources, VeyoraThemeMode.Light);
                var session = new StationSessionController(new OfflineManifestSource(), root, new StationDialogs(() => MainWindow));
                var model = new MainWindowViewModel(session, root, theme);
                var window = new MainWindow(model) { WindowState = WindowState.Maximized };
                MainWindow = window;
                window.Show();
                if (Array.IndexOf(_args, "--auto-load") >= 0 && Option("--project") != null)
                {
                    model.Live.SampleRoot = Option("--sample-root");
                    await model.Live.LoadAsync(Option("--project"));
                    if (!model.Live.IsLoaded)
                        return;
                    model.Live.SetDefaultManifests(Option("--manifest"), Option("--right-manifest"));
                    if (Option("--right-manifest") != null)
                        model.Live.Mode = (int)StationExecutionMode.DualCarrier;
                    if (model.Live.CanStart)
                        window.Title += " · 已就绪";
                }
            }
            catch (Exception ex)
            {
                if (MainWindow?.DataContext is MainWindowViewModel model)
                    model.Live.ShowError(ex.Message);
                else
                    StartupFailure("启动失败 " + ex.Message, 3);
            }
        }

        private void StartupFailure(string message, int code)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            new Window
            {
                Title = "6418 · 无法启动", Width = 460, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new System.Windows.Controls.TextBlock
                {
                    Margin = new Thickness(24), Text = message, TextWrapping = TextWrapping.Wrap
                }
            }.ShowDialog();
            Shutdown(code);
        }
    }

    /// <summary>确认回调可能来自会话线程，窗口的创建和显示都由所有者的 UI 线程负责。</summary>
    public sealed class StationDialogs : IStationDialogService
    {
        private readonly Func<Window> _owner;
        private readonly System.Windows.Threading.Dispatcher _ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;

        public StationDialogs(Func<Window> owner) => _owner = owner;

        public Task<bool> ConfirmRecipeSwitchAsync(StationRecipeCatalogItem current, StationRecipeCatalogItem target)
        {
            return _ui.InvokeAsync(() =>
            {
                var owner = _owner();
                if (owner == null || !owner.IsVisible || !owner.IsEnabled)
                    return false;
                var model = new RecipeSwitchConfirmViewModel(current.ProductLabel, target.ProductLabel,
                    current.Holes.Count, target.Holes.Count);
                return new RecipeSwitchConfirmDialog(model) { Owner = owner }.ShowDialog() == true;
            }).Task;
        }
    }
}
