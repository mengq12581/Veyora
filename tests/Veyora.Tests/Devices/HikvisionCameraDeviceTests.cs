using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Devices;

namespace Veyora.Tests.Devices
{
    /// <summary>
    /// 海康相机状态机：同步回调、并发拒止、超时迟到帧隔离、恢复与深拷贝。
    /// </summary>
    [TestClass]
    public sealed class HikvisionCameraDeviceTests
    {
        private static HikvisionCameraDevice CreateDevice(FakeCameraTransport transport, IVeyoraLogger logger = null)
        {
            return new HikvisionCameraDevice("hik-01", transport, logger);
        }

        [TestMethod]
        public async Task DisconnectedSoftTrigger_ReturnsDeviceFaultWithoutTriggering()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CameraErrorCodes.NotConnected, result.ErrorCode);
                Assert.AreEqual(0, transport.TriggerCount);
            }
        }

        [TestMethod]
        public async Task OpenAndClose_UpdateConnectionState()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.AreEqual(DeviceConnectionState.Disconnected, camera.ConnectionState);
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                Assert.AreEqual(DeviceConnectionState.Connected, camera.ConnectionState);
                Assert.AreEqual(1, transport.OpenCount);
                Assert.IsTrue((await camera.CloseAsync(CancellationToken.None)).IsSuccess);
                Assert.AreEqual(DeviceConnectionState.Disconnected, camera.ConnectionState);
                Assert.AreEqual(1, transport.CloseCount);
            }
        }

        [TestMethod]
        public async Task SynchronousCallback_DeepCopiesBufferBeforeCallbackReturns()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.FrameWidth = 4;
            transport.FrameHeight = 3;
            transport.FramePixelFormat = PixelFormatKind.Mono8;
            transport.OverwriteBufferAfterCallback = true;
            transport.NextFrameSeq = 7;
            byte[] expected = FakeCameraTransport.BuildBytes(4, 3, PixelFormatKind.Mono8);

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);

                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual(PixelFormatKind.Mono8, result.Value.PixelFormat);
                Assert.AreEqual(4, result.Value.Metadata.WidthPx);
                Assert.AreEqual(3, result.Value.Metadata.HeightPx);
                Assert.AreEqual(7L, result.Value.Metadata.FrameSequence);
                Assert.AreEqual("hik-01", result.Value.Metadata.CameraId);
                Assert.IsNull(result.Value.SourceFilePath);
                CollectionAssert.AreEqual(expected, result.Value.PixelBuffer);
                Assert.AreEqual(1, transport.TriggerCount);
            }
        }

        [TestMethod]
        public async Task Rgb24Frame_CopiesAllChannelsAndMetadata()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.FrameWidth = 2;
            transport.FrameHeight = 2;
            transport.FramePixelFormat = PixelFormatKind.Rgb24;
            transport.OverwriteBufferAfterCallback = true;
            transport.NextFrameSeq = 3;
            byte[] expected = FakeCameraTransport.BuildBytes(2, 2, PixelFormatKind.Rgb24);

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);

                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual(PixelFormatKind.Rgb24, result.Value.PixelFormat);
                Assert.AreEqual(12, result.Value.PixelBuffer.Length);
                CollectionAssert.AreEqual(expected, result.Value.PixelBuffer);
                Assert.AreEqual(3L, result.Value.Metadata.FrameSequence);
            }
        }

        [TestMethod]
        public async Task MissingCallback_TimesOutAndClearsPendingSlot()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(60, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CameraErrorCodes.Timeout, result.ErrorCode);
                Assert.IsNull(result.Value);
                Assert.AreEqual(1, transport.TriggerCount);

                // 槽位已释放：下一次请求可立即下发软触发并成功。
                transport.AutoDeliverOnTrigger = true;
                OperationResult<CapturedFrame> recovered = await camera.CaptureFrameAsync(500, CancellationToken.None);
                Assert.IsTrue(recovered.IsSuccess);
                Assert.AreEqual(2, transport.TriggerCount);
            }
        }

        [TestMethod]
        public async Task IdleLateFrame_IsDroppedAndNotReusedByNextRequest()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                transport.AutoDeliverOnTrigger = false;

                // 空闲时到达的帧必须直接丢弃，不能缓存给下一次请求。
                transport.DeliverFrame(5);

                Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(600, CancellationToken.None);
                await Task.Delay(80);
                Assert.IsFalse(pending.IsCompleted, "空闲迟到帧不得被复用为本次采集结果");

                transport.DeliverFrame(6);
                OperationResult<CapturedFrame> result = await pending;
                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual(6L, result.Value.Metadata.FrameSequence);
            }
        }

        [TestMethod]
        public async Task StaleSequenceFrame_IsRejectedWhilePending()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                transport.AutoDeliverOnTrigger = false;

                // 空闲先观察到序号 5，下一次请求的最小允许序号即为 5。
                transport.DeliverFrame(5);
                Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(2000, CancellationToken.None);

                transport.DeliverFrame(5);
                transport.DeliverFrame(4);
                await Task.Delay(60);
                Assert.IsFalse(pending.IsCompleted, "旧序号迟到帧不得完成当前请求");

                transport.DeliverFrame(6);
                OperationResult<CapturedFrame> result = await pending;
                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual(6L, result.Value.Metadata.FrameSequence);
            }
        }

        [TestMethod]
        public async Task ConcurrentOverlap_ReturnsCamBusyWithoutRetrigger()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                Task<OperationResult<CapturedFrame>> first = camera.CaptureFrameAsync(2000, CancellationToken.None);
                Assert.AreEqual(1, transport.TriggerCount);

                OperationResult<CapturedFrame> second = await camera.CaptureFrameAsync(500, CancellationToken.None);

                Assert.IsFalse(second.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, second.FailureKind);
                Assert.AreEqual(CameraErrorCodes.Busy, second.ErrorCode);
                Assert.AreEqual(1, transport.TriggerCount, "并发重叠请求不得重发软触发");
                Assert.IsFalse(first.IsCompleted);

                transport.DeliverFrame(1);
                OperationResult<CapturedFrame> firstResult = await first;
                Assert.IsTrue(firstResult.IsSuccess);
                Assert.AreEqual(1L, firstResult.Value.Metadata.FrameSequence);
            }
        }

        [TestMethod]
        public async Task TimeoutThenLateFrame_IsDroppedAndNextRequestRecovers()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);

                OperationResult<CapturedFrame> timedOut = await camera.CaptureFrameAsync(60, CancellationToken.None);
                Assert.AreEqual(CameraErrorCodes.Timeout, timedOut.ErrorCode);

                // 超时后迟到帧（序号 4）到达时槽位已清空，直接丢弃。
                transport.DeliverFrame(4);

                Task<OperationResult<CapturedFrame>> next = camera.CaptureFrameAsync(2000, CancellationToken.None);
                // 即便旧序号 4 在 pending 期间再次到达，也因不大于 MinDriverFrameSeq 被丢弃。
                transport.DeliverFrame(4);
                await Task.Delay(60);
                Assert.IsFalse(next.IsCompleted);

                transport.DeliverFrame(5);
                OperationResult<CapturedFrame> recovered = await next;
                Assert.IsTrue(recovered.IsSuccess);
                Assert.AreEqual(5L, recovered.Value.Metadata.FrameSequence);
                Assert.AreEqual(2, transport.TriggerCount);
            }
        }

        [TestMethod]
        public async Task CancelDuringCapture_ReturnsUserCanceledAndClearsPending()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                using (CancellationTokenSource cts = new CancellationTokenSource())
                {
                    Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(5000, cts.Token);
                    cts.Cancel();
                    OperationResult<CapturedFrame> canceled = await pending;

                    Assert.IsFalse(canceled.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.UserCanceled, canceled.FailureKind);
                }

                transport.AutoDeliverOnTrigger = true;
                OperationResult<CapturedFrame> recovered = await camera.CaptureFrameAsync(500, CancellationToken.None);
                Assert.IsTrue(recovered.IsSuccess);
            }
        }

        [TestMethod]
        public async Task HardwareTriggerMode_SwitchesToSoftwareAndRestoresAfterSuccess()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.CurrentTriggerMode = CameraTriggerMode.HardwareRisingEdge;
            transport.AutoDeliverOnTrigger = true;
            transport.NextFrameSeq = 11;

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);

                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual(11L, result.Value.Metadata.FrameSequence);
                CollectionAssert.AreEqual(
                    new[] { CameraTriggerMode.Software, CameraTriggerMode.HardwareRisingEdge },
                    transport.TriggerModeHistory.ToArray());
                Assert.AreEqual(CameraTriggerMode.HardwareRisingEdge, transport.CurrentTriggerMode);
                Assert.AreEqual(CameraTriggerMode.HardwareRisingEdge, camera.TriggerMode);
            }
        }

        [TestMethod]
        public async Task HardwareTriggerMode_RestoresPreviousModeAfterTimeout()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.CurrentTriggerMode = CameraTriggerMode.Continuous;
            transport.AutoDeliverOnTrigger = false;

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(60, CancellationToken.None);

                Assert.AreEqual(CameraErrorCodes.Timeout, result.ErrorCode);
                CollectionAssert.AreEqual(
                    new[] { CameraTriggerMode.Software, CameraTriggerMode.Continuous },
                    transport.TriggerModeHistory.ToArray());
                Assert.AreEqual(CameraTriggerMode.Continuous, transport.CurrentTriggerMode);
            }
        }

        [TestMethod]
        public async Task TriggerFailure_ReturnsDeviceFaultAndRestoresTriggerMode()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.CurrentTriggerMode = CameraTriggerMode.HardwareFallingEdge;
            transport.FailTrigger = true;

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(1, transport.TriggerCount);
                Assert.AreEqual(CameraTriggerMode.HardwareFallingEdge, transport.CurrentTriggerMode);
            }
        }

        [TestMethod]
        public async Task TriggerModeSwitchFailure_ReturnsDeviceFaultWithoutTriggering()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.CurrentTriggerMode = CameraTriggerMode.HardwareRisingEdge;
            transport.FailSetTriggerMode = true;

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(0, transport.TriggerCount);
                CollectionAssert.AreEqual(new[] { CameraTriggerMode.Software }, transport.TriggerModeHistory.ToArray());
            }
        }

        [TestMethod]
        public async Task UnsupportedPixelFormat_ReturnsDeviceFault()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(1000, CancellationToken.None);
                transport.DeliverRaw(1, 4, 3, PixelFormatKind.Unknown, new byte[12], false);

                OperationResult<CapturedFrame> result = await pending;
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CameraErrorCodes.UnsupportedPixelFormat, result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task EmptyBuffer_ReturnsDeviceFault()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(1000, CancellationToken.None);
                transport.DeliverRaw(1, 4, 3, PixelFormatKind.Mono8, new byte[12], true);

                OperationResult<CapturedFrame> result = await pending;
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CameraErrorCodes.EmptyBuffer, result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task BufferTooSmall_ReturnsDeviceFault()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(1000, CancellationToken.None);
                transport.DeliverRaw(1, 4, 3, PixelFormatKind.Mono8, new byte[5], false);

                OperationResult<CapturedFrame> result = await pending;
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CameraErrorCodes.BufferTooSmall, result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task ZeroDriverSequence_IsAcceptedWhilePending()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(1000, CancellationToken.None);
                transport.DeliverFrame(0, FakeCameraTransport.BuildBytes(4, 3, PixelFormatKind.Mono8));

                OperationResult<CapturedFrame> result = await pending;
                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual(0L, result.Value.Metadata.FrameSequence);
            }
        }

        [TestMethod]
        public async Task SetTriggerModeAndApplySettings_DelegateToTransport()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.SetTriggerModeAsync(CameraTriggerMode.Software, CancellationToken.None)).IsSuccess);
                Assert.AreEqual(CameraTriggerMode.Software, transport.CurrentTriggerMode);

                CameraSettingsSnapshot settings = new CameraSettingsSnapshot(CameraTriggerMode.Continuous, 2000.0, 6.0, 30.0);
                Assert.IsTrue((await camera.ApplySettingsAsync(settings, CancellationToken.None)).IsSuccess);
                Assert.AreSame(settings, transport.LastAppliedSettings);
                Assert.AreEqual(CameraTriggerMode.Continuous, camera.TriggerMode);

                OperationResult nullSettings = await camera.ApplySettingsAsync(null, CancellationToken.None);
                Assert.AreEqual(OperationFailureKind.ValidationError, nullSettings.FailureKind);
            }
        }

        [TestMethod]
        public async Task CaptureOnceAsync_MapsMetadataAndFailure()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.NextFrameSeq = 9;
            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrameInfo> ok = await camera.CaptureOnceAsync(500, CancellationToken.None);
                Assert.IsTrue(ok.IsSuccess);
                Assert.AreEqual(9L, ok.Value.FrameSequence);
                Assert.AreEqual(4, ok.Value.WidthPx);
                Assert.AreEqual(3, ok.Value.HeightPx);

                transport.FailTrigger = true;
                OperationResult<CapturedFrameInfo> failed = await camera.CaptureOnceAsync(500, CancellationToken.None);
                Assert.IsFalse(failed.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, failed.FailureKind);
                Assert.IsNull(failed.Value);
            }
        }

        [TestMethod]
        public async Task Dispose_WhilePendingFailsRequestAndRejectsLaterCapture()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            HikvisionCameraDevice camera = CreateDevice(transport);
            Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
            Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(5000, CancellationToken.None);

            camera.Dispose();
            OperationResult<CapturedFrame> pendingResult = await pending;

            Assert.IsFalse(pendingResult.IsSuccess);
            Assert.AreEqual(OperationFailureKind.DeviceFault, pendingResult.FailureKind);
            Assert.AreEqual(CameraErrorCodes.Disposed, pendingResult.ErrorCode);
            Assert.IsTrue(transport.IsDisposed);
            Assert.AreEqual(1, transport.DisposeCount);

            OperationResult<CapturedFrame> afterDispose = await camera.CaptureFrameAsync(500, CancellationToken.None);
            Assert.AreEqual(CameraErrorCodes.Disposed, afterDispose.ErrorCode);
        }

        [TestMethod]
        public async Task InternalTimeout_WhenTransportReturnsCanceled_IsDeviceFaultTimeout()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            transport.TriggerOverride = async ct =>
            {
                try
                {
                    await Task.Delay(5000, ct).ConfigureAwait(false);
                    return OperationResult.Ok();
                }
                catch (OperationCanceledException)
                {
                    return OperationResult.Canceled("传输层观察到 linkedCts 取消");
                }
            };

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(60, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CameraErrorCodes.Timeout, result.ErrorCode);
                Assert.AreNotEqual(OperationFailureKind.UserCanceled, result.FailureKind);
            }
        }

        [TestMethod]
        public async Task InternalTimeout_WhenTransportThrowsOperationCanceled_IsDeviceFaultTimeout()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            transport.TriggerOverride = async ct =>
            {
                await Task.Delay(5000, ct).ConfigureAwait(false);
                return OperationResult.Ok();
            };

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(60, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CameraErrorCodes.Timeout, result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task ExternalCancel_WhenTransportReturnsCanceled_IsUserCanceled()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.AutoDeliverOnTrigger = false;
            transport.TriggerOverride = async ct =>
            {
                try
                {
                    await Task.Delay(5000, ct).ConfigureAwait(false);
                    return OperationResult.Ok();
                }
                catch (OperationCanceledException)
                {
                    return OperationResult.Canceled("外部取消");
                }
            };

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                using (CancellationTokenSource cts = new CancellationTokenSource())
                {
                    Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(5000, cts.Token);
                    await Task.Delay(30);
                    cts.Cancel();
                    OperationResult<CapturedFrame> result = await pending;

                    Assert.IsFalse(result.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
                }
            }
        }

        [TestMethod]
        public async Task RestoreTriggerMode_CompletesBeforePendingSlotIsReleased()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.CurrentTriggerMode = CameraTriggerMode.HardwareRisingEdge;
            transport.AutoDeliverOnTrigger = false;
            TaskCompletionSource<OperationResult> restoreGate = new TaskCompletionSource<OperationResult>();
            TaskCompletionSource<bool> restoreStarted = new TaskCompletionSource<bool>();
            transport.SetTriggerModeOverride = (mode, ct) =>
            {
                if (mode == CameraTriggerMode.Software)
                {
                    transport.CurrentTriggerMode = mode;
                    return Task.FromResult(OperationResult.Ok());
                }

                restoreStarted.TrySetResult(true);
                return restoreGate.Task;
            };

            using (HikvisionCameraDevice camera = CreateDevice(transport))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                using (CancellationTokenSource cts = new CancellationTokenSource())
                {
                    Task<OperationResult<CapturedFrame>> first = camera.CaptureFrameAsync(5000, cts.Token);
                    cts.Cancel();
                    Assert.IsTrue(await AsyncWait.UntilAsync(() => restoreStarted.Task.IsCompleted));

                    // 恢复触发模式前态尚未完成时，新请求必须看到 CAM_BUSY 而不是抢占槽位。
                    OperationResult<CapturedFrame> overlapped = await camera.CaptureFrameAsync(300, CancellationToken.None);
                    Assert.IsFalse(overlapped.IsSuccess);
                    Assert.AreEqual(CameraErrorCodes.Busy, overlapped.ErrorCode);

                    restoreGate.TrySetResult(OperationResult.Ok());
                    OperationResult<CapturedFrame> firstResult = await first;
                    Assert.AreEqual(OperationFailureKind.UserCanceled, firstResult.FailureKind);
                }

                transport.AutoDeliverOnTrigger = true;
                OperationResult<CapturedFrame> recovered = await camera.CaptureFrameAsync(500, CancellationToken.None);
                Assert.IsTrue(recovered.IsSuccess);
            }
        }

        [TestMethod]
        public async Task DisposeDuringTriggerCallback_ReturnsDisposedAndSkipsTriggerModeRestore()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            transport.CurrentTriggerMode = CameraTriggerMode.HardwareRisingEdge;
            transport.AutoDeliverOnTrigger = false;
            HikvisionCameraDevice camera = CreateDevice(transport);
            transport.TriggerOverride = ct =>
            {
                camera.Dispose();
                return Task.FromResult(OperationResult.Ok());
            };

            Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
            OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(5000, CancellationToken.None);

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
            Assert.AreEqual(CameraErrorCodes.Disposed, result.ErrorCode);
            CollectionAssert.AreEqual(new[] { CameraTriggerMode.Software }, transport.TriggerModeHistory.ToArray());
            Assert.IsTrue(transport.IsDisposed);

            OperationResult<CapturedFrame> afterDispose = await camera.CaptureFrameAsync(500, CancellationToken.None);
            Assert.AreEqual(CameraErrorCodes.Disposed, afterDispose.ErrorCode);
        }

        [TestMethod]
        public async Task DisposeRace_ConcurrentCaptureAndDispose_NeverLeavesPendingSlotOrHangs()
        {
            for (int i = 0; i < 30; i++)
            {
                FakeCameraTransport transport = new FakeCameraTransport();
                transport.AutoDeliverOnTrigger = false;
                HikvisionCameraDevice camera = CreateDevice(transport);
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);

                Task<OperationResult<CapturedFrame>> capture = camera.CaptureFrameAsync(5000, CancellationToken.None);
                Task dispose = Task.Run(() => camera.Dispose());
                OperationResult<CapturedFrame> result = await capture;
                await dispose;

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.IsTrue(
                    result.ErrorCode == CameraErrorCodes.Disposed || result.ErrorCode == CameraErrorCodes.Timeout,
                    "意外错误码: " + result.ErrorCode);
                Assert.AreEqual(DeviceConnectionState.Disconnected, camera.ConnectionState);

                OperationResult<CapturedFrame> after = await camera.CaptureFrameAsync(500, CancellationToken.None);
                Assert.AreEqual(CameraErrorCodes.Disposed, after.ErrorCode);
            }
        }

        [TestMethod]
        public async Task DisposeThenConcurrentCaptures_AllRejectedWithoutTriggering()
        {
            for (int i = 0; i < 10; i++)
            {
                FakeCameraTransport transport = new FakeCameraTransport();
                HikvisionCameraDevice camera = CreateDevice(transport);
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                camera.Dispose();

                Task<OperationResult<CapturedFrame>>[] captures = new Task<OperationResult<CapturedFrame>>[8];
                for (int j = 0; j < captures.Length; j++)
                {
                    captures[j] = camera.CaptureFrameAsync(200, CancellationToken.None);
                }

                OperationResult<CapturedFrame>[] results = await Task.WhenAll(captures);
                foreach (OperationResult<CapturedFrame> result in results)
                {
                    Assert.IsFalse(result.IsSuccess);
                    Assert.AreEqual(CameraErrorCodes.Disposed, result.ErrorCode);
                }

                Assert.AreEqual(0, transport.TriggerCount);
            }
        }

        [TestMethod]
        public async Task IdleAndStaleLateFrames_ProduceDiagnosticLogs()
        {
            FakeCameraTransport transport = new FakeCameraTransport();
            RecordingLogSink sink = new RecordingLogSink();
            StructuredVeyoraLogger logger = new StructuredVeyoraLogger(VeyoraLogLevel.Trace, new ILogSink[] { sink });
            transport.AutoDeliverOnTrigger = false;

            using (HikvisionCameraDevice camera = CreateDevice(transport, logger))
            {
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                transport.DeliverFrame(5);
                Task<OperationResult<CapturedFrame>> pending = camera.CaptureFrameAsync(1000, CancellationToken.None);
                transport.DeliverFrame(5);
                transport.DeliverFrame(6);
                Assert.IsTrue((await pending).IsSuccess);
            }

            LogEntry[] entries = sink.Entries.ToArray();
            Assert.IsTrue(entries.Any(e => e.Level == VeyoraLogLevel.Debug && e.Message.Contains("丢弃空闲迟到帧")));
            Assert.IsTrue(entries.Any(e => e.Level == VeyoraLogLevel.Warn && e.Message.Contains("丢弃旧序号迟到帧")));
        }
    }
}
