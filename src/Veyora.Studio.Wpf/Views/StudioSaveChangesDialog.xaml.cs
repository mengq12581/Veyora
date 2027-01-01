using System.Windows;
using System.Windows.Input;

using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.Wpf.Views
{
    /// <summary>Studio 未保存改动三选对话框（保存 / 不保存 / 取消），纯 WPF 深色样式。</summary>
    public partial class StudioSaveChangesDialog : Window
    {
        /// <summary>初始化未保存更改对话框。</summary>
        public StudioSaveChangesDialog(string projectDisplayName)
        {
            InitializeComponent();
            string name = string.IsNullOrWhiteSpace(projectDisplayName) ? "当前工程" : projectDisplayName;
            MessageText.Text = "工程「" + name + "」有尚未保存的更改，是否先保存？";
            Choice = StudioSaveChangesChoice.Cancel;
        }

        /// <summary>用户选择结果。</summary>
        public StudioSaveChangesChoice Choice { get; private set; }

        private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            Choice = StudioSaveChangesChoice.Save;
            DialogResult = true;
        }

        private void OnDontSaveClick(object sender, RoutedEventArgs e)
        {
            Choice = StudioSaveChangesChoice.DontSave;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            Choice = StudioSaveChangesChoice.Cancel;
            DialogResult = false;
        }
    }
}
