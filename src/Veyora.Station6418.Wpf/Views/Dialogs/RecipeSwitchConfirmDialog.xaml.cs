using System;
using System.Windows;
using System.Windows.Controls;

using Veyora.Station6418.Wpf.ViewModels.Dialogs;
using Veyora.Wpf.Common.Controls;

namespace Veyora.Station6418.Wpf.Views.Dialogs
{
    /// <summary>
    /// 换型二次确认防呆弹窗：继承 <see cref="VeyoraDialogWindow"/>（自动继承宿主浅/深主题、CenterOwner、Esc 取消、关闭清事件）。
    /// 强防呆：<c>ConfirmOnEnter="False"</c>，默认聚焦“保持当前配方”，防止操作员误碰回车键意外换型；
    /// 取消或 Esc 仅关闭并返回 false，不产生任何换型副作用。
    /// </summary>
    public partial class RecipeSwitchConfirmDialog : VeyoraDialogWindow
    {
        /// <summary>以指定内容视图模型初始化弹窗。</summary>
        public RecipeSwitchConfirmDialog(RecipeSwitchConfirmViewModel viewModel)
        {
            if (viewModel == null)
            {
                throw new ArgumentNullException(nameof(viewModel));
            }

            InitializeComponent();
            DataContext = viewModel;
            ConfirmOnEnter = false;
            Style dialogStyle = TryFindResource(typeof(VeyoraDialogWindow)) as Style;
            if (dialogStyle != null && Style == null)
            {
                Style = dialogStyle;
            }
        }

        /// <inheritdoc />
        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            ApplyTemplate();
            // 默认聚焦取消按钮：即便误按回车，也只会保持当前配方，绝不触发换型确认。
            Button cancelButton = Template != null ? Template.FindName("CancelButton", this) as Button : null;
            if (cancelButton != null)
            {
                cancelButton.Focus();
            }
        }
    }
}
