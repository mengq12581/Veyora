using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Devices;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Studio.B1b.Tests;
using Veyora.Studio.Wpf.Debugging;

namespace Veyora.StudioB1b.Debugging
{
    /// <summary>
    /// 离线调试运行引擎单测：真实离线采图、端口值/帧快照捕获、总线立即清零（ActiveGuards == 0）、
    /// 防重入、代际与序号递增、取消与有界排空、异常/取消路径帧释放与历史不可变性。
    /// 注：Studio / Studio 测试工程按依赖红线不直接引用 HalconDotNet 程序集，测试图像用纯托管 BMP 写入，
    /// 帧失效断言经 VisionFrameSnapshot 公开契约的 Image 属性探测。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class StudioDebugSessionTests
    {
        [TestMethod, Timeout(30000)]
        public async Task RunOnceAsync_OfflineCameraFlow_CapturesPortsAndOwnedFrame_AndResetsBus()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-ok");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 64, 12.0);
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> flow = NewFlow(
                    "采图流程",
                    CameraNode("n_0001", "相机0", "images/sample.bmp"),
                    ComputeNode("n_0002", "计算0", "2 + 3"));

                using (var session = new StudioDebugSession())
                {
                    Assert.IsFalse(session.IsRunning);
                    Assert.AreEqual(0, session.CurrentGenerationId);

                    StudioDebugRunResult result = await session.RunOnceAsync(flow, options, CancellationToken.None);

                    Assert.AreEqual(1, result.GenerationId);
                    Assert.AreEqual(1, session.CurrentGenerationId);
                    Assert.IsFalse(session.IsRunning, "运行返回后会话必须回到空闲状态");
                    Assert.IsTrue(result.OverallResult.IsSuccess, result.OverallResult.Message);
                    Assert.AreEqual(StudioNodeRunState.Ok, result.OverallState);
                    Assert.IsNull(result.FirstIssue);
                    Assert.AreEqual(2, result.NodeSnapshots.Count);
                    Assert.AreEqual(StudioNodeRunState.Ok, result.NodeSnapshots["n_0001"].State);
                    Assert.AreEqual(StudioNodeRunState.Ok, result.NodeSnapshots["n_0002"].State);
                    Assert.AreEqual("相机0", result.NodeSnapshots["n_0001"].NodeName);
                    Assert.AreEqual("计算0", result.NodeSnapshots["n_0002"].NodeName);

                    // 总线句柄必须已在返回前全部释放，帧副本独立存活。
                    Assert.AreEqual(0, result.RemainingBusGuardCount, "运行返回后不得残留任何 HALCON 图像守卫（ActiveGuards == 0）");
                    StudioRawRunOutputs raw = result.RawOutputs;
                    Assert.IsNotNull(raw);
                    Assert.AreEqual(1, raw.GenerationId);
                    Assert.IsFalse(raw.IsDisposed);

                    IReadOnlyDictionary<string, object> cameraPorts = raw.PortValues["n_0001"];
                    Assert.AreEqual(64, (int)cameraPorts["Width"]);
                    Assert.AreEqual(64, (int)cameraPorts["Height"]);
                    StringAssert.EndsWith((string)cameraPorts["SourcePath"], "sample.bmp");
                    Assert.IsFalse(cameraPorts.ContainsKey("Image"), "图像守卫不得进入纯托管端口值表");
                    Assert.IsFalse(cameraPorts.ContainsKey("FrameInfo"), "引用类型对象不得进入纯托管端口值表");
                    Assert.AreEqual(5.0, (double)raw.PortValues["n_0002"]["Result"]);

                    Assert.AreEqual(1, raw.CapturedFrames.Count);
                    StudioCapturedFrameEntry frame = raw.CapturedFrames[0];
                    Assert.AreEqual("n_0001", frame.NodeKey);
                    Assert.AreEqual("相机0", frame.NodeName);
                    Assert.AreEqual("Image", frame.PortName);
                    Assert.AreEqual("图像", frame.PortDisplayName);
                    Assert.IsFalse(frame.HasReducedDomain);
                    Assert.AreEqual(64, frame.Snapshot.WidthPx);
                    Assert.AreEqual(64, frame.Snapshot.HeightPx);
                    Assert.IsTrue(frame.Snapshot.ChannelCount >= 1);
                    Assert.AreEqual("相机0", frame.Snapshot.SourceNodeName);
                    AssertSnapshotReadable(frame.Snapshot);

                    StudioRunHistoryEntry entry = result.HistoryEntry;
                    Assert.IsNotNull(entry);
                    Assert.AreEqual(1, entry.SequenceNumber);
                    Assert.AreEqual(1, entry.GenerationId);
                    Assert.AreEqual("采图流程", entry.FlowName);
                    Assert.AreEqual(StudioNodeRunState.Ok, entry.OverallState);
                    Assert.AreEqual(2, entry.ExecutedNodeCount);
                    Assert.AreEqual(2, entry.TotalNodeCount);
                    Assert.AreEqual("全部通过", entry.FirstIssueSummary);
                    Assert.IsNull(entry.FirstIssue);
                    Assert.AreEqual("计算0.结果=5", entry.KeyMetricsSummary);
                    Assert.IsTrue(entry.TotalElapsedMs >= 0.0);

                    // 结果释放后独立副本必须失效；重复释放幂等安全。
                    result.Dispose();
                    Assert.IsTrue(raw.IsDisposed);
                    Assert.AreEqual(0, raw.CapturedFrames.Count);
                    AssertSnapshotDisposed(frame.Snapshot);
                    result.Dispose();
                    Assert.AreEqual(0, result.RemainingBusGuardCount);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task RunOnceAsync_MissingImage_MapsDeviceFaultToAlgorithmFailed_AndLocatesFirstIssue()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-missing");
            try
            {
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> flow = NewFlow(
                    "缺图流程",
                    CameraNode("n_0001", "相机0", "images/missing.bmp"),
                    ComputeNode("n_0002", "计算0", "1 + 1"));

                using (var session = new StudioDebugSession())
                {
                    StudioDebugRunResult result = await session.RunOnceAsync(flow, options, CancellationToken.None);
                    try
                    {
                        Assert.IsFalse(result.OverallResult.IsSuccess);
                        Assert.AreEqual(OperationFailureKind.DeviceFault, result.OverallResult.FailureKind);
                        Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, result.OverallState);
                        Assert.AreEqual(0, result.RemainingBusGuardCount);

                        StudioNodeRunSnapshot camera = result.NodeSnapshots["n_0001"];
                        Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, camera.State);
                        Assert.IsTrue(camera.WasExecuted);
                        Assert.AreEqual(OperationFailureKind.DeviceFault, camera.FailureKind);
                        Assert.AreEqual(CameraErrorCodes.FileNotFound, camera.ErrorCode);

                        StudioNodeRunSnapshot compute = result.NodeSnapshots["n_0002"];
                        Assert.AreEqual(StudioNodeRunState.Skipped, compute.State);
                        Assert.IsFalse(compute.WasExecuted);
                        Assert.AreEqual(0.0, compute.ElapsedMs);

                        Assert.IsNotNull(result.FirstIssue);
                        Assert.AreEqual("n_0001", result.FirstIssue.NodeId);
                        Assert.AreEqual("相机0", result.FirstIssue.NodeName);
                        Assert.AreEqual("n_0001", result.FirstIssue.TopLevelNodeId);
                        Assert.AreEqual("相机0", result.FirstIssue.NodePathText);
                        Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, result.FirstIssue.State);
                        Assert.AreEqual(OperationFailureKind.DeviceFault, result.FirstIssue.FailureKind);
                        Assert.AreEqual(CameraErrorCodes.FileNotFound, result.FirstIssue.ErrorCode);
                        StringAssert.Contains(result.FirstIssue.Message, "missing.bmp");
                        StringAssert.Contains(result.HistoryEntry.FirstIssueSummary, "相机0");
                        StringAssert.Contains(result.HistoryEntry.FirstIssueSummary, "[CAM_FILE_NOT_FOUND]");
                        Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, result.HistoryEntry.OverallState);
                        Assert.AreEqual(1, result.HistoryEntry.ExecutedNodeCount);
                        Assert.AreEqual(2, result.HistoryEntry.TotalNodeCount);
                        Assert.AreEqual("—", result.HistoryEntry.KeyMetricsSummary);
                        Assert.AreEqual(0, result.RawOutputs.CapturedFrames.Count);
                        Assert.AreEqual(0, result.RawOutputs.PortValues.Count);
                    }
                    finally
                    {
                        result.Dispose();
                    }
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task RunOnceAsync_BrokenNodeReference_MapsValidationError_ToAlgorithmFailed()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-broken-link");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 64, 12.0);
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> flow = NewFlow(
                    "断链流程",
                    CameraNode("n_0001", "相机0", "images/sample.bmp"),
                    MeasureCircleNode("n_0002", "测圆0", "@n_9999:Image"));

