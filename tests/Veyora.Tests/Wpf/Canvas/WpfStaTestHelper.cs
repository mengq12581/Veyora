using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Halcon;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Tests.Wpf.Canvas
{
    /// <summary>
    /// WPF STA 单测辅助工具：在隔离 STA 线程中驱动真实 WPF 视觉树与 HALCON 18.11 原生画布，
    /// 并在退出时确定性关闭 Dispatcher，杜绝后台窗口残留。
    /// </summary>
    internal static class WpfStaTestHelper
    {
        private const int DefaultStaTimeoutMs = 30000;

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
            using (ManualResetEventSlim done = new ManualResetEventSlim(false))
            {
                Thread staThread = new Thread(() =>
                {
                    Dispatcher currentDispatcher = Dispatcher.CurrentDispatcher;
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
                        try
                        {
                            PumpEventsOnce(currentDispatcher);
                            currentDispatcher.InvokeShutdown();
                        }
                        catch (Exception ex)
                        {
                            Trace.TraceWarning("关闭 STA Dispatcher 时发生异常：{0}", ex);
                        }

                        done.Set();
                    }
                });

                staThread.SetApartmentState(ApartmentState.STA);
                staThread.IsBackground = true;
                staThread.Start();

                if (!done.Wait(timeoutMs))
                {
                    throw new TimeoutException("STA 单元测试执行超时（超过 " + timeoutMs + " ms）。");
                }

                staThread.Join(2000);
            }

            if (captured != null)
            {
                captured.Throw();
            }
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
