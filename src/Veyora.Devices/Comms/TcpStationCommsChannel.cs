using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;

namespace Veyora.Devices.Comms
{
    /// <summary>
    /// 基于原生 TcpClient 与 NetworkStream 的工站通信通道：异步可取消按行收发、写使能门限、写后读回校验且不自动重发。
    /// 取消或读超时会中止当前底层读并断开连接，避免半读帧或迟到应答污染后续请求。
    /// </summary>
    public sealed class TcpStationCommsChannel : IStationCommsChannel
    {
        /// <summary>
        /// 默认接收缓冲上限（字节）：未遇到换行符的累积缓冲超过该上限即断开并返回设备故障。
        /// </summary>
        public const int DefaultMaxReceiveBufferBytes = 64 * 1024;

        private const int ReadChunkSize = 1024;

        private readonly CommsChannelConfig _config;
        private readonly string _host;
        private readonly int _port;
        private readonly IVeyoraLogger _logger;
        private readonly SemaphoreSlim _ioGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _connectGate = new SemaphoreSlim(1, 1);
        private readonly object _stateGate = new object();
        private readonly object _bufferGate = new object();
        private readonly List<byte> _receiveBuffer = new List<byte>();

        private TcpClient _client;
        private NetworkStream _stream;
        private TcpClient _connectingClient;
        private int _maxReceiveBufferBytes = DefaultMaxReceiveBufferBytes;
        private int _connectionState = (int)DeviceConnectionState.Disconnected;
        private int _disposed;

        /// <summary>
        /// 初始化 TCP 通信通道；端点为 "host:port"。
        /// </summary>
        public TcpStationCommsChannel(
            CommsChannelConfig config,
            IVeyoraLogger logger = null,
            IClock clock = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _logger = logger ?? NullVeyoraLogger.Instance;

            int colon = config.Endpoint.LastIndexOf(':');
            if (colon <= 0 || colon == config.Endpoint.Length - 1)
            {
                throw new ArgumentException("TCP 端点必须为 host:port 格式: " + config.Endpoint, nameof(config));
            }

            string host = config.Endpoint.Substring(0, colon).Trim();
            string portText = config.Endpoint.Substring(colon + 1).Trim();
            int port;
            if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
            {
                throw new ArgumentException("TCP 端点端口无效: " + config.Endpoint, nameof(config));
            }

            if (host.Length >= 2 && host[0] == '[' && host[host.Length - 1] == ']')
            {
                host = host.Substring(1, host.Length - 2);
            }

            if (string.IsNullOrWhiteSpace(host))
            {
                throw new ArgumentException("TCP 端点主机不能为空: " + config.Endpoint, nameof(config));
            }

            _host = host;
            _port = port;
        }

        /// <inheritdoc />
        public string ChannelName => _config.ChannelName;

        /// <inheritdoc />
        public StationCommsRole Role => _config.Role;

        /// <inheritdoc />
        public DeviceConnectionState ConnectionState => (DeviceConnectionState)Volatile.Read(ref _connectionState);

        /// <summary>
        /// 当前写使能状态。
        /// </summary>
        public bool IsWriteEnabled => _config.IsWriteEnabled;

        /// <summary>
        /// 接收缓冲上限（字节），默认 <see cref="DefaultMaxReceiveBufferBytes"/>；超过上限时显式断开并返回设备故障。
        /// </summary>
        public int MaxReceiveBufferBytes
        {
            get { return Volatile.Read(ref _maxReceiveBufferBytes); }
            set
            {
                if (value <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "接收缓冲上限必须大于 0 字节。");
                }

                Volatile.Write(ref _maxReceiveBufferBytes, value);
            }
        }

        /// <inheritdoc />
        public async Task<OperationResult> ConnectAsync(CancellationToken ct)
        {
            if (IsDisposed())
            {
                return DisposedResult();
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("连接已取消");
            }

            // 与并发 ConnectAsync / DisconnectAsync 串行化，避免重复建连覆盖 _client 泄漏旧 TcpClient。
            if (!await WaitGateAsync(_connectGate, ct).ConfigureAwait(false))
            {
                return OperationResult.Canceled("连接已取消");
            }

            try
            {
                if (IsDisposed())
                {
                    return DisposedResult();
                }

                lock (_stateGate)
                {
                    if (_client != null && _client.Connected && ConnectionState == DeviceConnectionState.Connected)
                    {
                        return OperationResult.Ok("TCP 通道已连接");
                    }
                }

                AbortActiveConnection();
                return await ConnectCoreAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _connectGate.Release();
            }
        }

