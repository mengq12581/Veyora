using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;

namespace Veyora.Devices
{
    /// <summary>
    /// Basler 相机设备：通过可注入 <see cref="IBaslerTransport"/> 解耦 SDK，
    /// 复用 <see cref="SequencedCameraCaptureCoordinator"/> 完成跨请求旧帧序号隔离与深拷贝。
    /// </summary>
    public sealed class BaslerCameraDevice : IFrameCameraDevice
    {
        private readonly string _deviceId;
        private readonly IBaslerTransport _transport;
        private readonly SequencedCameraCaptureCoordinator _coordinator;
        private readonly IVeyoraLogger _logger;
        private int _connectionState;
        private int _disposed;

        /// <summary>
        /// 初始化 Basler 相机设备。设备接管注入传输的生命周期并在 <see cref="Dispose"/> 中释放。
        /// </summary>
        public BaslerCameraDevice(
            string deviceId,
            IBaslerTransport transport,
            IVeyoraLogger logger = null,
            IClock clock = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                throw new ArgumentException("相机标识不能为空。", nameof(deviceId));
            }

            _deviceId = deviceId;
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _logger = logger ?? NullVeyoraLogger.Instance;
            _coordinator = new SequencedCameraCaptureCoordinator(
                deviceId,
                () => _transport.IsConnected,
                () => _transport.CurrentTriggerMode,
                _transport.SetTriggerModeAsync,
                _transport.TriggerSoftwareAsync,
                clock,
                _logger);
            _transport.FrameReceived += OnTransportFrameReceived;
            Volatile.Write(ref _connectionState, _transport.IsConnected ? (int)DeviceConnectionState.Connected : (int)DeviceConnectionState.Disconnected);
        }

        /// <inheritdoc />
        public string DeviceId => _deviceId;

        /// <inheritdoc />
        public DeviceConnectionState ConnectionState => (DeviceConnectionState)Volatile.Read(ref _connectionState);

        /// <inheritdoc />
        public CameraTriggerMode TriggerMode => _transport.CurrentTriggerMode;

        /// <inheritdoc />
        public async Task<OperationResult> OpenAsync(CancellationToken ct)
        {
            if (IsDisposed())
            {
                return OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.Disposed, "Basler 相机已释放");
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("打开 Basler 相机已取消");
            }

            try
            {
                OperationResult result = await _transport.OpenAsync(ct).ConfigureAwait(false);
                if (result != null && result.IsSuccess)
                {
                    Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Connected);
                    return result;
                }

