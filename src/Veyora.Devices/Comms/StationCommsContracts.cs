using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Devices.Comms
{
    /// <summary>
    /// 工站通信错误码常量。
    /// </summary>
    public static class CommsErrorCodes
    {
        public const string WriteDisabled = "COMMS_WRITE_DISABLED";
        public const string NotConnected = "COMMS_NOT_CONNECTED";
        public const string Disconnected = "COMMS_DISCONNECTED";
        public const string Timeout = "COMMS_TIMEOUT";
        public const string ConnectTimeout = "COMMS_CONNECT_TIMEOUT";
        public const string ConnectFailed = "COMMS_CONNECT_FAILED";
        public const string SendFailed = "COMMS_SEND_FAILED";
        public const string ReceiveFailed = "COMMS_RECEIVE_FAILED";
        public const string ReadbackMismatch = "COMMS_READBACK_MISMATCH";
        public const string ReadbackVerifyFailed = "COMMS_READBACK_VERIFY_FAILED";
        public const string ReceiveBufferOverflow = "COMMS_RECEIVE_BUFFER_OVERFLOW";
        public const string InvalidPayload = "COMMS_INVALID_PAYLOAD";
        public const string InvalidTimeout = "COMMS_INVALID_TIMEOUT";
        public const string InvalidArgument = "COMMS_INVALID_ARGUMENT";
        public const string Disposed = "COMMS_DISPOSED";
    }

    /// <summary>
    /// 工站通信通道角色。
    /// </summary>
    public enum StationCommsRole
    {
        Plc = 0,
        BarcodeScanner = 1,
        Screwdriver = 2,
        Mes = 3
    }

    /// <summary>
    /// 通信通道配置（不可变）。写使能默认 false，未授权时拒绝一切真实写入。
    /// </summary>
    public sealed class CommsChannelConfig
    {
        /// <summary>
        /// 初始化通信通道配置。
        /// </summary>
        public CommsChannelConfig(
            string channelName,
            StationCommsRole role,
            string endpoint,
            int connectTimeoutMs = 3000,
            int readWriteTimeoutMs = 1000,
            bool isWriteEnabled = false)
        {
            if (string.IsNullOrWhiteSpace(channelName))
            {
                throw new ArgumentException("通道名称不能为空。", nameof(channelName));
            }

            if (string.IsNullOrWhiteSpace(endpoint))
            {
                throw new ArgumentException("通信端点不能为空。", nameof(endpoint));
            }

            if (connectTimeoutMs <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(connectTimeoutMs), "连接超时必须大于 0 毫秒。");
            }

            if (readWriteTimeoutMs <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(readWriteTimeoutMs), "读写超时必须大于 0 毫秒。");
            }

            ChannelName = channelName;
            Role = role;
            Endpoint = endpoint;
            ConnectTimeoutMs = connectTimeoutMs;
            ReadWriteTimeoutMs = readWriteTimeoutMs;
            IsWriteEnabled = isWriteEnabled;
        }

        /// <summary>
        /// 通道名称。
        /// </summary>
        public string ChannelName { get; }

        /// <summary>
        /// 通道角色（PLC / 扫码枪 / 电批 / MES）。
        /// </summary>
        public StationCommsRole Role { get; }

        /// <summary>
        /// 通信端点（IP:Port 或 COMx:BaudRate，来自外置配置）。
        /// </summary>
        public string Endpoint { get; }

        /// <summary>
        /// 连接超时（毫秒）。
        /// </summary>
        public int ConnectTimeoutMs { get; }

        /// <summary>
        /// 读写超时（毫秒）。
        /// </summary>
        public int ReadWriteTimeoutMs { get; }

        /// <summary>
        /// 写使能门限；默认 false，未开启时拒绝真实写入。
        /// </summary>
        public bool IsWriteEnabled { get; }
    }

    /// <summary>
    /// 通信通道共享入参校验与非泛型结果转换工具。
    /// </summary>
    internal static class CommsValidation
    {
        public static OperationResult ValidatePayload(string payload)
        {
            if (string.IsNullOrWhiteSpace(payload))
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    CommsErrorCodes.InvalidPayload,
                    "通信报文不能为空");
            }

            if (payload.IndexOf('\r') >= 0 || payload.IndexOf('\n') >= 0)
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    CommsErrorCodes.InvalidPayload,
                    "通信报文不得包含换行符");
            }

            return null;
        }

        public static OperationResult ValidateTimeout(int timeoutMs)
        {
            if (timeoutMs <= 0)
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    CommsErrorCodes.InvalidTimeout,
                    "通信超时必须大于 0 毫秒");
            }

            return null;
        }

        public static OperationResult<T> ToFailure<T>(OperationResult source)
        {
            if (source == null)
            {
                return OperationResult<T>.Fail(OperationFailureKind.DeviceFault, CommsErrorCodes.ReceiveFailed, "通信操作无返回结果");
            }

            if (source.FailureKind == OperationFailureKind.UserCanceled)
            {
                return OperationResult<T>.Canceled(source.Message);
            }

            OperationFailureKind failureKind = source.FailureKind == OperationFailureKind.None
                ? OperationFailureKind.DeviceFault
                : source.FailureKind;
            return OperationResult<T>.Fail(failureKind, source.ErrorCode, source.Message);
        }
    }

    /// <summary>
    /// 工站统一通信通道契约：在 Phase 0 <see cref="IStationComms"/> 之上补充行接收、请求应答与写后读回校验。
    /// </summary>
    public interface IStationCommsChannel : IStationComms
    {
        /// <summary>
        /// 通道角色。
        /// </summary>
        StationCommsRole Role { get; }

        /// <summary>
        /// 异步接收一行报文；超时返回 <see cref="OperationFailureKind.DeviceFault"/>，用户取消返回 <see cref="OperationFailureKind.UserCanceled"/>。
        /// </summary>
        Task<OperationResult<string>> ReceiveLineAsync(int timeoutMs, CancellationToken ct);

        /// <summary>
        /// 发送请求并等待一行应答。
        /// </summary>
        Task<OperationResult<string>> RequestResponseAsync(string payload, int timeoutMs, CancellationToken ct);

        /// <summary>
        /// 写入并读回校验；读回不一致返回 <see cref="OperationFailureKind.DeviceFault"/> 且绝不自动重发。
        /// </summary>
        Task<OperationResult> WriteVerifiedAsync(
            string payload,
            Func<string, bool> verifyReadback,
            int timeoutMs,
            CancellationToken ct);
    }
}