        /// <inheritdoc />
        public async Task<OperationResult> DisconnectAsync(CancellationToken ct)
        {
            if (IsDisposed())
            {
                return DisposedResult();
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("断开已取消");
            }

            if (!await WaitGateAsync(_connectGate, ct).ConfigureAwait(false))
            {
                return OperationResult.Canceled("断开已取消");
            }

            try
            {
                if (IsDisposed())
                {
                    return DisposedResult();
                }

                AbortActiveConnection();
                return OperationResult.Ok("TCP 通道已断开");
            }
            finally
            {
                _connectGate.Release();
            }
        }

        /// <inheritdoc />
        public async Task<OperationResult> SendAsync(string payload, CancellationToken ct)
        {
            OperationResult readyFailure = CheckReady(true);
            if (readyFailure != null)
            {
                return readyFailure;
            }

            OperationResult payloadFailure = CommsValidation.ValidatePayload(payload);
            if (payloadFailure != null)
            {
                return payloadFailure;
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("发送已取消");
            }

            if (!await WaitGateAsync(_ioGate, ct).ConfigureAwait(false))
            {
                return OperationResult.Canceled("发送已取消");
            }

            try
            {
                return await WriteLineAsync(payload, _config.ReadWriteTimeoutMs, ct).ConfigureAwait(false);
            }
            finally
            {
                _ioGate.Release();
            }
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

            if (!await WaitGateAsync(_ioGate, ct).ConfigureAwait(false))
            {
                return OperationResult<string>.Canceled("接收已取消");
            }

            try
            {
                return await ReadLineAsync(timeoutMs, ct).ConfigureAwait(false);
            }
            finally
            {
                _ioGate.Release();
            }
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

            if (!await WaitGateAsync(_ioGate, ct).ConfigureAwait(false))
            {
                return OperationResult<string>.Canceled("请求应答已取消");
            }

            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                OperationResult writeResult = await WriteLineAsync(payload, timeoutMs, ct).ConfigureAwait(false);
                if (!writeResult.IsSuccess)
                {
                    return CommsValidation.ToFailure<string>(writeResult);
                }

                int remainingMs = RemainingTimeoutMs(timeoutMs, stopwatch);
                if (remainingMs <= 0)
                {
                    // 写入后已无剩余时间读取应答：必须断开底层连接，防止迟到应答留在流里污染下一请求。
                    AbortActiveConnection();
                    return OperationResult<string>.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.Timeout,
                        "请求应答超时（" + timeoutMs + " ms），连接已断开");
                }

