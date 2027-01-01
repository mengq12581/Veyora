using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;

namespace Veyora.Flow
{
    /// <summary>
    /// 树形 AST 流程执行器：零静态状态、单会话串行防重入、全异步可取消。
    /// 每个实例持有独立数据总线与运行期变量表，多个实例可完全并发运行互不干扰。
    /// </summary>
    public sealed class FlowExecutor : IDisposable
    {
        private readonly IFlowNodeHandlerRegistry _registry;
        private readonly IVeyoraLogger _logger;
        private readonly IClock _clock;
        private readonly TypedDataBus _bus = new TypedDataBus();
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private volatile RuntimeVariableTable _variables = RuntimeVariableTable.CloneFrom(null);
        private const int Idle = 0;
        private const int Running = 1;
        private const int Closed = 2;
        private int _state;

        /// <summary>
        /// 创建流程执行器。
        /// </summary>
        /// <param name="registry">节点处理器注册表。</param>
        /// <param name="logger">日志器；为 null 时使用无状态空日志器。</param>
        /// <param name="clock">时钟；为 null 时使用系统时钟。</param>
        public FlowExecutor(IFlowNodeHandlerRegistry registry, IVeyoraLogger logger, IClock clock = null)
        {
            if (registry == null)
            {
                throw new ArgumentNullException(nameof(registry));
            }

            _registry = registry;
            _logger = logger ?? NullVeyoraLogger.Instance;
            _clock = clock ?? SystemClock.Instance;
        }

        /// <summary>本实例持有的现场数据总线；新一轮开始前自动清空并释放上一轮接管资源。</summary>
        public TypedDataBus DataBus
        {
            get { return _bus; }
        }

        /// <summary>最近一轮从工程变量表克隆出的运行期变量表。</summary>
        public RuntimeVariableTable Variables
        {
            get { return _variables; }
        }

