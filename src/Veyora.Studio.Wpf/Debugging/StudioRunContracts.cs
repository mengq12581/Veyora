using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;

namespace Veyora.Studio.Wpf.Debugging
{
    /// <summary>Studio 离线调试运行显式错误码常量。</summary>
    public static class StudioDebugErrorCodes
    {
        /// <summary>当前会话已有流程在运行或正在停止排空，并发调用被拒绝。</summary>
        public const string AlreadyRunning = "STUDIO_DEBUG_ALREADY_RUNNING";

        /// <summary>无法从总线图像守卫复制独立显示帧快照。</summary>
        public const string FrameCaptureFailed = "STUDIO_DEBUG_FRAME_CAPTURE_FAILED";
    }

    /// <summary>Studio 节点统一 7 态运行语义。</summary>
    public enum StudioNodeRunState
    {
        /// <summary>未运行：尚未执行本流程、工程/流程重置后、或本轮报告未覆盖该启用节点。</summary>
        NotRun = 0,

        /// <summary>禁用：节点 IsEnabled == false（优先级最高，运行前后均显示禁用）。</summary>
        Disabled = 1,

        /// <summary>跳过：节点启用但未执行（上游失败中止、手动取消中止、或位于未命中条件分支）。</summary>
        Skipped = 2,

        /// <summary>OK：节点已执行、Result.IsSuccess == true 且非条件 false。</summary>
        Ok = 3,

        /// <summary>业务 NG：Result.FailureKind == BusinessNg，或 Condition 节点 ConditionOutcome == false。</summary>
        BusinessNg = 4,

        /// <summary>算法失败：AlgorithmFailed / ValidationError / DeviceFault 等非取消、非业务 NG 失败。</summary>
        AlgorithmFailed = 5,

        /// <summary>已取消：节点执行中收到 UserCanceled 中止。</summary>
        Canceled = 6
    }

    /// <summary>单个节点的不可变运行态快照（按 NodeId 键控，legacy 流程回退 NodeName）。</summary>
    public sealed class StudioNodeRunSnapshot
    {
        internal StudioNodeRunSnapshot(
            string nodeKey,
            string nodeId,
            string nodeName,
            string toolTypeId,
            StudioNodeRunState state,
            bool wasExecuted,
            double elapsedMs,
            OperationFailureKind failureKind,
            string errorCode,
            string message,
            bool? conditionOutcome)
        {
            NodeKey = nodeKey ?? string.Empty;
            NodeId = nodeId ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
            ToolTypeId = toolTypeId ?? string.Empty;
            State = state;
            WasExecuted = wasExecuted;
            ElapsedMs = elapsedMs;
            FailureKind = failureKind;
            ErrorCode = errorCode ?? string.Empty;
            Message = message ?? string.Empty;
            ConditionOutcome = conditionOutcome;
        }

        /// <summary>规范运行时键：v3 为 NodeId，legacy 为 NodeName。</summary>
        public string NodeKey { get; }

        /// <summary>节点持久 ID（legacy 流程为空字符串）。</summary>
        public string NodeId { get; }

        /// <summary>节点显示名。</summary>
        public string NodeName { get; }

        /// <summary>稳定工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>映射后的 7 态运行语义（嵌套容器已汇总子节点最严重状态）。</summary>
        public StudioNodeRunState State { get; }

        /// <summary>本轮是否实际执行（禁用、跳过为 false）。</summary>
        public bool WasExecuted { get; }

        /// <summary>节点执行耗时（单位：ms；循环节点为各轮耗时之和）。</summary>
        public double ElapsedMs { get; }

        /// <summary>失败分类；条件不满足映射为业务 NG 时保留 BusinessNg，成功后为 None。</summary>
        public OperationFailureKind FailureKind { get; }

        /// <summary>稳定错误码；条件不满足为 CONDITION_NOT_MATCHED，成功/跳过/禁用通常为空。</summary>
        public string ErrorCode { get; }

