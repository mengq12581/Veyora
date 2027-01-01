using System.Windows;
using System.Windows.Input;

namespace Veyora.Studio.Wpf.Views
{
    /// <summary>Studio 纯 WPF 错误/信息提示对话框（替代 WinForms MessageBox，深色主题与主窗口一致）。</summary>
    public partial class StudioMessageDialog : Window
    {
        /// <summary>初始化对话框并填充标题与正文。</summary>
        public StudioMessageDialog(string title, string message)
        {
            InitializeComponent();
            TitleText.Text = string.IsNullOrWhiteSpace(title) ? "Veyora Vision" : title;
            MessageText.Text = message ?? string.Empty;
        }

        private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }
    }
}
