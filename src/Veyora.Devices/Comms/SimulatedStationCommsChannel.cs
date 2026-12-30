using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;

namespace Veyora.Devices.Comms
{
    /// <summary>
    /// 模拟工站通信通道：支持预设应答队列、延迟、断线、读回篡改注入与可取消等待，不依赖真实网络或串口。
    /// </summary>
    public sealed class SimulatedStationCommsChannel : IStationCommsChannel
    {
        private readonly CommsChannelConfig _config;
        private readonly IVeyoraLogger _logger;
        private readonly object _gate = new object();
        private readonly Queue<string> _responses = new Queue<string>();
        private readonly List<string> _sentPayloads = new List<string>();

        private int _connectionState = (int)DeviceConnectionState.Disconnected;
        private int _responseDelayMs;
        private string _readbackTamperText;
        private int _disposed;

        /// <summary>
        /// 初始化模拟通信通道。
        /// </summary>
        public SimulatedStationCommsChannel(
            CommsChannelConfig config,
            IVeyoraLogger logger = null,
            IClock clock = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? NullVeyoraLogger.Instance;
        }

        /// <inheritdoc />
        public string ChannelName => _config.ChannelName;

        /// <inheritdoc />
        public StationCommsRole Role => _config.Role;

        /// <inheritdoc />
        public DeviceConnectionState ConnectionState => (DeviceConnectionState)Volatile.Read(ref _connectionState);

        /// <summary>
        /// 模拟应答/读回的延迟毫秒数；0 表示立即返回。
        /// </summary>
        public int ResponseDelayMs
        {
            get { return Volatile.Read(ref _responseDelayMs); }
            set
            {
                if (value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "模拟应答延迟不能为负数。");
                }

                Volatile.Write(ref _responseDelayMs, value);
            }
        }

        /// <summary>
        /// 读回篡改注入文本；非 null 时写后读回返回该文本而非原样回显。
        /// </summary>
        public string ReadbackTamperText
        {
            get { return Volatile.Read(ref _readbackTamperText); }
            set { Volatile.Write(ref _readbackTamperText, value); }
        }

        /// <summary>
        /// 当前待消费的预设应答条数。
        /// </summary>
        public int PendingResponseCount
        {
            get
            {
                lock (_gate)
                {
                    return _responses.Count;
                }
            }
        }

        /// <summary>
        /// 已记录的成功发送报文快照。
        /// </summary>
        public IReadOnlyList<string> SentPayloads
        {
            get
            {
                lock (_gate)
                {
                    return _sentPayloads.ToArray();
                }
            }
        }

        /// <summary>
        /// 入队一条预设应答。
        /// </summary>
        public void EnqueueResponse(string line)
        {
            if (line == null)
            {
                throw new ArgumentNullException(nameof(line));
            }

            lock (_gate)
            {
                _responses.Enqueue(line);
            }
        }

        /// <summary>
        /// 批量入队预设应答。
        /// </summary>
        public void EnqueueResponses(IEnumerable<string> lines)
        {
            if (lines == null)
            {
                throw new ArgumentNullException(nameof(lines));
            }

            lock (_gate)
            {
                foreach (string line in lines)
                {
                    if (line == null)
                    {
                        throw new ArgumentException("预设应答集合不得包含 null 元素。", nameof(lines));
                    }

                    _responses.Enqueue(line);
                }
            }
        }

