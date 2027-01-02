using System.Windows;
using System.Windows.Input;

namespace Veyora.Studio.Wpf.Views
{
    /// <summary>Studio 纯 WPF 节点重命名输入对话框（深色主题，预填当前显示名，取消返回 null 语义）。</summary>
    public partial class StudioRenameDialog : Window
    {
        /// <summary>初始化重命名对话框并预填当前节点显示名。</summary>
        public StudioRenameDialog(string currentName)
            : this(currentName, null, null)
        {
        }

        /// <summary>
        /// 初始化重命名对话框并预填当前名称：可选覆盖标题与说明文案（如流程重命名），
        /// 为空时保持默认的节点重命名文案。
        /// </summary>
        public StudioRenameDialog(string currentName, string title, string hint)
        {
            InitializeComponent();
            if (!string.IsNullOrWhiteSpace(title))
            {
                Title = title;
                TitleText.Text = title;
            }

            if (!string.IsNullOrWhiteSpace(hint))
            {
                HintText.Text = hint;
            }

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
