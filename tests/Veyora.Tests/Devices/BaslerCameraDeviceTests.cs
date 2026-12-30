using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Devices;

namespace Veyora.Tests.Devices
{
    /// <summary>
    /// Basler 相机设备复用同一序号隔离状态机的回归验证。
    /// </summary>
    [TestClass]
    public sealed class BaslerCameraDeviceTests
    {
        [TestMethod]
        public async Task SynchronousCallback_ReturnsDeepCopiedFrame()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.FrameWidth = 3;
            transport.FrameHeight = 2;
            transport.OverwriteBufferAfterCallback = true;
            transport.NextFrameSeq = 4;
            byte[] expected = FakeCameraTransport.BuildBytes(3, 2, PixelFormatKind.Mono8);

            using (BaslerCameraDevice camera = new BaslerCameraDevice("basler-01", transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);

                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual("basler-01", result.Value.Metadata.CameraId);
                Assert.AreEqual(4L, result.Value.Metadata.FrameSequence);
                Assert.AreEqual(3, result.Value.Metadata.WidthPx);
                Assert.AreEqual(2, result.Value.Metadata.HeightPx);
                CollectionAssert.AreEqual(expected, result.Value.PixelBuffer);
                Assert.AreEqual(1, transport.TriggerCount);
            }
        }

        [TestMethod]
        public async Task ConcurrentOverlap_ReturnsCamBusyWithoutRetrigger()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (BaslerCameraDevice camera = new BaslerCameraDevice("basler-01", transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                Task<OperationResult<CapturedFrame>> first = camera.CaptureFrameAsync(2000, CancellationToken.None);
                OperationResult<CapturedFrame> second = await camera.CaptureFrameAsync(500, CancellationToken.None);

                Assert.IsFalse(second.IsSuccess);
                Assert.AreEqual(CameraErrorCodes.Busy, second.ErrorCode);
                Assert.AreEqual(1, transport.TriggerCount);

                transport.DeliverFrame(1);
                Assert.IsTrue((await first).IsSuccess);
            }
        }

        [TestMethod]
        public async Task HardwareTriggerMode_RestoresPreviousModeAfterTimeout()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.CurrentTriggerMode = CameraTriggerMode.HardwareRisingEdge;
            transport.AutoDeliverOnTrigger = false;
            using (BaslerCameraDevice camera = new BaslerCameraDevice("basler-01", transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(60, CancellationToken.None);

                Assert.AreEqual(CameraErrorCodes.Timeout, result.ErrorCode);
                CollectionAssert.AreEqual(
                    new[] { CameraTriggerMode.Software, CameraTriggerMode.HardwareRisingEdge },
                    ToArray(transport.TriggerModeHistory));
                Assert.AreEqual(CameraTriggerMode.HardwareRisingEdge, transport.CurrentTriggerMode);
            }
        }

        [TestMethod]
        public async Task CancelDuringCapture_ReturnsUserCanceledAndRecovers()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (BaslerCameraDevice camera = new BaslerCameraDevice("basler-01", transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                using (CancellationTokenSource cts = new CancellationTokenSource())
                {
                    Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(5000, cts.Token);
                    cts.Cancel();
                    OperationResult<CapturedFrame> canceled = await pending;
                    Assert.AreEqual(OperationFailureKind.UserCanceled, canceled.FailureKind);
                }

                transport.AutoDeliverOnTrigger = true;
                Assert.IsTrue((await camera.CaptureFrameAsync(500, CancellationToken.None)).IsSuccess);
            }
        }

        [TestMethod]
        public async Task Dispose_UnsubscribesTransportCallbackAndDisposesTransport()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            BaslerCameraDevice camera = new BaslerCameraDevice("basler-01", transport);
            Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
            camera.Dispose();

            Assert.IsTrue(transport.IsDisposed);
            transport.DeliverFrame(3);
            OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);
            Assert.AreEqual(CameraErrorCodes.Disposed, result.ErrorCode);
        }

        private static CameraTriggerMode[] ToArray(System.Collections.Generic.IReadOnlyList<CameraTriggerMode> list)
        {
            CameraTriggerMode[] copy = new CameraTriggerMode[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                copy[i] = list[i];
            }

            return copy;
        }
    }
}
