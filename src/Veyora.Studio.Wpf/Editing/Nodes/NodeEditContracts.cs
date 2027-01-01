using System;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editing.Nodes
{
    /// <summary>
    /// 节点编辑稳定错误码：服务与菜单以明确错误码拒绝无法安全处理的请求，
    /// 绝不静默断开引用或部分修改工程文档。
    /// </summary>
    public static class NodeEditErrorCodes
    {
        /// <summary>工程文档结构无效（缺少流程列表或含空流程项）。</summary>
        public const string DocumentInvalid = "NODE_EDIT_DOCUMENT_INVALID";

        /// <summary>目标流程定义无效（名称为空、流程重名或节点列表缺失）。</summary>
        public const string FlowInvalid = "NODE_EDIT_FLOW_INVALID";

        /// <summary>目标流程不属于当前工程文档。</summary>
        public const string FlowNotInDocument = "NODE_EDIT_FLOW_NOT_IN_DOCUMENT";

        /// <summary>工程或流程不是节点永久 ID 模式（schemaVersion 3）。</summary>
        public const string RequiresNodeIdMode = "NODE_EDIT_REQUIRES_NODE_ID_MODE";

        /// <summary>工程含 Studio 未识别数据（未知工具、工站数据或未知扩展键），处于只读保护。</summary>
        public const string ProjectProtected = "NODE_EDIT_PROJECT_PROTECTED";

        /// <summary>调用方会话处于只读保护（如工程包存在不可回收资源）。</summary>
        public const string ReadOnlyProtected = "NODE_EDIT_READ_ONLY_PROTECTED";

        /// <summary>studio.layout 扩展结构或数值边界无效。</summary>
        public const string LayoutInvalid = "NODE_EDIT_LAYOUT_INVALID";

        /// <summary>流程中不存在指定永久 ID 的节点。</summary>
        public const string NodeNotFound = "NODE_EDIT_NODE_NOT_FOUND";

        /// <summary>目标节点不是流程顶层节点，当前切片拒绝编辑嵌套节点。</summary>
        public const string NotTopLevel = "NODE_EDIT_NOT_TOP_LEVEL";

        /// <summary>重命名的新显示名为空。</summary>
        public const string RenameNameEmpty = "NODE_EDIT_RENAME_NAME_EMPTY";

        /// <summary>重命名的新显示名以 '@' 开头（保留给节点 ID 引用）。</summary>
        public const string RenameNamePrefixForbidden = "NODE_EDIT_RENAME_NAME_PREFIX_FORBIDDEN";

        /// <summary>重命名的新显示名与流程内节点名称或节点 ID 冲突。</summary>
        public const string RenameNameConflict = "NODE_EDIT_RENAME_NAME_CONFLICT";

        /// <summary>重命名请求尚未提供新名称。</summary>
        public const string NewNameRequired = "NODE_EDIT_NEW_NAME_REQUIRED";

        /// <summary>删除存在引用影响且未获显式确认。</summary>
        public const string DeleteRequiresConfirmation = "NODE_EDIT_DELETE_REQUIRES_CONFIRMATION";

        /// <summary>节点参数无法通过绑定校验（引用悬空、旧名称引用、畸形引用或类型错误）。</summary>
        public const string ParametersInvalid = "NODE_EDIT_PARAMETERS_INVALID";

        /// <summary>参数复制粘贴仅允许同类型工具节点之间进行。</summary>
        public const string ParameterTypeMismatch = "NODE_EDIT_PARAMETER_TYPE_MISMATCH";

        /// <summary>参数剪贴板为空。</summary>
        public const string ClipboardEmpty = "NODE_EDIT_CLIPBOARD_EMPTY";

        /// <summary>参数剪贴板捕获自其他工程文档。</summary>
        public const string ClipboardDocumentMismatch = "NODE_EDIT_CLIPBOARD_DOCUMENT_MISMATCH";

        /// <summary>参数剪贴板捕获自其他流程。</summary>
        public const string ClipboardFlowMismatch = "NODE_EDIT_CLIPBOARD_FLOW_MISMATCH";

        /// <summary>粘贴 Matching 参数时局部 ROI 键重映射发生冲突。</summary>
        public const string ParameterRoiConflict = "NODE_EDIT_PARAMETER_ROI_CONFLICT";

        /// <summary>重命名或复制 Matching 节点时局部 ROI 键与新显示名冲突，拒绝部分改名造成的不一致。</summary>
        public const string LocalRoiKeyConflict = "NODE_EDIT_LOCAL_ROI_KEY_CONFLICT";

        /// <summary>节点编辑请求类型不受支持。</summary>
        public const string UnsupportedRequest = "NODE_EDIT_UNSUPPORTED_REQUEST";

        /// <summary>底层节点服务拒绝操作（如身份快照或核心校验失败）。</summary>
        public const string CoreRejected = "NODE_EDIT_CORE_REJECTED";

        /// <summary>断开连接所属连线能力切片尚未接入，菜单不可用。</summary>
        public const string CapabilityDisconnectNotInstalled = "NODE_EDIT_CAPABILITY_DISCONNECT_NOT_INSTALLED";
    }

    /// <summary>节点编辑显式拒绝异常（携带稳定错误码、可选底层细节码、删除影响预览与上下文说明）。</summary>
    public sealed class NodeEditException : Exception
    {
        /// <summary>以稳定错误码与中文原因初始化异常。</summary>
        public NodeEditException(
            string errorCode,
            string message,
            string detailCode = null,
            Exception innerException = null,
            NodeDeletePreview deletePreview = null)
            : base(message, innerException)
        {
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "NODE_EDIT_ERROR" : errorCode;
            DetailCode = detailCode ?? string.Empty;
            DeletePreview = deletePreview;
        }

        /// <summary>稳定错误码（见 <see cref="NodeEditErrorCodes"/>）。</summary>
        public string ErrorCode { get; }

        /// <summary>底层细节错误码（如绑定校验的 PARAM_NODE_REF_UNRESOLVED）；无则为空字符串。</summary>
        public string DetailCode { get; }

        /// <summary>删除需确认时随异常返回的影响预览；非删除确认场景为 null。</summary>
        public NodeDeletePreview DeletePreview { get; }
    }

    /// <summary>节点右键菜单与编辑请求的动作种类（顺序与 B1-09 菜单基准一致）。</summary>
    public enum NodeEditAction
    {
        /// <summary>断开连接（本切片仅暴露能力占位，不执行）。</summary>
        Disconnect = 0,

        /// <summary>删除节点（含顶层层级子树）。</summary>
        Delete = 1,

        /// <summary>复制顶层节点及其子树并分配新 ID。</summary>
        Copy = 2,

        /// <summary>复制节点参数到内存剪贴板。</summary>
        CopyParameters = 3,

        /// <summary>将剪贴板参数粘贴到同类型节点。</summary>
        PasteParameters = 4,

        /// <summary>重命名节点（ID 不变）。</summary>
        Rename = 5,

        /// <summary>禁用或启用节点。</summary>
        SetEnabled = 6
    }

    /// <summary>
    /// 节点参数内存剪贴板快照：只在同工程、同流程、同工具类型的顶层节点之间粘贴。
    /// 实例不可变（参数以深克隆保存并只返回副本），不保存为静态可变全局状态。
    /// </summary>
    public sealed class NodeParameterClipboard
    {
        /// <summary>空剪贴板（尚未复制任何节点参数）。</summary>
        public static NodeParameterClipboard Empty { get; } = new NodeParameterClipboard();

        private readonly ProjectDocument<JObject> _sourceDocument;
        private readonly JObject _parameters;

        private NodeParameterClipboard()
        {
        }

        internal NodeParameterClipboard(
            ProjectDocument<JObject> sourceDocument,
            string sourceFlowName,
            string sourceNodeId,
            string sourceNodeName,
            string toolTypeId,
            JObject parameters)
        {
            _sourceDocument = sourceDocument;
            SourceFlowName = sourceFlowName ?? string.Empty;
            SourceNodeId = sourceNodeId ?? string.Empty;
            SourceNodeName = sourceNodeName ?? string.Empty;
            ToolTypeId = toolTypeId ?? string.Empty;
            _parameters = parameters == null ? new JObject() : (JObject)parameters.DeepClone();
        }

        /// <summary>是否已捕获有效参数快照。</summary>
        public bool HasValue => _sourceDocument != null;

        /// <summary>捕获参数时的工程文档引用（用于拒绝跨文档粘贴）。</summary>
        public ProjectDocument<JObject> SourceDocument => _sourceDocument;

        /// <summary>捕获参数时的来源流程名。</summary>
        public string SourceFlowName { get; }

        /// <summary>捕获参数时的来源节点永久 ID。</summary>
        public string SourceNodeId { get; }

        /// <summary>捕获参数时的来源节点显示名（用于 Matching 局部 ROI 键重映射）。</summary>
        public string SourceNodeName { get; }

        /// <summary>来源节点工具类型标识（粘贴必须同类型）。</summary>
        public string ToolTypeId { get; }

        /// <summary>参数深克隆副本；每次读取返回新的 JObject，外部修改不会污染剪贴板。</summary>
        public JObject Parameters => _parameters == null ? null : (JObject)_parameters.DeepClone();

        internal JObject CloneParameters()
        {
            return _parameters == null ? new JObject() : (JObject)_parameters.DeepClone();
        }
    }

    /// <summary>
    /// 节点编辑强类型请求基类：由菜单组件生成、供后续界面命令直接分派给
    /// <see cref="NodeEditService.Execute"/>；请求只携带节点永久 ID 与动作所需参数，不依赖字符串命令名。
    /// </summary>
    public abstract class NodeEditRequest
    {
        /// <summary>初始化请求动作与目标节点永久 ID。</summary>
        protected NodeEditRequest(NodeEditAction action, string nodeId)
        {
            Action = action;
            NodeId = nodeId ?? string.Empty;
        }

        /// <summary>请求动作。</summary>
        public NodeEditAction Action { get; }

        /// <summary>目标节点永久 ID。</summary>
        public string NodeId { get; }
    }

    /// <summary>复制顶层节点请求。</summary>
    public sealed class CopyNodeEditRequest : NodeEditRequest
    {
        /// <summary>初始化复制请求。</summary>
        public CopyNodeEditRequest(string nodeId)
            : base(NodeEditAction.Copy, nodeId)
        {
        }
    }

    /// <summary>重命名请求：菜单先给出待填写的空新名称，界面提示用户输入后经 <see cref="WithNewName"/> 得到完整请求。</summary>
    public sealed class RenameNodeEditRequest : NodeEditRequest
    {
        /// <summary>初始化重命名请求。</summary>
        public RenameNodeEditRequest(string nodeId, string newName = null)
            : base(NodeEditAction.Rename, nodeId)
        {
            NewName = newName;
        }

        /// <summary>新显示名；尚未由界面填写时为 null。</summary>
        public string NewName { get; }

        /// <summary>返回携带用户输入新名称的新请求。</summary>
        public RenameNodeEditRequest WithNewName(string newName)
        {
            return new RenameNodeEditRequest(NodeId, newName);
        }
    }

    /// <summary>删除请求：存在引用影响时必须由界面确认预览后经 <see cref="WithImpactAcknowledged"/> 再次提交。</summary>
    public sealed class DeleteNodeEditRequest : NodeEditRequest
    {
        /// <summary>初始化删除请求。</summary>
        public DeleteNodeEditRequest(string nodeId, bool impactAcknowledged = false)
            : base(NodeEditAction.Delete, nodeId)
        {
            ImpactAcknowledged = impactAcknowledged;
        }

        /// <summary>是否已向用户展示并确认删除影响清单。</summary>
        public bool ImpactAcknowledged { get; }

        /// <summary>返回已确认影响清单的删除请求。</summary>
        public DeleteNodeEditRequest WithImpactAcknowledged()
        {
            return new DeleteNodeEditRequest(NodeId, true);
        }
    }

    /// <summary>设置节点启用状态请求（商定目标状态，而非盲切换）。</summary>
    public sealed class SetNodeEnabledEditRequest : NodeEditRequest
    {
        /// <summary>初始化启用/禁用请求。</summary>
        public SetNodeEnabledEditRequest(string nodeId, bool isEnabled)
            : base(NodeEditAction.SetEnabled, nodeId)
        {
            IsEnabled = isEnabled;
        }

        /// <summary>期望的启用状态（true 为启用，false 为禁用）。</summary>
        public bool IsEnabled { get; }
    }

    /// <summary>复制节点参数请求。</summary>
    public sealed class CopyParametersEditRequest : NodeEditRequest
    {
        /// <summary>初始化复制参数请求。</summary>
        public CopyParametersEditRequest(string nodeId)
            : base(NodeEditAction.CopyParameters, nodeId)
        {
        }
    }

    /// <summary>粘贴节点参数请求：携带菜单生成时的剪贴板快照，服务端执行前再次校验同文档/同流程/同类型。</summary>
    public sealed class PasteParametersEditRequest : NodeEditRequest
    {
        /// <summary>初始化粘贴参数请求；空剪贴板归一为 <see cref="NodeParameterClipboard.Empty"/>，由服务端显式拒绝。</summary>
        public PasteParametersEditRequest(string nodeId, NodeParameterClipboard clipboard)
            : base(NodeEditAction.PasteParameters, nodeId)
        {
            Clipboard = clipboard ?? NodeParameterClipboard.Empty;
        }

        /// <summary>参数剪贴板快照。</summary>
        public NodeParameterClipboard Clipboard { get; }
    }
}
