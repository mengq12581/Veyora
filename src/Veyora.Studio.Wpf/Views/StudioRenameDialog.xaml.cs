using System.Windows;
using System.Windows.Input;

namespace Veyora.Studio.Wpf.Views
{
    /// <summary>Studio 纯 WPF 节点重命名输入对话框（深色主题，预填当前显示名，取消返回 null 语义）。</summary>
    public partial class StudioRenameDialog : Window
    {
        /// <summary>初始化重命名对话框并预填当前节点显示名。</summary>
        public StudioRenameDialog(string currentName)
        {
            InitializeComponent();
            NameBox.Text = currentName ?? string.Empty;
            Loaded += OnLoaded;
        }

        /// <summary>用户确认后的新显示名（未确认时为 null）。</summary>
        public string NewName { get; private set; }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            NameBox.Focus();
            NameBox.SelectAll();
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
            NewName = NameBox.Text ?? string.Empty;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            NewName = null;
            DialogResult = false;
        }
    }
}
