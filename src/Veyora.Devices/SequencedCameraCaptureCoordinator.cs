using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;

namespace Veyora.Devices
{
    /// <summary>
    /// 相机采集核心状态机：原子抢占单请求槽位、跨请求旧帧序号隔离、深拷贝原生缓冲。
    /// 海康与 Basler 设备共用本状态机，彻底避免超时后迟到帧污染下一次采集。
    /// </summary>
    public sealed class SequencedCameraCaptureCoordinator : IDisposable
    {
        private readonly string _cameraId;
        private readonly Func<bool> _isConnected;
        private readonly Func<CameraTriggerMode> _getTriggerMode;
        private readonly Func<CameraTriggerMode, CancellationToken, Task<OperationResult>> _setTriggerModeAsync;
        private readonly Func<CancellationToken, Task<OperationResult>> _triggerSoftwareAsync;
        private readonly IClock _clock;
        private readonly IVeyoraLogger _logger;

        // _slotGate 保护 _pending 槽位与 _disposed 标志的状态跃迁，彻底消除 Dispose 与 CaptureFrameAsync 的 TOCTOU。
        // SDK 回调 OnDriverFrame 不取该锁，仅无锁读取 _pending，避免在原生回调线程阻塞或重入死锁。
        private readonly object _slotGate = new object();

        private PendingCapture _pending;
        private long _nextRequestId;
        private long _lastSeenDriverSeq;
        private int _disposed;

        /// <summary>
        /// 初始化采集状态机。
        /// </summary>
        /// <param name="cameraId">相机标识，写入帧元数据。</param>
        /// <param name="isConnected">查询底层设备是否已连接。</param>
        /// <param name="getTriggerMode">查询当前触发模式。</param>
        /// <param name="setTriggerModeAsync">切换触发模式（用于临时切软触发及恢复前态）。</param>
        /// <param name="triggerSoftwareAsync">下发一次软触发。</param>
        /// <param name="clock">可注入时钟；为 null 时使用系统时钟。</param>
        /// <param name="logger">可注入日志器；为 null 时静默。</param>
        public SequencedCameraCaptureCoordinator(
            string cameraId,
            Func<bool> isConnected,
            Func<CameraTriggerMode> getTriggerMode,
            Func<CameraTriggerMode, CancellationToken, Task<OperationResult>> setTriggerModeAsync,
            Func<CancellationToken, Task<OperationResult>> triggerSoftwareAsync,
            IClock clock = null,
            IVeyoraLogger logger = null)
        {
            if (string.IsNullOrWhiteSpace(cameraId))
            {
                throw new ArgumentException("相机标识不能为空。", nameof(cameraId));
            }

            _cameraId = cameraId;
            _isConnected = isConnected ?? throw new ArgumentNullException(nameof(isConnected));
            _getTriggerMode = getTriggerMode ?? throw new ArgumentNullException(nameof(getTriggerMode));
            _setTriggerModeAsync = setTriggerModeAsync ?? throw new ArgumentNullException(nameof(setTriggerModeAsync));
            _triggerSoftwareAsync = triggerSoftwareAsync ?? throw new ArgumentNullException(nameof(triggerSoftwareAsync));
            _clock = clock ?? SystemClock.Instance;
            _logger = logger ?? NullVeyoraLogger.Instance;
        }

        /// <summary>
        /// 当前是否存在未完成的采集请求。
        /// </summary>
        public bool HasPendingRequest => Volatile.Read(ref _pending) != null;

        /// <summary>
        /// 当前已观察到的最大驱动帧序号。
        /// </summary>
        public long LastSeenDriverSeq => Volatile.Read(ref _lastSeenDriverSeq);

        /// <summary>
        /// 异步采集一帧。并发重叠立即返回 CAM_BUSY 且不重发软触发；
        /// 超时/取消后自动恢复触发模式前态并清理请求槽位，后续请求可正常恢复。
        /// </summary>
        public async Task<OperationResult<CapturedFrame>> CaptureFrameAsync(int timeoutMs, CancellationToken ct)
        {
            if (IsDisposed())
            {
                return DisposedResult();
            }

            if (timeoutMs <= 0)
            {
                return OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.ValidationError,
                    CameraErrorCodes.InvalidTimeout,
                    "采集超时必须大于 0 毫秒");
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult<CapturedFrame>.Canceled("采集已取消");
            }

            bool connected;
            try
            {
                connected = _isConnected();
            }
            catch (Exception ex)
            {
                _logger.Log(VeyoraLogLevel.Error, "查询相机连接状态异常", ex);
                return OperationResult<CapturedFrame>.FromException(ex, "查询相机连接状态", OperationFailureKind.DeviceFault);
            }

            if (!connected)
            {
                return OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.NotConnected,
                    "相机未连接，拒绝采集");
            }