        /// <summary>状态说明或错误消息；条件不满足标注“条件不满足”。</summary>
        public string Message { get; }

        /// <summary>仅条件块填充的求值结果；未求值或非条件节点为 null。</summary>
        public bool? ConditionOutcome { get; }
    }

    /// <summary>首错 / 首异常定位信息（支持嵌套子节点映射到顶层画布节点）。</summary>
    public sealed class StudioFirstIssueInfo
    {
        internal StudioFirstIssueInfo(
            string nodeId,
            string nodeName,
            string topLevelNodeId,
            string nodePathText,
            StudioNodeRunState state,
            OperationFailureKind failureKind,
            string errorCode,
            string message)
        {
            NodeId = nodeId ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
            TopLevelNodeId = topLevelNodeId ?? string.Empty;
            NodePathText = nodePathText ?? string.Empty;
            State = state;
            FailureKind = failureKind;
            ErrorCode = errorCode ?? string.Empty;
            Message = message ?? string.Empty;
        }

        /// <summary>真实出错节点 ID（v3 为节点持久 ID，legacy 回退节点显示名；可能是嵌套子节点）。</summary>
        public string NodeId { get; }

        /// <summary>真实出错节点显示名。</summary>
        public string NodeName { get; }

        /// <summary>画布上用于高亮定位的顶层节点 ID（v3 为节点持久 ID，legacy 回退显示名）。</summary>
        public string TopLevelNodeId { get; }

        /// <summary>从顶层节点到出错节点的可读路径，如 “测圆0” 或 “条件0 › 亮度检查1”。</summary>
        public string NodePathText { get; }

        /// <summary>出错节点映射后的运行语义（Canceled / AlgorithmFailed / BusinessNg 之一）。</summary>
        public StudioNodeRunState State { get; }

        /// <summary>原始失败分类（条件不满足为 BusinessNg）。</summary>
        public OperationFailureKind FailureKind { get; }

        /// <summary>原始稳定错误码（条件不满足为 CONDITION_NOT_MATCHED）。</summary>
        public string ErrorCode { get; }

        /// <summary>错误详情或条件说明。</summary>
        public string Message { get; }
    }

    /// <summary>单次运行的不可变历史摘要记录（严禁外部修改，与结果显示配置完全隔离）。</summary>
    public sealed class StudioRunHistoryEntry
    {
        internal StudioRunHistoryEntry(
            long sequenceNumber,
            long generationId,
            DateTimeOffset timestamp,
            string flowName,
            StudioNodeRunState overallState,
            double totalElapsedMs,
            int executedNodeCount,
            int totalNodeCount,
            string firstIssueSummary,
            StudioFirstIssueInfo firstIssue,
            string keyMetricsSummary)
        {
            SequenceNumber = sequenceNumber;
            GenerationId = generationId;
            Timestamp = timestamp;
            FlowName = flowName ?? string.Empty;
            OverallState = overallState;
            TotalElapsedMs = totalElapsedMs;
            ExecutedNodeCount = executedNodeCount;
            TotalNodeCount = totalNodeCount;
            FirstIssueSummary = firstIssueSummary ?? string.Empty;
            FirstIssue = firstIssue;
            KeyMetricsSummary = string.IsNullOrWhiteSpace(keyMetricsSummary) ? "—" : keyMetricsSummary;
        }

        /// <summary>从 1 递增的执行序号（同一调试会话内单调递增）。</summary>
        public long SequenceNumber { get; }

        /// <summary>单调递增防迟到代际号（与本次运行结果一致）。</summary>
        public long GenerationId { get; }

        /// <summary>本次运行完成时的时间戳。</summary>
        public DateTimeOffset Timestamp { get; }

        /// <summary>流程名。</summary>
        public string FlowName { get; }

        /// <summary>整轮流程的汇总运行语义。</summary>
        public StudioNodeRunState OverallState { get; }