                return await ReadLineAsync(remainingMs, ct).ConfigureAwait(false);
            }
            finally
            {
                _ioGate.Release();
            }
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

            if (!await WaitGateAsync(_ioGate, ct).ConfigureAwait(false))
            {
                return OperationResult.Canceled("写后读回校验已取消");
            }

            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                OperationResult writeResult = await WriteLineAsync(payload, timeoutMs, ct).ConfigureAwait(false);
                if (!writeResult.IsSuccess)
                {
                    return writeResult;
                }

                int remainingMs = RemainingTimeoutMs(timeoutMs, stopwatch);
                if (remainingMs <= 0)
                {
                    // 写入后已无剩余时间读回：必须断开底层连接，防止迟到读回留在流里污染下一请求。
                    AbortActiveConnection();
                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.Timeout,
                        "写后读回超时（" + timeoutMs + " ms），连接已断开");
                }

                OperationResult<string> readResult = await ReadLineAsync(remainingMs, ct).ConfigureAwait(false);
                if (!readResult.IsSuccess)
                {
                    return CommsValidation.ToFailure<string>(readResult);
                }

                string readback = readResult.Value;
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
            finally
            {
                _ioGate.Release();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            // 与 ConnectCoreAsync 的登记临界区互斥：Dispose 同时接管已连接客户端与在建客户端，避免泄漏。
            TcpClient activeClient;
            NetworkStream activeStream;
            TcpClient connectingClient;
            lock (_stateGate)
            {
                activeClient = _client;
                activeStream = _stream;
                connectingClient = _connectingClient;
                _client = null;
                _stream = null;
                _connectingClient = null;
            }

            Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Disconnected);
            lock (_bufferGate)
            {
                _receiveBuffer.Clear();
            }

            CleanupConnection(activeStream, activeClient);
            if (connectingClient != null && !ReferenceEquals(connectingClient, activeClient))
            {
                CleanupConnection(null, connectingClient);
            }
        }

        private async Task<OperationResult> ConnectCoreAsync(CancellationToken ct)
        {
            TcpClient client = null;
            NetworkStream stream = null;
            bool transferred = false;
            try
            {
                client = new TcpClient();
                client.NoDelay = true;
                lock (_stateGate)
                {
                    if (IsDisposed())
                    {
                        return DisposedResult();
                    }

                    _connectingClient = client;
                }

                Task connectTask;
                try
                {
                    connectTask = client.ConnectAsync(_host, _port);
                }
                catch (Exception ex) when (IsTransportException(ex))
                {
                    // net48 下 ConnectAsync 可能同步抛出 SocketException/ObjectDisposedException。
                    if (IsDisposed())
                    {
                        return DisposedResult();
                    }

                    if (ct.IsCancellationRequested)
                    {
                        return OperationResult.Canceled("连接已取消");
                    }

                    _logger.Log(VeyoraLogLevel.Warn, "TCP 发起连接同步失败: channel=" + ChannelName + ", endpoint=" + _config.Endpoint, ex);
                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.ConnectFailed,
                        "TCP 连接失败: " + _config.Endpoint + " (" + ex.Message + ")");
                }

                if (connectTask == null)
                {
                    if (IsDisposed())
                    {
                        return DisposedResult();
                    }

                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.ConnectFailed,
                        "TCP 连接未返回任务: " + _config.Endpoint);
                }

                bool connectedInTime = false;
                using (CancellationTokenSource timeoutCts = new CancellationTokenSource())
                using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
                {
                    timeoutCts.CancelAfter(_config.ConnectTimeoutMs);
                    Task delayTask = Task.Delay(Timeout.Infinite, linkedCts.Token);
                    Task completed = await Task.WhenAny(connectTask, delayTask).ConfigureAwait(false);
                    if (completed == connectTask)
                    {
                        timeoutCts.Cancel();
                        connectedInTime = true;
                    }
                }

                if (!connectedInTime)
                {
                    ObserveFault(connectTask);
                    if (IsDisposed())
                    {
                        return DisposedResult();
                    }

                    if (ct.IsCancellationRequested)
                    {
                        return OperationResult.Canceled("连接已取消");
                    }

                    _logger.Log(
                        VeyoraLogLevel.Warn,
                        "TCP 连接超时: channel=" + ChannelName + ", endpoint=" + _config.Endpoint + ", timeoutMs=" + _config.ConnectTimeoutMs);
                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.ConnectTimeout,
                        "TCP 连接超时（" + _config.ConnectTimeoutMs + " ms）: " + _config.Endpoint);
                }

                try
                {
                    await connectTask.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (IsDisposed())
                    {
                        return DisposedResult();
                    }

                    if (ct.IsCancellationRequested)
                    {
                        return OperationResult.Canceled("连接已取消");
                    }

                    _logger.Log(VeyoraLogLevel.Warn, "TCP 连接失败: channel=" + ChannelName + ", endpoint=" + _config.Endpoint, ex);
                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.ConnectFailed,
                        "TCP 连接失败: " + _config.Endpoint + " (" + ex.Message + ")");
                }

                try
                {
                    stream = client.GetStream();
                }
                catch (Exception ex)
                {
                    _logger.Log(VeyoraLogLevel.Error, "获取 TCP 网络流失败: channel=" + ChannelName, ex);
                    if (IsDisposed())
                    {
                        return DisposedResult();
                    }

                    return OperationResult.FromException(ex, "获取 TCP 网络流", OperationFailureKind.DeviceFault);
                }

                TcpClient previousClient;
                NetworkStream previousStream;
                lock (_stateGate)
                {
                    if (IsDisposed() || !ReferenceEquals(_connectingClient, client))
                    {
                        // Dispose 已接管该客户端，不得再登记为活动连接。
                        return DisposedResult();
                    }

                    _connectingClient = null;
                    previousClient = _client;
                    previousStream = _stream;
                    _client = client;
                    _stream = stream;
                    // 状态与客户端字段在同一临界区内发布，Dispose 随后进入时必然能观察到并覆盖为断开。
                    Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Connected);
                }

                transferred = true;
                lock (_bufferGate)
                {
                    _receiveBuffer.Clear();
                }

                CleanupConnection(previousStream, previousClient);
                if (IsDisposed())
                {
                    AbortActiveConnection();
                    return DisposedResult();
                }

                return OperationResult.Ok("TCP 通道已连接: " + _config.Endpoint);
            }
            catch (Exception ex)
            {
                if (IsDisposed())
                {
                    return DisposedResult();
                }

                _logger.Log(VeyoraLogLevel.Error, "TCP 连接异常: channel=" + ChannelName + ", endpoint=" + _config.Endpoint, ex);
                return OperationResult.FromException(ex, "TCP 连接", OperationFailureKind.DeviceFault);
            }
            finally
            {
                lock (_stateGate)
                {
                    if (ReferenceEquals(_connectingClient, client))
                    {
                        _connectingClient = null;
                    }
                }

                if (!transferred)
                {
                    CleanupConnection(stream, client);
                }
            }
        }

        private async Task<bool> WaitGateAsync(SemaphoreSlim gate, CancellationToken ct)
        {
            try
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        private OperationResult CheckReady(bool requireWrite)
        {
            if (IsDisposed())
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

        private async Task<OperationResult> WriteLineAsync(string payload, int timeoutMs, CancellationToken ct)
        {
            NetworkStream stream = GetStream();
            if (stream == null)
            {
                return OperationResult.Fail(OperationFailureKind.DeviceFault, CommsErrorCodes.NotConnected, "TCP 连接不可用");
            }

            byte[] bytes = Encoding.UTF8.GetBytes(payload + "\r\n");
            using (CancellationTokenSource timeoutCts = new CancellationTokenSource())
            using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
            {
                timeoutCts.CancelAfter(timeoutMs);
                Task writeTask;
                try
                {
                    writeTask = stream.WriteAsync(bytes, 0, bytes.Length);
                }
                catch (Exception ex) when (IsTransportException(ex))
                {
                    // net48 下 WriteAsync 可能同步抛出 SocketException/ObjectDisposedException，必须纳入显式清理。
                    AbortActiveConnection(stream);
                    _logger.Log(VeyoraLogLevel.Warn, "TCP 写入同步失败，连接已中断: channel=" + ChannelName, ex);
                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.Disconnected,
                        "TCP 写入失败，连接已中断: " + ex.Message);
                }

                if (writeTask == null)
                {
                    AbortActiveConnection(stream);
                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.SendFailed,
                        "TCP 写入未返回任务，连接已中断");
                }

                Task delayTask = Task.Delay(Timeout.Infinite, linkedCts.Token);
                Task completed = await Task.WhenAny(writeTask, delayTask).ConfigureAwait(false);
                if (completed != writeTask)
                {
                    AbortActiveConnection(stream);
                    ObserveFault(writeTask);
                    if (ct.IsCancellationRequested)
                    {
                        return OperationResult.Canceled("写入已取消");
                    }

                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.Timeout,
                        "写入超时（" + timeoutMs + " ms），连接已断开");
                }

                timeoutCts.Cancel();
                try
                {
                    await writeTask.ConfigureAwait(false);
                    return OperationResult.Ok();
                }
                catch (Exception ex) when (IsTransportException(ex))
                {
                    AbortActiveConnection(stream);
                    _logger.Log(VeyoraLogLevel.Warn, "TCP 写入失败，连接已中断: channel=" + ChannelName, ex);
                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.Disconnected,
                        "TCP 写入失败，连接已中断: " + ex.Message);
                }
            }
        }

        private async Task<OperationResult<string>> ReadLineAsync(int timeoutMs, CancellationToken ct)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (true)
            {
                string buffered;
                BufferExtractOutcome extractOutcome;
                lock (_bufferGate)
                {
                    extractOutcome = ExtractBufferedLineLocked(MaxReceiveBufferBytes, out buffered);
                }

                if (extractOutcome == BufferExtractOutcome.Line)
                {
                    return OperationResult<string>.Ok(buffered);
                }

                if (extractOutcome == BufferExtractOutcome.Overflow)
                {
                    AbortActiveConnection();
                    _logger.Log(
                        VeyoraLogLevel.Warn,
                        "TCP 接收缓冲超过上限，连接已断开: channel=" + ChannelName + ", maxBytes=" + MaxReceiveBufferBytes);
                    return OperationResult<string>.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.ReceiveBufferOverflow,
                        "TCP 接收缓冲超过上限 " + MaxReceiveBufferBytes + " 字节，连接已断开");
                }

                NetworkStream stream = GetStream();
                if (stream == null)
                {
                    return OperationResult<string>.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.NotConnected,
                        "TCP 连接不可用");
                }

                int remainingMs = RemainingTimeoutMs(timeoutMs, stopwatch);
                if (remainingMs <= 0)
                {
                    AbortActiveConnection(stream);
                    return OperationResult<string>.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.Timeout,
                        "读取应答超时（" + timeoutMs + " ms），连接已断开");
                }

                byte[] chunk = new byte[ReadChunkSize];
                int count;
                using (CancellationTokenSource timeoutCts = new CancellationTokenSource())
                using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
                {
                    timeoutCts.CancelAfter(remainingMs);
                    Task<int> readTask;
                    try
                    {
                        readTask = stream.ReadAsync(chunk, 0, chunk.Length);
                    }
                    catch (Exception ex) when (IsTransportException(ex))
                    {
                        // net48 下 ReadAsync 可能同步抛出 SocketException/ObjectDisposedException，必须纳入显式清理。
                        AbortActiveConnection(stream);
                        _logger.Log(VeyoraLogLevel.Warn, "TCP 读取同步失败，连接已中断: channel=" + ChannelName, ex);
                        return OperationResult<string>.Fail(
                            OperationFailureKind.DeviceFault,
                            CommsErrorCodes.Disconnected,
                            "TCP 读取失败，连接已中断: " + ex.Message);
                    }

                    if (readTask == null)
                    {
                        AbortActiveConnection(stream);
                        return OperationResult<string>.Fail(
                            OperationFailureKind.DeviceFault,
                            CommsErrorCodes.ReceiveFailed,
                            "TCP 读取未返回任务，连接已中断");
                    }

                    Task delayTask = Task.Delay(Timeout.Infinite, linkedCts.Token);
                    Task completed = await Task.WhenAny(readTask, delayTask).ConfigureAwait(false);
                    if (completed != readTask)
                    {
                        AbortActiveConnection(stream);
                        ObserveFault(readTask);
                        if (ct.IsCancellationRequested)
                        {
                            return OperationResult<string>.Canceled("接收已取消");
                        }

                        return OperationResult<string>.Fail(
                            OperationFailureKind.DeviceFault,
                            CommsErrorCodes.Timeout,
                            "读取应答超时（" + timeoutMs + " ms），连接已断开");
                    }

                    timeoutCts.Cancel();
                    try
                    {
                        count = await readTask.ConfigureAwait(false);
                    }
                    catch (Exception ex) when (IsTransportException(ex))
                    {
                        AbortActiveConnection(stream);
                        _logger.Log(VeyoraLogLevel.Warn, "TCP 读取失败，连接已中断: channel=" + ChannelName, ex);
                        return OperationResult<string>.Fail(
                            OperationFailureKind.DeviceFault,
                            CommsErrorCodes.Disconnected,
                            "TCP 读取失败，连接已中断: " + ex.Message);
                    }
                }

                if (count <= 0)
                {
                    AbortActiveConnection(stream);
                    _logger.Log(VeyoraLogLevel.Warn, "TCP 对端已关闭连接: channel=" + ChannelName);
                    return OperationResult<string>.Fail(
                        OperationFailureKind.DeviceFault,
                        CommsErrorCodes.Disconnected,
                        "TCP 对端已关闭连接");
                }

                lock (_bufferGate)
                {
                    for (int i = 0; i < count; i++)
                    {
                        _receiveBuffer.Add(chunk[i]);
                    }
                }
            }
        }

        /// <summary>
        /// 在持有 _bufferGate 的前提下，尝试从接收缓冲提取一行；无完整行时检查是否超过上限。
        /// 若提取单行本身或提取后的剩余半帧超过上限，返回 Overflow 由调用方断开并清空缓冲。
        /// </summary>
        private BufferExtractOutcome ExtractBufferedLineLocked(int maxBytes, out string line)
        {
            int newlineIndex = -1;
            for (int i = 0; i < _receiveBuffer.Count; i++)
            {
                if (_receiveBuffer[i] == (byte)'\n')
                {
                    newlineIndex = i;
                    break;
                }
            }

            if (newlineIndex < 0)
            {
                line = null;
                return _receiveBuffer.Count > maxBytes ? BufferExtractOutcome.Overflow : BufferExtractOutcome.NeedMore;
            }

            int length = newlineIndex;
            if (length > 0 && _receiveBuffer[length - 1] == (byte)'\r')
            {
                length--;
            }

            if (length > maxBytes)
            {
                line = null;
                return BufferExtractOutcome.Overflow;
            }

            byte[] lineBytes = new byte[length];
            _receiveBuffer.CopyTo(0, lineBytes, 0, length);
            _receiveBuffer.RemoveRange(0, newlineIndex + 1);
            if (_receiveBuffer.Count > maxBytes)
            {
                line = null;
                return BufferExtractOutcome.Overflow;
            }

            line = Encoding.UTF8.GetString(lineBytes);
            return BufferExtractOutcome.Line;
        }

        private NetworkStream GetStream()
        {
            lock (_stateGate)
            {
                return _stream;
            }
        }

        private static int RemainingTimeoutMs(int timeoutMs, Stopwatch stopwatch)
        {
            long elapsed = stopwatch.ElapsedMilliseconds;
            if (elapsed >= timeoutMs)
            {
                return 0;
            }

            return timeoutMs - (int)elapsed;
        }

        private void AbortActiveConnection(NetworkStream expectedStream = null)
        {
            TcpClient client;
            NetworkStream stream;
            lock (_stateGate)
            {
                if (expectedStream != null && !ReferenceEquals(_stream, expectedStream))
                {
                    // 目标流已被新连接替换，避免旧操作误清掉新连接。
                    return;
                }

                client = _client;
                stream = _stream;
                _client = null;
                _stream = null;
            }

            Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Disconnected);
            lock (_bufferGate)
            {
                _receiveBuffer.Clear();
            }

            CleanupConnection(stream, client);
        }

        private void CleanupConnection(NetworkStream stream, TcpClient client)
        {
            if (stream != null)
            {
                try
                {
                    stream.Dispose();
                }
                catch (Exception ex)
                {
                    LogDebug("释放 TCP 网络流异常: channel=" + ChannelName + ", message=" + ex.Message, ex);
                }
            }

            if (client != null)
            {
                try
                {
                    client.Close();
                }
                catch (Exception ex)
                {
                    LogDebug("关闭 TCP 客户端异常: channel=" + ChannelName + ", message=" + ex.Message, ex);
                }
            }
        }

        private void LogDebug(string message, Exception exception)
        {
            if (_logger.IsEnabled(VeyoraLogLevel.Debug))
            {
                _logger.Log(VeyoraLogLevel.Debug, message, exception);
            }
        }

        private static bool IsTransportException(Exception ex)
        {
            if (ex == null)
            {
                return false;
            }

            return ex is IOException
                || ex is SocketException
                || ex is ObjectDisposedException
                || ex is InvalidOperationException
                || ex is NotSupportedException;
        }

        private static void ObserveFault(Task task)
        {
            if (task == null)
            {
                return;
            }

            if (task.IsCompleted)
            {
                if (task.IsFaulted)
                {
                    _ = task.Exception;
                }

                return;
            }

            task.ContinueWith(
                t => { _ = t.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private bool IsDisposed()
        {
            return Volatile.Read(ref _disposed) != 0;
        }

        private static OperationResult DisposedResult()
        {
            return OperationResult.Fail(OperationFailureKind.DeviceFault, CommsErrorCodes.Disposed, "通信通道已释放");
        }

        private enum BufferExtractOutcome
        {
            NeedMore = 0,
            Line = 1,
            Overflow = 2
        }
    }
}
