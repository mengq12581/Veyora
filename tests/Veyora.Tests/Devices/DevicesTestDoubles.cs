using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Devices;

namespace Veyora.Tests.Devices
{
    /// <summary>
    /// 可手动推进的测试时钟，用于去抖窗口等纯时间逻辑测试。
    /// </summary>
    internal sealed class MutableClock : IClock
    {
        public MutableClock()
            : this(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero))
        {
        }

        public MutableClock(DateTimeOffset utcNow)
        {
            UtcNow = utcNow;
        }

        public DateTimeOffset UtcNow { get; set; }

        public DateTime LocalNow => UtcNow.LocalDateTime;

        public void Advance(int milliseconds)
        {
            UtcNow = UtcNow.AddMilliseconds(milliseconds);
        }
    }

    /// <summary>
    /// 记录日志条目的测试落点。
    /// </summary>
    internal sealed class RecordingLogSink : ILogSink
    {
        private readonly object _gate = new object();
        private readonly List<LogEntry> _entries = new List<LogEntry>();

        public IReadOnlyList<LogEntry> Entries
        {
            get
            {
                lock (_gate)
                {
                    return _entries.ToArray();
                }
            }
        }

        public void Write(LogEntry entry)
        {
            lock (_gate)
            {
                _entries.Add(entry);
            }
        }
    }

    /// <summary>
    /// 同时实现海康与 Basler 传输抽象的离线假相机，可同步或延迟回调原始帧。
    /// </summary>
    internal sealed class FakeCameraTransport : IHikvisionTransport, IBaslerTransport
    {
        private readonly object _gate = new object();

        public FakeCameraTransport()
        {
            CurrentTriggerMode = CameraTriggerMode.Software;
            FrameWidth = 4;
            FrameHeight = 3;
            FramePixelFormat = PixelFormatKind.Mono8;
            AutoDeliverOnTrigger = true;
            NextFrameSeq = 1;
        }

        public bool IsConnected { get; set; }

        public CameraTriggerMode CurrentTriggerMode { get; set; }

        public event EventHandler<RawCameraFrameEventArgs> FrameReceived;

        public int OpenCount { get; private set; }

        public int CloseCount { get; private set; }

        public int TriggerCount { get; private set; }

        public int DisposeCount { get; private set; }

        public bool IsDisposed { get; private set; }

        public bool AutoDeliverOnTrigger { get; set; }

        public bool OverwriteBufferAfterCallback { get; set; }

        public bool FailTrigger { get; set; }

        public bool FailSetTriggerMode { get; set; }

        public long NextFrameSeq { get; set; }

        public int FrameWidth { get; set; }

        public int FrameHeight { get; set; }

        public PixelFormatKind FramePixelFormat { get; set; }

        public CameraSettingsSnapshot LastAppliedSettings { get; private set; }

        /// <summary>
        /// 可选触发覆盖委托，用于模拟取消/超时/异常等传输层语义。
        /// </summary>
        public Func<CancellationToken, Task<OperationResult>> TriggerOverride { get; set; }

        /// <summary>
        /// 可选触发模式切换覆盖委托，用于模拟恢复前态耗时等竞态场景。
        /// </summary>
        public Func<CameraTriggerMode, CancellationToken, Task<OperationResult>> SetTriggerModeOverride { get; set; }

        public IReadOnlyList<CameraTriggerMode> TriggerModeHistory
        {
            get
            {
                lock (_gate)
                {
                    return TriggerModeHistoryList.ToArray();
                }
            }
        }

        private List<CameraTriggerMode> TriggerModeHistoryList { get; } = new List<CameraTriggerMode>();

        public Task<OperationResult> OpenAsync(CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled());
            }

            OpenCount++;
            IsConnected = true;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> CloseAsync(CancellationToken ct)
        {
            CloseCount++;
            IsConnected = false;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> SetTriggerModeAsync(CameraTriggerMode mode, CancellationToken ct)
        {
            lock (_gate)
            {
                TriggerModeHistoryList.Add(mode);
            }

            if (FailSetTriggerMode)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.DeviceFault, "FAKE_TRIGGER_MODE", "模拟切换触发模式失败"));
            }

            if (SetTriggerModeOverride != null)
            {
                return SetTriggerModeOverride(mode, ct);
            }

            CurrentTriggerMode = mode;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> ApplySettingsAsync(CameraSettingsSnapshot settings, CancellationToken ct)
        {
            LastAppliedSettings = settings;
            CurrentTriggerMode = settings.TriggerMode;
            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> TriggerSoftwareAsync(CancellationToken ct)
        {
            TriggerCount++;
            if (FailTrigger)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.DeviceFault, "FAKE_TRIGGER", "模拟软触发失败"));
            }

            if (TriggerOverride != null)
            {
                return TriggerOverride(ct);
            }

            if (AutoDeliverOnTrigger)
            {
                DeliverFrame(NextFrameSeq++);
            }

            return Task.FromResult(OperationResult.Ok());
        }

        public void DeliverFrame(long driverFrameSeq)
        {
            byte[] bytes = BuildBytes(FrameWidth, FrameHeight, FramePixelFormat);
            DeliverRaw(driverFrameSeq, FrameWidth, FrameHeight, FramePixelFormat, bytes, false);
        }

        public void DeliverFrame(long driverFrameSeq, byte[] bytes)
        {
            DeliverRaw(driverFrameSeq, FrameWidth, FrameHeight, FramePixelFormat, bytes, false);
        }

        public void DeliverRaw(
            long driverFrameSeq,
            int widthPx,
            int heightPx,
            PixelFormatKind pixelFormat,
            byte[] bytes,
            bool zeroPointer)
        {
            int length = bytes == null ? 0 : bytes.Length;
            IntPtr pointer = zeroPointer || length == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(length);
            try
            {
                if (pointer != IntPtr.Zero)
                {
                    Marshal.Copy(bytes, 0, pointer, length);
                }

                RawCameraFrame frame = new RawCameraFrame(
                    driverFrameSeq,
                    widthPx,
                    heightPx,
                    pixelFormat,
                    pointer,
                    length,
                    DateTimeOffset.UtcNow);
                EventHandler<RawCameraFrameEventArgs> handler = FrameReceived;
                if (handler != null)
                {
                    handler(this, new RawCameraFrameEventArgs(frame));
                }

                // 回调返回前就覆盖原生缓冲，验证设备已同步深拷贝而非持有悬空指针。
                if (pointer != IntPtr.Zero && OverwriteBufferAfterCallback)
                {
                    for (int i = 0; i < length; i++)
                    {
                        Marshal.WriteByte(pointer, i, 0xEE);
                    }
                }
            }
            finally
            {
                if (pointer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(pointer);
                }
            }
        }

        public static byte[] BuildBytes(int widthPx, int heightPx, PixelFormatKind pixelFormat)
        {
            int channels = pixelFormat == PixelFormatKind.Rgb24 ? 3 : 1;
            byte[] bytes = new byte[widthPx * heightPx * channels];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = (byte)((i * 7 + 3) % 251);
            }

            return bytes;
        }

        public void Dispose()
        {
            IsDisposed = true;
            DisposeCount++;
            IsConnected = false;
        }
    }

    /// <summary>
    /// 在测试输出目录下创建独立临时目录，避免向系统盘写入过程文件。
    /// </summary>
    internal sealed class TestWorkspace : IDisposable
    {
        public TestWorkspace()
        {
            RootPath = Path.Combine(BaseDirectory, "DevicesTestData", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(RootPath);
        }

        public static string BaseDirectory => AppContext.BaseDirectory;

        public string RootPath { get; }

        public string WriteFile(string relativePath, string content)
        {
            string fullPath = Path.Combine(RootPath, relativePath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(fullPath, content);
            return fullPath;
        }

        public string CreateDirectory(string relativePath)
        {
            string fullPath = Path.Combine(RootPath, relativePath);
            Directory.CreateDirectory(fullPath);
            return fullPath;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootPath))
                {
                    Directory.Delete(RootPath, true);
                }
            }
            catch (IOException)
            {
                // 测试清理失败不掩盖断言结果。
            }
            catch (UnauthorizedAccessException)
            {
                // 测试清理失败不掩盖断言结果。
            }
        }
    }

    /// <summary>
    /// 异步等待工具，避免使用阻塞式休眠或同步等待。
    /// </summary>
    internal static class AsyncWait
    {
        public static async Task<bool> UntilAsync(Func<bool> condition, int timeoutMs = 2000)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (!condition())
            {
                if (stopwatch.ElapsedMilliseconds >= timeoutMs)
                {
                    return false;
                }

                await Task.Delay(10).ConfigureAwait(false);
            }

            return true;
        }
    }
}
