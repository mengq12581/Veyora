using System.Collections.Generic;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Managers;

namespace Veyora.Studio.Wpf.Services
{
    /// <summary>有未保存改动时的三选提示结果（对应“保存 / 不保存 / 取消”）。</summary>
    public enum StudioSaveChangesChoice
    {
        /// <summary>先保存当前工程，再继续原操作。</summary>
        Save = 0,

        /// <summary>放弃当前未保存改动，继续原操作。</summary>
        DontSave = 1,

        /// <summary>取消原操作，保留当前工程现场。</summary>
        Cancel = 2
    }

    /// <summary>
    /// Studio 界面交互边界（对话框与文件选择器）：视图模型只通过本接口询问用户，
    /// 不直接持有 Window/MessageBox；测试可注入脚本化替身验证取消与失败路径。
    /// </summary>
    public interface IStudioDialogService
    {
        /// <summary>存在未保存改动时询问“保存 / 不保存 / 取消”。</summary>
        StudioSaveChangesChoice ConfirmSaveChanges(string projectDisplayName);

        /// <summary>打开 .VY 单文件工程的文件选择器；取消返回 null。</summary>
        string ShowOpenProjectDialog(string initialDirectory, string defaultExtension);

        /// <summary>导入旧版 *.rvproj.json 工程的文件选择器；取消返回 null。</summary>
        string ShowImportLegacyDialog(string initialDirectory);

        /// <summary>另存为 .VY 单文件工程的文件选择器；取消返回 null。</summary>
        string ShowSaveAsDialog(string suggestedFileName, string initialDirectory, string defaultExtension);

        /// <summary>展示错误信息（纯 WPF 对话框）。</summary>
        void ShowError(string title, string message);

        /// <summary>询问节点重命名后的新显示名（预填当前名）；用户取消返回 null。</summary>
        string PromptNodeRename(string currentName);

        /// <summary>连线将改变流程执行顺序时明确提示变化内容并询问是否应用；用户取消返回 false。</summary>
        bool ConfirmLinkOrderChange(string message);

        /// <summary>删除节点存在引用影响时展示影响清单并询问是否确认删除；用户取消返回 false。</summary>
        bool ConfirmNodeDeleteImpact(string message);

        /// <summary>询问流程重命名后的新名称（预填当前流程名）；用户取消返回 null。</summary>
        string PromptFlowRename(string currentName);

        /// <summary>删除流程前展示流程名与节点数并询问是否确认删除；用户取消返回 false。</summary>
        bool ConfirmFlowDelete(string flowName, int nodeCount);

        /// <summary>
        /// 节点参数草稿存在未提交修改时询问“放弃修改 / 继续编辑”：
        /// 返回 true 表示放弃修改并继续关闭/切换；返回 false（默认安全项“继续编辑”）表示保留草稿并中止。
        /// </summary>
        bool ConfirmDiscardEditorDraft(string nodeDisplayName);

        /// <summary>打开图像文件选择器（供 Camera 编辑器指定图像源）；取消返回 null。</summary>
        string ShowOpenImageFileDialog(string initialDirectory);

        /// <summary>打开文件夹选择器（供 Camera 编辑器文件目录源）；取消返回 null。</summary>
        string ShowSelectFolderDialog(string initialDirectory);

        /// <summary>打开相机管理模态弹窗；确定返回 true 并给出深拷贝结果列表，取消或只读关闭返回 false 且输出参数为 null。</summary>
        bool ShowCameraManager(CameraManagerRequest request, out IReadOnlyList<ProjectCameraConfig> updatedCameras);

        /// <summary>打开通信配置（离线）模态弹窗；确定返回 true 并给出深拷贝扩展对象，取消或只读关闭返回 false 且输出参数为 null。</summary>
        bool ShowCommsManager(CommsManagerRequest request, out JObject updatedCommsExtension);

        /// <summary>打开变量管理模态弹窗；确定返回 true 并给出变量表快照，取消或只读关闭返回 false 且输出参数为 null。</summary>
        bool ShowVariableManager(VariableManagerRequest request, out VariableTableSnapshot updatedVariables);
    }
}
