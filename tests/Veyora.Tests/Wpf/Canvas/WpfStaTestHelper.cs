using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Halcon;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Tests.Wpf.Canvas
{
    /// <summary>
    /// WPF STA 单测辅助工具：在隔离 STA 线程中驱动真实 WPF 视觉树与 HALCON 18.11 原生画布，
    /// 并在退出时确定性关闭 Dispatcher，杜绝后台窗口残留；超时路径同样执行有界收尾
    /// （隐藏/关闭残留窗口、终止检测子进程、停止 Dispatcher 并中止卡死线程）。
    /// </summary>
    internal static class WpfStaTestHelper
    {
        private const int DefaultStaTimeoutMs = 30000;
        private const int AbortThreadWaitMs = 1500;

        [ThreadStatic]
        private static StaRunScope _currentScope;

        /// <summary>登记在当前 STA 执行范围内、超时收尾时回到 STA 线程执行的清理动作。</summary>
        public static void RegisterCleanup(Action cleanup)
        {
            StaRunScope scope = _currentScope;
            if (scope != null)
            {
                scope.Add(cleanup);
            }
        }

        /// <summary>
        /// 在独立 STA 线程中执行测试委托，并将原始异常堆栈无损抛回 MSTest 线程。
        /// </summary>
        public static void RunOnSta(Action action, int timeoutMs = DefaultStaTimeoutMs)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            ExceptionDispatchInfo captured = null;
            StaRunScope scope = new StaRunScope();
            // 不使用 using 释放 done：超时路径下卡死的 STA 线程可能在之后才回到 finally 调用 done.Set()，
            // 不能因事件已释放而让后台线程抛出未处理异常。
            ManualResetEventSlim done = new ManualResetEventSlim(false);
            Thread staThread = new Thread(() =>
            {
                Dispatcher currentDispatcher = Dispatcher.CurrentDispatcher;
                scope.Dispatcher = currentDispatcher;
                scope.NativeThreadId = Native.GetCurrentThreadId();
                _currentScope = scope;
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    _currentScope = null;
                    try
                    {
                        PumpEventsOnce(currentDispatcher);
                        currentDispatcher.InvokeShutdown();
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("关闭 STA Dispatcher 时发生异常：{0}", ex);
                    }

                    try
                    {
                        done.Set();
                    }
                    catch (ObjectDisposedException)
                    {
                        // 超时收尾流程结束后不再需要通知等待方。
                    }
                }
            });

            staThread.SetApartmentState(ApartmentState.STA);
            staThread.IsBackground = true;
            staThread.Start();

            if (!done.Wait(timeoutMs))
            {
                AbortStaRun(scope, staThread, done);
                throw new TimeoutException("STA 单元测试执行超时（超过 " + timeoutMs + " ms）。");
            }

            staThread.Join(2000);

            if (captured != null)
            {
                captured.Throw();
            }
        }

        private sealed class StaRunScope
        {
            private readonly object _sync = new object();
            private readonly List<Action> _cleanups = new List<Action>();

            public Dispatcher Dispatcher { get; set; }

            public int NativeThreadId { get; set; }

            public void Add(Action cleanup)
            {
                if (cleanup == null)
                {
                    return;
                }

                lock (_sync)
                {
                    _cleanups.Add(cleanup);
                }
            }

            public Action[] Snapshot()
            {
                lock (_sync)
                {
                    return _cleanups.ToArray();
                }
            }
        }

        /// <summary>
        /// 超时有界收尾：先尝试在 STA 线程回放清理动作，再以跨线程 Win32 方式隐藏残留窗口、
        /// 终止检测子进程并关闭 Dispatcher；管理代码仍不退出时中止该 STA 线程，全部等待均有上限。
        /// </summary>
        private static void AbortStaRun(StaRunScope scope, Thread staThread, ManualResetEventSlim done)
        {
            Dispatcher dispatcher = scope.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted)
            {
                try
                {
                    dispatcher.InvokeAsync(() => RunCleanups(scope), DispatcherPriority.Send);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning("超时清理投递到 STA Dispatcher 失败：{0}", ex.Message);
                }
            }

            // 先回收检测子进程，再以异步方式隐藏窗口：ShowWindow 跨线程具有同步 SendMessage 语义，
            // 目标 STA 线程挂在不再泵消息的原生代码时会反过来阻塞测试主线程；ShowWindowAsync 只投递不阻塞。
            try
            {
                IsolatedWorkerClient.TerminateActiveWorkers();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("超时清理检测子进程失败：{0}", ex.Message);
            }

            HideThreadWindows(scope.NativeThreadId);

            if (dispatcher != null && !dispatcher.HasShutdownStarted)
            {
                try
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning("超时关闭 STA Dispatcher 失败：{0}", ex.Message);
                }
            }

            if (done.Wait(AbortThreadWaitMs))
            {
                return;
            }

            try
            {
                staThread.Abort();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("超时中止 STA 线程失败：{0}", ex.Message);
            }

            done.Wait(AbortThreadWaitMs);
        }

        private static void RunCleanups(StaRunScope scope)
        {
            foreach (Action cleanup in scope.Snapshot())
            {
                try
                {
                    cleanup();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning("STA 超时清理项执行异常：{0}", ex.Message);
                }
            }
        }

        private static void HideThreadWindows(int nativeThreadId)
        {
            if (nativeThreadId == 0)
            {
                return;
            }

            try
            {
                Native.EnumThreadWindows(
                    nativeThreadId,
                    (hwnd, lParam) =>
                    {
                        Native.ShowWindowAsync(hwnd, Native.SwHide);
                        return true;
                    },
                    IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("隐藏残留 STA 线程窗口失败：{0}", ex.Message);
            }
        }

        private delegate bool EnumThreadWindowsProc(IntPtr hwnd, IntPtr lParam);

        private static class Native
        {
            internal const int SwHide = 0;

            [DllImport("kernel32.dll")]
            internal static extern int GetCurrentThreadId();

            [DllImport("user32.dll")]
            internal static extern bool EnumThreadWindows(int threadId, EnumThreadWindowsProc callback, IntPtr lParam);

            [DllImport("user32.dll")]
            internal static extern bool ShowWindowAsync(IntPtr hwnd, int command);
        }

        /// <summary>
        /// 泵送一次 WPF Dispatcher 消息队列（不含 DoEvents，纯 WPF DispatcherFrame）。
        /// </summary>
        public static void PumpEventsOnce(Dispatcher dispatcher)
        {
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                return;
            }

            DispatcherFrame frame = new DispatcherFrame();
            dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        /// <summary>
        /// 在有界超时内持续泵送 Dispatcher 直到条件满足。
        /// </summary>
        public static bool WaitUntil(Dispatcher dispatcher, Func<bool> condition, int timeoutMs = 5000)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition())
                {
                    return true;
                }

                PumpEventsOnce(dispatcher);
                if (condition())
                {
                    return true;
                }

                Thread.Sleep(10);
            }

            return condition();
        }

        /// <summary>
        /// 创建用于托管 <see cref="VisionCanvasControl"/> 的离屏最小化无任务栏测试窗体。
        /// </summary>
        public static Window CreateTestHostWindow(UIElement content, double width = 480, double height = 360)
        {
            return new Window
            {
                Width = width,
                Height = height,
                Left = -2000,
                Top = -2000,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                Content = content
            };
        }

        /// <summary>
        /// 创建指定尺寸与常量灰度值的 8 位灰度图。
        /// </summary>
        public static HalconObjectGuard<HImage> CreateConstantByteImage(int widthPx, int heightPx, byte grayValue)
        {
            byte[] buffer = new byte[widthPx * heightPx];
            for (int i = 0; i < buffer.Length; i++)
            {
                buffer[i] = grayValue;
            }

            HalconImageService service = new HalconImageService();
            OperationResult<HalconObjectGuard<HImage>> res = service.CreateFromMono8Buffer(buffer, widthPx, heightPx);
            if (!res.IsSuccess)
            {
                throw new InvalidOperationException("创建测试灰度图失败：" + res.Message);
            }

            return res.Value;
        }

        /// <summary>
        /// 创建携带指定灰度值的 <see cref="VisionFrameSnapshot"/>。
        /// </summary>
        public static VisionFrameSnapshot CreateConstantSnapshot(
            int widthPx,
            int heightPx,
            byte grayValue,
            string sourceNodeName = "TestCamera",
            OverlayShapeDescriptor[] overlays = null,
            OverlayTextDescriptor[] texts = null)
        {
            using (HalconObjectGuard<HImage> imgGuard = CreateConstantByteImage(widthPx, heightPx, grayValue))
            {
                OperationResult<VisionFrameSnapshot> res = VisionFrameSnapshot.CreateOwnedCopy(
                    imgGuard.Value,
                    sourceNodeName,
                    overlays,
                    texts,
                    normalizeDisplayDomain: false);
                if (!res.IsSuccess)
                {
                    throw new InvalidOperationException("创建测试帧快照失败：" + res.Message);
                }

                return res.Value;
            }
        }

        /// <summary>
        /// 经真实 <see cref="PositionCorrectionService"/> 生成旋转降域图快照（HasReducedDomain == true）。
        /// </summary>
        public static VisionFrameSnapshot CreateRotatedReducedDomainSnapshot(int widthPx, int heightPx, byte grayValue)
        {
            using (HalconObjectGuard<HImage> imgGuard = CreateConstantByteImage(widthPx, heightPx, grayValue))
            {
                PositionCorrectionService service = new PositionCorrectionService();
                ImagePosePx referencePose = new ImagePosePx(heightPx * 0.5, widthPx * 0.5, 0.0);
                ImagePosePx currentPose = new ImagePosePx(heightPx * 0.5 + 12.0, widthPx * 0.5 - 8.0, 0.14);
                OperationResult<PositionCorrectionResult> corr = service.Correct(
                    imgGuard.Value,
                    new PositionCorrectionRequest(referencePose, currentPose, correctImage: true));

                if (!corr.IsSuccess || corr.Value.CorrectedImage == null)
                {
                    throw new InvalidOperationException("生成旋转降域图失败：" + corr.Message);
                }

                using (HalconObjectGuard<HImage> correctedGuard = corr.Value.CorrectedImage)
                {
                    OperationResult<VisionFrameSnapshot> snap = VisionFrameSnapshot.CreateOwnedCopy(
                        correctedGuard.Value,
                        "PositionCorrection",
                        normalizeDisplayDomain: false);
                    if (!snap.IsSuccess)
                    {
                        throw new InvalidOperationException("包装降域图快照失败：" + snap.Message);
                    }

                    return snap.Value;
                }
            }
        }

        /// <summary>
        /// 计算图像的平均灰度值（验证渲染视图非全黑）。
        /// </summary>
        public static double ComputeImageMeanGray(HImage image)
        {
            using (HRegion domain = image.GetDomain())
            {
                double deviation;
                return image.Intensity(domain, out deviation);
            }
        }
    }
}