                using (var session = new StudioDebugSession())
                {
                    StudioDebugRunResult result = await session.RunOnceAsync(flow, options, CancellationToken.None);
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Ok, result.NodeSnapshots["n_0001"].State);
                        StudioNodeRunSnapshot measure = result.NodeSnapshots["n_0002"];
                        Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, measure.State);
                        Assert.IsTrue(measure.WasExecuted);
                        Assert.AreEqual(OperationFailureKind.ValidationError, measure.FailureKind);
                        Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", measure.ErrorCode);

                        Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, result.OverallState);
                        Assert.IsNotNull(result.FirstIssue);
                        Assert.AreEqual("n_0002", result.FirstIssue.NodeId);
                        Assert.AreEqual("测圆0", result.FirstIssue.NodePathText);
                        Assert.AreEqual(OperationFailureKind.ValidationError, result.FirstIssue.FailureKind);
                        Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", result.FirstIssue.ErrorCode);

                        Assert.AreEqual(0, result.RemainingBusGuardCount, "断链失败后总线图像守卫也必须已释放");
                        Assert.AreEqual(1, result.RawOutputs.CapturedFrames.Count, "断链前已成功节点帧副本仍应捕获");
                        Assert.IsTrue(result.RawOutputs.PortValues.ContainsKey("n_0001"));
                        Assert.IsFalse(result.RawOutputs.PortValues.ContainsKey("n_0002"));
                        AssertSnapshotReadable(result.RawOutputs.CapturedFrames[0].Snapshot);
                    }
                    finally
                    {
                        result.Dispose();
                    }
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task RunOnceAsync_ConcurrentCall_IsRejected_AndGenerationIncrementsSequentially()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-reentry");
            try
            {
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> flow = NewFlow("防重入流程", DelayNode("n_0001", "延时0", 400));

                using (var session = new StudioDebugSession())
                {
                    Task<StudioDebugRunResult> first = session.RunOnceAsync(flow, options, CancellationToken.None);
                    Assert.IsTrue(session.IsRunning, "启动后必须立即处于运行中状态");

                    Exception rejected = CaptureRunException(session, flow, options);
                    Assert.IsInstanceOfType(rejected, typeof(InvalidOperationException));
                    Assert.AreEqual(StudioDebugErrorCodes.AlreadyRunning, rejected.Message);

                    StudioDebugRunResult result = await first;
                    try
                    {
                        Assert.AreEqual(1, result.GenerationId);
                        Assert.AreEqual(StudioNodeRunState.Ok, result.OverallState);
                        Assert.AreEqual(1, result.HistoryEntry.SequenceNumber);
                        Assert.AreEqual(0, result.RemainingBusGuardCount);
                    }
                    finally
                    {
                        result.Dispose();
                    }

                    Assert.IsFalse(session.IsRunning);
                    Assert.AreEqual(1, session.CurrentGenerationId);

                    StudioDebugRunResult second = await session.RunOnceAsync(flow, options, CancellationToken.None);
                    try
                    {
                        Assert.AreEqual(2, second.GenerationId);
                        Assert.AreEqual(2, second.HistoryEntry.SequenceNumber);
                        Assert.AreEqual(2, session.CurrentGenerationId);
                        Assert.AreEqual(StudioNodeRunState.Ok, second.OverallState);
                    }
                    finally
                    {
                        second.Dispose();
                    }
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task RunOnceAsync_RequestCancel_MidRun_ReturnsCanceledResult_AndSkipsDownstream()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-cancel");
            try
            {
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> flow = NewFlow(
                    "取消流程",
                    DelayNode("n_0001", "延时0", 5000),
                    DelayNode("n_0002", "延时1", 50));

                using (var session = new StudioDebugSession())
                {
                    Task<StudioDebugRunResult> runTask = session.RunOnceAsync(flow, options, CancellationToken.None);
                    await WaitUntilAsync(() => session.IsRunning, 2000, "等待运行开始");
                    await Task.Delay(120);
                    session.RequestCancelCurrent();
                    await AwaitBounded(runTask, 5000, "取消后应快速返回");

                    StudioDebugRunResult result = await runTask;
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Canceled, result.OverallState);
                        Assert.AreEqual(StudioNodeRunState.Canceled, result.NodeSnapshots["n_0001"].State);
                        Assert.IsTrue(result.NodeSnapshots["n_0001"].WasExecuted);
                        Assert.AreEqual(OperationFailureKind.UserCanceled, result.NodeSnapshots["n_0001"].FailureKind);
                        Assert.AreEqual(StudioNodeRunState.Skipped, result.NodeSnapshots["n_0002"].State);
                        Assert.IsFalse(result.NodeSnapshots["n_0002"].WasExecuted);
                        Assert.IsNotNull(result.FirstIssue);
                        Assert.AreEqual("n_0001", result.FirstIssue.NodeId);
                        Assert.AreEqual("延时0", result.FirstIssue.NodePathText);
                        Assert.AreEqual(StudioNodeRunState.Canceled, result.FirstIssue.State);
                        Assert.AreEqual(StudioNodeRunState.Canceled, result.HistoryEntry.OverallState);
                        Assert.IsTrue(result.TotalElapsedMs < 3000.0, "取消必须及时生效，实际耗时 " + result.TotalElapsedMs);
                    }
                    finally
                    {
                        result.Dispose();
                    }

                    Assert.IsFalse(session.IsRunning);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task RunOnceAsync_PreCanceledToken_ReturnsCanceledOverall_WithoutReports()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-precancel");
            try
            {
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> flow = NewFlow("预取消流程", DelayNode("n_0001", "延时0", 0));

                using (var session = new StudioDebugSession())
                using (var cts = new CancellationTokenSource())
                {
                    cts.Cancel();
                    StudioDebugRunResult result = await session.RunOnceAsync(flow, options, cts.Token);
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Canceled, result.OverallState);
                        Assert.AreEqual(StudioNodeRunState.NotRun, result.NodeSnapshots["n_0001"].State);
                        Assert.IsNull(result.FirstIssue);
                        StringAssert.Contains(result.HistoryEntry.FirstIssueSummary, "[USER_CANCELED]");
                        Assert.AreEqual(StudioNodeRunState.Canceled, result.HistoryEntry.OverallState);
                        Assert.AreEqual(0, result.RawOutputs.CapturedFrames.Count);
                        Assert.AreEqual(0, result.RemainingBusGuardCount);
                    }
                    finally
                    {
                        result.Dispose();
                    }

                    Assert.IsFalse(session.IsRunning);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task RunOnceAsync_CameraSucceededThenCanceled_CapturesFrame_AndReleasesBusImmediately()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-frame-cancel");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 64, 12.0);
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> flow = NewFlow(
                    "采图后取消",
                    CameraNode("n_0001", "相机0", "images/sample.bmp"),
                    DelayNode("n_0002", "延时0", 10000));

                using (var session = new StudioDebugSession())
                {
                    Task<StudioDebugRunResult> runTask = session.RunOnceAsync(flow, options, CancellationToken.None);
                    // 相机读取 64x64 BMP 仅数毫秒；等待充足窗口后再取消可稳定命中长延时节点。
                    await Task.Delay(700);
                    session.RequestCancelCurrent();
                    await AwaitBounded(runTask, 5000, "取消后应快速返回");

                    StudioDebugRunResult result = await runTask;
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Canceled, result.OverallState);
                        Assert.AreEqual(StudioNodeRunState.Ok, result.NodeSnapshots["n_0001"].State);
                        Assert.AreEqual(StudioNodeRunState.Canceled, result.NodeSnapshots["n_0002"].State);

                        // 运行返回前总线已被清空：原生守卫全部释放，独立帧副本仍可访问。
                        Assert.AreEqual(0, result.RemainingBusGuardCount, "取消路径也不得把总线图像守卫带出运行");
                        Assert.AreEqual(1, result.RawOutputs.CapturedFrames.Count);
                        StudioCapturedFrameEntry frame = result.RawOutputs.CapturedFrames[0];
                        Assert.AreEqual("n_0001", frame.NodeKey);
                        Assert.AreEqual(64, frame.Snapshot.WidthPx);
                        AssertSnapshotReadable(frame.Snapshot);

                        result.Dispose();
                        AssertSnapshotDisposed(frame.Snapshot);
                        result.Dispose();
                    }
                    finally
                    {
                        result.Dispose();
                    }
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task RunOnceAsync_ProjectBaseDirectoryChanged_RebuildsEnvironment_AndReusesWithinSameDirectory()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-base-dir");
            try
            {
                string dirA = Path.Combine(workDirectory, "project-a");
                string dirB = Path.Combine(workDirectory, "project-b");
                CreateSyntheticBmp(Path.Combine(dirA, "images"), "sample.bmp", 64, 12.0);
                Directory.CreateDirectory(dirB);
                var optionsA = new StudioDebugRunOptions(dirA);
                var optionsB = new StudioDebugRunOptions(dirB);
                ProjectFlow<JObject> flow = NewFlow("基准目录流程", CameraNode("n_0001", "相机0", "images/sample.bmp"));

                using (var session = new StudioDebugSession())
                {
                    StudioDebugRunResult first = await session.RunOnceAsync(flow, optionsA, CancellationToken.None);
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Ok, first.OverallState);
                        Assert.AreEqual(1, first.RawOutputs.CapturedFrames.Count);
                        Assert.AreEqual(0, first.RemainingBusGuardCount);
                    }
                    finally
                    {
                        first.Dispose();
                    }

                    // 同目录复用执行环境：再次运行仍成功并重新捕获独立帧。
                    StudioDebugRunResult second = await session.RunOnceAsync(flow, optionsA, CancellationToken.None);
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Ok, second.OverallState);
                        Assert.AreEqual(2, second.GenerationId);
                        Assert.AreEqual(1, second.RawOutputs.CapturedFrames.Count);
                        Assert.AreEqual(0, second.RemainingBusGuardCount);
                    }
                    finally
                    {
                        second.Dispose();
                    }

                    // 切换工程目录必须重建执行环境（旧环境仍指向 dirA，否则会误读旧图）。
                    StudioDebugRunResult third = await session.RunOnceAsync(flow, optionsB, CancellationToken.None);
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, third.OverallState);
                        Assert.IsNotNull(third.FirstIssue);
                        Assert.AreEqual(CameraErrorCodes.FileNotFound, third.FirstIssue.ErrorCode);
                        Assert.AreEqual(0, third.RawOutputs.CapturedFrames.Count);
                        Assert.AreEqual(0, third.RemainingBusGuardCount);
                    }
                    finally
                    {
                        third.Dispose();
                    }

                    StudioDebugRunResult fourth = await session.RunOnceAsync(flow, optionsA, CancellationToken.None);
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Ok, fourth.OverallState, "切回原目录后应重建环境并恢复正常");
                        Assert.AreEqual(4, fourth.GenerationId);
                        Assert.AreEqual(0, fourth.RemainingBusGuardCount);
                    }
                    finally
                    {
                        fourth.Dispose();
                    }
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task StopAndDrainAsync_CancelsInFlight_DrainsBounded_AndSessionStaysUsable()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-drain");
            try
            {
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> flow = NewFlow("排空流程", DelayNode("n_0001", "延时0", 5000));

                using (var session = new StudioDebugSession())
                {
                    Task<StudioDebugRunResult> runTask = session.RunOnceAsync(flow, options, CancellationToken.None);
                    await WaitUntilAsync(() => session.IsRunning, 2000, "等待运行开始");
                    await Task.Delay(80);

                    var stopwatch = Stopwatch.StartNew();
                    bool drained = await session.StopAndDrainAsync(3000);
                    stopwatch.Stop();
                    Assert.IsTrue(drained, "3 秒内应完成取消与排空");
                    Assert.IsTrue(stopwatch.ElapsedMilliseconds < 3000, "有界排空耗时过长：" + stopwatch.ElapsedMilliseconds);

                    await AwaitBounded(runTask, 2000, "排空后运行任务必须已结束");
                    StudioDebugRunResult canceled = await runTask;
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Canceled, canceled.OverallState);
                    }
                    finally
                    {
                        canceled.Dispose();
                    }

                    Assert.IsFalse(session.IsRunning);
                    Assert.IsTrue(await session.StopAndDrainAsync(), "空闲排空应立即返回 true");
                    await Assert.ThrowsExceptionAsync<ArgumentOutOfRangeException>(() => session.StopAndDrainAsync(-1));

                    // 未释放的会话在排空后仍可继续发起新一轮运行并按需重建执行环境。
                    ProjectFlow<JObject> nextFlow = NewFlow("续跑流程", DelayNode("n_0010", "延时0", 0));
                    StudioDebugRunResult next = await session.RunOnceAsync(nextFlow, options, CancellationToken.None);
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Ok, next.OverallState);
                        Assert.AreEqual(2, next.GenerationId);
                        Assert.AreEqual(2, next.HistoryEntry.SequenceNumber);
                        Assert.AreEqual(0, next.RemainingBusGuardCount);
                    }
                    finally
                    {
                        next.Dispose();
                    }
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task Dispose_CancelsInFlight_Bounded_IsIdempotent_AndRejectsFurtherRuns()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("debug-session-dispose");
            try
            {
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> flow = NewFlow("关窗流程", DelayNode("n_0001", "延时0", 5000));

                var session = new StudioDebugSession();
                Task<StudioDebugRunResult> runTask = session.RunOnceAsync(flow, options, CancellationToken.None);
                await WaitUntilAsync(() => session.IsRunning, 2000, "等待运行开始");
                await Task.Delay(80);

                var stopwatch = Stopwatch.StartNew();
                session.Dispose();
                stopwatch.Stop();
                Assert.IsTrue(stopwatch.ElapsedMilliseconds < 3000, "关窗释放必须有界返回：" + stopwatch.ElapsedMilliseconds);

                await AwaitBounded(runTask, 2000, "关窗释放后运行任务必须已结束");
                StudioDebugRunResult canceled = await runTask;
                try
                {
                    Assert.AreEqual(StudioNodeRunState.Canceled, canceled.OverallState);
                    Assert.AreEqual(StudioNodeRunState.Canceled, canceled.NodeSnapshots["n_0001"].State);
                }
                finally
                {
                    canceled.Dispose();
                }

                Assert.IsFalse(session.IsRunning);
                session.Dispose();
                session.Dispose();

                Exception rejected = CaptureRunException(session, flow, options);
                Assert.IsInstanceOfType(rejected, typeof(ObjectDisposedException));

                await session.StopAndDrainAsync();
                using (var fresh = new StudioDebugSession())
                {
                    fresh.Dispose();
                    fresh.Dispose();
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        private static void AssertSnapshotReadable(VisionFrameSnapshot snapshot)
        {
            PropertyInfo imageProperty = ImageProperty();
            Assert.IsNotNull(imageProperty.GetValue(snapshot), "有效帧快照必须持有可读位图");
        }

        private static void AssertSnapshotDisposed(VisionFrameSnapshot snapshot)
        {
            PropertyInfo imageProperty = ImageProperty();
            TargetInvocationException failure = Assert.ThrowsException<TargetInvocationException>(() => imageProperty.GetValue(snapshot));
            Assert.IsInstanceOfType(failure.InnerException, typeof(ObjectDisposedException), "已释放帧快照不得再暴露位图");
        }

        private static PropertyInfo ImageProperty()
        {
            PropertyInfo property = typeof(VisionFrameSnapshot).GetProperty("Image", BindingFlags.Public | BindingFlags.Instance);
            Assert.IsNotNull(property, "VisionFrameSnapshot 必须公开 Image 属性");
            return property;
        }

        private static Exception CaptureRunException(StudioDebugSession session, ProjectFlow<JObject> flow, StudioDebugRunOptions options)
        {
            try
            {
                _ = session.RunOnceAsync(flow, options, CancellationToken.None);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs, string description)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > timeoutMs)
                {
                    Assert.Fail("等待条件超时（" + timeoutMs + " ms）：" + description);
                }

                await Task.Delay(10);
            }
        }

        private static async Task AwaitBounded(Task task, int timeoutMs, string description)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.AreSame(task, completed, "等待超时（" + timeoutMs + " ms）：" + description);
        }

        /// <summary>纯托管写入 24 位未压缩 BMP 灰度圆斑样图（不依赖 HalconDotNet 编译引用）。</summary>
        private static void CreateSyntheticBmp(string directory, string fileName, int size, double radius)
        {
            Directory.CreateDirectory(directory);
            const int HeaderSize = 54;
            int rowBytes = ((size * 3) + 3) / 4 * 4;
            int pixelBytes = rowBytes * size;
            byte[] data = new byte[HeaderSize + pixelBytes];
            data[0] = (byte)'B';
            data[1] = (byte)'M';
            WriteInt32(data, 2, data.Length);
            WriteInt32(data, 10, HeaderSize);
            WriteInt32(data, 14, 40);
            WriteInt32(data, 18, size);
            WriteInt32(data, 22, size);
            WriteInt16(data, 26, 1);
            WriteInt16(data, 28, 24);
            WriteInt32(data, 34, pixelBytes);

            double center = (size - 1) / 2.0;
            for (int row = 0; row < size; row++)
            {
                int targetRow = size - 1 - row;
                int rowOffset = HeaderSize + (targetRow * rowBytes);
                for (int column = 0; column < size; column++)
                {
                    double dx = column - center;
                    double dy = row - center;
                    byte level = (byte)(Math.Sqrt((dx * dx) + (dy * dy)) <= radius ? 180 : 30);
                    int offset = rowOffset + (column * 3);
                    data[offset] = level;
                    data[offset + 1] = level;
                    data[offset + 2] = level;
                }
            }

            File.WriteAllBytes(Path.Combine(directory, fileName), data);
        }

        private static void WriteInt32(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void WriteInt16(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
        }

        private static ProjectFlow<JObject> NewFlow(string name, params ProjectNode[] nodes)
        {
            var flow = new ProjectFlow<JObject> { Name = name };
            if (nodes != null)
            {
                flow.Nodes.AddRange(nodes);
            }

            return flow;
        }

        private static ProjectNode CameraNode(string id, string name, string imagePath)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.Camera,
                Name = name,
                Parameters = new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = imagePath,
                    ["mForRead"] = true
                }
            };
        }

        private static ProjectNode ComputeNode(string id, string name, string expression)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = name,
                Parameters = new JObject { ["expression"] = expression }
            };
        }

        private static ProjectNode MeasureCircleNode(string id, string name, string imagesLink)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.MeasureCircle,
                Name = name,
                Parameters = new JObject { ["mImages"] = imagesLink }
            };
        }

        private static ProjectNode DelayNode(string id, string name, int durationMs)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.Delay,
                Name = name,
                Parameters = new JObject { ["durationMs"] = durationMs }
            };
        }
    }

    /// <summary>有界不可变运行历史存储单测：容量淘汰、最新在前、旧快照不可变、清空与按工程重置。</summary>
    [TestClass, DoNotParallelize]
    public sealed class StudioRunHistoryStoreTests
    {
        [TestMethod, Timeout(30000)]
        public async Task HistoryStore_KeepsNewestFirstBoundedSnapshot_AndNeverMutatesOldSnapshots()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("history-store");
            try
            {
                var store = new StudioRunHistoryStore(3);
                Assert.AreEqual(3, store.Capacity);
                Assert.AreEqual(0, store.Count);
                Assert.IsNull(store.Latest);
                Assert.IsNull(store.ProjectKey);
                Assert.AreEqual(0, store.Entries.Count);

                ProjectFlow<JObject> flow = NewFlow("历史流程", DelayNode("n_0001", "延时0", 0));
                var options = new StudioDebugRunOptions(workDirectory);
                var entries = new List<StudioRunHistoryEntry>();
                using (var session = new StudioDebugSession())
                {
                    for (int i = 0; i < 5; i++)
                    {
                        StudioDebugRunResult result = await session.RunOnceAsync(flow, options, CancellationToken.None);
                        entries.Add(result.HistoryEntry);
                        Assert.AreSame(result.HistoryEntry, store.Add(result.HistoryEntry));
                        result.Dispose();
                    }
                }

                Assert.AreEqual(1, entries[0].SequenceNumber);
                Assert.AreEqual(5, entries[4].SequenceNumber);
                Assert.AreEqual(5, entries[4].GenerationId);
                Assert.AreEqual("历史流程", entries[4].FlowName);
                Assert.AreEqual(StudioNodeRunState.Ok, entries[4].OverallState);
                Assert.AreEqual(1, entries[4].ExecutedNodeCount);
                Assert.AreEqual(1, entries[4].TotalNodeCount);
                Assert.AreEqual("全部通过", entries[4].FirstIssueSummary);
                Assert.IsNull(entries[4].FirstIssue);
                Assert.AreEqual("—", entries[4].KeyMetricsSummary);
                Assert.IsTrue(entries[4].Timestamp > DateTimeOffset.MinValue);

                // 有界淘汰最旧记录：仅保留最新 3 条且最新在前。
                Assert.AreEqual(3, store.Count);
                Assert.AreSame(entries[4], store.Entries[0]);
                Assert.AreSame(entries[3], store.Entries[1]);
                Assert.AreSame(entries[2], store.Entries[2]);
                Assert.AreSame(entries[4], store.Latest);

                // 已取出的历史快照不可被外部修改，也不受后续写入影响。
                IReadOnlyList<StudioRunHistoryEntry> snapshot = store.Entries;
                Assert.ThrowsException<NotSupportedException>(() => ((IList<StudioRunHistoryEntry>)snapshot)[0] = null);
                Assert.ThrowsException<NotSupportedException>(() => ((IList<StudioRunHistoryEntry>)snapshot).Add(entries[0]));

                store.Add(entries[0]);
                Assert.AreEqual(3, snapshot.Count, "旧快照在后续写入后必须保持不变");
                Assert.AreSame(entries[4], snapshot[0]);
                Assert.AreSame(entries[2], snapshot[2]);
                Assert.AreSame(entries[0], store.Entries[0]);
                Assert.AreSame(entries[4], store.Entries[1]);
                Assert.AreSame(entries[3], store.Entries[2], "容量 3 写入新记录后最旧的 entries[2] 被淘汰");
                Assert.AreEqual(3, store.Count);

                store.Clear();
                Assert.AreEqual(0, store.Count);
                Assert.IsNull(store.Latest);
                Assert.AreEqual(0, store.Entries.Count);
                Assert.AreEqual(3, snapshot.Count, "清空不得修改已取出的旧快照");

                store.Add(entries[1]);
                store.ResetForProject("工程甲.VY");
                Assert.AreEqual(0, store.Count);
                Assert.IsNull(store.Latest);
                Assert.AreEqual("工程甲.VY", store.ProjectKey);

                store.Add(entries[2]);
                store.ResetForProject("   ");
                Assert.AreEqual(0, store.Count);
                Assert.IsNull(store.ProjectKey);
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void HistoryStore_RejectsInvalidCapacityAndNullEntry()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new StudioRunHistoryStore(0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new StudioRunHistoryStore(-5));
            var store = new StudioRunHistoryStore(1);
            Assert.ThrowsException<ArgumentNullException>(() => store.Add(null));
            Assert.AreEqual(StudioRunHistoryStore.DefaultCapacity, new StudioRunHistoryStore().Capacity);
        }

        private static ProjectFlow<JObject> NewFlow(string name, params ProjectNode[] nodes)
        {
            var flow = new ProjectFlow<JObject> { Name = name };
            if (nodes != null)
            {
                flow.Nodes.AddRange(nodes);
            }

            return flow;
        }

        private static ProjectNode DelayNode(string id, string name, int durationMs)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.Delay,
                Name = name,
                Parameters = new JObject { ["durationMs"] = durationMs }
            };
        }
    }
}