        /// <summary>流程总耗时（单位：ms）。</summary>
        public double TotalElapsedMs { get; }

        /// <summary>本轮实际执行过的节点数（含嵌套节点，按节点去重计）。</summary>
        public int ExecutedNodeCount { get; }

        /// <summary>流程节点总数（含嵌套条件/循环子节点）。</summary>
        public int TotalNodeCount { get; }

        /// <summary>首错摘要：无错为“全部通过”，有错为“节点路径 [错误码] 简述”。</summary>
        public string FirstIssueSummary { get; }

        /// <summary>首错定位信息；全部通过或流程级取消无具体出错节点时为 null。</summary>
        public StudioFirstIssueInfo FirstIssue { get; }

        /// <summary>关键输出摘要（如首个测圆/亮度/计算值），无值时“—”。</summary>
        public string KeyMetricsSummary { get; }
    }

    /// <summary>离线调试运行选项（只读，允许注入离线图像/服务依赖用于测试）。</summary>
    public sealed class StudioDebugRunOptions
    {
        /// <summary>默认选项：无工程基准目录、StopOnFailure、无覆盖、生产默认平台依赖。</summary>
        public static StudioDebugRunOptions Default { get; } = new StudioDebugRunOptions();

        /// <summary>
        /// 创建离线调试运行选项。
        /// </summary>
        /// <param name="projectBaseDirectory">工程资源基准目录（相对图像/模型路径按此解析）；为 null 表示不做目录重建。</param>
        /// <param name="failurePolicy">节点失败处理策略，默认 <see cref="NodeFailurePolicy.StopOnFailure"/>。</param>
        /// <param name="overrides">只读运行期覆盖表；为 null 时使用空表。</param>
        /// <param name="platformDependencies">平台依赖覆盖（生产为 null，使用真实 HALCON 服务）；测试可注入跟踪替身。</param>
        public StudioDebugRunOptions(
            string projectBaseDirectory = null,
            NodeFailurePolicy failurePolicy = NodeFailurePolicy.StopOnFailure,
            FlowRunOverrides overrides = null,
            PlatformFlowDependencies platformDependencies = null)
        {
            if (!Enum.IsDefined(typeof(NodeFailurePolicy), failurePolicy))
            {
                throw new ArgumentOutOfRangeException(nameof(failurePolicy), "未知的节点失败处理策略。");
            }

            ProjectBaseDirectory = string.IsNullOrWhiteSpace(projectBaseDirectory) ? null : projectBaseDirectory.Trim();
            FailurePolicy = failurePolicy;
            Overrides = overrides ?? FlowRunOverrides.Empty;
            PlatformDependencies = platformDependencies;
        }

        /// <summary>工程资源基准目录；变化时调试会话重建执行环境。</summary>
        public string ProjectBaseDirectory { get; }

        /// <summary>节点失败处理策略。</summary>
        public NodeFailurePolicy FailurePolicy { get; }

        /// <summary>只读运行期覆盖表（恒不为 null）。</summary>
        public FlowRunOverrides Overrides { get; }

        /// <summary>平台依赖覆盖（生产为 null）。</summary>
        public PlatformFlowDependencies PlatformDependencies { get; }
    }

    /// <summary>Studio 离线调试运行会话契约。</summary>
    public interface IStudioDebugSession : IDisposable
    {
        /// <summary>指示当前是否有流程正在后台执行（或取消后有界排空中）。</summary>
        bool IsRunning { get; }

        /// <summary>最近一次被接受的运行代际号（从 1 单调递增）。</summary>
        long CurrentGenerationId { get; }

        /// <summary>
        /// 异步运行一次给定流程并返回不可变结果快照（含独立帧副本，调用方负责释放）。
        /// 并发运行或会话已停止/释放时显式拒绝，绝不排队静默叠加。
        /// </summary>
        Task<StudioDebugRunResult> RunOnceAsync(
            ProjectFlow<JObject> flow,
            StudioDebugRunOptions options,
            CancellationToken cancellationToken);

