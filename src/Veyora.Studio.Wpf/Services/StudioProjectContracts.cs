using System;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Services
{
    /// <summary>工程会话的来源类型，用于标题栏来源徽标与保存路径策略。</summary>
    public enum StudioProjectOrigin
    {
        /// <summary>工作台内新建的 v3 工程（尚未落盘）。</summary>
        New = 0,

        /// <summary>从原生单文件 .VY 打开的工程。</summary>
        NativePackage = 1,

        /// <summary>从旧版 *.rvproj.json 工程只读导入的工程（原件不得改写）。</summary>
        LegacyJsonImport = 2
    }

    /// <summary>
    /// Studio 工程操作显式失败（读取/导入/升级/保存等），携带稳定错误码与上下文，
    /// 界面只展示原因并保留当前现场，绝不吞异常或伪造成功。
    /// </summary>
    public class StudioProjectException : Exception
    {
        /// <summary>初始化带错误码的工程操作异常。</summary>
        public StudioProjectException(string errorCode, string message, Exception innerException = null)
            : base(message, innerException)
        {
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "PROJECT_ERROR" : errorCode;
        }

        /// <summary>稳定错误码（如 PROJECT_OPEN_INVALID / PROJECT_SAVE_FAILED / PROJECT_READ_ONLY_PROTECTED）。</summary>
        public string ErrorCode { get; }
    }

    /// <summary>
    /// 当前目标路径不允许覆盖（旧版来源只读保护），调用方必须改走“另存为”选择新的 .VY 路径。
    /// </summary>
    public sealed class StudioProjectSaveRequiresSaveAsException : StudioProjectException
    {
        /// <summary>初始化另存保护异常。</summary>
        public StudioProjectSaveRequiresSaveAsException(string message, string targetPath)
            : base("PROJECT_SAVE_REQUIRES_SAVE_AS", message)
        {
            TargetPath = targetPath ?? string.Empty;
        }

        /// <summary>被拒绝覆盖的目标路径。</summary>
        public string TargetPath { get; }
    }

    /// <summary>
    /// 工作台会话持有的工程工作副本：流程文档 + 来源元数据 + 原生 .VY 路径 + 只读保护状态。
    /// 界面只编辑 <see cref="Document"/> 中的流程与布局扩展；其余随包资源由内核工程会话管理。
    /// </summary>
    public sealed class StudioProjectSessionData
    {
        /// <summary>初始化工程会话数据。</summary>
        public StudioProjectSessionData(
            ProjectDocument<JObject> document,
            StudioProjectOrigin origin,
            string nativePath,
            string sourcePath,
            int sourceSchemaVersion,
            bool isReadOnlyProtected = false,
            string protectionReason = null,
            string resourceRoot = null)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            Document = document;
            Origin = origin;
            NativePath = string.IsNullOrWhiteSpace(nativePath) ? null : nativePath;
            SourcePath = string.IsNullOrWhiteSpace(sourcePath) ? null : sourcePath;
            SourceSchemaVersion = sourceSchemaVersion;
            IsReadOnlyProtected = isReadOnlyProtected;
            ProtectionReason = isReadOnlyProtected ? (protectionReason ?? string.Empty) : string.Empty;
            ResourceRoot = string.IsNullOrWhiteSpace(resourceRoot) ? null : resourceRoot;
        }

        /// <summary>可编辑工程文档（常规工程为 v3 节点 ID 模式；只读保护的旧工程保持原版本）。</summary>
        public ProjectDocument<JObject> Document { get; }

        /// <summary>会话开始时工程来源（保存后不篡改来源，保证来源徽标可追溯）。</summary>
        public StudioProjectOrigin Origin { get; }

        /// <summary>当前原生 .VY 保存路径；新建或仅导入旧 .rvproj.json 时为 null。</summary>
        public string NativePath { get; }

        /// <summary>原始来源文件路径（打开 .VY 时为该 .VY；导入旧工程时为旧文件；新建为 null）。</summary>
        public string SourcePath { get; }

        /// <summary>来源文件 schemaVersion（新建为 0；旧工程为 1/2/3）。</summary>
        public int SourceSchemaVersion { get; }

        /// <summary>
        /// 是否处于只读保护：工程含未安装扩展的工站/工具数据（如 6418 专用数据），
        /// 未装扩展时禁止升级、编辑与保存以免破坏引用，仅允许安全查看。
        /// </summary>
        public bool IsReadOnlyProtected { get; }

        /// <summary>只读保护原因说明（非保护时为空字符串）。</summary>
        public string ProtectionReason { get; }

        /// <summary>
        /// 工程相对资源（<c>models/</c>、<c>calibrations/</c> 等）解析基准目录：
        /// 打开 <c>.VY</c> 时为会话自持的解压资源根，打开/导入 <c>*.rvproj.json</c> 时为该文件所在目录，新建未落盘工程为 null。
        /// </summary>
        public string ResourceRoot { get; }

        /// <summary>保存成功后返回仅更新原生路径的新会话数据（保留原资源根），其余元数据保持可追溯。</summary>
        public StudioProjectSessionData WithSaved(string nativePath)
        {
            return WithSaved(nativePath, ResourceRoot);
        }

        /// <summary>保存成功后返回更新原生路径与资源根的新会话数据，其余元数据保持可追溯。</summary>
        public StudioProjectSessionData WithSaved(string nativePath, string resourceRoot)
        {
            return new StudioProjectSessionData(
                Document,
                Origin,
                nativePath,
                SourcePath,
                SourceSchemaVersion,
                IsReadOnlyProtected,
                ProtectionReason,
                resourceRoot);
        }
    }

    /// <summary>
    /// Studio 工程访问网关：隔离界面与内核（新建 / 打开 / 只读导入旧 .rvproj.json / 保存 .VY / 脏状态）。
    /// 由 <c>StudioProjectSessionGateway</c> 适配 <c>Veyora.Platform.Projects.ProjectSession</c> 实现。
    /// </summary>
    public interface IStudioProjectGateway
    {
        /// <summary>原生单文件工程扩展名（默认大写 ".VY"，识别不区分大小写）。</summary>
        string NativeExtension { get; }

        /// <summary>新建内存中的空工程（schemaVersion 3、一个空流程）。</summary>
        StudioProjectSessionData CreateNew();

        /// <summary>打开工程文件：.VY 单文件包或旧 *.rvproj.json（旧工程只读导入）。</summary>
        StudioProjectSessionData Open(string path);

        /// <summary>只读导入旧 *.rvproj.json 工程并在内存中处理，原文件字节不变。</summary>
        StudioProjectSessionData ImportLegacyJson(string path);

        /// <summary>将当前会话保存到指定的原生 .VY 路径；失败不得破坏既有文件与内存现场。</summary>
        StudioProjectSessionData Save(StudioProjectSessionData session, string nativePath);

        /// <summary>查询会话当前是否存在未保存改动（由内核会话基线比较得出）。</summary>
        bool HasUnsavedChanges(StudioProjectSessionData session);
    }
}
