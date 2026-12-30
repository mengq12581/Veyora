using System;
using System.IO;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;

namespace Veyora.Devices
{
    /// <summary>
    /// 离线文件回放相机：支持单图、目录顺序循环与只读 <see cref="OverrideFilePath"/> 单次采图。
    /// 缺图、空目录或不可读时显式返回 <see cref="OperationFailureKind.DeviceFault"/>，绝不返回陈旧图像。
    /// </summary>
    public sealed class OfflineFileCameraDevice : IFrameCameraDevice
    {
        private static readonly string[] ImageExtensions = new[] { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff" };

        private readonly string _deviceId;
        private readonly string _replayPath;
        private readonly string _overrideFilePath;
        private readonly IVeyoraLogger _logger;
        private readonly IClock _clock;

        private volatile CameraSettingsSnapshot _currentSettings;
        private long _frameSequence;
        private long _directoryCursor;
        private int _connectionState;
        private int _disposed;

        /// <summary>
        /// 初始化离线文件相机。
        /// </summary>
        /// <param name="deviceId">相机标识。</param>
        /// <param name="replayPath">回放文件或目录路径；文件缺失或目录为空时在采集阶段返回设备故障。</param>
        /// <param name="overrideFilePath">只读单次覆盖文件路径；非空时优先于 <paramref name="replayPath"/>。</param>
        /// <param name="logger">可注入日志器。</param>
        /// <param name="clock">可注入时钟。</param>
        public OfflineFileCameraDevice(
            string deviceId,
            string replayPath,
            string overrideFilePath = null,
            IVeyoraLogger logger = null,
            IClock clock = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                throw new ArgumentException("相机标识不能为空。", nameof(deviceId));
            }

            _deviceId = deviceId;
            _replayPath = replayPath;
            _overrideFilePath = string.IsNullOrWhiteSpace(overrideFilePath) ? null : overrideFilePath;
            _logger = logger ?? NullVeyoraLogger.Instance;
            _clock = clock ?? SystemClock.Instance;
            _currentSettings = new CameraSettingsSnapshot(CameraTriggerMode.Software, 0.0, 0.0, 0.0);
        }

        /// <inheritdoc />
        public string DeviceId => _deviceId;

        /// <inheritdoc />
        public DeviceConnectionState ConnectionState =>
            Volatile.Read(ref _connectionState) == 1 ? DeviceConnectionState.Connected : DeviceConnectionState.Disconnected;

        /// <inheritdoc />
        public CameraTriggerMode TriggerMode => _currentSettings.TriggerMode;

        /// <summary>
        /// 配置的回放文件或目录路径。
        /// </summary>
        public string ReplayPath => _replayPath;

        /// <summary>
        /// 只读单次覆盖文件路径；非空时优先于 <see cref="ReplayPath"/>，且不修改实例配置。
        /// </summary>
        public string OverrideFilePath => _overrideFilePath;

        /// <summary>
        /// 当前设置快照。
        /// </summary>
        public CameraSettingsSnapshot CurrentSettings => _currentSettings;