        /// <summary>请求取消当前在途运行（无在途运行时为安全空操作）。</summary>
        void RequestCancelCurrent();

        /// <summary>
        /// 有界取消并排空在途运行，随后释放执行器与模型缓存；在超时内排空成功返回 true，超时返回 false。
        /// 未释放的会话在排空成功后仍可继续发起新一轮运行。
        /// </summary>
        Task<bool> StopAndDrainAsync(int timeoutMs = 3000);

        /// <summary>
        /// 使当前执行环境的模型缓存中指定模型路径失效（工程保存新模板后刷新缓存）；
        /// 环境尚未创建或会话已释放时返回 false，不抛异常。
        /// </summary>
        bool InvalidateModelCache(string path);
    }

    /// <summary>单个已捕获的图像输出端口快照条目（持有脱离总线生命周期的独立显示帧副本）。</summary>
    public sealed class StudioCapturedFrameEntry
    {
        internal StudioCapturedFrameEntry(
            string nodeKey,
            string nodeName,
            string portName,
            string portDisplayName,
            VisionFrameSnapshot snapshot,
            bool hasReducedDomain)
        {
            NodeKey = nodeKey ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
            PortName = portName ?? string.Empty;
            PortDisplayName = string.IsNullOrWhiteSpace(portDisplayName) ? PortName : portDisplayName;
            Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            HasReducedDomain = hasReducedDomain;
        }

        /// <summary>所属节点运行时键（v3 为 NodeId，legacy 为 NodeName）。</summary>
        public string NodeKey { get; }

        /// <summary>所属节点显示名。</summary>
        public string NodeName { get; }

        /// <summary>输出端口名（如 "Image"、"ROI"）。</summary>
        public string PortName { get; }

        /// <summary>端口显示名（如 "图像"、"修正图像"、"区域图像"）。</summary>
        public string PortDisplayName { get; }

        /// <summary>独立显示帧副本（已展开显示域，完全脱离总线图像守卫生命周期）。</summary>
        public VisionFrameSnapshot Snapshot { get; }

        /// <summary>源图像在复制前是否带缩减定义域（如 ROI 裁剪图）；副本已展开为完整矩形显示域。</summary>
        public bool HasReducedDomain { get; }
    }

    /// <summary>
    /// 单轮运行的原始媒体与端口值输出：与 <c>Veyora.Studio.Wpf.Media</c> 适配器解耦的中间契约，
    /// 持有全部独立帧副本，释放时幂等释放所有帧快照。
    /// </summary>
    public sealed class StudioRawRunOutputs : IDisposable
    {
        private StudioCapturedFrameEntry[] _frames;

        internal StudioRawRunOutputs(
            long generationId,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> portValues,
            StudioCapturedFrameEntry[] frames)
        {
            GenerationId = generationId;
            PortValues = portValues ?? EmptyPortValues;
            _frames = frames ?? Array.Empty<StudioCapturedFrameEntry>();
        }

        private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> EmptyPortValues { get; } =
            new ReadOnlyDictionary<string, IReadOnlyDictionary<string, object>>(
                new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal));

        /// <summary>本次输出所属代际号。</summary>
        public long GenerationId { get; }

        /// <summary>按节点运行时键与端口名索引的纯托管标量/几何输出值（不含图像守卫与引用类型集合）。</summary>
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> PortValues { get; }

        /// <summary>按流程节点顺序捕获的图像输出端口独立帧副本列表；释放后返回空列表。</summary>
        public IReadOnlyList<StudioCapturedFrameEntry> CapturedFrames
        {
            get { return _frames ?? (IReadOnlyList<StudioCapturedFrameEntry>)Array.Empty<StudioCapturedFrameEntry>(); }
        }

        /// <summary>指示本输出对象是否已被释放（释放后全部帧快照均已释放）。</summary>
        public bool IsDisposed
        {
            get { return Volatile.Read(ref _frames) == null; }
        }

