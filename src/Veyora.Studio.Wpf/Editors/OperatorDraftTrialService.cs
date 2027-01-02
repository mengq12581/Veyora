using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;

namespace Veyora.Studio.Wpf.Editors
{
    /// <summary>草稿试算显式错误码常量（仅用于服务自身产生的取消/失效快照）。</summary>
    public static class OperatorTrialErrorCodes
    {
        /// <summary>本次试算被更新的请求取代，结果已丢弃并当场释放。</summary>
        public const string Superseded = "OPERATOR_TRIAL_SUPERSEDED";

        /// <summary>本次试算被取消（用户取消或服务关闭），结果已丢弃并当场释放。</summary>
        public const string Canceled = "OPERATOR_TRIAL_CANCELED";

        /// <summary>前一次在途试算未在限定时间内排空，本次试算未启动。</summary>
        public const string Busy = "OPERATOR_TRIAL_BUSY";
    }

    /// <summary>
    /// 单次草稿试算结果快照：携带目标节点运行态、纯托管端口值副本与独立显示帧结果。
    /// 显示帧（<see cref="RunResult"/>）所有权随本快照转移，由 <see cref="Dispose"/> 幂等释放。
    /// </summary>
    public sealed class OperatorEditorTrialSnapshot : IDisposable
    {
        private static readonly IReadOnlyDictionary<string, object> EmptyPortValues =
            new ReadOnlyDictionary<string, object>(new Dictionary<string, object>(StringComparer.Ordinal));

        private StudioDebugRunResult _runResult;
        private int _disposed;

        /// <summary>初始化试算结果快照。</summary>
        public OperatorEditorTrialSnapshot(
            long generationId,
            string targetNodeId,
            StudioNodeRunState nodeState,
            double elapsedMs,
            string errorCode,
            string message,
            IReadOnlyDictionary<string, object> nodePortValues,
            StudioDebugRunResult runResult)
        {
            GenerationId = generationId;
            TargetNodeId = targetNodeId ?? string.Empty;
            NodeState = nodeState;
            ElapsedMs = elapsedMs;
            ErrorCode = errorCode ?? string.Empty;
            Message = message ?? string.Empty;
            NodePortValues = nodePortValues ?? EmptyPortValues;
            _runResult = runResult;
        }

        /// <summary>本次试算代际号（由服务单调递增，用于过滤迟到回调）。</summary>
        public long GenerationId { get; }

        /// <summary>试算目标节点运行时标识。</summary>
        public string TargetNodeId { get; }

        /// <summary>目标节点的运行语义状态。</summary>
        public StudioNodeRunState NodeState { get; }

        /// <summary>目标节点执行耗时（单位：ms）。</summary>
        public double ElapsedMs { get; }

        /// <summary>节点错误码或服务级取消/失效码；正常为空字符串。</summary>
        public string ErrorCode { get; }

        /// <summary>状态说明或错误消息。</summary>
        public string Message { get; }

        /// <summary>目标节点纯托管端口值副本（不含图像守卫，释放后仍可读取）。</summary>
        public IReadOnlyDictionary<string, object> NodePortValues { get; }

        /// <summary>本次试算的完整运行结果（持有独立显示帧）；已释放或迟到被丢弃时为 null。</summary>
        public StudioDebugRunResult RunResult
        {
            get { return _runResult; }
        }

        /// <summary>指示本快照是否已释放。</summary>
        public bool IsDisposed
        {
            get { return Volatile.Read(ref _disposed) != 0; }
        }

