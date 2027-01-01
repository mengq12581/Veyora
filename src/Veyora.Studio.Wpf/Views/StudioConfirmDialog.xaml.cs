using System.Windows;
using System.Windows.Input;

namespace Veyora.Studio.Wpf.Views
{
    /// <summary>
    /// Studio 纯 WPF 二次确认对话框（深色主题）：用于连线改变执行顺序与删除节点影响确认；
    /// 默认按钮按调用方要求设置为“取消”或“确认”，确保破坏性/顺序调整操作必须显式点击确认。
    /// </summary>
    public partial class StudioConfirmDialog : Window
    {
        /// <summary>初始化确认对话框并填充标题、正文与按钮文案。</summary>
        public StudioConfirmDialog(string title, string message, string confirmText, string cancelText, bool confirmIsDefault)
        {
            InitializeComponent();
            TitleText.Text = string.IsNullOrWhiteSpace(title) ? "Veyora Vision" : title;
            MessageText.Text = message ?? string.Empty;
            ConfirmButton.Content = string.IsNullOrWhiteSpace(confirmText) ? "确定" : confirmText;
            CancelButton.Content = string.IsNullOrWhiteSpace(cancelText) ? "取消" : cancelText;
            CancelButton.IsCancel = true;
            if (confirmIsDefault)
            {
                ConfirmButton.IsDefault = true;
            }
            else
            {
                CancelButton.IsDefault = true;
            }
        }

        private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