            long requestId = Interlocked.Increment(ref _nextRequestId);
            long minDriverFrameSeq = Volatile.Read(ref _lastSeenDriverSeq);
            // RunContinuationsAsynchronously：避免在 SDK 回调线程上内联执行恢复触发模式等后续逻辑导致重入死锁。
            PendingCapture current = new PendingCapture(
                requestId,
                minDriverFrameSeq,
                new TaskCompletionSource<OperationResult<CapturedFrame>>(TaskCreationOptions.RunContinuationsAsynchronously));

            // 槽位抢占与释放已释放检查在同一临界区内完成：Dispose 之后绝不可能再登记新请求。
            lock (_slotGate)
            {
                if (IsDisposed())
                {
                    return DisposedResult();
                }

                if (_pending != null)
                {
                    return OperationResult<CapturedFrame>.Fail(
                        OperationFailureKind.DeviceFault,
                        CameraErrorCodes.Busy,
                        "存在未完成的采集请求，拒绝并发采集");
                }

                Volatile.Write(ref _pending, current);
            }

            bool switchedToSoftware = false;
            CameraTriggerMode previousMode = CameraTriggerMode.Software;
            try
            {
                using (CancellationTokenSource timeoutCts = new CancellationTokenSource())
                using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
                {
                    timeoutCts.CancelAfter(timeoutMs);
                    using (linkedCts.Token.Register(() => current.Completion.TrySetCanceled()))
                    {
                        CameraTriggerMode activeMode;
                        try
                        {
                            activeMode = _getTriggerMode();
                        }
                        catch (Exception ex)
                        {
                            _logger.Log(VeyoraLogLevel.Error, "查询相机触发模式异常", ex);
                            return OperationResult<CapturedFrame>.FromException(ex, "查询触发模式", OperationFailureKind.DeviceFault);
                        }

                        if (activeMode != CameraTriggerMode.Software)
                        {
                            previousMode = activeMode;
                            OperationResult switchResult;
                            try
                            {
                                Task<OperationResult> switchTask;
                                lock (_slotGate)
                                {
                                    if (IsDisposed())
                                    {
                                        return DisposedResult();
                                    }

                                    // 在锁内发起切换，保证与 Dispose 的先后顺序确定。
                                    switchTask = _setTriggerModeAsync(CameraTriggerMode.Software, linkedCts.Token);
                                }

                                switchResult = switchTask == null
                                    ? null
                                    : await switchTask.ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                return BuildCanceledOrTimeout(ct, timeoutMs);
                            }

                            if (switchResult == null || !switchResult.IsSuccess)
                            {
                                return MapFailure(
                                    switchResult,
                                    ct,
                                    timeoutCts.IsCancellationRequested,
                                    timeoutMs,
                                    CameraErrorCodes.TriggerModeFailed,
                                    "切换软触发失败");
                            }

                            switchedToSoftware = true;
                        }

                        OperationResult triggerResult;
                        try
                        {
                            Task<OperationResult> triggerTask;
                            lock (_slotGate)
                            {
                                if (IsDisposed())
                                {
                                    return DisposedResult();
                                }

                                // 在锁内发起软触发，保证 Dispose 之后不再下发新的触发指令。
                                triggerTask = _triggerSoftwareAsync(linkedCts.Token);
                            }

                            triggerResult = triggerTask == null
                                ? null
                                : await triggerTask.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return BuildCanceledOrTimeout(ct, timeoutMs);
                        }

                        if (triggerResult == null || !triggerResult.IsSuccess)
                        {
                            return MapFailure(
                                triggerResult,
                                ct,
                                timeoutCts.IsCancellationRequested,
                                timeoutMs,
                                CameraErrorCodes.TriggerFailed,
                                "下发软触发失败");
                        }

                        try
                        {
                            return await current.Completion.Task.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return BuildCanceledOrTimeout(ct, timeoutMs);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return BuildCanceledOrTimeout(ct, timeoutMs);
            }
            catch (Exception ex)
            {
                _logger.Log(VeyoraLogLevel.Error, "相机采集执行异常", ex);
                return OperationResult<CapturedFrame>.FromException(ex, "相机采集", OperationFailureKind.DeviceFault);
            }
            finally
            {
                if (!current.Completion.Task.IsCompleted)
                {
                    // 异常路径兜底：确保不会遗留永远未完成的请求。
                    current.Completion.TrySetCanceled();
                }

                // 必须先恢复触发模式前态，再释放请求槽位；否则下一请求可能在相机仍处于软触发时抢占槽位。
                if (switchedToSoftware)
                {
                    await RestoreTriggerModeAsync(previousMode).ConfigureAwait(false);
                }

                lock (_slotGate)
                {
                    if (ReferenceEquals(_pending, current))
                    {
                        Volatile.Write(ref _pending, null);
                    }
                }
            }
        }

        /// <summary>
        /// 驱动帧回调入口（线程安全，可能运行在 SDK 原生线程）。
        /// 空闲迟到帧与旧序号迟到帧一律丢弃；接受帧时立即深拷贝原生缓冲，避免悬空指针。
        /// </summary>
        public void OnDriverFrame(RawCameraFrame frame)
        {
            if (frame == null)
            {
                _logger.Log(VeyoraLogLevel.Warn, "收到空原始帧回调，已忽略");
                return;
            }

            long driverFrameSeq = frame.DriverFrameSeq;
            if (driverFrameSeq > 0)
            {
                UpdateLastSeenSequence(driverFrameSeq);
            }

            PendingCapture pending = Volatile.Read(ref _pending);
            if (pending == null)
            {
                _logger.Log(
                    VeyoraLogLevel.Debug,
                    "丢弃空闲迟到帧: camera=" + _cameraId + ", driverFrameSeq=" + driverFrameSeq);
                return;
            }

            if (driverFrameSeq > 0 && driverFrameSeq <= pending.MinDriverFrameSeq)
            {
                _logger.Log(
                    VeyoraLogLevel.Warn,
                    "丢弃旧序号迟到帧: camera=" + _cameraId
                    + ", driverFrameSeq=" + driverFrameSeq
                    + ", minDriverFrameSeq=" + pending.MinDriverFrameSeq
                    + ", requestId=" + pending.RequestId);
                return;
            }

            if (pending.Completion.Task.IsCompleted)
            {
                // 请求已超时/取消/释放但 finally 尚未清理槽位，不得把迟到帧写回已完成请求或缓存。
                _logger.Log(
                    VeyoraLogLevel.Debug,
                    "请求已完成，丢弃迟到帧: camera=" + _cameraId + ", driverFrameSeq=" + driverFrameSeq);
                return;
            }

            if (frame.WidthPx <= 0 || frame.HeightPx <= 0)
            {
                pending.Completion.TrySetResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.InvalidDimensions,
                    "相机帧尺寸无效: " + frame.WidthPx + "x" + frame.HeightPx));
                return;
            }

            if (frame.PixelFormat != PixelFormatKind.Mono8 && frame.PixelFormat != PixelFormatKind.Rgb24)
            {
                pending.Completion.TrySetResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.UnsupportedPixelFormat,
                    "相机帧像素格式不受支持: " + frame.PixelFormat));
                return;
            }

            if (frame.DataPointer == IntPtr.Zero || frame.DataLength <= 0)
            {
                pending.Completion.TrySetResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.EmptyBuffer,
                    "相机帧缓冲区为空"));
                return;
            }

            long expectedLength = frame.PixelFormat == PixelFormatKind.Rgb24
                ? (long)frame.WidthPx * frame.HeightPx * 3L
                : (long)frame.WidthPx * frame.HeightPx;
            if (frame.DataLength < expectedLength)
            {
                pending.Completion.TrySetResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.BufferTooSmall,
                    "相机帧缓冲区长度不足: actual=" + frame.DataLength + ", expected=" + expectedLength));
                return;
            }

            try
            {
                byte[] copied = new byte[frame.DataLength];
                Marshal.Copy(frame.DataPointer, copied, 0, frame.DataLength);

                DateTimeOffset capturedAtUtc = frame.CapturedAtUtc == default(DateTimeOffset)
                    ? _clock.UtcNow
                    : frame.CapturedAtUtc;
                CapturedFrameInfo metadata = new CapturedFrameInfo(
                    _cameraId,
                    driverFrameSeq,
                    frame.WidthPx,
                    frame.HeightPx,
                    capturedAtUtc);
                CapturedFrame capturedFrame = new CapturedFrame(metadata, frame.PixelFormat, copied, null);
                pending.Completion.TrySetResult(OperationResult<CapturedFrame>.Ok(capturedFrame));
            }
            catch (Exception ex)
            {
                _logger.Log(VeyoraLogLevel.Error, "深拷贝相机原始帧失败", ex);
                pending.Completion.TrySetResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.FrameCopyFailed,
                    "深拷贝相机原始帧失败: " + ex.Message));
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            PendingCapture pending;
            lock (_slotGate)
            {
                if (_disposed != 0)
                {
                    return;
                }

                Volatile.Write(ref _disposed, 1);
                pending = _pending;
                Volatile.Write(ref _pending, null);
            }

            if (pending != null)
            {
                pending.Completion.TrySetResult(DisposedResult());
            }
        }

        private bool IsDisposed()
        {
            return Volatile.Read(ref _disposed) != 0;
        }

        private static OperationResult<CapturedFrame> DisposedResult()
        {
            return OperationResult<CapturedFrame>.Fail(
                OperationFailureKind.DeviceFault,
                CameraErrorCodes.Disposed,
                "相机设备已释放");
        }

        private OperationResult<CapturedFrame> BuildCanceledOrTimeout(CancellationToken externalCt, int timeoutMs)
        {
            // 仅外部 CancellationToken 取消才归类为用户取消；内部 timeoutMs 到期必须归类为设备超时故障。
            if (externalCt.IsCancellationRequested)
            {
                return OperationResult<CapturedFrame>.Canceled("采集已取消");
            }

            return OperationResult<CapturedFrame>.Fail(
                OperationFailureKind.DeviceFault,
                CameraErrorCodes.Timeout,
                "采集超时（" + timeoutMs + " ms），已恢复触发模式并清理请求槽位");
        }

        private static OperationResult<CapturedFrame> MapFailure(
            OperationResult source,
            CancellationToken externalCt,
            bool timeoutTriggered,
            int timeoutMs,
            string fallbackErrorCode,
            string fallbackMessage)
        {
            if (source == null)
            {
                return OperationResult<CapturedFrame>.Fail(OperationFailureKind.DeviceFault, fallbackErrorCode, fallbackMessage);
            }

            if (source.FailureKind == OperationFailureKind.UserCanceled)
            {
                if (externalCt.IsCancellationRequested)
                {
                    return OperationResult<CapturedFrame>.Canceled(source.Message);
                }

                if (timeoutTriggered)
                {
                    // 传输层观察到 linkedCts 内部超时取消时可能返回 Canceled，绝不能误报为用户取消。
                    return OperationResult<CapturedFrame>.Fail(
                        OperationFailureKind.DeviceFault,
                        CameraErrorCodes.Timeout,
                        "采集超时（" + timeoutMs + " ms）");
                }

                string canceledMessage = string.IsNullOrWhiteSpace(source.Message) ? fallbackMessage : source.Message;
                return OperationResult<CapturedFrame>.Fail(OperationFailureKind.DeviceFault, fallbackErrorCode, canceledMessage);
            }

            OperationFailureKind failureKind = source.FailureKind == OperationFailureKind.None
                ? OperationFailureKind.DeviceFault
                : source.FailureKind;
            string errorCode = string.IsNullOrWhiteSpace(source.ErrorCode) ? fallbackErrorCode : source.ErrorCode;
            string message = string.IsNullOrWhiteSpace(source.Message) ? fallbackMessage : source.Message;
            return OperationResult<CapturedFrame>.Fail(failureKind, errorCode, message);
        }

        private async Task RestoreTriggerModeAsync(CameraTriggerMode previousMode)
        {
            try
            {
                if (IsDisposed())
                {
                    _logger.Log(VeyoraLogLevel.Debug, "相机已释放，跳过恢复触发模式: " + previousMode);
                    return;
                }

                if (!_isConnected())
                {
                    _logger.Log(VeyoraLogLevel.Warn, "相机已断开，跳过恢复触发模式: " + previousMode);
                    return;
                }

                // 恢复前态独立于用户取消令牌：采集已超时或取消也必须把相机带回原触发模式。
                OperationResult restoreResult = await _setTriggerModeAsync(previousMode, CancellationToken.None).ConfigureAwait(false);
                if (restoreResult == null || !restoreResult.IsSuccess)
                {
                    _logger.Log(
                        VeyoraLogLevel.Error,
                        "恢复相机触发模式失败: previousMode=" + previousMode
                        + ", errorCode=" + (restoreResult == null ? "<null>" : restoreResult.ErrorCode)
                        + ", message=" + (restoreResult == null ? "<null>" : restoreResult.Message));
                }
            }
            catch (Exception ex)
            {
                _logger.Log(VeyoraLogLevel.Error, "恢复相机触发模式异常: previousMode=" + previousMode, ex);
            }
        }

        private void UpdateLastSeenSequence(long driverFrameSeq)
        {
            while (true)
            {
                long current = Volatile.Read(ref _lastSeenDriverSeq);
                if (current >= driverFrameSeq)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _lastSeenDriverSeq, driverFrameSeq, current) == current)
                {
                    return;
                }
            }
        }

        private sealed class PendingCapture
        {
            public PendingCapture(long requestId, long minDriverFrameSeq, TaskCompletionSource<OperationResult<CapturedFrame>> completion)
            {
                RequestId = requestId;
                MinDriverFrameSeq = minDriverFrameSeq;
                Completion = completion;
            }

            public long RequestId { get; }

            public long MinDriverFrameSeq { get; }

            public TaskCompletionSource<OperationResult<CapturedFrame>> Completion { get; }
        }
    }
}