        /// <summary>
        /// 执行给定流程。同一实例上的并发调用按到达顺序串行化，确保前一轮取消信号完整收敛后再启动新轮。
        /// </summary>
        public async Task<OperationResult<FlowRunReport>> ExecuteFlowAsync<TStation>(
            ProjectFlow<TStation> flow,
            FlowExecutionOptions options,
            CancellationToken ct)
        {
            if (Volatile.Read(ref _state) == Closed)
            {
                throw new ObjectDisposedException(nameof(FlowExecutor));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            FlowExecutionOptions effectiveOptions = options ?? FlowExecutionOptions.Default;
            string sessionId = string.IsNullOrWhiteSpace(effectiveOptions.SessionId)
                ? Guid.NewGuid().ToString("N")
                : effectiveOptions.SessionId.Trim();
            Stopwatch totalWatch = Stopwatch.StartNew();

            try
            {
                await _gate.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex)
            {
                Log(_logger, VeyoraLogLevel.Warn, "流程 " + flow.Name + " 在等待会话锁时被取消。", ex);
                return OperationResult<FlowRunReport>.Canceled("流程执行已取消。");
            }

            // 等待者只持有排队资格。与 Dispose 原子交接总线所有权，关闭后不再开新一轮。
            if (Interlocked.CompareExchange(ref _state, Running, Idle) != Idle)
            {
                _gate.Release();
                throw new ObjectDisposedException(nameof(FlowExecutor));
            }

            try
            {
                IVeyoraLogger flowLogger = CreateFlowLogger(sessionId);
                NodeIdentitySnapshot identity;
                try
                {
                    identity = FlowNodeIdentity.Attach(flow);
                }
                catch (Exception ex) when (ex is InvalidDataException || ex is InvalidOperationException || ex is ArgumentException)
                {
                    Log(flowLogger, VeyoraLogLevel.Error, "流程 " + flow.Name + " 节点身份无效: " + ex.Message, ex);
                    return OperationResult<FlowRunReport>.Fail(OperationFailureKind.ValidationError, "FLOW_NODE_IDENTITY_INVALID",
                        "流程 " + flow.Name + " 节点身份无效: " + ex.Message);
                }

                try
                {
                    _bus.ResetCycle();
                    _bus.BindNodeIdentities(identity);
                }
                catch (Exception ex)
                {
                    Log(flowLogger, VeyoraLogLevel.Error, "流程 " + flow.Name + " 启动前重置数据总线失败: " + ex.Message, ex);
                    return OperationResult<FlowRunReport>.Fail(OperationFailureKind.DeviceFault, "FLOW_BUS_RESET_FAILED",
                        "流程 " + flow.Name + " 启动前重置数据总线失败: " + ex.Message);
                }

                RuntimeVariableTable variables = RuntimeVariableTable.CloneFrom(flow.Variables);
                _variables = variables;
                _bus.Variables = variables;

                var reports = new List<NodeExecutionReport>();
                var context = new RunContext(this, effectiveOptions, sessionId, flow.Station, _bus, variables, reports, _clock);
                OperationResult overall;
                try
                {
                    overall = await context.ExecuteSequenceAsync(flow.Nodes ?? new List<ProjectNode>(), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex)
                {
                    overall = OperationResult.FromException(ex, "流程 " + flow.Name, OperationFailureKind.AlgorithmFailed);
                }
                catch (Exception ex)
                {
                    overall = OperationResult.FromException(ex, "流程 " + flow.Name, OperationFailureKind.AlgorithmFailed);
                    Log(flowLogger, VeyoraLogLevel.Error, "流程 " + flow.Name + " 执行异常: " + ex.Message, ex);
                }

                totalWatch.Stop();
                var report = new FlowRunReport(flow.Name, sessionId, overall, totalWatch.Elapsed.TotalMilliseconds, reports);
                if (overall.IsSuccess)
                {
                    Log(flowLogger, VeyoraLogLevel.Info, "流程 " + flow.Name + " 执行完成，会话 " + sessionId + "，耗时 "
                        + totalWatch.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture) + " ms。");
                    return OperationResult<FlowRunReport>.Ok(report);
                }

                Log(flowLogger, VeyoraLogLevel.Warn, "流程 " + flow.Name + " 未成功结束，会话 " + sessionId + "，分类 "
                    + overall.FailureKind + "，错误码 " + overall.ErrorCode + "：" + overall.Message);
                return OperationResult<FlowRunReport>.FailWithValue(report, overall.FailureKind, overall.ErrorCode, overall.Message);
            }
            finally
            {
                try
                {
                    if (Interlocked.CompareExchange(ref _state, Idle, Running) == Closed)
                    {
                        try
                        {
                            _bus.Dispose();
                        }
                        catch (Exception disposeEx)
                        {
                            // 关闭发生在途时总线接管的资源释放异常不得覆盖本轮执行结果，仅记录日志。
                            Log(_logger, VeyoraLogLevel.Error, "流程 " + flow.Name + " 在途关闭时释放数据总线异常: " + disposeEx.Message, disposeEx);
                        }
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }
        }

        /// <summary>
        /// 停止接收执行请求。空闲时立即释放总线，在途时由该轮退出时释放。
        /// 不同步等待节点，允许从节点回调内关闭。需要中断本轮时由调用方取消执行令牌。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _state, Closed) == Idle)
            {
                _bus.Dispose();
            }
        }

        private IVeyoraLogger CreateFlowLogger(string sessionId)
        {
            StructuredVeyoraLogger structured = _logger as StructuredVeyoraLogger;
            if (structured != null)
            {
                return structured.ForContext("Flow", sessionId);
            }

            return _logger;
        }

        private IVeyoraLogger CreateNodeLogger(string sessionId, string nodeName)
        {
            StructuredVeyoraLogger structured = _logger as StructuredVeyoraLogger;
            if (structured != null)
            {
                return structured.ForContext("Flow", sessionId, nodeName);
            }

            return _logger;
        }

        private static void Log(IVeyoraLogger logger, VeyoraLogLevel level, string message, Exception exception = null)
        {
            if (logger != null && logger.IsEnabled(level))
            {
                logger.Log(level, message, exception);
            }
        }

        /// <summary>单次运行上下文：持有本轮报告集合与序列执行逻辑，供内置控制块回调。</summary>
        private sealed class RunContext : IFlowSequenceRunner
        {
            private const int MaxSkipDepth = 128;

            private readonly FlowExecutor _owner;
            private readonly FlowExecutionOptions _options;
            private readonly string _sessionId;
            private readonly object _station;
            private readonly TypedDataBus _bus;
            private readonly RuntimeVariableTable _variables;
            private readonly List<NodeExecutionReport> _reports;
            private readonly IClock _clock;
            private readonly IVeyoraLogger _flowLogger;

            public RunContext(
                FlowExecutor owner,
                FlowExecutionOptions options,
                string sessionId,
                object station,
                TypedDataBus bus,
                RuntimeVariableTable variables,
                List<NodeExecutionReport> reports,
                IClock clock)
            {
                _owner = owner;
                _options = options;
                _sessionId = sessionId;
                _station = station;
                _bus = bus;
                _variables = variables;
                _reports = reports;
                _clock = clock;
                _flowLogger = owner.CreateFlowLogger(sessionId);
            }

            public async Task<OperationResult> ExecuteSequenceAsync(IReadOnlyList<ProjectNode> nodes, CancellationToken ct)
            {
                if (nodes == null || nodes.Count == 0)
                {
                    return OperationResult.Ok();
                }

                for (int i = 0; i < nodes.Count; i++)
                {
                    if (ct.IsCancellationRequested)
                    {
                        RecordSkippedRange(nodes, i);
                        return OperationResult.Canceled("流程执行已取消。");
                    }

                    OperationResult nodeResult = await ExecuteNodeAsync(nodes[i], ct).ConfigureAwait(false);
                    if (nodeResult.IsSuccess)
                    {
                        continue;
                    }

                    bool continueForJudge = _options.FailurePolicy == NodeFailurePolicy.ContinueAlgorithmFailureForJudge
                        && nodeResult.FailureKind == OperationFailureKind.AlgorithmFailed;
                    if (continueForJudge)
                    {
                        continue;
                    }

                    RecordSkippedRange(nodes, i + 1);
                    return nodeResult;
                }

                return OperationResult.Ok();
            }

            public void RecordSkipped(IReadOnlyList<ProjectNode> nodes)
            {
                if (nodes == null)
                {
                    return;
                }

                for (int i = 0; i < nodes.Count; i++)
                {
                    RecordSkippedRecursive(nodes[i], 0);
                }
            }

            private void RecordSkippedRange(IReadOnlyList<ProjectNode> nodes, int startIndex)
            {
                if (nodes == null || startIndex >= nodes.Count)
                {
                    return;
                }

                for (int i = startIndex; i < nodes.Count; i++)
                {
                    RecordSkippedRecursive(nodes[i], 0);
                }
            }

            private void RecordSkippedRecursive(ProjectNode node, int depth)
            {
                if (node == null)
                {
                    return;
                }

                // 跳过/未执行分支必须清空该节点及其子节点上一轮迭代可能残留的总线端口，避免下游误读旧值。
                _bus.ClearNode(FlowNodeIdentity.GetRuntimeKey(node));
                AddReport(node, false, node.IsEnabled, OperationResult.Ok("节点未执行。"), 0.0, null);
                if (depth >= MaxSkipDepth)
                {
                    return;
                }

                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    RecordSkippedRecursiveList(condition.Then, depth + 1);
                    RecordSkippedRecursiveList(condition.Else, depth + 1);
                    return;
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null)
                {
                    RecordSkippedRecursiveList(loop.Body, depth + 1);
                }
            }

            private void RecordSkippedRecursiveList(List<ProjectNode> nodes, int depth)
            {
                if (nodes == null)
                {
                    return;
                }

                for (int i = 0; i < nodes.Count; i++)
                {
                    RecordSkippedRecursive(nodes[i], depth);
                }
            }

            private async Task<OperationResult> ExecuteNodeAsync(ProjectNode node, CancellationToken ct)
            {
                if (node == null)
                {
                    return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "FLOW_NODE_NULL", "流程节点列表包含空节点。");
                }

                if (!node.IsEnabled)
                {
                    AddReport(node, false, false, OperationResult.Ok("节点已禁用。"), 0.0, null);
                    Log(_flowLogger, VeyoraLogLevel.Debug, "节点 " + node.Name + " 已禁用，跳过执行。");
                    return OperationResult.Ok();
                }

                string runtimeKey = FlowNodeIdentity.GetRuntimeKey(node);
                _bus.ClearNode(runtimeKey);
                IVeyoraLogger nodeLogger = _owner.CreateNodeLogger(_sessionId, node.Name);
                Stopwatch watch = Stopwatch.StartNew();
                OperationResult result;
                IFlowNodeHandler handler;
                if (!_owner._registry.TryGetHandler(node.ToolTypeId, out handler))
                {
                    result = OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "FLOW_HANDLER_MISSING",
                        "节点 " + node.Name + " 的工具类型 " + (node.ToolTypeId ?? "(空)") + " 未注册处理器（需要加载对应工具扩展包）。");
                }
                else
                {
                    var request = new FlowNodeExecutionRequest(
                        node, _bus, _variables, _options.Overrides, _sessionId, _station, this, nodeLogger, _clock);
                    try
                    {
                        Task<OperationResult> task = handler.ExecuteAsync(request, ct);
                        if (task == null)
                        {
                            result = OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "FLOW_HANDLER_NULL_TASK",
                                "节点 " + node.Name + " 处理器返回空任务。");
                        }
                        else
                        {
                            OperationResult awaited = await task.ConfigureAwait(false);
                            result = awaited ?? OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "FLOW_HANDLER_NULL_RESULT",
                                "节点 " + node.Name + " 处理器返回空结果。");
                        }
                    }
                    catch (OperationCanceledException ex)
                    {
                        result = OperationResult.FromException(ex, "节点 " + node.Name, OperationFailureKind.AlgorithmFailed);
                        Log(nodeLogger, VeyoraLogLevel.Warn, "节点 " + node.Name + " 执行被取消。");
                    }
                    catch (Exception ex)
                    {
                        result = OperationResult.FromException(ex, "节点 " + node.Name, OperationFailureKind.AlgorithmFailed);
                        Log(nodeLogger, VeyoraLogLevel.Error, "节点 " + node.Name + " 执行异常: " + ex.Message, ex);
                    }
                }