        /// <summary>
        /// 注入断线：连接状态变为断开，后续读写返回设备故障。
        /// </summary>
        public void SimulateDisconnect()
        {
            Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Disconnected);
        }

        /// <inheritdoc />
        public Task<OperationResult> ConnectAsync(CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.DeviceFault, CommsErrorCodes.Disposed, "通信通道已释放"));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("连接模拟通道已取消"));
            }

            Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Connected);
            return Task.FromResult(OperationResult.Ok("模拟通信通道已连接"));
        }

        /// <inheritdoc />
        public Task<OperationResult> DisconnectAsync(CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.DeviceFault, CommsErrorCodes.Disposed, "通信通道已释放"));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("断开模拟通道已取消"));
            }

            Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Disconnected);
            return Task.FromResult(OperationResult.Ok("模拟通信通道已断开"));
        }

        /// <inheritdoc />
        public Task<OperationResult> SendAsync(string payload, CancellationToken ct)
        {
            OperationResult readyFailure = CheckReady(true);
            if (readyFailure != null)
            {
                return Task.FromResult(readyFailure);
            }

            OperationResult payloadFailure = CommsValidation.ValidatePayload(payload);
            if (payloadFailure != null)
            {
                return Task.FromResult(payloadFailure);
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("发送已取消"));
            }

            RecordSent(payload);
            return Task.FromResult(OperationResult.Ok("模拟发送成功"));
        }

        /// <inheritdoc />
        public async Task<OperationResult<string>> ReceiveLineAsync(int timeoutMs, CancellationToken ct)
        {
            OperationResult readyFailure = CheckReady(false);
            if (readyFailure != null)
            {
                return CommsValidation.ToFailure<string>(readyFailure);
            }

            OperationResult timeoutFailure = CommsValidation.ValidateTimeout(timeoutMs);
            if (timeoutFailure != null)
            {
                return CommsValidation.ToFailure<string>(timeoutFailure);
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult<string>.Canceled("接收已取消");
            }

            return await ReceiveCoreAsync(timeoutMs, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<OperationResult<string>> RequestResponseAsync(string payload, int timeoutMs, CancellationToken ct)
        {
            OperationResult readyFailure = CheckReady(true);
            if (readyFailure != null)
            {
                return CommsValidation.ToFailure<string>(readyFailure);
            }

            OperationResult timeoutFailure = CommsValidation.ValidateTimeout(timeoutMs);
            if (timeoutFailure != null)
            {
                return CommsValidation.ToFailure<string>(timeoutFailure);
            }

            OperationResult payloadFailure = CommsValidation.ValidatePayload(payload);
            if (payloadFailure != null)
            {
                return CommsValidation.ToFailure<string>(payloadFailure);
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult<string>.Canceled("请求应答已取消");
            }

            RecordSent(payload);
            return await ReceiveCoreAsync(timeoutMs, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<OperationResult> WriteVerifiedAsync(
            string payload,
            Func<string, bool> verifyReadback,
            int timeoutMs,
            CancellationToken ct)
        {
            OperationResult readyFailure = CheckReady(true);
            if (readyFailure != null)
            {
                return readyFailure;
            }

            OperationResult timeoutFailure = CommsValidation.ValidateTimeout(timeoutMs);
            if (timeoutFailure != null)
            {
                return timeoutFailure;
            }

            OperationResult payloadFailure = CommsValidation.ValidatePayload(payload);
            if (payloadFailure != null)
            {
                return payloadFailure;
            }

            if (verifyReadback == null)
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    CommsErrorCodes.InvalidArgument,
                    "读回校验委托不能为空");
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("写后读回校验已取消");
            }

            RecordSent(payload);
            WaitOutcome waitOutcome = await WaitResponseDelayAsync(ResponseDelayMs, timeoutMs, ct).ConfigureAwait(false);
            if (waitOutcome == WaitOutcome.Canceled)
            {
                return OperationResult.Canceled("写后读回校验已取消");
            }

            if (waitOutcome == WaitOutcome.TimedOut)
            {
                return OperationResult.Fail(
                    OperationFailureKind.DeviceFault,
                    CommsErrorCodes.Timeout,
                    "写后读回等待超时（" + timeoutMs + " ms）");
            }

            string tamperText = ReadbackTamperText;
            string readback = tamperText ?? payload;
            bool verified;
            try
            {
                verified = verifyReadback(readback);
            }
            catch (Exception ex)
            {
                _logger.Log(VeyoraLogLevel.Error, "读回校验回调异常: channel=" + ChannelName, ex);
                return OperationResult.Fail(
                    OperationFailureKind.DeviceFault,
                    CommsErrorCodes.ReadbackVerifyFailed,
                    "读回校验回调异常: " + ex.Message);
            }

            if (!verified)
            {
                _logger.Log(
                    VeyoraLogLevel.Warn,
                    "写后读回校验不一致，拒绝自动重发: channel=" + ChannelName + ", payload=" + payload + ", readback=" + readback);
                return OperationResult.Fail(
                    OperationFailureKind.DeviceFault,
                    CommsErrorCodes.ReadbackMismatch,
                    "写后读回校验不一致，拒绝自动重发: payload=" + payload + ", readback=" + readback);
            }

            return OperationResult.Ok("写后读回校验通过");
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Disconnected);
        }

        private OperationResult CheckReady(bool requireWrite)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return OperationResult.Fail(OperationFailureKind.DeviceFault, CommsErrorCodes.Disposed, "通信通道已释放");
            }

            if (Volatile.Read(ref _connectionState) != (int)DeviceConnectionState.Connected)
            {
                return OperationResult.Fail(OperationFailureKind.DeviceFault, CommsErrorCodes.NotConnected, "通信通道未连接");
            }

            if (requireWrite && !_config.IsWriteEnabled)
            {
                return OperationResult.Fail(
                    OperationFailureKind.DeviceFault,
                    CommsErrorCodes.WriteDisabled,
                    "写使能未开启，拒绝写入: channel=" + _config.ChannelName);
            }

            return null;
        }

        private async Task<OperationResult<string>> ReceiveCoreAsync(int timeoutMs, CancellationToken ct)
        {
            string line;
            bool hasResponse;
            lock (_gate)
            {
                hasResponse = _responses.Count > 0;
                line = hasResponse ? _responses.Dequeue() : null;
            }

            if (!hasResponse)
            {
                try
                {
                    await Task.Delay(timeoutMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return OperationResult<string>.Canceled("接收已取消");
                }

                return OperationResult<string>.Fail(
                    OperationFailureKind.DeviceFault,
                    CommsErrorCodes.Timeout,
                    "等待模拟应答超时（" + timeoutMs + " ms）");
            }

            WaitOutcome waitOutcome = await WaitResponseDelayAsync(ResponseDelayMs, timeoutMs, ct).ConfigureAwait(false);
            if (waitOutcome == WaitOutcome.Canceled)
            {
                return OperationResult<string>.Canceled("接收已取消");
            }

            if (waitOutcome == WaitOutcome.TimedOut)
            {
                return OperationResult<string>.Fail(
                    OperationFailureKind.DeviceFault,
                    CommsErrorCodes.Timeout,
                    "等待模拟应答超时（" + timeoutMs + " ms）");
            }

            return OperationResult<string>.Ok(line);
        }

        private static async Task<WaitOutcome> WaitResponseDelayAsync(int delayMs, int timeoutMs, CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return WaitOutcome.Canceled;
            }

            if (delayMs <= 0)
            {
                return WaitOutcome.Completed;
            }

            using (CancellationTokenSource timeoutCts = new CancellationTokenSource())
            using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
            {
                timeoutCts.CancelAfter(timeoutMs);
                try
                {
                    await Task.Delay(delayMs, linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested)
                    {
                        return WaitOutcome.Canceled;
                    }

                    return WaitOutcome.TimedOut;
                }

                return WaitOutcome.Completed;
            }
        }

        private void RecordSent(string payload)
        {
            lock (_gate)
            {
                _sentPayloads.Add(payload);
            }
        }

        private enum WaitOutcome
        {
            Completed = 0,
            TimedOut = 1,
            Canceled = 2
        }
    }
}