        /// <summary>释放全部已捕获帧快照；重复调用幂等且安全。</summary>
        public void Dispose()
        {
            StudioCapturedFrameEntry[] frames = Interlocked.Exchange(ref _frames, null);
            if (frames == null)
            {
                return;
            }

            List<Exception> failures = null;
            for (int i = 0; i < frames.Length; i++)
            {
                StudioCapturedFrameEntry frame = frames[i];
                if (frame == null || frame.Snapshot == null)
                {
                    continue;
                }

                try
                {
                    frame.Snapshot.Dispose();
                }
                catch (Exception ex)
                {
                    if (failures == null)
                    {
                        failures = new List<Exception>();
                    }

                    failures.Add(ex);
                }
            }

            if (failures != null)
            {
                throw new AggregateException("释放运行帧快照时发生异常。", failures);
            }
        }
    }

    /// <summary>单次调试运行的完整结果（持有独立帧副本快照，由接收方负责生命周期并释放）。</summary>
    public sealed class StudioDebugRunResult : IDisposable
    {
        private int _disposed;

        internal StudioDebugRunResult(
            long generationId,
            string flowName,
            StudioNodeRunState overallState,
            double totalElapsedMs,
            IReadOnlyDictionary<string, StudioNodeRunSnapshot> nodeSnapshots,
            StudioFirstIssueInfo firstIssue,
            StudioRunHistoryEntry historyEntry,
            StudioRawRunOutputs rawOutputs,
            OperationResult overallResult,
            int remainingBusGuardCount)
        {
            GenerationId = generationId;
            FlowName = flowName ?? string.Empty;
            OverallState = overallState;
            TotalElapsedMs = totalElapsedMs;
            NodeSnapshots = nodeSnapshots ?? new ReadOnlyDictionary<string, StudioNodeRunSnapshot>(
                new Dictionary<string, StudioNodeRunSnapshot>(StringComparer.Ordinal));
            FirstIssue = firstIssue;
            HistoryEntry = historyEntry;
            RawOutputs = rawOutputs;
            OverallResult = overallResult;
            RemainingBusGuardCount = remainingBusGuardCount;
        }

        /// <summary>本次运行的单调递增代际号（用于过滤迟到回调）。</summary>
        public long GenerationId { get; }

        /// <summary>流程名。</summary>
        public string FlowName { get; }

        /// <summary>整轮流程汇总运行语义。</summary>
        public StudioNodeRunState OverallState { get; }

        /// <summary>流程总耗时（单位：ms）。</summary>
        public double TotalElapsedMs { get; }

        /// <summary>按节点运行时键索引的节点运行态快照。</summary>
        public IReadOnlyDictionary<string, StudioNodeRunSnapshot> NodeSnapshots { get; }

        /// <summary>首错定位信息；无出错节点时为 null。</summary>
        public StudioFirstIssueInfo FirstIssue { get; }

        /// <summary>与本次运行对应、可直接追加到历史存储的不可变摘要记录。</summary>
        public StudioRunHistoryEntry HistoryEntry { get; }

        /// <summary>原始媒体与端口值输出（拥有独立帧副本，随本结果释放）。</summary>
        public StudioRawRunOutputs RawOutputs { get; }

        /// <summary>流程引擎整体执行结果（含流程级失败/取消原因）。</summary>
        public OperationResult OverallResult { get; }

        /// <summary>
        /// 本次运行捕获完成并立即清空数据总线后仍存活的 HALCON 图像守卫数量；
        /// 健康状态恒为 0（等价于 <c>ActiveGuards == 0</c>），供诊断与自动化测试断言。
        /// </summary>
        public int RemainingBusGuardCount { get; }

        /// <summary>释放本次结果持有的全部独立帧副本；重复调用幂等且安全。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            StudioRawRunOutputs rawOutputs = RawOutputs;
            if (rawOutputs != null)
            {
                rawOutputs.Dispose();
            }
        }
    }
}