        /// <inheritdoc />
        public Task<OperationResult> OpenAsync(CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.Disposed, "离线相机已释放"));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("打开离线相机已取消"));
            }

            Volatile.Write(ref _connectionState, 1);
            return Task.FromResult(OperationResult.Ok("离线文件相机已就绪"));
        }

        /// <inheritdoc />
        public Task<OperationResult> CloseAsync(CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.Disposed, "离线相机已释放"));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("关闭离线相机已取消"));
            }

            Volatile.Write(ref _connectionState, 0);
            return Task.FromResult(OperationResult.Ok("离线文件相机关闭"));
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
            if (Volatile.Read(ref _disposed) != 0)
            {
                return Task.FromResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.Disposed,
                    "离线相机已释放"));
            }

            if (timeoutMs <= 0)
            {
                return Task.FromResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.ValidationError,
                    CameraErrorCodes.InvalidTimeout,
                    "采集超时必须大于 0 毫秒"));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult<CapturedFrame>.Canceled("离线采集已取消"));
            }

            if (Volatile.Read(ref _connectionState) != 1)
            {
                return Task.FromResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.NotConnected,
                    "离线相机未打开"));
            }

            string targetPath = _overrideFilePath ?? _replayPath;
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                return Task.FromResult(OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.FileNotFound,
                    "未配置离线回放路径"));
            }

            if (Directory.Exists(targetPath))
            {
                return Task.FromResult(CaptureFromDirectory(targetPath));
            }

            if (File.Exists(targetPath))
            {
                return Task.FromResult(CaptureFromFile(targetPath));
            }

            return Task.FromResult(OperationResult<CapturedFrame>.Fail(
                OperationFailureKind.DeviceFault,
                CameraErrorCodes.FileNotFound,
                "离线回放路径不存在: " + targetPath));
        }

        /// <inheritdoc />
        public Task<OperationResult> SetTriggerModeAsync(CameraTriggerMode mode, CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.Disposed, "离线相机已释放"));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("切换触发模式已取消"));
            }

            if (mode != CameraTriggerMode.Software)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.UnsupportedTriggerMode,
                    "离线文件相机仅支持软触发模式: " + mode));
            }

            return Task.FromResult(OperationResult.Ok());
        }

        /// <inheritdoc />
        public Task<OperationResult> ApplySettingsAsync(CameraSettingsSnapshot settings, CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.DeviceFault, CameraErrorCodes.Disposed, "离线相机已释放"));
            }

            if (settings == null)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    CameraErrorCodes.InvalidSettings,
                    "相机设置快照不能为空"));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("应用相机设置已取消"));
            }

            if (settings.TriggerMode != CameraTriggerMode.Software)
            {
                return Task.FromResult(OperationResult.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.UnsupportedTriggerMode,
                    "离线文件相机仅支持软件触发设置: " + settings.TriggerMode));
            }

            _currentSettings = settings;
            return Task.FromResult(OperationResult.Ok());
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Volatile.Write(ref _connectionState, 0);
        }

        private OperationResult<CapturedFrame> CaptureFromDirectory(string directory)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(directory);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                _logger.Log(VeyoraLogLevel.Error, "枚举离线回放目录失败: " + directory, ex);
                return OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.FileUnreadable,
                    "离线回放目录不可读: " + directory + " (" + ex.Message + ")");
            }

            string[] images = Array.FindAll(files, IsSupportedImage);
            if (images.Length == 0)
            {
                return OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.EmptyDirectory,
                    "离线回放目录为空或没有支持的图像: " + directory);
            }

            Array.Sort(images, StringComparer.OrdinalIgnoreCase);
            long cursor = Interlocked.Increment(ref _directoryCursor) - 1;
            int index = (int)(cursor % images.Length);
            string selected = images[index];
            if (!File.Exists(selected))
            {
                return OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.FileNotFound,
                    "离线回放文件已不存在: " + selected);
            }

            return CaptureFromFile(selected);
        }

        private OperationResult<CapturedFrame> CaptureFromFile(string filePath)
        {
            string readError;
            if (!TryVerifyReadable(filePath, out readError))
            {
                _logger.Log(VeyoraLogLevel.Error, "离线回放文件不可读: " + filePath + " (" + readError + ")");
                return OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.FileUnreadable,
                    "离线回放文件不可读: " + filePath + " (" + readError + ")");
            }

            long sequence = Interlocked.Increment(ref _frameSequence);
            CapturedFrameInfo metadata = new CapturedFrameInfo(_deviceId, sequence, 0, 0, _clock.UtcNow);
            CapturedFrame frame = new CapturedFrame(metadata, PixelFormatKind.FileReference, null, filePath);
            return OperationResult<CapturedFrame>.Ok(frame);
        }

        private static bool TryVerifyReadable(string filePath, out string error)
        {
            try
            {
                using (FileStream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (stream.Length < 0)
                    {
                        error = "无效文件长度";
                        return false;
                    }
                }

                error = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool IsSupportedImage(string filePath)
        {
            string extension = Path.GetExtension(filePath);
            if (string.IsNullOrEmpty(extension))
            {
                return false;
            }

            for (int i = 0; i < ImageExtensions.Length; i++)
            {
                if (string.Equals(extension, ImageExtensions[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
