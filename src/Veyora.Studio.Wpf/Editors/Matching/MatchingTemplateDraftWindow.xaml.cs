using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace Veyora.Studio.Wpf.Editors.Matching
{
    /// <summary>
    /// 独立三级模板草稿窗口（TBD-07）：
    /// 「确定」仅在子草稿校验并训练暂存模型通过后调用注入的 ApplySubDraft 回调写入二级草稿；
    /// 「取消」/右上角 X / Esc / 关闭窗口一律执行取消动作，立即删除本次新建的隔离暂存文件，
    /// 二级草稿与现网 `.shm` 零改动。
    /// </summary>
    public partial class MatchingTemplateDraftWindow : Window
    {
        private bool _closingAfterDecision;

        /// <summary>初始化窗口（供设计器与无参构造使用）。</summary>
        public MatchingTemplateDraftWindow()
        {
            InitializeComponent();
            Closing += OnWindowClosing;
        }

        /// <summary>以指定三级模板草稿视图模型初始化窗口并绑定数据上下文。</summary>
        public MatchingTemplateDraftWindow(MatchingTemplateDraftViewModel viewModel)
            : this()
        {
            if (viewModel == null)
            {
                throw new ArgumentNullException(nameof(viewModel));
            }

            ViewModel = viewModel;
            DataContext = viewModel;
        }

        /// <summary>当前绑定的三级模板草稿视图模型。</summary>
        public MatchingTemplateDraftViewModel ViewModel { get; private set; }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_closingAfterDecision || ViewModel == null)
            {
                return;
            }

            // 通过 X / Alt+F4 / 外部 Close 关闭：等价于取消，立即删除本次新建的暂存模型文件。
            if (!ViewModel.IsConfirmed && !ViewModel.IsCancelled)
            {
                ViewModel.Cancel();
            }
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
            {
                return;
            }

            e.Handled = true;
            CancelAndClose();
        }

        private void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            if (ViewModel == null)
            {
                return;
            }

            if (!ViewModel.TryConfirm())
            {
                return;
            }

            _closingAfterDecision = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            CancelAndClose();
        }

        private void CancelAndClose()
        {
            if (ViewModel != null && !ViewModel.IsConfirmed)
            {
                ViewModel.Cancel();
            }

            _closingAfterDecision = true;
            Close();
        }

        /// <inheritdoc />
        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            if (ViewModel != null && !ViewModel.IsConfirmed && !ViewModel.IsCancelled)
            {
                ViewModel.Cancel();
            }
        }
    }
}
