using System;
using System.IO;
using System.Windows;

using Microsoft.Win32;

using Veyora.Studio.Wpf.Views;

namespace Veyora.Studio.Wpf.Services
{
    /// <summary>
    /// 真实 WPF 对话框实现：文件选择器使用 WPF 自带 <see cref="OpenFileDialog"/> / <see cref="SaveFileDialog"/>，
    /// 提示与错误使用 Studio 自有纯 WPF 深色对话框；绝不使用 WinForms MessageBox。
    /// </summary>
    public sealed class StudioWpfDialogService : IStudioDialogService
    {
        private readonly Func<Window> _ownerProvider;

        /// <summary>注入所属窗口提供器（用于模态居中；返回 null 时不指定 Owner）。</summary>
        public StudioWpfDialogService(Func<Window> ownerProvider)
        {
            _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));
        }

        /// <inheritdoc />
        public StudioSaveChangesChoice ConfirmSaveChanges(string projectDisplayName)
        {
            var dialog = new StudioSaveChangesDialog(projectDisplayName);
            Window owner = _ownerProvider();
            if (owner != null && owner.IsVisible)
            {
                dialog.Owner = owner;
            }

            dialog.ShowDialog();
            return dialog.Choice;
        }

        /// <inheritdoc />
        public string ShowOpenProjectDialog(string initialDirectory, string defaultExtension)
        {
            var dialog = new OpenFileDialog
            {
                Title = "打开 Veyora 工程",
                Filter = "Veyora 单文件工程 (*.VY)|*.VY|所有文件 (*.*)|*.*",
                DefaultExt = defaultExtension,
                CheckFileExists = true,
                Multiselect = false
            };
            ApplyInitialDirectory(dialog, initialDirectory);
            return ShowOpenFile(dialog);
        }

        /// <inheritdoc />
        public string ShowImportLegacyDialog(string initialDirectory)
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入旧工程（只读原件，不写回旧文件）",
                Filter = "旧版工程 (*.rvproj.json)|*.rvproj.json|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            ApplyInitialDirectory(dialog, initialDirectory);
            return ShowOpenFile(dialog);
        }

        /// <inheritdoc />
        public string ShowSaveAsDialog(string suggestedFileName, string initialDirectory, string defaultExtension)
        {
            var dialog = new SaveFileDialog
            {
                Title = "另存为 Veyora 单文件工程",
                Filter = "Veyora 单文件工程 (*.VY)|*.VY",
                DefaultExt = defaultExtension,
                AddExtension = true,
                OverwritePrompt = true,
                FileName = string.IsNullOrWhiteSpace(suggestedFileName) ? "未命名工程" : suggestedFileName
            };
            ApplyInitialDirectory(dialog, initialDirectory);
            Window owner = _ownerProvider();
            bool accepted = owner != null && owner.IsVisible ? dialog.ShowDialog(owner) == true : dialog.ShowDialog() == true;
            return accepted ? dialog.FileName : null;
        }

        /// <inheritdoc />
        public void ShowError(string title, string message)
        {
            var dialog = new StudioMessageDialog(title, message);
            AttachOwner(dialog);
            dialog.ShowDialog();
        }

        /// <inheritdoc />
        public string PromptNodeRename(string currentName)
        {
            var dialog = new StudioRenameDialog(currentName);
            AttachOwner(dialog);
            bool? accepted = dialog.ShowDialog();
            return accepted == true ? dialog.NewName : null;
        }

        /// <inheritdoc />
        public bool ConfirmLinkOrderChange(string message)
        {
            // 调整执行顺序会改变流程行为：确认按钮不作默认键，按 Enter 默认落到“取消”，必须显式点击才应用。
            var dialog = new StudioConfirmDialog("确认调整执行顺序", message, "应用顺序调整", "取消", false);
            AttachOwner(dialog);
            return dialog.ShowDialog() == true;
        }

        /// <inheritdoc />
        public bool ConfirmNodeDeleteImpact(string message)
        {
            var dialog = new StudioConfirmDialog("确认删除节点", message, "确认删除", "取消", false);
            AttachOwner(dialog);
            return dialog.ShowDialog() == true;
        }

        private void AttachOwner(Window dialog)
        {
            Window owner = _ownerProvider();
            if (owner != null && owner.IsVisible)
            {
                dialog.Owner = owner;
            }
        }

        private string ShowOpenFile(OpenFileDialog dialog)
        {
            Window owner = _ownerProvider();
            bool accepted = owner != null && owner.IsVisible ? dialog.ShowDialog(owner) == true : dialog.ShowDialog() == true;
            return accepted ? dialog.FileName : null;
        }

        private static void ApplyInitialDirectory(FileDialog dialog, string initialDirectory)
        {
            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            {
                dialog.InitialDirectory = initialDirectory;
            }
        }
    }
}
