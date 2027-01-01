using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editing.Drop
{
    /// <summary>工具卡拖入尝试的终态分类。</summary>
    public enum ToolDropStatus
    {
        /// <summary>已通过全部校验并在当前流程创建节点、写入布局。</summary>
        Created = 0,

        /// <summary>被工程状态、只读保护、当前流程或工具目录校验拒绝，文档未被修改。</summary>
        Rejected = 1,

        /// <summary>用户取消（Esc、画布外释放、丢失鼠标捕获或未超过拖动阈值），文档未被修改。</summary>
        Cancelled = 2
    }

    /// <summary>工具卡拖拽被取消的原因。</summary>
    public enum ToolDragCancelReason
    {
        /// <summary>按 Esc 取消。</summary>
        Escape = 0,

        /// <summary>在流程画布范围外释放。</summary>
        OutsideCanvas = 1,

        /// <summary>拖拽过程中丢失鼠标捕获（或按键已松开但未收到抬起事件）。</summary>
        LostMouseCapture = 2,

        /// <summary>按下后未超过拖动阈值即释放，按点击处理，不创建节点。</summary>
        BelowThreshold = 3,

        /// <summary>宿主中止（窗口关闭/宿主不可用）。</summary>
        Aborted = 4
    }

    /// <summary>工具卡拖入创建节点的稳定失败码（供界面日志与集成层显式识别，不做字符串猜测）。</summary>
    public static class ToolDropErrorCodes
    {
        /// <summary>未打开工程。</summary>
        public const string NoProject = "DROP_NO_PROJECT";

        /// <summary>工程处于只读保护。</summary>
        public const string ReadOnlyProtected = "DROP_READ_ONLY_PROTECTED";

        /// <summary>工程不是节点 ID 模式（schemaVersion 3）。</summary>
        public const string SchemaUnsupported = "DROP_SCHEMA_UNSUPPORTED";

        /// <summary>没有选中的当前流程。</summary>
        public const string NoCurrentFlow = "DROP_NO_CURRENT_FLOW";

        /// <summary>目标流程不属于当前工程文档。</summary>
        public const string FlowNotCurrent = "DROP_FLOW_NOT_CURRENT";

        /// <summary>当前流程节点列表缺失。</summary>
        public const string FlowInvalid = "DROP_FLOW_INVALID";

        /// <summary>工具类型不在真实平台工具目录中。</summary>
        public const string UnknownTool = "DROP_UNKNOWN_TOOL";

        /// <summary>工具显示名不可用作节点显示名。</summary>
        public const string ToolNameInvalid = "DROP_TOOL_NAME_INVALID";

        /// <summary>落点几何无效或无法换算为世界坐标。</summary>
        public const string InvalidPosition = "DROP_INVALID_POSITION";

        /// <summary>既有 studio.layout 结构非法导致布局写入失败（已回滚）。</summary>
        public const string LayoutInvalid = "DROP_LAYOUT_INVALID";

        /// <summary>创建后流程身份校验失败（已回滚）。</summary>
        public const string FlowInvariant = "DROP_FLOW_INVARIANT";

        /// <summary>无法为节点分配唯一显示名。</summary>
        public const string NameAllocationFailed = "DROP_NAME_ALLOCATION_FAILED";

        /// <summary>读取工具默认参数模板失败。</summary>
        public const string DefaultParametersFailed = "DROP_DEFAULT_PARAMETERS_FAILED";

        /// <summary>其他创建失败（已回滚）。</summary>
        public const string CreateFailed = "DROP_CREATE_FAILED";

        /// <summary>节点已创建并写入文档，但同步到工作台界面失败（文档已修改，绝不可宣称未改动）。</summary>
        public const string UiSyncFailed = "DROP_UI_SYNC_FAILED";
    }

    /// <summary>
    /// 工具卡拖入结果（强类型）：成功时携带新建节点、真实目录描述、归属流程与落点坐标；
    /// 失败时携带稳定错误码与原因；取消时携带取消原因。任何非 Created 结果均保证文档零修改。
    /// </summary>
    public sealed class ToolDropResult
    {
        private ToolDropResult(
            ToolDropStatus status,
            ToolDragCancelReason? cancelReason,
            string errorCode,
            string errorMessage,
            string toolTypeId,
            VisionToolDescriptor descriptor,
            ProjectNode node,
            ProjectFlow<JObject> flow,
            double worldX,
            double worldY,
            double nodeX,
            double nodeY)
        {
            Status = status;
            CancelReason = cancelReason;
            ErrorCode = errorCode ?? string.Empty;
            ErrorMessage = errorMessage ?? string.Empty;
            ToolTypeId = toolTypeId ?? string.Empty;
            Descriptor = descriptor;
            Node = node;
            Flow = flow;
            FlowName = flow != null ? (flow.Name ?? string.Empty) : string.Empty;
            NodeId = node != null ? (node.Id ?? string.Empty) : string.Empty;
            NodeName = node != null ? (node.Name ?? string.Empty) : string.Empty;
            WorldX = worldX;
            WorldY = worldY;
            NodeX = nodeX;
            NodeY = nodeY;
        }

        /// <summary>结果分类。</summary>
        public ToolDropStatus Status { get; }

        /// <summary>是否成功创建节点。</summary>
        public bool IsCreated => Status == ToolDropStatus.Created;

        /// <summary>是否被校验拒绝。</summary>
        public bool IsRejected => Status == ToolDropStatus.Rejected;

        /// <summary>是否为用户取消。</summary>
        public bool IsCancelled => Status == ToolDropStatus.Cancelled;

        /// <summary>稳定失败码（仅 Rejected 非空）。</summary>
        public string ErrorCode { get; }

        /// <summary>面向用户的失败原因（仅 Rejected 非空）。</summary>
        public string ErrorMessage { get; }

        /// <summary>取消原因（仅 Cancelled 有值）。</summary>
        public ToolDragCancelReason? CancelReason { get; }

        /// <summary>尝试拖入的工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>命中的真实平台工具目录描述（仅 Created 非空）。</summary>
        public VisionToolDescriptor Descriptor { get; }

        /// <summary>新建节点（仅 Created 非空）。</summary>
        public ProjectNode Node { get; }

        /// <summary>节点归属的当前流程（仅 Created 非空）。</summary>
        public ProjectFlow<JObject> Flow { get; }

        /// <summary>节点归属流程名（仅 Created 非空）。</summary>
        public string FlowName { get; }

        /// <summary>新建节点的永久 ID（仅 Created 非空）。</summary>
        public string NodeId { get; }

        /// <summary>新建节点的显示名（仅 Created 非空）。</summary>
        public string NodeName { get; }

        /// <summary>指针落点的世界坐标 X（DIP，仅 Created 有效）。</summary>
        public double WorldX { get; }

        /// <summary>指针落点的世界坐标 Y（DIP，仅 Created 有效）。</summary>
        public double WorldY { get; }

        /// <summary>写入 studio.layout 的节点左上角世界坐标 X（DIP，仅 Created 有效）。</summary>
        public double NodeX { get; }

        /// <summary>写入 studio.layout 的节点左上角世界坐标 Y（DIP，仅 Created 有效）。</summary>
        public double NodeY { get; }

        internal static ToolDropResult Created(
            VisionToolDescriptor descriptor,
            ProjectFlow<JObject> flow,
            ProjectNode node,
            double worldX,
            double worldY,
            double nodeX,
            double nodeY)
        {
            return new ToolDropResult(
                ToolDropStatus.Created,
                null,
                string.Empty,
                string.Empty,
                descriptor.ToolTypeId,
                descriptor,
                node,
                flow,
                worldX,
                worldY,
                nodeX,
                nodeY);
        }

        internal static ToolDropResult Rejected(string errorCode, string errorMessage, string toolTypeId)
        {
            return new ToolDropResult(
                ToolDropStatus.Rejected,
                null,
                errorCode,
                errorMessage,
                toolTypeId,
                null,
                null,
                null,
                0.0,
                0.0,
                0.0,
                0.0);
        }

        internal static ToolDropResult Cancelled(ToolDragCancelReason reason, string toolTypeId)
        {
            return new ToolDropResult(
                ToolDropStatus.Cancelled,
                reason,
                string.Empty,
                string.Empty,
                toolTypeId,
                null,
                null,
                null,
                0.0,
                0.0,
                0.0,
                0.0);
        }
    }
}
