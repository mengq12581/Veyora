using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Devices
{
    /// <summary>
    /// 纯 C# 采图载荷像素格式（零 HALCON 依赖，用于跨越设备层与领域/视觉层边界）。
    /// </summary>
    public enum PixelFormatKind
    {
        Unknown = 0,
        Mono8 = 1,
        Rgb24 = 2,
        FileReference = 3
    }

    /// <summary>
    /// 相机触发模式。
    /// </summary>
    public enum CameraTriggerMode
    {
        Continuous = 0,
        Software = 1,
        HardwareRisingEdge = 2,
        HardwareFallingEdge = 3
    }

    /// <summary>
    /// 相机错误码常量，便于调用方与日志统一检索。
    /// </summary>
    public static class CameraErrorCodes
    {
        public const string NotConnected = "CAM_NOT_CONNECTED";
        public const string Busy = "CAM_BUSY";
        public const string Timeout = "CAM_TIMEOUT";
        public const string InvalidTimeout = "CAM_INVALID_TIMEOUT";
        public const string TriggerFailed = "CAM_TRIGGER_FAILED";
        public const string TriggerModeFailed = "CAM_TRIGGER_MODE_FAILED";
        public const string UnsupportedTriggerMode = "CAM_UNSUPPORTED_TRIGGER_MODE";
        public const string UnsupportedPixelFormat = "CAM_UNSUPPORTED_PIXEL_FORMAT";
        public const string EmptyBuffer = "CAM_EMPTY_BUFFER";
        public const string InvalidDimensions = "CAM_INVALID_DIMENSIONS";
        public const string BufferTooSmall = "CAM_BUFFER_TOO_SMALL";
        public const string FrameCopyFailed = "CAM_FRAME_COPY_FAILED";
        public const string FileNotFound = "CAM_FILE_NOT_FOUND";
        public const string EmptyDirectory = "CAM_EMPTY_DIRECTORY";
        public const string FileUnreadable = "CAM_FILE_UNREADABLE";
        public const string InvalidSettings = "CAM_INVALID_SETTINGS";
        public const string InvalidTriggerMode = "CAM_INVALID_TRIGGER_MODE";
        public const string Disposed = "CAM_DISPOSED";
    }

    /// <summary>
    /// 纯 C# 采图载荷。相机模式持有深拷贝后的托管像素数组；离线文件模式仅携带文件路径引用。
    /// </summary>
    public sealed class CapturedFrame
    {
        /// <summary>
        /// 初始化采集帧载荷。
        /// </summary>
        public CapturedFrame(
            CapturedFrameInfo metadata,
            PixelFormatKind pixelFormat,
            byte[] pixelBuffer,
            string sourceFilePath)
        {
            Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
            PixelFormat = pixelFormat;
            PixelBuffer = pixelBuffer;
            SourceFilePath = sourceFilePath;
        }

        /// <summary>
        /// 采集帧元数据。
        /// </summary>
        public CapturedFrameInfo Metadata { get; }

        /// <summary>
        /// 像素格式；离线文件模式为 <see cref="PixelFormatKind.FileReference"/>。
        /// </summary>
        public PixelFormatKind PixelFormat { get; }

        /// <summary>
        /// 像素字节数组（相机原生缓冲深拷贝后的托管数组）；文件模式为 null。
        /// </summary>
        public byte[] PixelBuffer { get; }

        /// <summary>
        /// 文件/目录回放模式的源文件路径；相机模式为 null。
        /// </summary>
        public string SourceFilePath { get; }
    }

    /// <summary>
    /// 相机设置快照（不可变）。
    /// </summary>
    public sealed class CameraSettingsSnapshot
    {
        /// <summary>
        /// 初始化相机设置快照。
        /// </summary>
        public CameraSettingsSnapshot(
            CameraTriggerMode triggerMode,
            double exposureTimeUs,
            double gainDb,
            double frameRateHz)
        {
            TriggerMode = triggerMode;
            ExposureTimeUs = exposureTimeUs;
            GainDb = gainDb;
            FrameRateHz = frameRateHz;
        }

        /// <summary>
        /// 触发模式。
        /// </summary>
        public CameraTriggerMode TriggerMode { get; }

        /// <summary>
        /// 曝光时间（微秒）。
        /// </summary>
        public double ExposureTimeUs { get; }

        /// <summary>
        /// 增益（dB）。
        /// </summary>
        public double GainDb { get; }

        /// <summary>
        /// 目标帧率（Hz）。
        /// </summary>
        public double FrameRateHz { get; }
    }

    /// <summary>
    /// 扩展相机契约：在 Phase 0 <see cref="ICameraDevice"/> 之上补充像素载荷与触发控制，保持向后兼容。
    /// </summary>
    public interface IFrameCameraDevice : ICameraDevice
    {
        /// <summary>
        /// 当前触发模式。
        /// </summary>
        CameraTriggerMode TriggerMode { get; }

        /// <summary>
        /// 异步采集一帧图像；超时与用户取消、设备故障语义严格区分。
        /// </summary>
        Task<OperationResult<CapturedFrame>> CaptureFrameAsync(int timeoutMs, CancellationToken ct);

        /// <summary>
        /// 异步切换触发模式。
        /// </summary>
        Task<OperationResult> SetTriggerModeAsync(CameraTriggerMode mode, CancellationToken ct);

        /// <summary>
        /// 异步应用曝光/增益/帧率/触发模式等设置。
        /// </summary>
        Task<OperationResult> ApplySettingsAsync(CameraSettingsSnapshot settings, CancellationToken ct);
    }

    /// <summary>
    /// 相机驱动上报的原始帧描述：仅借用原生缓冲指针，回调返回后即失效，消费方必须立即深拷贝。
    /// </summary>
    public sealed class RawCameraFrame
    {
        /// <summary>
        /// 初始化原始帧描述。
        /// </summary>
        public RawCameraFrame(
            long driverFrameSeq,
            int widthPx,
            int heightPx,
            PixelFormatKind pixelFormat,
            IntPtr dataPointer,
            int dataLength,
            DateTimeOffset capturedAtUtc)
        {
            DriverFrameSeq = driverFrameSeq;
            WidthPx = widthPx;
            HeightPx = heightPx;
            PixelFormat = pixelFormat;
            DataPointer = dataPointer;
            DataLength = dataLength;
            CapturedAtUtc = capturedAtUtc;
        }

        /// <summary>
        /// 驱动帧序号；0 表示驱动未提供序号。
        /// </summary>
        public long DriverFrameSeq { get; }

        /// <summary>
        /// 图像宽度（单位：px）。
        /// </summary>
        public int WidthPx { get; }

        /// <summary>
        /// 图像高度（单位：px）。
        /// </summary>
        public int HeightPx { get; }

        /// <summary>
        /// 像素格式；仅支持 <see cref="PixelFormatKind.Mono8"/> 与 <see cref="PixelFormatKind.Rgb24"/>。
        /// </summary>
        public PixelFormatKind PixelFormat { get; }

        /// <summary>
        /// 原生像素缓冲起始指针（仅回调期间有效）。
        /// </summary>
        public IntPtr DataPointer { get; }

        /// <summary>
        /// 原生像素缓冲有效字节数。
        /// </summary>
        public int DataLength { get; }

        /// <summary>
        /// 驱动采图时间（UTC）；为 default 时由设备时钟补齐。
        /// </summary>
        public DateTimeOffset CapturedAtUtc { get; }
    }

    /// <summary>
    /// 原始帧回调事件参数。
    /// </summary>
    public sealed class RawCameraFrameEventArgs : EventArgs
    {
        /// <summary>
        /// 初始化事件参数。
        /// </summary>
        public RawCameraFrameEventArgs(RawCameraFrame frame)
        {
            Frame = frame ?? throw new ArgumentNullException(nameof(frame));
        }

        /// <summary>
        /// 原始帧描述。
        /// </summary>
        public RawCameraFrame Frame { get; }
    }

    /// <summary>
    /// 海康相机 SDK 传输抽象（零外部 SDK 强引用，真实适配可后挂）。
    /// </summary>
    public interface IHikvisionTransport : IDisposable
    {
        /// <summary>
        /// 指示底层设备是否已连接。
        /// </summary>
        bool IsConnected { get; }

        /// <summary>
        /// 底层当前触发模式。
        /// </summary>
        CameraTriggerMode CurrentTriggerMode { get; }

        /// <summary>
        /// 驱动帧到达回调；可能在 SDK 线程同步触发。
        /// </summary>
        event EventHandler<RawCameraFrameEventArgs> FrameReceived;

        /// <summary>
        /// 打开设备。
        /// </summary>
        Task<OperationResult> OpenAsync(CancellationToken ct);

        /// <summary>
        /// 关闭设备。
        /// </summary>
        Task<OperationResult> CloseAsync(CancellationToken ct);

        /// <summary>
        /// 设置触发模式。
        /// </summary>
        Task<OperationResult> SetTriggerModeAsync(CameraTriggerMode mode, CancellationToken ct);

        /// <summary>
        /// 应用相机设置。
        /// </summary>
        Task<OperationResult> ApplySettingsAsync(CameraSettingsSnapshot settings, CancellationToken ct);

        /// <summary>
        /// 下发一次软触发指令。
        /// </summary>
        Task<OperationResult> TriggerSoftwareAsync(CancellationToken ct);
    }

    /// <summary>
    /// Basler 相机 SDK 传输抽象（零外部 SDK 强引用，真实适配可后挂）。
    /// </summary>
    public interface IBaslerTransport : IDisposable
    {
        /// <summary>
        /// 指示底层设备是否已连接。
        /// </summary>
        bool IsConnected { get; }

        /// <summary>
        /// 底层当前触发模式。
        /// </summary>
        CameraTriggerMode CurrentTriggerMode { get; }

        /// <summary>
        /// 驱动帧到达回调；可能在 SDK 线程同步触发。
        /// </summary>
        event EventHandler<RawCameraFrameEventArgs> FrameReceived;

        /// <summary>
        /// 打开设备。
        /// </summary>
        Task<OperationResult> OpenAsync(CancellationToken ct);

        /// <summary>
        /// 关闭设备。
        /// </summary>
        Task<OperationResult> CloseAsync(CancellationToken ct);

        /// <summary>
        /// 设置触发模式。
        /// </summary>
        Task<OperationResult> SetTriggerModeAsync(CameraTriggerMode mode, CancellationToken ct);

        /// <summary>
        /// 应用相机设置。
        /// </summary>
        Task<OperationResult> ApplySettingsAsync(CameraSettingsSnapshot settings, CancellationToken ct);

        /// <summary>
        /// 下发一次软触发指令。
        /// </summary>
        Task<OperationResult> TriggerSoftwareAsync(CancellationToken ct);
    }
}
