using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Platform.FlowAdapters;

namespace Veyora.Studio.Wpf.Debugging
{
    /// <summary>
    /// Studio 离线调试运行引擎：单会话串行防重入、单调代际号、后台执行，
    /// 运行返回前在后台线程捕获纯托管端口值副本与独立显示帧副本并立即清空数据总线
    /// （确保本轮 <see cref="HalconObjectGuard{T}"/> 全部当场释放、<c>ActiveGuards == 0</c>）。
    /// 零静态可变状态；实例级持有可复用的 <see cref="FlowExecutor"/> + <see cref="HalconModelCache"/>，
    /// 按工程基准目录或释放重建，并在停止排空时彻底释放。
    /// </summary>
    public sealed class StudioDebugSession : IStudioDebugSession
    {
        private const int DisposeDrainTimeoutMs = 3000;

        // SemaphoreSlim 未访问 AvailableWaitHandle 时不持有非托管句柄，故意不在 Dispose 中释放它，
        // 避免与并发的 Wait(0)/WaitAsync/Release 竞争抛出 ObjectDisposedException。
        private readonly SemaphoreSlim _runGate = new SemaphoreSlim(1, 1);
        private readonly object _sync = new object();
        private readonly IVeyoraLogger _logger;

        private CancellationTokenSource _activeCts;
        private ExecutionEnvironment _environment;
        private long _generationId;
        private long _sequenceNumber;
        private TaskCompletionSource<bool> _activeRunCompletion;
        private int _running;
        private int _stopping;
        private int _disposed;

        /// <summary>
        /// 创建离线调试运行会话。
        /// </summary>
        /// <param name="logger">可选日志器；为 null 时使用无状态空日志器。</param>
        public StudioDebugSession(IVeyoraLogger logger = null)
        {
            _logger = logger;
        }

        /// <summary>指示当前是否有流程正在后台执行（或取消后有界排空中）。</summary>
        public bool IsRunning
        {
            get { return Volatile.Read(ref _running) != 0; }
        }

        /// <summary>最近一次被接受的运行代际号（从 1 单调递增）。</summary>
        public long CurrentGenerationId
        {
            get { return Interlocked.Read(ref _generationId); }
        }

        /// <summary>
        /// 异步运行一次给定流程；并发调用以 <see cref="StudioDebugErrorCodes.AlreadyRunning"/> 显式拒绝，
        /// 已释放的会话抛出 <see cref="ObjectDisposedException"/>。
        /// </summary>
        public Task<StudioDebugRunResult> RunOnceAsync(
            ProjectFlow<JObject> flow,
            StudioDebugRunOptions options,
            CancellationToken cancellationToken)
        {
            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(StudioDebugSession));
            }

            if (Volatile.Read(ref _stopping) != 0)
            {
                throw new InvalidOperationException(StudioDebugErrorCodes.AlreadyRunning);
            }

            if (!_runGate.Wait(0))
            {
                throw new InvalidOperationException(StudioDebugErrorCodes.AlreadyRunning);
            }

