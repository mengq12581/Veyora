using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editing.Links
{
    /// <summary>
    /// 手动连线重排的稳定错误码：界面提示与回归断言只依赖错误码，不依赖文案。
    /// </summary>
    public static class StudioLinkErrorCodes
    {
        /// <summary>源/目标节点 ID 为空或仅空白。</summary>
        public const string NodeIdRequired = "LINK_NODE_ID_REQUIRED";

        /// <summary>源/目标节点 ID 不符合永久 ID 格式（<c>[A-Za-z][A-Za-z0-9_]{0,63}</c>）。</summary>
        public const string NodeIdInvalid = "LINK_NODE_ID_INVALID";

        /// <summary>传入的流程不是给定工程文档 <c>Flows</c> 中的实例。</summary>
        public const string FlowNotInDocument = "LINK_FLOW_NOT_IN_DOCUMENT";

        /// <summary>工程不是节点永久 ID 模式（schemaVersion 3），旧版工程需先另存升级。</summary>
        public const string RequiresNodeIdMode = "LINK_REQUIRES_NODE_ID_MODE";

        /// <summary>流程树结构或节点身份不满足 schemaVersion 3 不变量（缺 ID、重复 ID/显示名、块类型不符等）。</summary>
        public const string FlowInvalid = "LINK_FLOW_INVALID";

        /// <summary>流程含非内置工具，无法通过内置引用白名单确认其数据依赖。</summary>
        public const string UnsupportedTool = "LINK_UNSUPPORTED_TOOL";

        /// <summary>流程含非空工站数据，可能包含无法结构化扫描的节点引用。</summary>
        public const string UnsupportedStationData = "LINK_UNSUPPORTED_STATION_DATA";

        /// <summary>工程含 <c>studio.layout</c> / <c>studio.comms</c> 之外的顶层扩展键，可能包含无法结构化扫描的节点引用。</summary>
        public const string UnsupportedExtensionData = "LINK_UNSUPPORTED_EXTENSION_DATA";

        /// <summary>目标流程中不存在指定永久 ID 的节点。</summary>
        public const string NodeNotFound = "LINK_NODE_NOT_FOUND";

        /// <summary>节点 ID 属于同一工程的其他流程；禁止跨流程连线。</summary>
        public const string CrossFlowNode = "LINK_CROSS_FLOW_NODE";

        /// <summary>源与目标为同一节点；禁止自环。</summary>
        public const string SelfLoop = "LINK_SELF_LOOP";

        /// <summary>源与目标不在同一父容器（顶层 / 条件 Then / 条件 Else / 循环 Body）；拒绝跨嵌套边界重排。</summary>
        public const string NestingBoundary = "LINK_NESTING_BOUNDARY";

        /// <summary>重排会使现有数据依赖的消费节点先于生产者执行。</summary>
        public const string BreaksDataDependency = "LINK_BREAKS_DATA_DEPENDENCY";

        /// <summary>预检服务抛出异常或未返回结果（非只读保护、非业务拒绝）；界面必须显式提示预检失败，不得误报为不可编辑。</summary>
        public const string PrecheckFailed = "LINK_PRECHECK_FAILED";

        /// <summary>预检已通过但应用阶段发生意外失败，已回滚节点顺序。</summary>
        public const string ApplyFailed = "LINK_APPLY_FAILED";
    }

    /// <summary>
    /// 手动连线重排会破坏的一条现有数据依赖：消费节点通过结构化引用字段引用了生产者输出，
    /// 但重排后消费节点会先于生产者执行。
    /// </summary>
    public sealed class StudioLinkDependencyConflict
    {
        internal StudioLinkDependencyConflict(
            string consumerNodeId,
            string consumerNodeName,
            string producerNodeId,
            string producerNodeName,
            string parameterPath,
            string rawReference)
        {
            ConsumerNodeId = consumerNodeId ?? string.Empty;
            ConsumerNodeName = consumerNodeName ?? string.Empty;
            ProducerNodeId = producerNodeId ?? string.Empty;
            ProducerNodeName = producerNodeName ?? string.Empty;
            ParameterPath = parameterPath ?? string.Empty;
            RawReference = rawReference ?? string.Empty;
        }

        /// <summary>消费节点（在参数中引用生产者输出的一方）永久 ID。</summary>
        public string ConsumerNodeId { get; }

        /// <summary>消费节点显示名。</summary>
        public string ConsumerNodeName { get; }

        /// <summary>生产者（被引用输出所属节点）永久 ID。</summary>
        public string ProducerNodeId { get; }

        /// <summary>生产者显示名。</summary>
        public string ProducerNodeName { get; }

        /// <summary>引用出现的结构化参数路径，例如 <c>Parameters.mImages</c>。</summary>
        public string ParameterPath { get; }

        /// <summary>原始引用文本（表达式为完整字段文本，链接为链接文本）。</summary>
        public string RawReference { get; }
    }

    /// <summary>
    /// 手动连线的重排计划：将目标节点（连线终点/下游）移动到源节点（连线起点/上游）正后方，
    /// 仅在两者当前的同一父容器（顶层 <c>Flow</c>、条件 <c>Then/Else</c> 或循环 <c>Body</c>）内重排。
    /// </summary>
    public sealed class StudioLinkPlan
    {
        internal StudioLinkPlan(
            string fromNodeId,
            string fromNodeName,
            string toNodeId,
            string toNodeName,
            string containerPath,
            IList<string> siblingIdsBefore,
            IList<string> siblingIdsAfter,
            bool isNoOp)
        {
            FromNodeId = fromNodeId ?? string.Empty;
            FromNodeName = fromNodeName ?? string.Empty;
            ToNodeId = toNodeId ?? string.Empty;
            ToNodeName = toNodeName ?? string.Empty;
            ContainerPath = containerPath ?? string.Empty;
            SiblingIdsBefore = new ReadOnlyCollection<string>(new List<string>(siblingIdsBefore ?? new List<string>()));
            SiblingIdsAfter = new ReadOnlyCollection<string>(new List<string>(siblingIdsAfter ?? new List<string>()));
            IsNoOp = isNoOp;
        }

        /// <summary>源节点永久 ID（连线起点/上游，重排中位置保持不变）。</summary>
        public string FromNodeId { get; }

        /// <summary>源节点显示名。</summary>
        public string FromNodeName { get; }

        /// <summary>目标节点永久 ID（连线终点/下游）。</summary>
        public string ToNodeId { get; }

        /// <summary>目标节点显示名。</summary>
        public string ToNodeName { get; }

        /// <summary>被移动的节点永久 ID（恒等于 <see cref="ToNodeId"/>：目标节点移到源节点之后）。</summary>
        public string MovedNodeId
        {
            get { return ToNodeId; }
        }

        /// <summary>
        /// 父容器稳定路径：<c>Flow</c>、<c>Condition[&lt;id&gt;].Then</c>、<c>Condition[&lt;id&gt;].Else</c>
        /// 或 <c>Loop[&lt;id&gt;].Body</c>。
        /// </summary>
        public string ContainerPath { get; }

        /// <summary>重排前该容器内直接子节点 ID 顺序。</summary>
        public IReadOnlyList<string> SiblingIdsBefore { get; }

        /// <summary>重排后该容器内直接子节点 ID 顺序（无操作时与 <see cref="SiblingIdsBefore"/> 相同）。</summary>
        public IReadOnlyList<string> SiblingIdsAfter { get; }

        /// <summary>目标节点原本已紧邻源节点之后（该连线已存在），应用时不会修改任何内容。</summary>
        public bool IsNoOp { get; }
    }

    /// <summary>
    /// 手动连线预检结果：只读计算结果；允许时给出可执行计划，拒绝时给出稳定错误码、可读原因与依赖冲突明细。
    /// </summary>
    public sealed class StudioLinkPrecheckResult
    {
        private static readonly IReadOnlyList<StudioLinkDependencyConflict> EmptyConflicts =
            new ReadOnlyCollection<StudioLinkDependencyConflict>(new List<StudioLinkDependencyConflict>());

        private StudioLinkPrecheckResult(
            bool canApply,
            string errorCode,
            string errorMessage,
            StudioLinkPlan plan,
            IReadOnlyList<StudioLinkDependencyConflict> conflicts)
        {
            CanApply = canApply;
            ErrorCode = canApply ? null : (string.IsNullOrWhiteSpace(errorCode) ? StudioLinkErrorCodes.ApplyFailed : errorCode);
            ErrorMessage = canApply ? string.Empty : (errorMessage ?? string.Empty);
            Plan = canApply ? plan : null;
            Conflicts = conflicts ?? EmptyConflicts;
        }

        /// <summary>是否允许应用本次连线重排。</summary>
        public bool CanApply { get; }

        /// <summary>拒绝错误码（允许时为 null；稳定常量见 <see cref="StudioLinkErrorCodes"/>）。</summary>
        public string ErrorCode { get; }

        /// <summary>拒绝原因（允许时为空字符串）。</summary>
        public string ErrorMessage { get; }

        /// <summary>可执行的顺序重排计划（拒绝时为 null）。</summary>
        public StudioLinkPlan Plan { get; }

        /// <summary>会破坏的现有数据依赖明细（仅 <see cref="StudioLinkErrorCodes.BreaksDataDependency"/> 时非空）。</summary>
        public IReadOnlyList<StudioLinkDependencyConflict> Conflicts { get; }

        internal static StudioLinkPrecheckResult Allowed(StudioLinkPlan plan)
        {
            if (plan == null)
            {
                throw new ArgumentNullException(nameof(plan));
            }

            return new StudioLinkPrecheckResult(true, null, string.Empty, plan, EmptyConflicts);
        }

        internal static StudioLinkPrecheckResult Rejected(
            string errorCode,
            string errorMessage,
            IList<StudioLinkDependencyConflict> conflicts = null)
        {
            IReadOnlyList<StudioLinkDependencyConflict> copied = EmptyConflicts;
            if (conflicts != null && conflicts.Count > 0)
            {
                copied = new ReadOnlyCollection<StudioLinkDependencyConflict>(new List<StudioLinkDependencyConflict>(conflicts));
            }

            return new StudioLinkPrecheckResult(false, errorCode, errorMessage, null, copied);
        }
    }

    /// <summary>
    /// 手动连线重排被拒绝或应用失败（显式失败语义）：携带稳定错误码与预检结果；
    /// 抛出该异常时工程文档、节点顺序、节点参数与扩展均保持调用前状态。
    /// </summary>
    public sealed class StudioLinkEditException : InvalidOperationException
    {
        /// <summary>初始化带错误码与预检结果的手动连线异常。</summary>
        public StudioLinkEditException(
            string errorCode,
            string message,
            StudioLinkPrecheckResult precheckResult,
            Exception innerException = null)
            : base(message ?? string.Empty, innerException)
        {
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? StudioLinkErrorCodes.ApplyFailed : errorCode;
            PrecheckResult = precheckResult;
        }

        /// <summary>稳定错误码（见 <see cref="StudioLinkErrorCodes"/>）。</summary>
        public string ErrorCode { get; }

        /// <summary>导致本次失败的预检结果（含原因与依赖冲突明细）；回滚类失败时为触发前的预检结果。</summary>
        public StudioLinkPrecheckResult PrecheckResult { get; }
    }

    /// <summary>
    /// Studio 手动连线编辑服务的接线契约（B1-06 / B1-10，顺序树模型）：
    /// 以 <c>ProjectDocument&lt;JObject&gt;</c>、流程与永久节点 ID 为输入，提供只读预检与失败零修改的原子重排应用。
    /// </summary>
    /// <remarks>
    /// <para><b>连线语义</b>：Veyora 的 schemaVersion 3 没有独立边集合，“连线”就是同一父容器内节点列表的相邻执行关系
    /// （<c>FlowExecutor</c> 按列表顺序执行，画布 <c>FlowEdgeLayer</c> 按列表顺序绘制方向箭头）。
    /// 应用 <c>from → to</c> 的含义是：源节点 <c>fromNodeId</c>（上游/前驱）位置保持不变，目标节点 <c>toNodeId</c>（下游/后继）
    /// 被移动到源节点正后方成为其直接后继。由于是线性顺序，重排同时会改变源节点原后继与目标节点原前驱的相邻关系，
    /// 这是顺序树模型的固有结果，不另建边对象；绝不按节点编号、名称或 ID 排序。</para>
    /// <para><b>允许范围</b>：仅同一父容器（顶层 <c>flow.Nodes</c>，或同一条件块的 <c>Then</c>/<c>Else</c>，或同一循环块的 <c>Body</c>）
    /// 内的兄弟节点之间重排；源与目标必须属于 <c>flow</c>，且 <c>flow</c> 必须是 <c>document.Flows</c> 中的实例；仅节点永久 ID 模式
    /// （schemaVersion 3）；流程只含平台内置工具、无非空 <c>Station</c> 数据、顶层扩展仅允许 <c>studio.layout</c> 与 <c>studio.comms</c>
    /// （这些数据可能含无法结构化扫描的节点引用）。只读保护会话、未知顶层扩展与资源回收由会话网关负责，调用方不得对只读保护工程调用本服务。</para>
    /// <para><b>拒绝条件（失败零修改）</b>：自环（<c>LINK_SELF_LOOP</c>）、跨流程节点（<c>LINK_CROSS_FLOW_NODE</c>）、
    /// 不存在节点（<c>LINK_NODE_NOT_FOUND</c>）、跨父容器/破坏嵌套结构（<c>LINK_NESTING_BOUNDARY</c>）、
    /// 破坏现有数据依赖（<c>LINK_BREAKS_DATA_DEPENDENCY</c>）及身份/模式/范围校验失败；
    /// <see cref="Precheck"/> 不修改任何对象；<see cref="Apply"/> 被拒绝或异常时恢复原顺序并抛出 <see cref="StudioLinkEditException"/>，不留部分重排。</para>
    /// <para><b>数据依赖口径</b>：复用 <c>Veyora.Flow</c> 的结构化引用模型（<see cref="NodeReferenceService.FindReferences"/> 的内置工具白名单，
    /// 含链接字段、表达式链接 token 与旧 <c>mChar_Info</c>/<c>operations</c>），以流程树先序（自身→Then→Else→Body）作为执行顺序；
    /// 仅当一条原本满足“生产者先于消费者”的依赖在重排后变为“消费者先于生产者”才判为破坏；不使用全局文本扫描、不把普通文本参数当依赖。</para>
    /// <para><b>修改边界（执行线不自动绑定参数）</b>：只改动目标父容器对应的 <c>List&lt;ProjectNode&gt;</c> 顺序
    /// （原位 Remove/Insert，保留列表实例与节点对象实例），成功后刷新节点身份快照；不修改任何节点 <c>Parameters</c>、
    /// <c>Name</c>、<c>Id</c>、<c>IsEnabled</c>、子树内容、<c>extensions["studio.layout"]</c> 或其他扩展，不写文件。
    /// 连线只建立执行顺序关系，绝不自动改写引用参数（例如不会把目标节点的 <c>mImages</c> 绑定到源节点输出）。</para>
    /// <para><b>断线（断开连接）边界与方案：本轮不支持，且不得伪造。</b>
    /// 当前 schemaVersion 3 的顺序树没有边集合或断点字段：相邻两节点之间的连线无法“仅删除连线而保留执行顺序”地无损持久化——
    /// 两节点仍然相邻就仍是连线，拆开就必须改变执行顺序（重排/移入移出嵌套块）或新增 schema 字段。
    /// 因此本服务不提供断开 API、不插入占位节点、不改 schema。后续方案（需另立 ADR 与切片）：
    /// (a) 把“断开连接”定义为顺序树上的重排或移出操作（调用本服务或后续移动服务，并明确执行顺序随之变化，符合 B1-10 与 TBD-26/TBD-33）；
    /// 或 (b) 若产品确需“断线但保持执行顺序”，在 schemaVersion 4（或受控扩展）中显式定义边/断点模型，并同步执行器、迁移、布局与序列化。</para>
    /// <para><b>界面接线契约</b>：由 Studio ViewModel 在 UI 线程、会话可编辑（非只读保护）时调用；悬停/拖拽预览阶段调用
    /// <see cref="Precheck"/> 展示是否允许与原因；确认连线手势时调用 <see cref="Apply"/>；成功后 ViewModel 负责按对应容器的新顺序
    /// （见 <see cref="StudioLinkPlan.SiblingIdsAfter"/>）重新同步画布节点集合与选中状态、刷新方向箭头，并通过既有会话网关流程标记脏状态与保存；
    /// 布局坐标（<c>studio.layout</c>）是否重排由界面另行决定，本服务不改写。</para>
    /// </remarks>
    public interface IStudioLinkEditService
    {
        /// <summary>
        /// 只读预检：以 <paramref name="fromNodeId"/>（上游，位置保持）与 <paramref name="toNodeId"/>（下游，移到源节点正后方）
        /// 建立手动连线，返回是否允许、计划或拒绝原因；不修改文档、流程、节点、参数与扩展。
        /// </summary>
        StudioLinkPrecheckResult Precheck(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string fromNodeId,
            string toNodeId);

        /// <summary>
        /// 原子应用手动连线重排：先执行与 <see cref="Precheck"/> 相同的校验，通过后原位重排目标父容器并刷新节点身份快照；
        /// 拒绝或失败时抛出 <see cref="StudioLinkEditException"/> 且不改动任何状态；目标已紧邻源节点之后时返回无操作计划、不修改任何内容。
        /// </summary>
        StudioLinkPlan Apply(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string fromNodeId,
            string toNodeId);
    }
}