                if (result == null)
                {
                    Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Faulted);
                    return OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.NotConnected, "打开 Basler 相机失败");
                }

                if (result.FailureKind != OperationFailureKind.UserCanceled)
                {
                    Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Faulted);
                }

                return result;
            }
            catch (OperationCanceledException)
            {
                return OperationResult.Canceled("打开 Basler 相机已取消");
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Faulted);
                _logger.Log(VeyoraLogLevel.Error, "打开 Basler 相机异常", ex);
                return OperationResult.FromException(ex, "打开 Basler 相机", OperationFailureKind.DeviceFault);
            }
        }

        /// <inheritdoc />
        public async Task<OperationResult> CloseAsync(CancellationToken ct)
        {
            if (IsDisposed())
            {
                return OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.Disposed, "Basler 相机已释放");
            }

            try
            {
                OperationResult result = await _transport.CloseAsync(ct).ConfigureAwait(false);
                if (result == null || result.IsSuccess)
                {
                    Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Disconnected);
                    return result ?? OperationResult.Ok();
                }

                if (result.FailureKind != OperationFailureKind.UserCanceled)
                {
                    Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Faulted);
                }

                return result;
            }
            catch (OperationCanceledException)
            {
                return OperationResult.Canceled("关闭 Basler 相机已取消");
            }
            catch (Exception ex)
            {
                _logger.Log(VeyoraLogLevel.Error, "关闭 Basler 相机异常", ex);
                return OperationResult.FromException(ex, "关闭 Basler 相机", OperationFailureKind.DeviceFault);
            }
        }

        /// <inheritdoc />
        public async Task<OperationResult<CapturedFrameInfo>> CaptureOnceAsync(int timeoutMs, CancellationToken ct)
        {
            OperationResult<CapturedFrame> result = await CaptureFrameAsync(timeoutMs, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                return OperationResult<CapturedFrameInfo>.Ok(result.Value.Metadata, result.Message);
            }

            OperationFailureKind failureKind = result.FailureKind == OperationFailureKind.None
                ? OperationFailureKind.DeviceFault
                : result.FailureKind;
            return OperationResult<CapturedFrameInfo>.Fail(failureKind, result.ErrorCode, result.Message);
        }

        /// <inheritdoc />
        public Task<OperationResult<CapturedFrame>> CaptureFrameAsync(int timeoutMs, CancellationToken ct)
        {
            if (IsDisposed())
            {
                return Task.FromResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.Disposed,
                    "Basler 相机已释放"));
            }

            return _coordinator.CaptureFrameAsync(timeoutMs, ct);
        }

        /// <inheritdoc />
        public async Task<OperationResult> SetTriggerModeAsync(CameraTriggerMode mode, CancellationToken ct)
        {
            if (IsDisposed())
            {
                return OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.Disposed, "Basler 相机已释放");
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("切换触发模式已取消");
            }

            try
            {
                OperationResult result = await _transport.SetTriggerModeAsync(mode, ct).ConfigureAwait(false);
                return result ?? OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.TriggerModeFailed, "切换触发模式无返回结果");
            }
            catch (OperationCanceledException)
            {
                return OperationResult.Canceled("切换触发模式已取消");
            }
            catch (Exception ex)
            {
                _logger.Log(VeyoraLogLevel.Error, "切换 Basler 相机触发模式异常", ex);
                return OperationResult.FromException(ex, "切换触发模式", OperationFailureKind.DeviceFault);
            }
        }

        /// <inheritdoc />
        public async Task<OperationResult> ApplySettingsAsync(CameraSettingsSnapshot settings, CancellationToken ct)
        {
            if (IsDisposed())
            {
                return OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.Disposed, "Basler 相机已释放");
            }

            if (settings == null)
            {
                return OperationResult.Fail(OperationFailureKind.ValidationError, CameraErrorCodes.InvalidSettings, "相机设置快照不能为空");
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("应用相机设置已取消");
            }

            try
            {
                OperationResult result = await _transport.ApplySettingsAsync(settings, ct).ConfigureAwait(false);
                return result ?? OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.InvalidSettings, "应用相机设置无返回结果");
            }
            catch (OperationCanceledException)
            {
                return OperationResult.Canceled("应用相机设置已取消");
            }
            catch (Exception ex)
            {
                _logger.Log(VeyoraLogLevel.Error, "应用 Basler 相机设置异常", ex);
                return OperationResult.FromException(ex, "应用相机设置", OperationFailureKind.DeviceFault);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _transport.FrameReceived -= OnTransportFrameReceived;
            _coordinator.Dispose();
            Volatile.Write(ref _connectionState, (int)DeviceConnectionState.Disconnected);
            try
            {
                _transport.Dispose();
            }
            catch (Exception ex)
            {
                _logger.Log(VeyoraLogLevel.Error, "释放 Basler 相机传输异常", ex);
            }
        }

        private bool IsDisposed()
        {
            return Volatile.Read(ref _disposed) != 0;
        }

        private void OnTransportFrameReceived(object sender, RawCameraFrameEventArgs e)
        {
            if (e == null || e.Frame == null)
            {
                _logger.Log(VeyoraLogLevel.Warn, "Basler 相机收到空原始帧回调参数，已忽略");
                return;
            }

            _coordinator.OnDriverFrame(e.Frame);
        }
    }
}