            CancellationTokenSource linkedCts = null;
            TaskCompletionSource<bool> completion = null;
            long generation = 0;
            bool rejected = false;
            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _stopping) != 0)
                {
                    rejected = true;
                }
                else
                {
                    linkedCts = cancellationToken.CanBeCanceled
                        ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                        : new CancellationTokenSource();
                    completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _activeCts = linkedCts;
                    _activeRunCompletion = completion;
                    generation = Interlocked.Increment(ref _generationId);
                    Volatile.Write(ref _running, 1);
                }
            }

            if (rejected)
            {
                _runGate.Release();
                if (Volatile.Read(ref _disposed) != 0)
                {
                    throw new ObjectDisposedException(nameof(StudioDebugSession));
                }

                throw new InvalidOperationException(StudioDebugErrorCodes.AlreadyRunning);
            }

            return RunCoreAsync(flow, options, generation, linkedCts, completion);
        }

        /// <summary>请求取消当前在途运行（无在途运行时为安全空操作）。</summary>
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
        /// 有界取消并排空在途运行，随后释放执行器与模型缓存；在超时内排空成功返回 true，超时返回 false。
        /// 未释放的会话在排空成功后仍可继续发起新一轮运行（下一次运行按需重建执行环境）；
        /// 若等待超时，则在途任务真正退出时补做环境释放并恢复接收新运行，不会永久卡死。
        /// </summary>
        public async Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
        {
            if (timeoutMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutMs), "排空等待超时不能为负数。");
            }

            Interlocked.Exchange(ref _stopping, 1);
            lock (_sync)
            {
                if (_activeCts != null)
                {
                    _activeCts.Cancel();
                }
            }

            bool acquired = await _runGate.WaitAsync(timeoutMs).ConfigureAwait(false);
            if (!acquired)
            {
                // 超时：不在本次调用内无限等待，登记在途任务真正退出后的延迟清理与恢复，避免 _stopping 永久卡死。
                ScheduleDeferredDrainCleanup();
                return false;
            }

            try
            {
                DisposeEnvironment();
            }
            finally
            {
                if (Volatile.Read(ref _disposed) == 0)
                {
                    Interlocked.Exchange(ref _stopping, 0);
                }

                _runGate.Release();
            }

            return true;
        }

        private void ScheduleDeferredDrainCleanup()
        {
            TaskCompletionSource<bool> completion;
            lock (_sync)
            {
                completion = _activeRunCompletion;
            }

            if (completion == null)
            {
                return;
            }

            _ = completion.Task.ContinueWith(
                completed => CompleteDeferredDrainAfterRunExit(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private void CompleteDeferredDrainAfterRunExit()
        {
            if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _stopping) == 0)
            {
                return;
            }

            if (!_runGate.Wait(0))
            {
                // 运行门被其他排空等待者持有：由该等待者完成环境释放与接收状态恢复。
                return;
            }

            bool owned = false;
            try
            {
                if (Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _stopping) != 0)
                {
                    owned = true;
                    DisposeEnvironment();
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("排空超时后在途任务退出时释放执行环境失败：{0}", ex.Message);
            }
            finally
            {
                if (owned && Volatile.Read(ref _disposed) == 0)
                {
                    Interlocked.Exchange(ref _stopping, 0);
                }

                _runGate.Release();
            }
        }

        /// <summary>
        /// 使当前执行环境的模型缓存中指定模型路径失效；环境尚未创建或会话已释放时返回 false。
        /// </summary>
        public bool InvalidateModelCache(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            lock (_sync)
            {
                ExecutionEnvironment environment = _environment;
                if (environment == null || Volatile.Read(ref _disposed) != 0)
                {
                    return false;
                }

                try
                {
                    return environment.ModelCache.Invalidate(path);
                }
                catch (ObjectDisposedException ex)
                {
                    Trace.TraceWarning("刷新模型缓存失败（模型缓存已释放）：{0}", ex.Message);
                    return false;
                }
            }
        }

        /// <summary>
        /// 释放调试会话：置位关闭标记、取消在途运行并有界排空，随后释放执行器与模型缓存；重复调用幂等安全。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Interlocked.Exchange(ref _stopping, 1);
            lock (_sync)
            {
                if (_activeCts != null)
                {
                    _activeCts.Cancel();
                }
            }

            // 排空失败（超时）时由在途运行退出时的 finally 兜底释放执行环境，本处直接返回不阻塞关闭流程。
            if (!_runGate.Wait(DisposeDrainTimeoutMs))
            {
                return;
            }

            try
            {
                DisposeEnvironment();
            }
            finally
            {
                _runGate.Release();
            }
        }

        private async Task<StudioDebugRunResult> RunCoreAsync(
            ProjectFlow<JObject> flow,
            StudioDebugRunOptions options,
            long generation,
            CancellationTokenSource cts,
            TaskCompletionSource<bool> completion)
        {
            try
            {
                return await Task.Run(() => ExecuteOnBackgroundAsync(flow, options, generation, cts.Token)).ConfigureAwait(false);
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_activeCts, cts))
                    {
                        _activeCts = null;
                    }

                    Volatile.Write(ref _running, 0);
                }

                cts.Dispose();

                if (Volatile.Read(ref _disposed) != 0)
                {
                    // 关闭排空兜底：在途任务退出瞬间（仍持有 _runGate）立即释放执行器与模型缓存。
                    try
                    {
                        DisposeEnvironment();
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("调试会话关闭时释放执行环境失败：{0}", ex.Message);
                    }
                }

                _runGate.Release();
                if (completion != null)
                {
                    completion.TrySetResult(true);
                }
            }
        }

        private async Task<StudioDebugRunResult> ExecuteOnBackgroundAsync(
            ProjectFlow<JObject> flow,
            StudioDebugRunOptions options,
            long generation,
            CancellationToken ct)
        {
            ExecutionEnvironment environment = EnsureEnvironment(options);
            var flowOptions = new FlowExecutionOptions(
                options.FailurePolicy,
                options.Overrides,
                "studio-" + generation.ToString(CultureInfo.InvariantCulture));

            var totalWatch = Stopwatch.StartNew();
            OperationResult<FlowRunReport> run;
            FlowRunReport report;
            double totalElapsedMs;
            RawCaptureResult capture;
            StudioRawRunOutputs rawOutputs = null;
            try
            {
                try
                {
                    run = await environment.Executor.ExecuteFlowAsync(flow, flowOptions, ct).ConfigureAwait(false);
                    totalWatch.Stop();

                    report = run == null ? null : run.Value;
                    totalElapsedMs = report != null ? report.TotalElapsedMs : totalWatch.Elapsed.TotalMilliseconds;

                    capture = CaptureRawOutputs(environment, flow, generation);
                    rawOutputs = capture.Outputs;
                    environment.RawOutputsCapturedObserver?.Invoke(rawOutputs);
                }
                finally
                {
                    // 执行器抛异常、取消、捕获失败或成功：均在本次运行返回前立即清空数据总线，绝不把 HALCON 守卫带出本次运行；
                    // 本重置自身抛错时仍由外层 finally 兜底释放已捕获的原始帧。
                    environment.Executor.DataBus.ResetCycle();
                }

                // 必须在清空总线之后统计仍存活的守卫数（健康状态恒为 0，供 ActiveGuards == 0 断言）。
                int remainingBusGuards = CountActiveGuards(capture.Guards);
                StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, report, run);
                long sequenceNumber = Interlocked.Increment(ref _sequenceNumber);
                string keyMetrics = BuildKeyMetricsSummary(environment.Registry, flow, rawOutputs);
                var historyEntry = new StudioRunHistoryEntry(
                    sequenceNumber,
                    generation,
                    DateTimeOffset.Now,
                    flow.Name ?? string.Empty,
                    mapping.OverallState,
                    totalElapsedMs,
                    mapping.ExecutedNodeCount,
                    mapping.TotalNodeCount,
                    mapping.FirstIssueSummary,
                    mapping.FirstIssue,
                    keyMetrics);
                var result = new StudioDebugRunResult(
                    generation,
                    flow.Name ?? string.Empty,
                    mapping.OverallState,
                    totalElapsedMs,
                    mapping.NodeSnapshots,
                    mapping.FirstIssue,
                    historyEntry,
                    rawOutputs,
                    run,
                    remainingBusGuards);
                // 所有权已移交给结果对象，局部不再持有，外层 finally 不再重复释放。
                rawOutputs = null;
                return result;
            }
            finally
            {
                // 覆盖整个“执行 + 捕获 + 总线重置 + 结果构建”区间：任何提前异常（含 ResetCycle 自身抛错）
                // 都会在这里确定性释放已捕获的原始帧快照；成功移交所有权后 rawOutputs 已置空，不重复释放。
                if (rawOutputs != null)
                {
                    rawOutputs.Dispose();
                }
            }
        }

        private ExecutionEnvironment EnsureEnvironment(StudioDebugRunOptions options)
        {
            string baseDirectory = options.ProjectBaseDirectory;
            if (_environment != null
                && string.Equals(_environment.ProjectBaseDirectory, baseDirectory, StringComparison.OrdinalIgnoreCase)
                && ReferenceEquals(_environment.Dependencies, options.PlatformDependencies))
            {
                return _environment;
            }

            DisposeEnvironment();

            var modelCache = new HalconModelCache();
            try
            {
                PlatformToolRegistry registry = PlatformToolRegistry.Create(options.PlatformDependencies, modelCache, baseDirectory);
                var executor = new FlowExecutor(registry.Handlers, _logger);
                _environment = new ExecutionEnvironment(baseDirectory, options.PlatformDependencies, modelCache, registry, executor);
                return _environment;
            }
            catch
            {
                modelCache.Dispose();
                throw;
            }
        }

        private void DisposeEnvironment()
        {
            ExecutionEnvironment environment = _environment;
            _environment = null;
            if (environment == null)
            {
                return;
            }

            Exception firstFailure = null;
            try
            {
                environment.Executor.Dispose();
            }
            catch (Exception ex)
            {
                firstFailure = ex;
            }

            try
            {
                environment.ModelCache.Dispose();
            }
            catch (Exception ex)
            {
                if (firstFailure == null)
                {
                    firstFailure = ex;
                }
            }

            if (firstFailure != null)
            {
                ExceptionDispatchInfo.Capture(firstFailure).Throw();
            }
        }

        private static RawCaptureResult CaptureRawOutputs(
            ExecutionEnvironment environment,
            ProjectFlow<JObject> flow,
            long generation)
        {
            var frames = new List<StudioCapturedFrameEntry>();
            var guards = new List<object>();
            try
            {
                var portValues = new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal);
                IReadOnlyList<ProjectNode> nodes = FlowNodeIdentity.WalkNodes(flow.Nodes);
                for (int i = 0; i < nodes.Count; i++)
                {
                    ProjectNode node = nodes[i];
                    if (node == null)
                    {
                        continue;
                    }

                    string nodeKey = FlowNodeIdentity.GetRuntimeKey(node);
                    if (string.IsNullOrEmpty(nodeKey))
                    {
                        continue;
                    }

                    IReadOnlyList<string> portNames = environment.Executor.DataBus.GetPortNames(nodeKey);
                    if (portNames == null || portNames.Count == 0)
                    {
                        continue;
                    }

                    VisionToolDescriptor descriptor = null;
                    if (!string.IsNullOrEmpty(node.ToolTypeId))
                    {
                        environment.Registry.TryGetDescriptor(node.ToolTypeId, out descriptor);
                    }

                    var values = new Dictionary<string, object>(StringComparer.Ordinal);
                    for (int p = 0; p < portNames.Count; p++)
                    {
                        string portName = portNames[p];
                        object rawValue;
                        if (!environment.Executor.DataBus.TryGet<object>(nodeKey, portName, out rawValue) || rawValue == null)
                        {
                            continue;
                        }

                        if (IsImageGuard(rawValue))
                        {
                            string displayName = ResolvePortDisplayName(descriptor, portName);
                            frames.Add(HalconFrameBridge.CaptureFrame(nodeKey, node.Name ?? string.Empty, portName, displayName, rawValue));
                            guards.Add(rawValue);
                            continue;
                        }

                        if (IsScalarOrGeometry(rawValue))
                        {
                            values[portName] = rawValue;
                        }
                    }

                    if (values.Count > 0)
                    {
                        portValues[nodeKey] = new ReadOnlyDictionary<string, object>(values);
                    }
                }

                var outputs = new StudioRawRunOutputs(
                    generation,
                    new ReadOnlyDictionary<string, IReadOnlyDictionary<string, object>>(portValues),
                    frames.ToArray());
                return new RawCaptureResult(outputs, guards.ToArray());
            }
            catch
            {
                for (int i = 0; i < frames.Count; i++)
                {
                    try
                    {
                        frames[i].Snapshot.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("回滚已捕获帧快照失败：{0}", ex.Message);
                    }
                }

                throw;
            }
        }

        private static bool IsImageGuard(object rawValue)
        {
            if (rawValue == null)
            {
                return false;
            }

            Type type = rawValue.GetType();
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(HalconObjectGuard<>))
            {
                return false;
            }

            Type argument = type.GetGenericArguments()[0];
            return string.Equals(argument.FullName, HalconFrameBridge.ImageTypeFullName, StringComparison.Ordinal);
        }

        private static int CountActiveGuards(object[] guards)
        {
            if (guards == null || guards.Length == 0)
            {
                return 0;
            }

            int active = 0;
            for (int i = 0; i < guards.Length; i++)
            {
                if (HalconFrameBridge.IsGuardAlive(guards[i]))
                {
                    active++;
                }
            }

            return active;
        }

        private static bool IsScalarOrGeometry(object rawValue)
        {
            if (rawValue == null)
            {
                return false;
            }

            Type type = rawValue.GetType();
            if (string.Equals(type.Namespace, "HalconDotNet", StringComparison.Ordinal))
            {
                // HALCON 原生包装类型（HObject/HRegion/HTuple 等）不属于纯托管标量或几何值。
                return false;
            }

            if (type.IsPrimitive || type.IsEnum)
            {
                return true;
            }

            if (rawValue is string || rawValue is decimal)
            {
                return true;
            }

            // 几何与位姿结构体均为托管值类型，复制值本身即完全脱离总线与原生句柄。
            return type.IsValueType;
        }

        private static string ResolvePortDisplayName(VisionToolDescriptor descriptor, string portName)
        {
            if (descriptor != null && descriptor.Outputs != null)
            {
                for (int i = 0; i < descriptor.Outputs.Count; i++)
                {
                    PortDescriptor port = descriptor.Outputs[i];
                    if (port != null && string.Equals(port.Name, portName, StringComparison.Ordinal))
                    {
                        return string.IsNullOrWhiteSpace(port.DisplayName) ? portName : port.DisplayName;
                    }
                }
            }

            return portName;
        }

        private static string BuildKeyMetricsSummary(
            PlatformToolRegistry registry,
            ProjectFlow<JObject> flow,
            StudioRawRunOutputs rawOutputs)
        {
            if (rawOutputs == null || flow == null)
            {
                return "—";
            }

            const int MaxMetrics = 2;
            var parts = new List<string>();
            IReadOnlyList<ProjectNode> nodes = FlowNodeIdentity.WalkNodes(flow.Nodes);
            for (int i = 0; i < nodes.Count && parts.Count < MaxMetrics; i++)
            {
                ProjectNode node = nodes[i];
                if (node == null)
                {
                    continue;
                }

                string nodeKey = FlowNodeIdentity.GetRuntimeKey(node);
                IReadOnlyDictionary<string, object> ports;
                if (string.IsNullOrEmpty(nodeKey) || !rawOutputs.PortValues.TryGetValue(nodeKey, out ports) || ports == null)
                {
                    continue;
                }

                string[] preferredPorts = GetPreferredMetricPorts(node.ToolTypeId);
                for (int p = 0; p < preferredPorts.Length && parts.Count < MaxMetrics; p++)
                {
                    object rawValue;
                    if (!ports.TryGetValue(preferredPorts[p], out rawValue))
                    {
                        continue;
                    }

                    string formatted = FormatMetricValue(rawValue);
                    if (formatted == null)
                    {
                        continue;
                    }

                    VisionToolDescriptor descriptor = null;
                    if (registry != null && !string.IsNullOrEmpty(node.ToolTypeId))
                    {
                        registry.TryGetDescriptor(node.ToolTypeId, out descriptor);
                    }

                    string portLabel = ResolvePortDisplayName(descriptor, preferredPorts[p]);
                    parts.Add((node.Name ?? string.Empty) + "." + portLabel + "=" + formatted);
                    break;
                }
            }

            return parts.Count == 0 ? "—" : string.Join("；", parts.ToArray());
        }

        private static string[] GetPreferredMetricPorts(string toolTypeId)
        {
            switch (toolTypeId)
            {
                case ToolTypeIds.MeasureCircle:
                    return new[] { PlatformFlowPorts.Radius, PlatformFlowPorts.CenterX, PlatformFlowPorts.CenterY };
                case ToolTypeIds.LumaCheck:
                    return new[] { PlatformFlowPorts.Mean };
                case ToolTypeIds.DataCompute:
                case ToolTypeIds.Assign:
                case ToolTypeIds.Loop:
                case ToolTypeIds.Condition:
                    return new[] { PlatformFlowPorts.Result };
                case ToolTypeIds.BuildPp:
                    return new[] { "Distance", "MidX", "MidY" };
                case ToolTypeIds.Matching:
                    return new[] { PlatformFlowPorts.Score, PlatformFlowPorts.X, PlatformFlowPorts.Y };
                case ToolTypeIds.PositionCorrection:
                    return new[] { PlatformFlowPorts.OffsetX, PlatformFlowPorts.OffsetY };
                case ToolTypeIds.AffineTransform:
                    return new[] { PlatformFlowPorts.OutX, PlatformFlowPorts.OutY };
                case ToolTypeIds.MeasureCalib:
                    return new[] { PlatformFlowPorts.ScaleX };
                case ToolTypeIds.CalibCoord:
                    return new[] { PlatformFlowPorts.Rms };
                default:
                    return Array.Empty<string>();
            }
        }

        private static string FormatMetricValue(object value)
        {
            if (value is double)
            {
                return FormatDouble((double)value);
            }

            if (value is float)
            {
                return FormatDouble((float)value);
            }

            if (value is decimal)
            {
                return FormatDouble((double)(decimal)value);
            }

            if (value is int || value is long || value is short || value is byte)
            {
                return ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture);
            }

            if (value is bool)
            {
                return (bool)value ? "true" : "false";
            }

            if (value is string)
            {
                string text = ((string)value).Trim();
                if (text.Length == 0)
                {
                    return null;
                }

                const int MaxTextLength = 32;
                return text.Length > MaxTextLength ? text.Substring(0, MaxTextLength) + "…" : text;
            }

            if (value is Enum)
            {
                return value.ToString();
            }

            return null;
        }

        private static string FormatDouble(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return null;
            }

            double rounded = Math.Round(value, 4, MidpointRounding.AwayFromZero);
            if (rounded == 0.0)
            {
                rounded = 0.0;
            }

            return rounded.ToString("0.####", CultureInfo.InvariantCulture);
        }

        /// <summary>单次捕获的原始输出与总线图像守卫引用（仅用于排空后存活探测）。</summary>
        private sealed class RawCaptureResult
        {
            public RawCaptureResult(StudioRawRunOutputs outputs, object[] guards)
            {
                Outputs = outputs;
                Guards = guards;
            }

            public StudioRawRunOutputs Outputs { get; }

            public object[] Guards { get; }
        }

        /// <summary>
        /// HALCON 图像守卫 → 独立显示帧的桥接器。
        /// Veyora.Studio.Wpf 按依赖边界（仅引用 Wpf.Common + Platform）不直接引用 HalconDotNet 程序集，
        /// 故不出现 HalconDotNet 编译期类型名，仅经 Veyora.Halcon 的公开契约
        /// （<see cref="HalconObjectGuard{T}"/>、<see cref="VisionFrameSnapshot"/>）完成守卫存活探测、
        /// 缩减定义域判断与 <c>VisionFrameSnapshot.CreateOwnedCopy</c> 帧复制；
        /// 任何契约缺失或复制失败均显式抛出 STUDIO_DEBUG_FRAME_CAPTURE_FAILED，绝不静默吞掉。
        /// </summary>
        private static class HalconFrameBridge
        {
            public const string ImageTypeFullName = "HalconDotNet.HImage";

            public static bool IsGuardAlive(object guard)
            {
                if (guard == null)
                {
                    return false;
                }

                PropertyInfo hasValue = guard.GetType().GetProperty("HasValue", BindingFlags.Public | BindingFlags.Instance);
                if (hasValue == null || hasValue.PropertyType != typeof(bool))
                {
                    return false;
                }

                return (bool)hasValue.GetValue(guard);
            }

            public static StudioCapturedFrameEntry CaptureFrame(
                string nodeKey,
                string nodeName,
                string portName,
                string portDisplayName,
                object guard)
            {
                if (!IsGuardAlive(guard))
                {
                    throw new InvalidOperationException(
                        StudioDebugErrorCodes.FrameCaptureFailed + ": 节点 " + nodeName + " 端口 " + portName + " 的图像守卫已释放。");
                }

                PropertyInfo valueProperty = guard.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
                object image = valueProperty == null ? null : valueProperty.GetValue(guard);
                if (image == null || !string.Equals(image.GetType().FullName, ImageTypeFullName, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        StudioDebugErrorCodes.FrameCaptureFailed + ": 节点 " + nodeName + " 端口 " + portName + " 的图像守卫未持有有效 HImage。");
                }

                MethodInfo createMethod = FindCreateOwnedCopyMethod();
                object invokeResult;
                try
                {
                    invokeResult = createMethod.Invoke(null, new object[] { image, nodeName ?? string.Empty, null, null, true, 1.0, 1.0 });
                }
                catch (TargetInvocationException ex)
                {
                    Exception inner = ex.InnerException ?? ex;
                    throw new InvalidOperationException(StudioDebugErrorCodes.FrameCaptureFailed + ": " + inner.Message, inner);
                }

                var created = invokeResult as OperationResult<VisionFrameSnapshot>;
                if (created == null || !created.IsSuccess || created.Value == null)
                {
                    string detail = created == null
                        ? "未返回 VisionFrameSnapshot 结果。"
                        : (string.IsNullOrWhiteSpace(created.ErrorCode) ? created.Message : created.ErrorCode + " " + created.Message);
                    throw new InvalidOperationException(StudioDebugErrorCodes.FrameCaptureFailed + ": " + detail);
                }

                bool hasReducedDomain = DetectReducedDomain(image, created.Value);
                return new StudioCapturedFrameEntry(nodeKey, nodeName, portName, portDisplayName, created.Value, hasReducedDomain);
            }

            private static MethodInfo FindCreateOwnedCopyMethod()
            {
                MethodInfo[] methods = typeof(VisionFrameSnapshot).GetMethods(BindingFlags.Public | BindingFlags.Static);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo method = methods[i];
                    if (!string.Equals(method.Name, "CreateOwnedCopy", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length == 7
                        && parameters[1].ParameterType == typeof(string)
                        && parameters[4].ParameterType == typeof(bool)
                        && parameters[5].ParameterType == typeof(double)
                        && parameters[6].ParameterType == typeof(double))
                    {
                        return method;
                    }
                }

                throw new InvalidOperationException(
                    StudioDebugErrorCodes.FrameCaptureFailed + ": VisionFrameSnapshot.CreateOwnedCopy 公开契约缺失。");
            }

            private static bool DetectReducedDomain(object image, VisionFrameSnapshot snapshot)
            {
                try
                {
                    MethodInfo getDomain = image.GetType().GetMethod(
                        "GetDomain",
                        BindingFlags.Public | BindingFlags.Instance,
                        null,
                        Type.EmptyTypes,
                        null);
                    if (getDomain == null)
                    {
                        return snapshot.HasReducedDomain;
                    }

                    object domain = getDomain.Invoke(image, null);
                    if (domain == null)
                    {
                        return snapshot.HasReducedDomain;
                    }

                    try
                    {
                        PropertyInfo areaProperty = domain.GetType().GetProperty("Area", BindingFlags.Public | BindingFlags.Instance);
                        if (areaProperty == null)
                        {
                            return snapshot.HasReducedDomain;
                        }

                        object areaValue = areaProperty.GetValue(domain);
                        long area = areaValue == null ? 0L : Convert.ToInt64(areaValue, CultureInfo.InvariantCulture);
                        return area != (long)snapshot.WidthPx * snapshot.HeightPx;
                    }
                    finally
                    {
                        IDisposable disposable = domain as IDisposable;
                        if (disposable != null)
                        {
                            disposable.Dispose();
                        }
                    }
                }
                catch (Exception ex) when (ex is TargetInvocationException || ex is InvalidCastException || ex is FormatException || ex is OverflowException)
                {
                    Trace.TraceWarning("探测源图像缩减定义域失败，按完整定义域处理：{0}", ex.Message);
                    return snapshot.HasReducedDomain;
                }
            }
        }

        /// <summary>会话级执行环境：同一工程基准目录与依赖实例下复用，目录/依赖变化或排空时整体重建。</summary>
        private sealed class ExecutionEnvironment
        {
            public ExecutionEnvironment(
                string projectBaseDirectory,
                PlatformFlowDependencies dependencies,
                HalconModelCache modelCache,
                PlatformToolRegistry registry,
                FlowExecutor executor)
            {
                ProjectBaseDirectory = projectBaseDirectory;
                Dependencies = dependencies;
                ModelCache = modelCache;
                Registry = registry;
                Executor = executor;
            }

            public string ProjectBaseDirectory { get; }

            public PlatformFlowDependencies Dependencies { get; }

            public HalconModelCache ModelCache { get; }

            public PlatformToolRegistry Registry { get; }

            public FlowExecutor Executor { get; }

            /// <summary>
            /// 仅测试构造执行环境时可选注入的捕获观察回调（在原始输出捕获成功、总线重置之前触发），
            /// 用于核对异常路径下已捕获原始帧的确定性释放；生产环境由 <see cref="EnsureEnvironment"/> 创建，恒为 null。
            /// </summary>
            public Action<StudioRawRunOutputs> RawOutputsCapturedObserver { get; set; }
        }
    }
}
