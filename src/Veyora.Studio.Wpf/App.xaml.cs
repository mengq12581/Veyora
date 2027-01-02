using System.Diagnostics;
using System.Windows;

using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf
{
    /// <summary>
    /// Veyora Vision Studio 应用入口：装配内核工程会话网关、离线调试运行会话、纯 WPF 对话框服务、
    /// 平台工具目录与主窗口；退出时释放调试会话与当前工程会话（含 .VY 解压资源根）。
    /// </summary>
    public partial class App : Application
    {
        private StudioProjectSessionGateway _gateway;
        private StudioDebugSession _debugSession;

        /// <inheritdoc />
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            _gateway = new StudioProjectSessionGateway();
            _debugSession = new StudioDebugSession();
            var dialogs = new StudioWpfDialogService(() => MainWindow);
            var descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
            var viewModel = new StudioWindowViewModel(_gateway, dialogs, descriptors, _debugSession);
            // 工作台主窗口与视图模型复用同一份真实平台工具目录，拖入创建节点的默认参数与左侧工具箱完全同源。
            var window = new MainWindow(viewModel, new ToolNodeCreationService(descriptors));
            MainWindow = window;
            window.Show();
        }

        /// <inheritdoc />
        protected override void OnExit(ExitEventArgs e)
        {
            DispatcherUnhandledException -= OnDispatcherUnhandledException;
            if (_debugSession != null)
            {
                _debugSession.Dispose();
                _debugSession = null;
            }

            if (_gateway != null)
            {
                _gateway.Dispose();
                _gateway = null;
            }

            base.OnExit(e);
        }

        private static void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            // 兜底日志：显式记录未捕获 UI 异常，便于排查；不静默吞掉异常语义。
            Trace.TraceError("Studio 未捕获 UI 异常：" + e.Exception);
        }
    }
}
