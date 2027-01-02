using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

using Microsoft.Win32;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Managers;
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

        /// <inheritdoc />
        public string PromptFlowRename(string currentName)
        {
            var dialog = new StudioRenameDialog(
                currentName,
                "重命名流程",
                "输入新的流程名称（最多 64 个字符，不得包含 / \\ : * ? \" < > | 等非法字符，且不得与工程内其他流程重名）：");
            AttachOwner(dialog);
            bool? accepted = dialog.ShowDialog();
            return accepted == true ? dialog.NewName : null;
        }

        /// <inheritdoc />
        public bool ConfirmFlowDelete(string flowName, int nodeCount)
        {
            string message = "确定要删除流程「" + (flowName ?? string.Empty) + "」吗？\n该流程包含 "
                + Math.Max(0, nodeCount).ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " 个节点，删除后不可恢复（保存工程后生效）。";
            // 删除流程为破坏性操作：确认按钮不作默认键，按 Enter 默认落到“取消”，必须显式点击才应用。
            var dialog = new StudioConfirmDialog("确认删除流程", message, "确认删除", "取消", false);
            AttachOwner(dialog);
            return dialog.ShowDialog() == true;
        }

        /// <inheritdoc />
        public bool ConfirmDiscardEditorDraft(string nodeDisplayName)
        {
            string displayName = string.IsNullOrWhiteSpace(nodeDisplayName) ? "当前节点" : nodeDisplayName.Trim();
            string message = "节点「" + displayName + "」的参数存在未提交的修改。\n"
                + "选择「放弃修改」将丢弃这些草稿改动并关闭编辑器；选择「继续编辑」将保留草稿并回到编辑界面。";
            // 默认安全选项为“继续编辑”：确认按钮不作默认键，按 Enter / Esc 均落到“继续编辑”并返回 false。
            var dialog = new StudioConfirmDialog("放弃未保存的参数修改？", message, "放弃修改", "继续编辑", false);
            AttachOwner(dialog);
            return dialog.ShowDialog() == true;
        }

        /// <inheritdoc />
        public string ShowOpenImageFileDialog(string initialDirectory)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择图像文件",
                Filter = "图像文件 (*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff;*.gif)|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff;*.gif|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            ApplyInitialDirectory(dialog, initialDirectory);
            return ShowOpenFile(dialog);
        }

        /// <inheritdoc />
        public string ShowSelectFolderDialog(string initialDirectory)
        {
            var browseInfo = new BrowseInfo
            {
                HwndOwner = ResolveOwnerHandle(),
                DisplayName = new string('\0', 260),
                Title = "选择图像文件夹",
                Flags = (uint)(BrowseInfoFlags.ReturnOnlyFileSystemDirectories
                    | BrowseInfoFlags.NewDialogStyle
                    | BrowseInfoFlags.EditBox),
                Callback = null,
                CallbackParam = IntPtr.Zero,
                ImageIndex = 0
            };

            string initialFullPath = null;
            if (!string.IsNullOrWhiteSpace(initialDirectory))
            {
                try
                {
                    string candidate = Path.GetFullPath(initialDirectory.Trim());
                    if (Directory.Exists(candidate))
                    {
                        initialFullPath = candidate;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is System.Security.SecurityException)
                {
                    System.Diagnostics.Trace.TraceWarning("忽略非法的文件夹选择初始目录：" + ex.Message);
                }
            }

            if (initialFullPath != null)
            {
                browseInfo.Callback = OnBrowseFolderCallback;
                browseInfo.CallbackParam = Marshal.StringToHGlobalUni(initialFullPath);
            }

            IntPtr pidl = IntPtr.Zero;
            try
            {
                pidl = SHBrowseForFolder(ref browseInfo);
                if (pidl == IntPtr.Zero)
                {
                    return null;
                }

                var buffer = new StringBuilder(260);
                if (!SHGetPathFromIDList(pidl, buffer))
                {
                    return null;
                }

                string selected = buffer.ToString();
                return string.IsNullOrWhiteSpace(selected) ? null : selected;
            }
            finally
            {
                if (pidl != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(pidl);
                }

                if (browseInfo.CallbackParam != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(browseInfo.CallbackParam);
                }
            }
        }

        /// <inheritdoc />
        public bool ShowCameraManager(CameraManagerRequest request, out IReadOnlyList<ProjectCameraConfig> updatedCameras)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            var dialog = new CameraManagerDialog(request);
            AttachOwner(dialog);
            bool? accepted = dialog.ShowDialog();
            if (accepted == true && dialog.Accepted && dialog.ResultCameras != null)
            {
                updatedCameras = dialog.ResultCameras;
                return true;
            }

            updatedCameras = null;
            return false;
        }

        /// <inheritdoc />
        public bool ShowCommsManager(CommsManagerRequest request, out JObject updatedCommsExtension)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            var dialog = new CommsManagerDialog(request);
            AttachOwner(dialog);
            bool? accepted = dialog.ShowDialog();
            if (accepted == true && dialog.Accepted && dialog.ResultExtension != null)
            {
                updatedCommsExtension = dialog.ResultExtension;
                return true;
            }

            updatedCommsExtension = null;
            return false;
        }

        /// <inheritdoc />
        public bool ShowVariableManager(VariableManagerRequest request, out VariableTableSnapshot updatedVariables)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            var dialog = new VariableManagerDialog(request);
            AttachOwner(dialog);
            bool? accepted = dialog.ShowDialog();
            if (accepted == true && dialog.Accepted && dialog.ResultVariables != null)
            {
                updatedVariables = dialog.ResultVariables;
                return true;
            }

            updatedVariables = null;
            return false;
        }

        private IntPtr ResolveOwnerHandle()
        {
            Window owner = _ownerProvider();
            if (owner == null)
            {
                return IntPtr.Zero;
            }

            IntPtr handle = new WindowInteropHelper(owner).Handle;
            return handle != IntPtr.Zero ? handle : IntPtr.Zero;
        }

        private static int OnBrowseFolderCallback(IntPtr hwnd, uint message, IntPtr lParam, IntPtr lpData)
        {
            const uint BffmInitialized = 1;
            const uint BffmSetSelectionW = 0x0400 + 103;
            const int BffmSelectionPath = 1;
            if (message == BffmInitialized && lpData != IntPtr.Zero)
            {
                SendMessage(hwnd, BffmSetSelectionW, new IntPtr(BffmSelectionPath), lpData);
            }

            return 0;
        }

        private const uint BifReturnOnlyFsDirs = 0x0001;
        private const uint BifNewDialogStyle = 0x0040;
        private const uint BifEditBox = 0x0010;

        [Flags]
        private enum BrowseInfoFlags : uint
        {
            ReturnOnlyFileSystemDirectories = BifReturnOnlyFsDirs,
            NewDialogStyle = BifNewDialogStyle,
            EditBox = BifEditBox
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int BrowseCallbackProc(IntPtr hwnd, uint message, IntPtr lParam, IntPtr lpData);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BrowseInfo
        {
            public IntPtr HwndOwner;
            public IntPtr RootPidl;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string DisplayName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string Title;
            public uint Flags;
            [MarshalAs(UnmanagedType.FunctionPtr)]
            public BrowseCallbackProc Callback;
            public IntPtr CallbackParam;
            public int ImageIndex;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHBrowseForFolder(ref BrowseInfo browseInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SHGetPathFromIDList(IntPtr pidl, StringBuilder pathBuffer);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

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
