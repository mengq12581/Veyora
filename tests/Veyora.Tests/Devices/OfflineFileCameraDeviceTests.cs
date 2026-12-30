using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Devices;

namespace Veyora.Tests.Devices
{
    /// <summary>
    /// 离线文件回放相机：单图、目录循环、只读覆盖路径与缺图/空目录不返回旧图。
    /// </summary>
    [TestClass]
    public sealed class OfflineFileCameraDeviceTests
    {
        [TestMethod]
        public async Task SingleFile_ReturnsFileReferenceAndMonotonicSequence()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("sample.png", "image-a");
                MutableClock clock = new MutableClock(new DateTimeOffset(2026, 12, 30, 1, 2, 3, TimeSpan.Zero));
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file, null, null, clock))
                {
                    Assert.AreEqual("cam-offline", camera.DeviceId);
                    Assert.AreEqual(CameraTriggerMode.Software, camera.TriggerMode);
                    OperationResult open = await camera.OpenAsync(CancellationToken.None);
                    Assert.IsTrue(open.IsSuccess);
                    Assert.AreEqual(DeviceConnectionState.Connected, camera.ConnectionState);

                    OperationResult<CapturedFrame> first = await camera.CaptureFrameAsync(500, CancellationToken.None);
                    OperationResult<CapturedFrame> second = await camera.CaptureFrameAsync(500, CancellationToken.None);

                    Assert.IsTrue(first.IsSuccess);
                    Assert.IsTrue(second.IsSuccess);
                    Assert.AreEqual(PixelFormatKind.FileReference, first.Value.PixelFormat);
                    Assert.IsNull(first.Value.PixelBuffer);
                    Assert.AreEqual(file, first.Value.SourceFilePath);
                    Assert.AreEqual("cam-offline", first.Value.Metadata.CameraId);
                    Assert.AreEqual(clock.UtcNow, first.Value.Metadata.CapturedAtUtc);
                    Assert.AreEqual(1L, first.Value.Metadata.FrameSequence);
                    Assert.AreEqual(2L, second.Value.Metadata.FrameSequence);
                }
            }
        }

        [TestMethod]
        public async Task Directory_CyclesImagesInDeterministicOrderAndSkipsOtherFiles()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string directory = workspace.CreateDirectory("replay");
                string fileA = workspace.WriteFile(@"replay\a.png", "a");
                string fileB = workspace.WriteFile(@"replay\b.jpg", "b");
                string fileC = workspace.WriteFile(@"replay\c.bmp", "c");
                workspace.WriteFile(@"replay\notes.txt", "ignored");

                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-dir", directory))
                {
                    Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                    string[] expected = new[] { fileA, fileB, fileC, fileA };
                    for (int i = 0; i < expected.Length; i++)
                    {
                        OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);
                        Assert.IsTrue(result.IsSuccess, "第 " + i + " 次采集应成功");
                        Assert.AreEqual(expected[i], result.Value.SourceFilePath);
                        Assert.AreEqual(i + 1L, result.Value.Metadata.FrameSequence);
                    }
                }
            }
        }

        [TestMethod]
        public async Task MissingFileAfterSuccessfulCapture_ReturnsDeviceFaultAndNeverOldFrame()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("only.png", "image");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file))
                {
                    Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                    OperationResult<CapturedFrame> first = await camera.CaptureFrameAsync(500, CancellationToken.None);
                    Assert.IsTrue(first.IsSuccess);

                    File.Delete(file);
                    OperationResult<CapturedFrame> second = await camera.CaptureFrameAsync(500, CancellationToken.None);

                    Assert.IsFalse(second.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.DeviceFault, second.FailureKind);
                    Assert.AreEqual(CameraErrorCodes.FileNotFound, second.ErrorCode);
                    Assert.IsNull(second.Value);
                }
            }
        }

        [TestMethod]
        public async Task EmptyDirectory_ReturnsDeviceFaultWithEmptyDirectoryCode()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string directory = workspace.CreateDirectory("empty");
                workspace.WriteFile(@"empty\readme.txt", "no images");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-empty", directory))
                {
                    Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                    OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);
                    Assert.IsFalse(result.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                    Assert.AreEqual(CameraErrorCodes.EmptyDirectory, result.ErrorCode);
                    Assert.IsNull(result.Value);
                }
            }
        }

        [TestMethod]
        public async Task OverrideFilePath_TakesPriorityAndDoesNotFallbackToReplayPath()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string replayFile = workspace.WriteFile("replay.png", "replay");
                string overrideFile = workspace.WriteFile("override.png", "override");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-override", replayFile, overrideFile))
                {
                    Assert.AreEqual(replayFile, camera.ReplayPath);
                    Assert.AreEqual(overrideFile, camera.OverrideFilePath);
                    Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);

                    OperationResult<CapturedFrame> first = await camera.CaptureFrameAsync(500, CancellationToken.None);
                    Assert.IsTrue(first.IsSuccess);
                    Assert.AreEqual(overrideFile, first.Value.SourceFilePath);

                    File.Delete(overrideFile);
                    OperationResult<CapturedFrame> second = await camera.CaptureFrameAsync(500, CancellationToken.None);
                    Assert.IsFalse(second.IsSuccess);
                    Assert.AreEqual(CameraErrorCodes.FileNotFound, second.ErrorCode);
                    Assert.IsNull(second.Value);
                    Assert.AreEqual(replayFile, camera.ReplayPath);
                }
            }
        }

        [TestMethod]
        public async Task CaptureWithoutOpen_ReturnsNotConnectedFault()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("sample.png", "image");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file))
                {
                    OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);
                    Assert.IsFalse(result.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                    Assert.AreEqual(CameraErrorCodes.NotConnected, result.ErrorCode);
                }
            }
        }

        [TestMethod]
        public async Task ClosedCamera_RejectsCapture()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("sample.png", "image");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file))
                {
                    Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                    Assert.IsTrue((await camera.CloseAsync(CancellationToken.None)).IsSuccess);
                    Assert.AreEqual(DeviceConnectionState.Disconnected, camera.ConnectionState);

                    OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);
                    Assert.IsFalse(result.IsSuccess);
                    Assert.AreEqual(CameraErrorCodes.NotConnected, result.ErrorCode);
                }
            }
        }

        [TestMethod]
        public async Task CanceledToken_ReturnsUserCanceled()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("sample.png", "image");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file))
                {
                    Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                    using (CancellationTokenSource cts = new CancellationTokenSource())
                    {
                        cts.Cancel();
                        OperationResult<CapturedFrame> capture = await camera.CaptureFrameAsync(500, cts.Token);
                        Assert.IsFalse(capture.IsSuccess);
                        Assert.AreEqual(OperationFailureKind.UserCanceled, capture.FailureKind);

                        OperationResult openCanceled = await camera.OpenAsync(cts.Token);
                        Assert.AreEqual(OperationFailureKind.UserCanceled, openCanceled.FailureKind);
                    }
                }
            }
        }

        [TestMethod]
        public async Task TriggerMode_OnlySoftwareSupported()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("sample.png", "image");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file))
                {
                    OperationResult software = await camera.SetTriggerModeAsync(CameraTriggerMode.Software, CancellationToken.None);
                    Assert.IsTrue(software.IsSuccess);
                    OperationResult hardware = await camera.SetTriggerModeAsync(CameraTriggerMode.HardwareRisingEdge, CancellationToken.None);
                    Assert.IsFalse(hardware.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.DeviceFault, hardware.FailureKind);
                    Assert.AreEqual(CameraErrorCodes.UnsupportedTriggerMode, hardware.ErrorCode);
                    Assert.AreEqual(CameraTriggerMode.Software, camera.TriggerMode);
                }
            }
        }

        [TestMethod]
        public async Task ApplySettings_StoresSoftwareSettingsAndRejectsHardwareTrigger()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("sample.png", "image");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file))
                {
                    OperationResult nullSettings = await camera.ApplySettingsAsync(null, CancellationToken.None);
                    Assert.AreEqual(OperationFailureKind.ValidationError, nullSettings.FailureKind);

                    CameraSettingsSnapshot settings = new CameraSettingsSnapshot(CameraTriggerMode.Software, 1200.5, 3.5, 15.0);
                    OperationResult applied = await camera.ApplySettingsAsync(settings, CancellationToken.None);
                    Assert.IsTrue(applied.IsSuccess);
                    Assert.AreSame(settings, camera.CurrentSettings);
                    Assert.AreEqual(1200.5, camera.CurrentSettings.ExposureTimeUs);

                    CameraSettingsSnapshot hardware = new CameraSettingsSnapshot(CameraTriggerMode.HardwareFallingEdge, 900.0, 1.0, 10.0);
                    OperationResult rejected = await camera.ApplySettingsAsync(hardware, CancellationToken.None);
                    Assert.AreEqual(OperationFailureKind.DeviceFault, rejected.FailureKind);
                    Assert.AreEqual(CameraErrorCodes.UnsupportedTriggerMode, rejected.ErrorCode);
                    Assert.AreSame(settings, camera.CurrentSettings);
                }
            }
        }

        [TestMethod]
        public async Task CaptureOnceAsync_MapsMetadataAndFailure()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("sample.png", "image");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file))
                {
                    Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                    OperationResult<CapturedFrameInfo> ok = await camera.CaptureOnceAsync(500, CancellationToken.None);
                    Assert.IsTrue(ok.IsSuccess);
                    Assert.AreEqual("cam-offline", ok.Value.CameraId);
                    Assert.AreEqual(1L, ok.Value.FrameSequence);

                    File.Delete(file);
                    OperationResult<CapturedFrameInfo> failed = await camera.CaptureOnceAsync(500, CancellationToken.None);
                    Assert.IsFalse(failed.IsSuccess);
                    Assert.AreEqual(CameraErrorCodes.FileNotFound, failed.ErrorCode);
                    Assert.IsNull(failed.Value);
                }
            }
        }

        [TestMethod]
        public async Task InvalidTimeout_ReturnsValidationError()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("sample.png", "image");
                using (OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file))
                {
                    Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                    OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(0, CancellationToken.None);
                    Assert.IsFalse(result.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.ValidationError, result.FailureKind);
                    Assert.AreEqual(CameraErrorCodes.InvalidTimeout, result.ErrorCode);
                }
            }
        }

        [TestMethod]
        public async Task Dispose_RejectsSubsequentOperations()
        {
            using (TestWorkspace workspace = new TestWorkspace())
            {
                string file = workspace.WriteFile("sample.png", "image");
                OfflineFileCameraDevice camera = new OfflineFileCameraDevice("cam-offline", file);
                Assert.IsTrue((await camera.OpenAsync(CancellationToken.None)).IsSuccess);
                camera.Dispose();
                camera.Dispose();

                OperationResult<CapturedFrame> result = await camera.CaptureFrameAsync(500, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CameraErrorCodes.Disposed, result.ErrorCode);
            }
        }
    }
}
