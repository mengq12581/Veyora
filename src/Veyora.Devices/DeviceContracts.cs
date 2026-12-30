using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Devices
{
    /// <summary>
    /// 设备连接状态枚举。
    /// </summary>
    public enum DeviceConnectionState
    {
        Disconnected = 0,
        Connecting = 1,
        Connected = 2,
        Faulted = 3
    }

    /// <summary>
    /// 单帧采集元数据（仅描述元数据，不耦合具体 UI 或 HALCON 句柄）。
    /// </summary>
    public sealed class CapturedFrameInfo
    {
        /// <summary>
        /// 初始化采集帧元数据。
        /// </summary>
        public CapturedFrameInfo(
            string cameraId,
            long frameSequence,
            int widthPx,
            int heightPx,
            DateTimeOffset capturedAtUtc)
        {
            CameraId = cameraId ?? string.Empty;
            FrameSequence = frameSequence;
            WidthPx = widthPx;
            HeightPx = heightPx;
            CapturedAtUtc = capturedAtUtc;
        }

        /// <summary>
        /// 相机设备标识。
        /// </summary>
        public string CameraId { get; }

        /// <summary>
        /// 硬件/驱动帧序号。
        /// </summary>
        public long FrameSequence { get; }

        /// <summary>
        /// 图像宽度（单位：px）。
        /// </summary>
        public int WidthPx { get; }

        /// <summary>
        /// 图像高度（单位：px）。
        /// </summary>
        public int HeightPx { get; }

        /// <summary>
        /// 采集时间戳（UTC）。
        /// </summary>
        public DateTimeOffset CapturedAtUtc { get; }
    }

    /// <summary>
    /// 工业相机抽象契约（零 UI / 零 WinForms 依赖）。
    /// </summary>
    public interface ICameraDevice : IDisposable
    {
        /// <summary>
        /// 相机唯一标识。
        /// </summary>
        string DeviceId { get; }

        /// <summary>
        /// 当前连接状态。
        /// </summary>
        DeviceConnectionState ConnectionState { get; }

        /// <summary>
        /// 异步打开相机设备。
        /// </summary>
        Task<OperationResult> OpenAsync(CancellationToken ct);

        /// <summary>
        /// 异步关闭相机设备。
        /// </summary>
        Task<OperationResult> CloseAsync(CancellationToken ct);

        /// <summary>
        /// 异步触发一次单帧采集。
        /// </summary>
        Task<OperationResult<CapturedFrameInfo>> CaptureOnceAsync(int timeoutMs, CancellationToken ct);
    }

    /// <summary>
    /// 工站外部通信契约（如 PLC / 上位机 TCP 协议），由具体实现负责断线重连与状态核对。
    /// </summary>
    public interface IStationComms : IDisposable
    {
        /// <summary>
        /// 通信通道名称。
        /// </summary>
        string ChannelName { get; }

        /// <summary>
        /// 当前连接状态。
        /// </summary>
        DeviceConnectionState ConnectionState { get; }

        /// <summary>
        /// 异步建立通信连接。
        /// </summary>
        Task<OperationResult> ConnectAsync(CancellationToken ct);

        /// <summary>
        /// 异步断开通信连接。
        /// </summary>
        Task<OperationResult> DisconnectAsync(CancellationToken ct);

        /// <summary>
        /// 异步发送一条工站协议消息。
        /// </summary>
        Task<OperationResult> SendAsync(string payload, CancellationToken ct);
    }
}
