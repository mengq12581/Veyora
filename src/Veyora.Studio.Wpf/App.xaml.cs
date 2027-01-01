using System.Windows;

using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf
{
    /// <summary>
    /// Veyora Vision Studio 应用入口：装配内核工程会话网关、纯 WPF 对话框服务、平台工具目录与主窗口；
    /// 退出时释放当前工程会话（含 .VY 解压资源根）。
    /// </summary>
    public partial class App : Application
    {
        private StudioProjectSessionGateway _gateway;

        /// <inheritdoc />
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            _gateway = new StudioProjectSessionGateway();
            var dialogs = new StudioWpfDialogService(() => MainWindow);
            var viewModel = new StudioWindowViewModel(_gateway, dialogs, StudioAppComposition.LoadPlatformToolDescriptors());
            var window = new MainWindow(viewModel);
            MainWindow = window;
            window.Show();
        }

        /// <inheritdoc />
        protected override void OnExit(ExitEventArgs e)
        {
            if (_gateway != null)
            {
                _gateway.Dispose();
                _gateway = null;
            }

            base.OnExit(e);
        }
    }
}
