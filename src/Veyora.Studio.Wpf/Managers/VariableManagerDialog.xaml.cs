using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

using Veyora.Wpf.Common.Controls;

namespace Veyora.Studio.Wpf.Managers
{
    /// <summary>
    /// 变量管理纯 WPF 弹窗（基于 <see cref="VeyoraDialogWindow"/> + Studio 深色主题）：
    /// 统一展示当前流程 4 类变量与引用次数；编辑仅发生在内存草稿，取消 / X / Esc 零脏写；
    /// 删除已被引用的变量前以内嵌确认面板列出全部受影响节点与字段路径，确认后仅删除定义、不改写节点参数；
    /// 只读保护时禁用新增/编辑/删除与确定保存按钮。
    /// </summary>
    public partial class VariableManagerDialog : VeyoraDialogWindow
    {
        private readonly VariableManagerViewModel _viewModel;
        private Button _confirmButton;
        private bool _rejectNextClose;

        /// <summary>按请求创建变量管理弹窗并加载深拷贝草稿与引用扫描结果。</summary>
        public VariableManagerDialog(VariableManagerRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            _viewModel = new VariableManagerViewModel(request);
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
        public VariableManagerViewModel ViewModel
        {
            get { return _viewModel; }
        }

        /// <summary>是否已通过校验并接受本次修改。</summary>
        public bool Accepted { get; private set; }

        /// <summary>确定后返回的变量表快照；取消或只读拒绝时为 null。</summary>
        public VariableTableSnapshot ResultVariables { get; private set; }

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
                _viewModel.ErrorMessage = VariableManagerViewModel.ReadOnlyRejectedMessage;
                _rejectNextClose = true;
                return;
            }

            VariableTableSnapshot snapshot;
            if (!_viewModel.TryBuildResult(out snapshot))
            {
                _rejectNextClose = true;
                return;
            }

            ResultVariables = snapshot;
            Accepted = true;
        }

        private void OnDialogCancelled(object sender, EventArgs e)
        {
            ResultVariables = null;
            Accepted = false;
        }
    }
}
