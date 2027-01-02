using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

using Newtonsoft.Json.Linq;

using Veyora.Wpf.Common.Controls;

namespace Veyora.Studio.Wpf.Managers
{
    /// <summary>
    /// 通信配置（离线）纯 WPF 弹窗（基于 <see cref="VeyoraDialogWindow"/> + Studio 深色主题）：
    /// 醒目标注「离线配置模式 · 仅编辑工程配置，不连接真实设备或打开端口」，
    /// 仅编辑内存草稿，绝不打开网络或串口端口；取消 / X / Esc 零脏写；校验失败不关闭并定位首错通道；
    /// 只读保护时禁用新增/编辑/删除与确定保存按钮。
    /// </summary>
    public partial class CommsManagerDialog : VeyoraDialogWindow
    {
        private readonly CommsManagerViewModel _viewModel;
        private Button _confirmButton;
        private bool _rejectNextClose;

        /// <summary>按请求创建通信配置离线弹窗并读取草稿。</summary>
        public CommsManagerDialog(CommsManagerRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            _viewModel = new CommsManagerViewModel(request);
            InitializeComponent();
            DataContext = _viewModel;
            if (_viewModel.IsReadOnly)
            {
                CancelText = "关闭";
            }

            Style dialogStyle = TryFindResource(typeof(VeyoraDialogWindow)) as Style;
            if (dialogStyle != null)
            {
                Style = dialogStyle;
            }

            Confirmed += OnDialogConfirmed;
            Cancelled += OnDialogCancelled;
        }

        /// <summary>弹窗视图模型（供宿主与测试读取）。</summary>
        public CommsManagerViewModel ViewModel
        {
            get { return _viewModel; }
        }

        /// <summary>是否已通过校验并接受本次修改。</summary>
        public bool Accepted { get; private set; }

        /// <summary>确定后返回的扩展对象（<c>version = 1</c>）；取消或只读拒绝时为 null。</summary>
        public JObject ResultExtension { get; private set; }

        /// <inheritdoc />
        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _confirmButton = GetTemplateChild("ConfirmButton") as Button;
            if (_confirmButton != null)
            {
                _confirmButton.IsEnabled = !_viewModel.IsReadOnly;
            }
        }

        /// <inheritdoc />
        protected override void OnClosing(CancelEventArgs e)
        {
            if (_rejectNextClose)
            {
                _rejectNextClose = false;
                e.Cancel = true;
                return;
            }

            base.OnClosing(e);
        }

        private void OnDialogConfirmed(object sender, EventArgs e)
        {
            if (_viewModel.IsReadOnly)
            {
                _viewModel.ErrorMessage = CommsManagerViewModel.ReadOnlyRejectedMessage;
                _rejectNextClose = true;
                return;
            }

            JObject extension;
            if (!_viewModel.TryBuildResult(out extension))
            {
                _rejectNextClose = true;
                return;
            }

            ResultExtension = extension;
            Accepted = true;
        }

        private void OnDialogCancelled(object sender, EventArgs e)
        {
            ResultExtension = null;
            Accepted = false;
        }
    }
}
