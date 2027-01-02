using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

using Veyora.Flow;
using Veyora.Wpf.Common.Controls;

namespace Veyora.Studio.Wpf.Managers
{
    /// <summary>
    /// 相机管理纯 WPF 弹窗（基于 <see cref="VeyoraDialogWindow"/> + Studio 深色主题）：
    /// 打开时对相机列表深拷贝草稿；取消 / X / Esc 零脏写；确定前全量校验并定位首错行，失败时不关闭；
    /// 只读保护时禁用新增/编辑/删除与确定保存按钮，仅允许查看并关闭。
    /// </summary>
    public partial class CameraManagerDialog : VeyoraDialogWindow
    {
        private readonly CameraManagerViewModel _viewModel;
        private Button _confirmButton;
        private bool _rejectNextClose;

        /// <summary>按请求创建相机管理弹窗并加载深拷贝草稿。</summary>
        public CameraManagerDialog(CameraManagerRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            _viewModel = new CameraManagerViewModel(request);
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
        public CameraManagerViewModel ViewModel
        {
            get { return _viewModel; }
        }

        /// <summary>是否已通过校验并接受本次修改。</summary>
        public bool Accepted { get; private set; }

        /// <summary>确定后返回的相机配置深拷贝列表；取消或只读拒绝时为 null。</summary>
        public IReadOnlyList<ProjectCameraConfig> ResultCameras { get; private set; }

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
                _viewModel.ErrorMessage = CameraManagerViewModel.ReadOnlyRejectedMessage;
                _rejectNextClose = true;
                return;
            }

            IReadOnlyList<ProjectCameraConfig> cameras;
            if (!_viewModel.TryBuildResult(out cameras))
            {
                _rejectNextClose = true;
                return;
            }

            ResultCameras = cameras;
            Accepted = true;
        }

        private void OnDialogCancelled(object sender, EventArgs e)
        {
            ResultCameras = null;
            Accepted = false;
        }
    }
}