                watch.Stop();
                bool? conditionOutcome = null;
                if (string.Equals(node.ToolTypeId, ToolTypeIds.Condition, StringComparison.Ordinal))
                {
                    bool matched;
                    if (_bus.TryGet<bool>(runtimeKey, "Result", out matched))
                    {
                        conditionOutcome = matched;
                    }
                }

                AddReport(node, true, true, result, watch.Elapsed.TotalMilliseconds, conditionOutcome);
                if (!result.IsSuccess)
                {
                    bool continueForJudge = _options.FailurePolicy == NodeFailurePolicy.ContinueAlgorithmFailureForJudge
                        && result.FailureKind == OperationFailureKind.AlgorithmFailed;
                    if (continueForJudge)
                    {
                        _bus.ClearNode(runtimeKey);
                        Log(nodeLogger, VeyoraLogLevel.Warn, "节点 " + node.Name + " 算法失败（" + result.ErrorCode
                            + "），已清空端口并按策略继续至末尾判定。");
                    }
                    else
                    {
                        Log(nodeLogger, VeyoraLogLevel.Warn, "节点 " + node.Name + " 执行失败（" + result.FailureKind + "/"
                            + result.ErrorCode + "）: " + result.Message);
                    }
                }
                else
                {
                    Log(nodeLogger, VeyoraLogLevel.Debug, "节点 " + node.Name + " 执行成功，耗时 "
                        + watch.Elapsed.TotalMilliseconds.ToString("F3", CultureInfo.InvariantCulture) + " ms。");
                }

                return result;
            }

            private void AddReport(
                ProjectNode node,
                bool wasExecuted,
                bool isEnabled,
                OperationResult result,
                double elapsedMs,
                bool? conditionOutcome)
            {
                _reports.Add(new NodeExecutionReport(node.Name, node.ToolTypeId, wasExecuted, isEnabled, result, elapsedMs, conditionOutcome, node.Id));
            }
        }
    }
}