        /// <summary>释放快照持有的独立显示帧结果；重复调用幂等安全。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            StudioDebugRunResult result = Interlocked.Exchange(ref _runResult, null);
            if (result != null)
            {
                result.Dispose();
            }
        }
    }

    /// <summary>
    /// 草稿前缀试算服务：
    /// 1. <see cref="BuildTrialFlow"/> 克隆流程前缀至目标节点并用草稿深拷贝替换目标节点，绝不修改主文档；
    /// 2. 持有独立 <see cref="IStudioDebugSession"/>，每次试算递增代际号并在发起新试算前自动取消前一次；
    /// 3. 迟到回调（代际号不匹配、已取消或服务已关闭）当场 Dispose 运行结果，确保 ActiveGuards == 0；
    /// 4. 关窗/切节点时用 <see cref="CancelAndDrainAsync"/> 做有界排空。
    /// </summary>
    public sealed class OperatorDraftTrialService : IDisposable
    {
        private const int PredecessorDrainTimeoutMs = 3000;

        private readonly IStudioDebugSession _session;
        private readonly object _sync = new object();

        private CancellationTokenSource _activeCts;
        private Task _activeTrialTask;
        private long _currentGenerationId;
        private int _running;
        private int _disposed;

        /// <summary>注入隔离的调试会话（独立于主流程运行会话，绝不污染主流程运行历史）。</summary>
        public OperatorDraftTrialService(IStudioDebugSession isolatedTrialSession)
        {
            if (isolatedTrialSession == null)
            {
                throw new ArgumentNullException(nameof(isolatedTrialSession));
            }

            _session = isolatedTrialSession;
        }

        /// <summary>指示当前是否有在途草稿试算。</summary>
        public bool IsTrialRunning
        {
            get { return Volatile.Read(ref _running) != 0; }
        }

        /// <summary>最近一次被接受的试算代际号（从 1 单调递增）。</summary>
        public long CurrentGenerationId
        {
            get { return Interlocked.Read(ref _currentGenerationId); }
        }

        /// <summary>
        /// 构造试算用前缀流程：按先序复制流程前缀至目标节点（含嵌套条件/循环容器内的目标路径），
        /// 目标节点替换为 <paramref name="draftNode"/> 的深拷贝；原 <paramref name="sourceFlow"/> 零改动。
        /// 目标节点在后序位置的下游节点被裁剪，不会参与本次试算。
        /// </summary>
        public static ProjectFlow<JObject> BuildTrialFlow(
            ProjectFlow<JObject> sourceFlow,
            string targetNodeId,
            ProjectNode draftNode)
        {
            if (sourceFlow == null)
            {
                throw new ArgumentNullException(nameof(sourceFlow));
            }

            if (string.IsNullOrWhiteSpace(targetNodeId))
            {
                throw new ArgumentException("试算目标节点标识不能为空。", nameof(targetNodeId));
            }

            if (draftNode == null)
            {
                throw new ArgumentNullException(nameof(draftNode));
            }

            string normalizedTarget = targetNodeId.Trim();
            bool found = false;
            List<ProjectNode> prefixNodes = BuildNodePrefix(sourceFlow.Nodes, normalizedTarget, draftNode, ref found);
            if (!found)
            {
                throw new InvalidOperationException("试算流程中未找到目标节点：" + normalizedTarget);
            }

            return new ProjectFlow<JObject>
            {
                Name = sourceFlow.Name,
                Variables = CloneVariables(sourceFlow.Variables),
                Station = CloneStation(sourceFlow.Station),
                Nodes = prefixNodes
            };
        }

        /// <summary>
        /// 发起一次草稿试算：若前一次试算在途则先取消并等待其退出，再以递增代际号执行前缀克隆流。
        /// 返回的快照可能携带取消/失效错误码且 RunResult 为 null（此时显示帧已当场释放）。
        /// </summary>
        public Task<OperatorEditorTrialSnapshot> RunDraftTrialAsync(
            ProjectFlow<JObject> sourceFlow,
            string targetNodeId,
            ProjectNode draftNode,
            StudioDebugRunOptions options,
            CancellationToken externalToken)
        {
            if (sourceFlow == null)
            {
                throw new ArgumentNullException(nameof(sourceFlow));
            }

            if (string.IsNullOrWhiteSpace(targetNodeId))
            {
                throw new ArgumentException("试算目标节点标识不能为空。", nameof(targetNodeId));
            }

            if (draftNode == null)
            {
                throw new ArgumentNullException(nameof(draftNode));
            }

            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            ThrowIfDisposed();

            // 先在调用线程完成流程前缀克隆（含校验目标节点存在），参数/结构错误立即向调用方暴露。
            ProjectFlow<JObject> trialFlow = BuildTrialFlow(sourceFlow, targetNodeId.Trim(), draftNode);
            string runtimeKey = FlowNodeIdentity.GetRuntimeKey(draftNode);
            if (string.IsNullOrEmpty(runtimeKey))
            {
                runtimeKey = targetNodeId.Trim();
            }

            CancellationTokenSource linkedCts;
            Task predecessorTask;
            TaskCompletionSource<OperatorEditorTrialSnapshot> completion;
            long generation;
            lock (_sync)
            {
                ThrowIfDisposed();
                CancellationTokenSource previousCts = _activeCts;
                predecessorTask = _activeTrialTask;
                if (previousCts != null)
                {
                    // 在同一把锁内取消，保证前一任务不会在我们读取后才销毁其 CTS。
                    previousCts.Cancel();
                }

                linkedCts = externalToken.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
                    : new CancellationTokenSource();
                generation = Interlocked.Increment(ref _currentGenerationId);
                completion = new TaskCompletionSource<OperatorEditorTrialSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                _activeCts = linkedCts;
                _activeTrialTask = completion.Task;
                Volatile.Write(ref _running, 1);
            }

            _ = ExecuteTrialAsync(
                trialFlow,
                targetNodeId.Trim(),
                runtimeKey,
                options,
                generation,
                linkedCts,
                predecessorTask,
                completion);
            return completion.Task;
        }

        /// <summary>请求取消当前在途试算（无在途试算或已释放时为安全空操作）。</summary>
        public void RequestCancelCurrent()
        {
            lock (_sync)
            {
                if (_activeCts != null)
                {
                    _activeCts.Cancel();
                }
            }
        }

        /// <summary>
        /// 有界取消并排空在途试算：取消当前试算并等待调试会话与本次试算任务在超时内退出。
        /// 在超时内完成排空返回 true，超时返回 false（迟到结果仍会在到达时被当场释放）。
        /// </summary>
        public async Task<bool> CancelAndDrainAsync(int timeoutMs = 3000)
        {
            if (timeoutMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutMs), "排空等待超时不能为负数。");
            }

            var watch = Stopwatch.StartNew();
            CancellationTokenSource cts;
            Task activeTask;
            lock (_sync)
            {
                cts = _activeCts;
                activeTask = _activeTrialTask;
                if (cts != null)
                {
                    cts.Cancel();
                }
            }

            bool sessionDrained = await _session.StopAndDrainAsync(timeoutMs).ConfigureAwait(false);
            if (!sessionDrained)
            {
                return false;
            }

            if (activeTask == null || activeTask.IsCompleted)
            {
                return true;
            }

            int remainingMs = timeoutMs - (int)watch.ElapsedMilliseconds;
            if (remainingMs <= 0)
            {
                return activeTask.IsCompleted;
            }

            Task delay = Task.Delay(remainingMs);
            Task winner = await Task.WhenAny(activeTask, delay).ConfigureAwait(false);
            if (!ReferenceEquals(winner, activeTask))
            {
                return false;
            }

            await ObserveTaskAsync(activeTask).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// 释放试算服务：置位关闭标记、取消在途试算并释放调试点会话（内部有界排空）；重复调用幂等安全。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            CancellationTokenSource cts;
            Task activeTask;
            lock (_sync)
            {
                cts = _activeCts;
                _activeCts = null;
                if (cts != null)
                {
                    cts.Cancel();
                }

                activeTask = _activeTrialTask;
                _activeTrialTask = null;
            }

            try
            {
                // 调试会话内部有界排空在途运行（默认 3000 ms）并释放执行环境与模型缓存。
                _session.Dispose();
            }
            finally
            {
                Volatile.Write(ref _running, 0);
                if (activeTask != null)
                {
                    // 观察异常避免未观察任务异常；任务会在会话排空后自行结束并释放迟到结果。
                    _ = ObserveTaskAsync(activeTask);
                }
            }
        }

        private async Task ExecuteTrialAsync(
            ProjectFlow<JObject> trialFlow,
            string targetNodeId,
            string runtimeKey,
            StudioDebugRunOptions options,
            long generation,
            CancellationTokenSource linkedCts,
            Task predecessorTask,
            TaskCompletionSource<OperatorEditorTrialSnapshot> completion)
        {
            StudioDebugRunResult unownedResult = null;
            try
            {
                if (predecessorTask != null && !predecessorTask.IsCompleted)
                {
                    Task timeoutTask = Task.Delay(PredecessorDrainTimeoutMs);
                    Task winner = await Task.WhenAny(predecessorTask, timeoutTask).ConfigureAwait(false);
                    if (!ReferenceEquals(winner, predecessorTask))
                    {
                        completion.TrySetResult(CreateCanceledSnapshot(
                            generation,
                            targetNodeId,
                            OperatorTrialErrorCodes.Busy,
                            "上一次试算未在限定时间内结束，本次试算未启动。"));
                        return;
                    }
                }

                if (predecessorTask != null)
                {
                    await ObserveTaskAsync(predecessorTask).ConfigureAwait(false);
                }

                if (IsStale(generation, linkedCts, out string staleCode, out string staleMessage))
                {
                    completion.TrySetResult(CreateCanceledSnapshot(generation, targetNodeId, staleCode, staleMessage));
                    return;
                }

                StudioDebugRunResult runResult;
                try
                {
                    runResult = await _session.RunOnceAsync(trialFlow, options, linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    completion.TrySetResult(CreateCanceledSnapshot(
                        generation,
                        targetNodeId,
                        OperatorTrialErrorCodes.Canceled,
                        "草稿试算已取消，本次结果已丢弃。"));
                    return;
                }
                catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0)
                {
                    completion.TrySetResult(CreateCanceledSnapshot(
                        generation,
                        targetNodeId,
                        OperatorTrialErrorCodes.Canceled,
                        "草稿试算服务已关闭，本次结果已丢弃。"));
                    return;
                }

                unownedResult = runResult;

                // 迟到回调过滤：代际号不匹配、已取消或已关闭时当场 Dispose，绝不让显示帧泄漏。
                if (IsStale(generation, linkedCts, out staleCode, out staleMessage))
                {
                    DisposeQuietly(unownedResult);
                    unownedResult = null;
                    completion.TrySetResult(CreateCanceledSnapshot(generation, targetNodeId, staleCode, staleMessage));
                    return;
                }

                if (unownedResult == null)
                {
                    completion.TrySetResult(CreateCanceledSnapshot(
                        generation,
                        targetNodeId,
                        OperatorTrialErrorCodes.Canceled,
                        "调试会话未返回试算结果，本次试算无输出。"));
                    return;
                }

                OperatorEditorTrialSnapshot snapshot = BuildSnapshot(generation, targetNodeId, runtimeKey, unownedResult);
                unownedResult = null;
                completion.TrySetResult(snapshot);
            }
            catch (Exception ex)
            {
                DisposeQuietly(unownedResult);
                unownedResult = null;
                completion.TrySetException(ex);
            }
            finally
            {
                if (unownedResult != null)
                {
                    DisposeQuietly(unownedResult);
                }

                lock (_sync)
                {
                    if (ReferenceEquals(_activeCts, linkedCts))
                    {
                        _activeCts = null;
                    }

                    if (generation == Interlocked.Read(ref _currentGenerationId))
                    {
                        Volatile.Write(ref _running, 0);
                    }

                    linkedCts.Dispose();
                }
            }
        }

        private bool IsStale(long generation, CancellationTokenSource linkedCts, out string errorCode, out string message)
        {
            if (generation != Interlocked.Read(ref _currentGenerationId))
            {
                errorCode = OperatorTrialErrorCodes.Superseded;
                message = "本次草稿试算已被更新的试算请求取代，结果已丢弃并释放显示帧。";
                return true;
            }

            if (Volatile.Read(ref _disposed) != 0 || linkedCts.IsCancellationRequested)
            {
                errorCode = OperatorTrialErrorCodes.Canceled;
                message = "本次草稿试算已取消，结果已丢弃并释放显示帧。";
                return true;
            }

            errorCode = string.Empty;
            message = string.Empty;
            return false;
        }

        private static OperatorEditorTrialSnapshot BuildSnapshot(
            long generation,
            string targetNodeId,
            string runtimeKey,
            StudioDebugRunResult runResult)
        {
            StudioNodeRunSnapshot nodeSnapshot = null;
            if (runResult.NodeSnapshots != null)
            {
                if (!runResult.NodeSnapshots.TryGetValue(runtimeKey, out nodeSnapshot)
                    && !string.Equals(runtimeKey, targetNodeId, StringComparison.Ordinal))
                {
                    runResult.NodeSnapshots.TryGetValue(targetNodeId, out nodeSnapshot);
                }
            }

            StudioNodeRunState nodeState = nodeSnapshot != null ? nodeSnapshot.State : runResult.OverallState;
            double elapsedMs = nodeSnapshot != null ? nodeSnapshot.ElapsedMs : runResult.TotalElapsedMs;
            string errorCode = nodeSnapshot != null
                ? nodeSnapshot.ErrorCode
                : (runResult.OverallResult != null && !runResult.OverallResult.IsSuccess ? runResult.OverallResult.ErrorCode : string.Empty);
            string message = nodeSnapshot != null
                ? nodeSnapshot.Message
                : (runResult.OverallResult != null ? runResult.OverallResult.Message : string.Empty);

            IReadOnlyDictionary<string, object> portValues = null;
            StudioRawRunOutputs rawOutputs = runResult.RawOutputs;
            if (rawOutputs != null && rawOutputs.PortValues != null)
            {
                if (!rawOutputs.PortValues.TryGetValue(runtimeKey, out portValues)
                    && !string.Equals(runtimeKey, targetNodeId, StringComparison.Ordinal))
                {
                    rawOutputs.PortValues.TryGetValue(targetNodeId, out portValues);
                }
            }

            return new OperatorEditorTrialSnapshot(
                generation,
                targetNodeId,
                nodeState,
                elapsedMs,
                errorCode,
                message,
                portValues,
                runResult);
        }

        private static OperatorEditorTrialSnapshot CreateCanceledSnapshot(
            long generation,
            string targetNodeId,
            string errorCode,
            string message)
        {
            return new OperatorEditorTrialSnapshot(
                generation,
                targetNodeId,
                StudioNodeRunState.Canceled,
                0.0,
                errorCode,
                message,
                null,
                null);
        }

        private static List<ProjectNode> BuildNodePrefix(
            IList<ProjectNode> nodes,
            string targetNodeId,
            ProjectNode draftNode,
            ref bool found)
        {
            var prefix = new List<ProjectNode>();
            if (nodes == null)
            {
                return prefix;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                ProjectNode node = nodes[i];
                if (node == null)
                {
                    continue;
                }

                if (string.Equals(FlowNodeIdentity.GetRuntimeKey(node), targetNodeId, StringComparison.Ordinal))
                {
                    prefix.Add(OperatorNodeClone.CloneNode(draftNode));
                    found = true;
                    return prefix;
                }

                var condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    bool thenFound = false;
                    List<ProjectNode> thenPrefix = BuildNodePrefix(condition.Then, targetNodeId, draftNode, ref thenFound);
                    if (thenFound)
                    {
                        var clonedCondition = (ConditionBlockNode)OperatorNodeClone.CloneNode(condition);
                        clonedCondition.Then = thenPrefix;
                        clonedCondition.Else = new List<ProjectNode>();
                        prefix.Add(clonedCondition);
                        found = true;
                        return prefix;
                    }

                    bool elseFound = false;
                    List<ProjectNode> elsePrefix = BuildNodePrefix(condition.Else, targetNodeId, draftNode, ref elseFound);
                    if (elseFound)
                    {
                        var clonedCondition = (ConditionBlockNode)OperatorNodeClone.CloneNode(condition);
                        clonedCondition.Then = new List<ProjectNode>();
                        clonedCondition.Else = elsePrefix;
                        prefix.Add(clonedCondition);
                        found = true;
                        return prefix;
                    }

                    prefix.Add(OperatorNodeClone.CloneNode(condition));
                    continue;
                }

                var loop = node as LoopBlockNode;
                if (loop != null)
                {
                    bool bodyFound = false;
                    List<ProjectNode> bodyPrefix = BuildNodePrefix(loop.Body, targetNodeId, draftNode, ref bodyFound);
                    if (bodyFound)
                    {
                        var clonedLoop = (LoopBlockNode)OperatorNodeClone.CloneNode(loop);
                        clonedLoop.Body = bodyPrefix;
                        prefix.Add(clonedLoop);
                        found = true;
                        return prefix;
                    }

                    prefix.Add(OperatorNodeClone.CloneNode(loop));
                    continue;
                }

                prefix.Add(OperatorNodeClone.CloneNode(node));
            }

            return prefix;
        }

        private static VariableTable CloneVariables(VariableTable source)
        {
            var clone = new VariableTable();
            if (source == null)
            {
                return clone;
            }

            foreach (KeyValuePair<string, double> pair in source.Numbers)
            {
                clone.Numbers[pair.Key] = pair.Value;
            }

            foreach (KeyValuePair<string, long> pair in source.Integers)
            {
                clone.Integers[pair.Key] = pair.Value;
            }

            foreach (KeyValuePair<string, bool> pair in source.Flags)
            {
                clone.Flags[pair.Key] = pair.Value;
            }

            foreach (KeyValuePair<string, string> pair in source.Text)
            {
                clone.Text[pair.Key] = pair.Value;
            }

            return clone;
        }

        private static JObject CloneStation(JObject station)
        {
            return station == null ? null : (JObject)station.DeepClone();
        }

        private static async Task ObserveTaskAsync(Task task)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("等待草稿试算任务结束时观察到异常：{0}", ex.Message);
            }
        }

        private static void DisposeQuietly(StudioDebugRunResult result)
        {
            if (result == null)
            {
                return;
            }

            try
            {
                result.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("释放迟到的草稿试算显示帧失败：{0}", ex.Message);
            }
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(OperatorDraftTrialService));
            }
        }
    }
}
