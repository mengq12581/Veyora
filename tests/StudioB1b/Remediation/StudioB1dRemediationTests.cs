using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Platform.FlowAdapters;
using Veyora.Platform.Projects;
using Veyora.Studio.B1b.Tests;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Controls;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Media;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;
using Veyora.StudioB1b.Media;
using Veyora.StudioB1b.Verification;

namespace Veyora.StudioB1b.Remediation
{
    /// <summary>
    /// B-1d 终审阻断项与视觉缺陷整改回归测试：
    /// 1) 失败/取消节点即使写入过部分端口值，结果行仍恒为“—”；
    /// 2) 运行中新建/打开/导入/保存/另存/新增流程命令禁用且异步入口拒绝；切工程前先排空旧运行，排空超时中止切换并保留旧会话；
    /// 3) 媒体转换异常时原始结果与其帧仍确定性释放（ActiveGuards == 0），适配器登记失败不破坏原始帧所有权；
    /// 4) 排空超时不放行关闭；在途任务退出后会话恢复接收新运行、VM 恢复可再次运行；
    /// 5) 关窗异步排空完成后经调度器延后触发二次关闭，不触发 Closing 同步重入异常；用户取消关闭时准确复位重入标记。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class StudioB1dRemediationTests
    {
        private const double HostWidth = 900.0;
        private const double HostHeight = 640.0;

        #region 1. 失败/取消节点输出端口强制“—”

        [TestMethod, Timeout(60000)]
        public async Task FailedAndCanceledNodes_WithPartialPortValues_AlwaysProjectDash()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("remediate-partial-ports");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dropService = new ToolNodeCreationService(descriptors);
                var dialogs = new FakeDialogService();
                var session = new FixedResultDebugSession();
                gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                vm = new StudioWindowViewModel(gateway, dialogs, descriptors, session);
                vm.NewProject();

                FlowNodeViewModel okNode = DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 0);
                FlowNodeViewModel failedNode = DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 1);
                FlowNodeViewModel canceledNode = DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 2);
                Assert.AreEqual(3, vm.Nodes.Count, "应创建 3 个数据计算节点");

                var snapshots = new Dictionary<string, StudioNodeRunSnapshot>(StringComparer.Ordinal)
                {
                    [okNode.NodeId] = CreateSnapshot(okNode.NodeId, okNode.Name, ToolTypeIds.DataCompute, StudioNodeRunState.Ok, true, OperationFailureKind.None, string.Empty, string.Empty),
                    [failedNode.NodeId] = CreateSnapshot(failedNode.NodeId, failedNode.Name, ToolTypeIds.DataCompute, StudioNodeRunState.AlgorithmFailed, true, OperationFailureKind.AlgorithmFailed, "TEST_ALGO_FAILED", "模拟节点写入部分端口后失败"),
                    [canceledNode.NodeId] = CreateSnapshot(canceledNode.NodeId, canceledNode.Name, ToolTypeIds.DataCompute, StudioNodeRunState.Canceled, true, OperationFailureKind.UserCanceled, "USER_CANCELED", "模拟节点写入部分端口后取消")
                };
                var portValues = new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal)
                {
                    [okNode.NodeId] = new Dictionary<string, object>(StringComparer.Ordinal) { [PlatformFlowPorts.Result] = 12.5 },
                    [failedNode.NodeId] = new Dictionary<string, object>(StringComparer.Ordinal) { [PlatformFlowPorts.Result] = 42.0 },
                    [canceledNode.NodeId] = new Dictionary<string, object>(StringComparer.Ordinal) { [PlatformFlowPorts.Result] = 7.0 }
                };
                session.Result = CreateRunResult(
                    1,
                    vm.SelectedFlow.Name,
                    StudioNodeRunState.AlgorithmFailed,
                    snapshots,
                    CreateRawOutputs(1, portValues, null),
                    0);

                StudioRunHistoryEntry entry = await vm.RunFlowAsync();
                Assert.IsNotNull(entry, "运行应返回历史摘要");
                Assert.IsFalse(vm.IsRunning, "运行结束后应退出运行态");
                Assert.AreEqual(0, dialogs.ErrorTitles.Count, "正常回填不应弹出错误：" + string.Join("|", dialogs.ErrorTitles));

                vm.SelectNode(okNode);
                PortRowViewModel okRow = vm.SelectedNodeOutputRows.FirstOrDefault(row => row.Name == PlatformFlowPorts.Result);
                Assert.IsNotNull(okRow, "计算节点应提供 Result 输出端口");
                Assert.IsTrue(okRow.HasValue, "OK 节点仍应回填真实输出值");
                Assert.AreEqual("12.5", okRow.ValueText);

                vm.SelectNode(failedNode);
                Assert.IsTrue(vm.SelectedNodeOutputRows.Count > 0, "算法失败节点应仍列出输出端口定义");
                Assert.IsTrue(
                    vm.SelectedNodeOutputRows.All(row => !row.HasValue && row.ValueText == "—"),
                    "算法失败节点即使已写入部分输出端口，结果列也必须恒为“—”："
                    + string.Join(",", vm.SelectedNodeOutputRows.Select(row => row.Name + "=" + row.ValueText)));

                vm.SelectNode(canceledNode);
                Assert.IsTrue(vm.SelectedNodeOutputRows.Count > 0, "已取消节点应仍列出输出端口定义");
                Assert.IsTrue(
                    vm.SelectedNodeOutputRows.All(row => !row.HasValue && row.ValueText == "—"),
                    "已取消节点即使已写入部分输出端口，结果列也必须恒为“—”："
                    + string.Join(",", vm.SelectedNodeOutputRows.Select(row => row.Name + "=" + row.ValueText)));
            }
            finally
            {
                if (vm != null)
                {
                    vm.Dispose();
                }

                if (gateway != null)
                {
                    gateway.Dispose();
                }

                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        #endregion

        #region 2. 运行中工程命令防护与切工程前排空顺序

        [TestMethod, Timeout(60000)]
        public async Task CommandsWhileRunning_ProjectIoAndAddFlowDisabled_AndAsyncEntriesRejected()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("remediate-command-guards");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dropService = new ToolNodeCreationService(descriptors);
                var dialogs = new FakeDialogService();
                var session = new ControllableDebugSession();
                gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                vm = new StudioWindowViewModel(gateway, dialogs, descriptors, session);
                vm.NewProject();
                DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 0);

                Assert.IsTrue(vm.NewProjectCommand.CanExecute(null), "空闲时新建命令应可用");
                Assert.IsTrue(vm.OpenProjectCommand.CanExecute(null), "空闲时打开命令应可用");
                Assert.IsTrue(vm.ImportLegacyProjectCommand.CanExecute(null), "空闲时导入命令应可用");
                Assert.IsTrue(vm.SaveCommand.CanExecute(null), "空闲时可编辑工程的保存命令应可用");
                Assert.IsTrue(vm.SaveAsCommand.CanExecute(null), "空闲时可编辑工程的另存命令应可用");
                Assert.IsTrue(vm.AddFlowCommand.CanExecute(null), "空闲时新增流程命令应可用 ");
                Assert.IsTrue(vm.RunFlowCommand.CanExecute(null), "空闲时应可运行流程");

                Task<StudioRunHistoryEntry> runTask = vm.RunFlowAsync();
                Assert.IsTrue(vm.IsRunning, "发起运行后应立刻进入运行态");

                Assert.IsFalse(vm.NewProjectCommand.CanExecute(null), "运行中新建工程命令必须禁用");
                Assert.IsFalse(vm.OpenProjectCommand.CanExecute(null), "运行中打开工程命令必须禁用");
                Assert.IsFalse(vm.ImportLegacyProjectCommand.CanExecute(null), "运行中导入旧工程命令必须禁用");
                Assert.IsFalse(vm.SaveCommand.CanExecute(null), "运行中保存命令必须禁用");
                Assert.IsFalse(vm.SaveAsCommand.CanExecute(null), "运行中另存命令必须禁用");
                Assert.IsFalse(vm.AddFlowCommand.CanExecute(null), "运行中新增流程命令必须禁用");
                Assert.IsFalse(vm.RunFlowCommand.CanExecute(null), "运行中不得重入再次运行");
                Assert.IsTrue(vm.StopFlowCommand.CanExecute(null), "运行中应允许请求停止");

                // 异步入口同样必须显式拒绝，不弹对话框、不触达网关。
                int saveAsRequestsBefore = dialogs.SaveAsRequests.Count;
                Assert.AreEqual(StudioWindowViewModel.SaveOutcome.Failed, await vm.SaveAsync(), "运行中异步保存入口必须拒绝");
                Assert.AreEqual(StudioWindowViewModel.SaveOutcome.Failed, await vm.SaveAsAsync(), "运行中异步另存入口必须拒绝");
                Assert.AreEqual(saveAsRequestsBefore, dialogs.SaveAsRequests.Count, "运行中保存入口不得弹出另存对话框");

                int openDialogBefore = dialogs.OpenDialogRequests;
                await vm.OpenProjectAsync();
                Assert.AreEqual(openDialogBefore, dialogs.OpenDialogRequests, "运行中异步打开入口必须在弹文件框前拒绝");

                int importDialogBefore = dialogs.ImportDialogRequests;
                await vm.ImportLegacyProjectAsync();
                Assert.AreEqual(importDialogBefore, dialogs.ImportDialogRequests, "运行中异步导入入口必须在弹文件框前拒绝");

                int saveChoicesBefore = dialogs.SaveChangesRequests.Count;
                int flowsBefore = vm.Flows.Count;
                await vm.NewProjectAsync();
                Assert.AreEqual(saveChoicesBefore, dialogs.SaveChangesRequests.Count, "运行中异步新建入口不得触发未保存询问");
                Assert.AreEqual(flowsBefore, vm.Flows.Count);

                // 同步入口与直接调用同样受防护。
                vm.NewProject();
                vm.OpenProject();
                vm.ImportLegacyProject();
                vm.Save();
                vm.SaveAs();
                vm.AddFlow();
                Assert.AreEqual(openDialogBefore, dialogs.OpenDialogRequests, "运行中同步打开入口必须拒绝");
                Assert.AreEqual(importDialogBefore, dialogs.ImportDialogRequests, "运行中同步导入入口必须拒绝");
                Assert.AreEqual(flowsBefore, vm.Flows.Count, "运行中新增流程必须被拒绝");

                session.CompletePendingRun(StudioNodeRunState.Ok, vm.SelectedFlow.Name);
                StudioRunHistoryEntry entry = await AwaitBounded(runTask, 5000, "完成运行后应返回历史摘要");
                Assert.IsNotNull(entry);
                Assert.IsFalse(vm.IsRunning, "运行结束后应退出运行态");

                Assert.IsTrue(vm.NewProjectCommand.CanExecute(null), "运行结束后新建命令应恢复可用");
                Assert.IsTrue(vm.OpenProjectCommand.CanExecute(null), "运行结束后打开命令应恢复可用");
                Assert.IsTrue(vm.ImportLegacyProjectCommand.CanExecute(null), "运行结束后导入命令应恢复可用");
                Assert.IsTrue(vm.SaveCommand.CanExecute(null), "运行结束后保存命令应恢复可用");
                Assert.IsTrue(vm.SaveAsCommand.CanExecute(null), "运行结束后另存命令应恢复可用");
                Assert.IsTrue(vm.AddFlowCommand.CanExecute(null), "运行结束后新增流程命令应恢复可用");
                Assert.IsTrue(vm.RunFlowCommand.CanExecute(null), "运行结束后应可再次运行");
            }
            finally
            {
                if (vm != null)
                {
                    vm.Dispose();
                }

                if (gateway != null)
                {
                    gateway.Dispose();
                }

                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(60000)]
        public async Task ProjectSwitch_DrainsOldRunBeforeGatewayOpen_AndAbortsWhenDrainTimesOut()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("remediate-switch-drain");
            StudioProjectSessionGateway innerGateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dialogs = new FakeDialogService();
                string vyA = FixtureDocuments.CreateCleanVyFile(workDirectory, "甲工程.VY", "甲流程");
                string vyB = FixtureDocuments.CreateCleanVyFile(workDirectory, "乙工程.VY", "乙流程");
                string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2("旧流程"));

                var events = new List<string>();
                innerGateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                var gateway = new RecordingAsyncGateway(innerGateway, events);
                var session = new RecordingOrderDebugSession(events) { ForceRunning = true, DrainResult = true };
                vm = new StudioWindowViewModel(gateway, dialogs, descriptors, session);

                // ---------- 切工程：必须先排空旧运行，再调用网关 OpenAsync（网关 SwapTo 会释放旧会话资源根） ----------
                dialogs.OpenPaths.Enqueue(vyA);
                await vm.OpenProjectAsync();
                Assert.IsTrue(vm.HasProject, "打开工程失败：" + string.Join(" | ", dialogs.ErrorMessages));
                Assert.AreEqual(vyA, vm.Session.NativePath);
                int drainIndex = events.IndexOf("session.drain");
                int openIndex = events.IndexOf("gateway.open");
                Assert.IsTrue(drainIndex >= 0, "打开工程前必须请求排空旧运行");
                Assert.IsTrue(openIndex > drainIndex, "必须先排空旧运行再调用网关 OpenAsync，实际事件序列：" + string.Join(" → ", events));

                // ---------- 排空超时：中止切换并保留旧会话与原文档 ----------
                StudioProjectSessionData sessionBefore = vm.Session;
                string documentBefore = ProjectJson.Write(sessionBefore.Document);
                Assert.IsFalse(vm.IsDirty, "刚打开的工程应无未保存改动");
                session.ForceRunning = true;
                session.DrainResult = false;

                events.Clear();
                dialogs.OpenPaths.Enqueue(vyB);
                await vm.OpenProjectAsync();
                Assert.AreSame(sessionBefore, vm.Session, "打开排空超时必须保留旧会话引用");
                Assert.AreEqual(documentBefore, ProjectJson.Write(vm.Session.Document), "打开排空超时不得污染原文档");
                Assert.AreEqual(vyA, vm.Session.NativePath, "打开排空超时后当前工程路径必须保持不变");
                Assert.IsFalse(events.Contains("gateway.open"), "排空超时时不得调用网关 OpenAsync 释放旧会话资源根");
                Assert.IsTrue(events.Contains("session.drain"), "应先尝试排空旧运行");
                Assert.IsFalse(vm.IsProjectBusy, "中止后忙碌态必须复位");
                Assert.AreEqual(0, dialogs.ErrorTitles.Count, "排空超时中止切换不应弹出错误对话框");
                StringAssert.Contains(vm.StatusMessage, "已取消打开工程");

                events.Clear();
                await vm.NewProjectAsync();
                Assert.AreSame(sessionBefore, vm.Session, "新建排空超时必须保留旧会话引用");
                Assert.IsFalse(events.Contains("gateway.new"), "排空超时时不得调用网关 CreateNewAsync");
                Assert.IsTrue(events.Contains("session.drain"));
                StringAssert.Contains(vm.StatusMessage, "已取消新建工程");

                events.Clear();
                dialogs.ImportPaths.Enqueue(legacyPath);
                await vm.ImportLegacyProjectAsync();
                Assert.AreSame(sessionBefore, vm.Session, "导入排空超时必须保留旧会话引用");
                Assert.IsFalse(events.Contains("gateway.import"), "排空超时时不得调用网关 ImportLegacyJsonAsync");
                Assert.IsTrue(events.Contains("session.drain"));
                StringAssert.Contains(vm.StatusMessage, "已取消导入旧工程");

                // 恢复接收后再次打开应成功切换。
                session.DrainResult = true;
                events.Clear();
                dialogs.OpenPaths.Enqueue(vyB);
                await vm.OpenProjectAsync();
                Assert.AreEqual(vyB, vm.Session.NativePath, "排空恢复后应成功切换到新工程");
                Assert.IsTrue(events.IndexOf("session.drain") < events.IndexOf("gateway.open"), "再次切换仍应先排空再打开");
            }
            finally
            {
                if (vm != null)
                {
                    vm.Dispose();
                }

                if (innerGateway != null)
                {
                    innerGateway.Dispose();
                }

                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        #endregion

        #region 3. 媒体转换异常释放与 ActiveGuards == 0

        [TestMethod, Timeout(60000)]
        public async Task MediaConversionFailure_DisposesRawResultFrames_AndKeepsActiveGuardsZero()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("remediate-media-failure");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dropService = new ToolNodeCreationService(descriptors);
                var dialogs = new FakeDialogService();
                var session = new PoisoningDebugSession();
                gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                vm = new StudioWindowViewModel(gateway, dialogs, descriptors, session);

                using (var fixture = new B1ExitSyntheticFixture())
                {
                    vm.NewProject();
                    FlowNodeViewModel cameraA = DropAndApply(vm, dropService, ToolTypeIds.Camera, 0);
                    FlowNodeViewModel cameraB = DropAndApply(vm, dropService, ToolTypeIds.Camera, 1);
                    ConfigureCamera(cameraA, fixture.AbsoluteImagePath);
                    ConfigureCamera(cameraB, fixture.AbsoluteImagePath);

                    StudioRunHistoryEntry entry = await vm.RunFlowAsync();
                    Assert.IsTrue(session.LastRunCompleted, "真实离线运行必须完成并返回结果");
                    Assert.AreEqual(2, session.LastCapturedFrameCount, "两个相机节点应捕获两帧原始帧副本");
                    Assert.AreEqual(0, session.LastRemainingGuards, "运行返回后总线图像守卫必须清零（ActiveGuards == 0）");
                    Assert.IsNotNull(session.LastResult, "包装会话应持有本次原始结果");
                    Assert.IsTrue(session.LastResult.RawOutputs.IsDisposed, "媒体转换抛异常时原始结果持有的帧仍必须经 using 确定性释放");
                    MediaTestFrames.AssertFrameDisposed(session.LastFirstFrameSnapshot);
                    MediaTestFrames.AssertFrameDisposed(session.LastPoisonedFrameSnapshot);

                    Assert.IsFalse(vm.IsRunning, "转换异常后应退出运行态");
                    Assert.IsFalse(vm.HasRunResult, "转换失败不得把半成品结果投影为当前结果");
                    Assert.AreEqual(0, vm.ImageSources.Count, "转换失败不得残留图像源");
                    Assert.IsNull(vm.SelectedImageSource, "转换失败不得选中图像源");
                    Assert.AreEqual(0, vm.RunHistory.Count, "转换失败不得写入运行历史");
                    Assert.AreEqual(1, dialogs.ErrorTitles.Count, "应显式报告运行失败");
                    Assert.AreEqual("运行流程失败", dialogs.ErrorTitles[0]);
                    StringAssert.Contains(dialogs.ErrorMessages[0], StudioDebugErrorCodes.FrameCaptureFailed);
                    Assert.IsTrue(vm.RunFlowCommand.CanExecute(null), "转换异常后应恢复运行态可再次运行");
                }
            }
            finally
            {
                if (vm != null)
                {
                    vm.Dispose();
                }

                if (gateway != null)
                {
                    gateway.Dispose();
                }

                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public void RunMediaAdapter_RegistrationFailure_ThrowsAndKeepsRawFrameForOwnerDisposal()
        {
            VisionFrameSnapshot frame = MediaTestFrames.CreateFrame("源节点", 16, 12);
            try
            {
                // 节点键为空白：显示副本复制成功后，登记为 StudioImageSourceEntry 时由键校验抛出 ArgumentException，
                // 覆盖“已创建但尚未登记进集合的显示副本”局部兜底释放分支，且原始帧仍由调用方/结果统一释放。
                StudioCapturedFrameEntry entry = CreateCapturedFrameEntry(string.Empty, "源节点", "Image", "图像", frame, false);
                StudioRawRunOutputs rawOutputs = CreateRawOutputs(1, null, new[] { entry });

                Assert.ThrowsException<ArgumentException>(() => StudioRunMediaAdapter.Convert(rawOutputs));
                MediaTestFrames.AssertFrameAlive(frame, 1);
                Assert.IsFalse(rawOutputs.IsDisposed, "转换失败不得越权释放原始输出");

                rawOutputs.Dispose();
                MediaTestFrames.AssertFrameDisposed(frame);
            }
            finally
            {
                frame.Dispose();
            }
        }

        #endregion

        #region 4. 排空超时：不放行关闭、会话与 VM 恢复

        [TestMethod, Timeout(30000)]
        public async Task StopAndDrainAsync_Timeout_DoesNotPermanentlyBlockSessionRecovery()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("remediate-session-timeout");
            try
            {
                var options = new StudioDebugRunOptions(workDirectory);
                ProjectFlow<JObject> slowFlow = NewFlow("长延时流程", DelayNode("n_0001", "延时0", 5000));
                ProjectFlow<JObject> fastFlow = NewFlow("恢复流程", DelayNode("n_0002", "延时1", 0));

                using (var session = new StudioDebugSession())
                {
                    Task<StudioDebugRunResult> runTask = session.RunOnceAsync(slowFlow, options, CancellationToken.None);
                    Assert.IsTrue(session.IsRunning, "发起运行后会话应处于运行中");

                    // 超时时间 0：在途运行尚未退出，WaitAsync 必然超时返回 false。
                    bool drained = await session.StopAndDrainAsync(0);
                    Assert.IsFalse(drained, "在途运行未退出时排空必须返回 false");

                    Exception rejected = CaptureRunException(session, slowFlow, options);
                    Assert.IsInstanceOfType(rejected, typeof(InvalidOperationException), "排空未完成期间新运行应被拒绝");
                    Assert.AreEqual(StudioDebugErrorCodes.AlreadyRunning, rejected.Message);

                    StudioDebugRunResult canceled = await AwaitBounded(runTask, 5000, "取消后原运行应有界退出");
                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Canceled, canceled.OverallState);
                        Assert.AreEqual(0, canceled.RemainingBusGuardCount);
                    }
                    finally
                    {
                        canceled.Dispose();
                    }

                    // 原任务退出后，超时排空登记的延迟清理必须恢复接收状态；允许短暂线程调度窗口。
                    StudioDebugRunResult next = null;
                    var watch = Stopwatch.StartNew();
                    while (next == null)
                    {
                        try
                        {
                            next = await session.RunOnceAsync(fastFlow, options, CancellationToken.None);
                        }
                        catch (InvalidOperationException ex) when (string.Equals(ex.Message, StudioDebugErrorCodes.AlreadyRunning, StringComparison.Ordinal))
                        {
                            if (watch.ElapsedMilliseconds > 3000)
                            {
                                Assert.Fail("排空超时后在途任务已退出，但会话仍永久拒绝新运行");
                            }

                            await Task.Delay(10);
                        }
                    }

                    try
                    {
                        Assert.AreEqual(StudioNodeRunState.Ok, next.OverallState, "恢复后的新运行应正常完成");
                        Assert.AreEqual(2, next.GenerationId, "恢复后的新运行代际号应继续单调递增");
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

        [TestMethod, Timeout(60000)]
        public async Task TryCloseAsync_DrainTimeout_DoesNotAllowClose_AndRunRecoveryAfterPendingExits()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("remediate-close-timeout");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dropService = new ToolNodeCreationService(descriptors);
                var dialogs = new FakeDialogService();
                var session = new ControllableDebugSession();
                gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                vm = new StudioWindowViewModel(gateway, dialogs, descriptors, session);
                vm.NewProject();
                DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 0);

                Task<StudioRunHistoryEntry> runTask = vm.RunFlowAsync();
                Assert.IsTrue(vm.IsRunning, "发起运行后应进入运行态");

                session.DrainResult = false;
                bool allowClose = await vm.TryCloseAsync();
                Assert.IsFalse(allowClose, "运行排空超时必须暂不放行关闭");
                Assert.IsTrue(vm.IsRunning, "排空超时后原运行仍应保持运行态");
                Assert.IsFalse(vm.IsDisposed, "未放行关闭时不得释放视图模型");
                Assert.AreEqual(0, dialogs.SaveChangesRequests.Count, "排空超时应在保存提示之前返回");
                StringAssert.Contains(vm.StatusMessage, "暂不关闭");
                StringAssert.Contains(vm.LogText, "关闭已暂缓");

                // 原在途任务最终退出：VM 应退出运行态并恢复可再次运行。
                session.CompletePendingRun(StudioNodeRunState.Ok, vm.SelectedFlow.Name);
                StudioRunHistoryEntry firstEntry = await AwaitBounded(runTask, 5000, "原在途任务退出后应返回结果");
                Assert.IsNotNull(firstEntry);
                Assert.IsFalse(vm.IsRunning, "原任务退出后应退出运行态");
                Assert.IsTrue(vm.RunFlowCommand.CanExecute(null), "原任务退出后应恢复可再次运行");

                session.DrainResult = true;
                Task<StudioRunHistoryEntry> secondRun = vm.RunFlowAsync();
                Assert.IsTrue(vm.IsRunning, "恢复后应可启动新一轮运行");
                session.CompletePendingRun(StudioNodeRunState.Ok, vm.SelectedFlow.Name);
                StudioRunHistoryEntry secondEntry = await AwaitBounded(secondRun, 5000, "恢复后的新运行应返回结果");
                Assert.IsNotNull(secondEntry);
                Assert.IsFalse(vm.IsRunning);
                Assert.AreEqual(2, vm.RunHistory.Count, "两次运行都应写入不可变运行历史");
            }
            finally
            {
                if (vm != null)
                {
                    vm.Dispose();
                }

                if (gateway != null)
                {
                    gateway.Dispose();
                }

                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        #endregion

        #region 5. 主窗口异步关闭：经调度器安全二次关闭与取消后重入标记复位

        [TestMethod, Timeout(60000)]
        public void MainWindow_AsyncCloseCompletion_DefersSecondCloseViaDispatcher_NoUnhandledException()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("remediate-close-dispatcher");
                var dialogs = new FakeDialogService();
                StudioProjectSessionGateway gateway = null;
                StudioWindowViewModel vm = null;
                MainWindow window = null;
                try
                {
                    IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                    var dropService = new ToolNodeCreationService(descriptors);
                    var session = new SynchronousDrainDebugSession { ForceRunning = true };
                    gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                    vm = new StudioWindowViewModel(gateway, dialogs, descriptors, session);

                    window = new MainWindow(vm, dropService)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -4000,
                        Top = -3000,
                        Width = 1280,
                        Height = 800,
                        ShowInTaskbar = false,
                        ShowActivated = false
                    };
                    window.Show();
                    StudioStaHelper.Pump(window);
                    Assert.IsTrue(vm.HasPendingWork, "会话报告在途运行时必须判定为存在待收敛工作");

                    var dispatcher = Dispatcher.CurrentDispatcher;
                    var unhandled = new List<Exception>();
                    DispatcherUnhandledExceptionEventHandler tracker = (s, args) =>
                    {
                        unhandled.Add(args.Exception);
                        args.Handled = true;
                    };
                    dispatcher.UnhandledException += tracker;
                    try
                    {
                        // TryCloseAsync 的排空等待在本用例中同步完成：旧实现会在 Closing 同步栈内直接重入 Close()。
                        window.Close();
                        Assert.IsTrue(window.IsVisible, "首次 Closing 应先取消并由调度器延后二次关闭");

                        var watch = Stopwatch.StartNew();
                        while (window.IsVisible && watch.ElapsedMilliseconds < 3000)
                        {
                            PumpOnce();
                            Thread.Sleep(10);
                        }

                        Assert.IsFalse(window.IsVisible, "调度器执行延后的二次 Close 后窗口应完成关闭");
                        Assert.AreEqual(0, unhandled.Count, "异步关闭全过程不得出现未处理异常：" + string.Join(" | ", unhandled.Select(item => item.GetType().Name + ":" + item.Message)));
                        Assert.IsTrue(vm.IsDisposed, "窗口关闭后必须释放视图模型");
                        Assert.IsTrue(session.ForceRunning, "释放前不得由关闭路径擅自篡改外部会话状态");
                        Assert.IsTrue(session.DrainCalls >= 1, "关窗前必须请求排空在途运行");
                        Assert.AreEqual(0, dialogs.ErrorTitles.Count, "正常异步关闭不得弹出错误对话框");
                    }
                    finally
                    {
                        dispatcher.UnhandledException -= tracker;
                    }
                }
                finally
                {
                    if (window != null && window.IsVisible)
                    {
                        dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                        window.Close();
                    }

                    if (gateway != null)
                    {
                        gateway.Dispose();
                    }

                    StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void MainWindow_AsyncCloseCancel_ResetsReentryFlag_AndLaterCloseSucceeds()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("remediate-close-cancel");
                var dialogs = new FakeDialogService();
                StudioProjectSessionGateway gateway = null;
                StudioWindowViewModel vm = null;
                MainWindow window = null;
                try
                {
                    IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                    var dropService = new ToolNodeCreationService(descriptors);
                    var session = new SynchronousDrainDebugSession { ForceRunning = true };
                    gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                    vm = new StudioWindowViewModel(gateway, dialogs, descriptors, session);
                    vm.NewProject();
                    vm.AddFlow();
                    Assert.IsTrue(vm.IsDirty, "新增流程后工程应为脏状态");
                    // 新建工程的前置排空已收敛一次；重新置位在途运行以模拟关闭前仍有在途工作。
                    session.ForceRunning = true;
                    Assert.IsTrue(vm.HasPendingWork, "会话报告在途运行时关闭必须先排空");

                    window = new MainWindow(vm, dropService)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -4000,
                        Top = -3000,
                        Width = 1280,
                        Height = 800,
                        ShowInTaskbar = false,
                        ShowActivated = false
                    };
                    window.Show();
                    StudioStaHelper.Pump(window);

                    var dispatcher = Dispatcher.CurrentDispatcher;
                    var unhandled = new List<Exception>();
                    DispatcherUnhandledExceptionEventHandler tracker = (s, args) =>
                    {
                        unhandled.Add(args.Exception);
                        args.Handled = true;
                    };
                    dispatcher.UnhandledException += tracker;
                    try
                    {
                        // 第一次关闭：排空完成后用户选择取消，窗口保持打开且防重入标记必须复位。
                        dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Cancel);
                        window.Close();
                        Assert.IsTrue(window.IsVisible, "用户取消关闭后窗口必须保持打开");
                        Assert.AreEqual(1, dialogs.SaveChangesRequests.Count, "应完成一次未保存询问");
                        Assert.IsFalse(vm.IsDisposed, "取消关闭不得释放视图模型");
                        StringAssert.Contains(vm.StatusMessage, "已取消关闭");

                        // 第二次关闭：重入标记已复位，应能再次进入异步关闭并最终关闭。
                        dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                        window.Close();

                        var watch = Stopwatch.StartNew();
                        while (window.IsVisible && watch.ElapsedMilliseconds < 3000)
                        {
                            PumpOnce();
                            Thread.Sleep(10);
                        }

                        Assert.IsFalse(window.IsVisible, "取消后再次关闭应经调度器完成最终关闭");
                        Assert.AreEqual(2, dialogs.SaveChangesRequests.Count, "第二次关闭应重新执行未保存询问");
                        Assert.IsTrue(vm.IsDisposed, "最终关闭后必须释放视图模型");
                        Assert.AreEqual(0, unhandled.Count, "关闭–取消–再关闭全过程不得出现未处理异常：" + string.Join(" | ", unhandled.Select(item => item.GetType().Name + ":" + item.Message)));
                    }
                    finally
                    {
                        dispatcher.UnhandledException -= tracker;
                    }
                }
                finally
                {
                    if (window != null && window.IsVisible)
                    {
                        dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                        window.Close();
                    }

                    if (gateway != null)
                    {
                        gateway.Dispose();
                    }

                    StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
                }
            });
        }

        #endregion

        #region 辅助：节点/流程/反射产物构造

        private static DropSurface SurfaceAt(double x, double y)
        {
            return new DropSurface(x, y, HostWidth, HostHeight, 0.0, 0.0, 1.0);
        }

        private static FlowNodeViewModel DropAndApply(
            StudioWindowViewModel vm,
            ToolNodeCreationService dropService,
            string toolTypeId,
            int slot)
        {
            ToolDropResult result = dropService.CreateNode(
                vm.Session,
                vm.SelectedFlow.Flow,
                toolTypeId,
                SurfaceAt(220.0, 90.0 + slot * 72.0));
            Assert.IsTrue(result.IsCreated, "拖入创建节点失败（" + toolTypeId + "）：" + result.ErrorCode + " " + result.ErrorMessage);
            Assert.IsTrue(vm.ApplyDroppedNode(result), "视图模型未接受拖入创建结果：" + toolTypeId);
            return vm.Nodes.First(item => ReferenceEquals(item.Node, result.Node));
        }

        private static void ConfigureCamera(FlowNodeViewModel camera, string imagePath)
        {
            JObject parameters = camera.Node.Parameters;
            parameters["mImageSource"] = "指定图像";
            parameters["mImagePath"] = imagePath;
            parameters["mForRead"] = true;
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

        private static StudioNodeRunSnapshot CreateSnapshot(
            string nodeKey,
            string nodeName,
            string toolTypeId,
            StudioNodeRunState state,
            bool wasExecuted,
            OperationFailureKind failureKind,
            string errorCode,
            string message)
        {
            ConstructorInfo ctor = typeof(StudioNodeRunSnapshot).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[]
                {
                    typeof(string), typeof(string), typeof(string), typeof(string), typeof(StudioNodeRunState),
                    typeof(bool), typeof(double), typeof(OperationFailureKind), typeof(string), typeof(string), typeof(bool?)
                },
                null);
            Assert.IsNotNull(ctor, "StudioNodeRunSnapshot 内部构造器缺失");
            return (StudioNodeRunSnapshot)ctor.Invoke(new object[]
            {
                nodeKey, nodeKey, nodeName, toolTypeId, state, wasExecuted, 1.0, failureKind, errorCode, message, null
            });
        }

        private static StudioCapturedFrameEntry CreateCapturedFrameEntry(
            string nodeKey,
            string nodeName,
            string portName,
            string portDisplayName,
            VisionFrameSnapshot snapshot,
            bool hasReducedDomain)
        {
            ConstructorInfo ctor = typeof(StudioCapturedFrameEntry).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[]
                {
                    typeof(string), typeof(string), typeof(string), typeof(string), typeof(VisionFrameSnapshot), typeof(bool)
                },
                null);
            Assert.IsNotNull(ctor, "StudioCapturedFrameEntry 内部构造器缺失");
            return (StudioCapturedFrameEntry)ctor.Invoke(new object[]
            {
                nodeKey, nodeName, portName, portDisplayName, snapshot, hasReducedDomain
            });
        }

        private static StudioRawRunOutputs CreateRawOutputs(
            long generationId,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> portValues,
            StudioCapturedFrameEntry[] frames)
        {
            ConstructorInfo ctor = typeof(StudioRawRunOutputs).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[]
                {
                    typeof(long),
                    typeof(IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>>),
                    typeof(StudioCapturedFrameEntry[])
                },
                null);
            Assert.IsNotNull(ctor, "StudioRawRunOutputs 内部构造器缺失");
            return (StudioRawRunOutputs)ctor.Invoke(new object[]
            {
                generationId,
                portValues ?? new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal),
                frames ?? Array.Empty<StudioCapturedFrameEntry>()
            });
        }

        private static StudioDebugRunResult CreateRunResult(
            long generationId,
            string flowName,
            StudioNodeRunState overallState,
            IReadOnlyDictionary<string, StudioNodeRunSnapshot> snapshots,
            StudioRawRunOutputs rawOutputs,
            int remainingBusGuardCount)
        {
            IReadOnlyDictionary<string, StudioNodeRunSnapshot> safeSnapshots = snapshots
                ?? new Dictionary<string, StudioNodeRunSnapshot>(StringComparer.Ordinal);
            ConstructorInfo historyCtor = typeof(StudioRunHistoryEntry).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[]
                {
                    typeof(long), typeof(long), typeof(DateTimeOffset), typeof(string), typeof(StudioNodeRunState),
                    typeof(double), typeof(int), typeof(int), typeof(string), typeof(StudioFirstIssueInfo), typeof(string)
                },
                null);
            Assert.IsNotNull(historyCtor, "StudioRunHistoryEntry 内部构造器缺失");
            var history = (StudioRunHistoryEntry)historyCtor.Invoke(new object[]
            {
                generationId,
                generationId,
                DateTimeOffset.Now,
                flowName ?? string.Empty,
                overallState,
                1.0,
                safeSnapshots.Count,
                safeSnapshots.Count,
                overallState == StudioNodeRunState.Ok ? "全部通过" : "测试故障",
                null,
                "测试=1"
            });

            ConstructorInfo resultCtor = typeof(StudioDebugRunResult).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[]
                {
                    typeof(long), typeof(string), typeof(StudioNodeRunState), typeof(double),
                    typeof(IReadOnlyDictionary<string, StudioNodeRunSnapshot>), typeof(StudioFirstIssueInfo),
                    typeof(StudioRunHistoryEntry), typeof(StudioRawRunOutputs), typeof(OperationResult), typeof(int)
                },
                null);
            Assert.IsNotNull(resultCtor, "StudioDebugRunResult 内部构造器缺失");
            return (StudioDebugRunResult)resultCtor.Invoke(new object[]
            {
                generationId,
                flowName ?? string.Empty,
                overallState,
                1.0,
                safeSnapshots,
                null,
                history,
                rawOutputs,
                null,
                remainingBusGuardCount
            });
        }

        #endregion

        #region 辅助：测试替身与 STA 泵

        private sealed class FixedResultDebugSession : IStudioDebugSession
        {
            public StudioDebugRunResult Result { get; set; }

            public bool IsRunning => false;

            public long CurrentGenerationId => 0;

            public Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                return Task.FromResult(Result);
            }

            public void RequestCancelCurrent()
            {
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                return Task.FromResult(true);
            }

            public void Dispose()
            {
            }
            public bool InvalidateModelCache(string path)
            {
                return false;
            }

        }

        /// <summary>可控挂起/完成运行的调试会话替身，用于验证运行中命令防护、关窗排空超时与恢复。</summary>
        private sealed class ControllableDebugSession : IStudioDebugSession
        {
            private readonly object _sync = new object();
            private TaskCompletionSource<StudioDebugRunResult> _pending;
            private long _generation;
            private bool _forceRunning;

            public bool DrainResult { get; set; } = true;

            public bool ForceRunning
            {
                get { return Volatile.Read(ref _forceRunning); }
                set { _forceRunning = value; }
            }

            public bool IsRunning
            {
                get
                {
                    if (ForceRunning)
                    {
                        return true;
                    }

                    lock (_sync)
                    {
                        return _pending != null;
                    }
                }
            }

            public long CurrentGenerationId
            {
                get { return Interlocked.Read(ref _generation); }
            }

            public Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                lock (_sync)
                {
                    if (_pending != null)
                    {
                        throw new InvalidOperationException(StudioDebugErrorCodes.AlreadyRunning);
                    }

                    var tcs = new TaskCompletionSource<StudioDebugRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pending = tcs;
                    Interlocked.Increment(ref _generation);
                    return tcs.Task;
                }
            }

            public void CompletePendingRun(StudioNodeRunState state, string flowName)
            {
                TaskCompletionSource<StudioDebugRunResult> tcs;
                long generation;
                lock (_sync)
                {
                    tcs = _pending;
                    generation = Interlocked.Read(ref _generation);
                    _pending = null;
                }

                Assert.IsNotNull(tcs, "当前没有挂起的在途运行");
                StudioDebugRunResult result = CreateRunResult(
                    generation,
                    flowName,
                    state,
                    new Dictionary<string, StudioNodeRunSnapshot>(StringComparer.Ordinal),
                    CreateRawOutputs(generation, null, null),
                    0);
                tcs.TrySetResult(result);
            }

            public void RequestCancelCurrent()
            {
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                return Task.FromResult(DrainResult);
            }

            public void Dispose()
            {
            }
            public bool InvalidateModelCache(string path)
            {
                return false;
            }

        }

        /// <summary>同步完成排空的调试会话替身：使 TryCloseAsync 在 Closing 栈内同步完成，用于验证二次关闭必须经调度器延后。</summary>
        private sealed class SynchronousDrainDebugSession : IStudioDebugSession
        {
            private bool _forceRunning;
            private bool _drained;

            public bool ForceRunning
            {
                get { return Volatile.Read(ref _forceRunning); }
                set
                {
                    _forceRunning = value;
                    if (value)
                    {
                        // 重新置位“在途运行”时恢复未排空状态。
                        _drained = false;
                    }
                }
            }

            public int DrainCalls { get; private set; }

            // 与真实会话契约一致：排空成功后不再报告运行中（ForceRunning 仍保持测试预置值不被篡改）。
            public bool IsRunning => ForceRunning && !_drained;

            public long CurrentGenerationId => 0;

            public Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                throw new NotSupportedException("本替身不执行真实运行。");
            }

            public void RequestCancelCurrent()
            {
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                DrainCalls++;
                _drained = true;
                return Task.FromResult(true);
            }

            public void Dispose()
            {
            }
            public bool InvalidateModelCache(string path)
            {
                return false;
            }

        }

        /// <summary>记录排空调用顺序的调试会话替身（与记录网关共享事件序列）。</summary>
        private sealed class RecordingOrderDebugSession : IStudioDebugSession
        {
            private readonly List<string> _events;

            public RecordingOrderDebugSession(List<string> events)
            {
                _events = events;
            }

            public bool ForceRunning { get; set; }

            public bool DrainResult { get; set; } = true;

            public bool IsRunning => ForceRunning;

            public long CurrentGenerationId => 0;

            public Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                throw new NotSupportedException("本替身不执行真实运行。");
            }

            public void RequestCancelCurrent()
            {
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                _events.Add("session.drain");
                return Task.FromResult(DrainResult);
            }

            public void Dispose()
            {
            }
            public bool InvalidateModelCache(string path)
            {
                return false;
            }

        }

        /// <summary>真实调试会话包装：真实运行后破坏最后一帧副本使媒体转换在第 2 帧失败，同时保留第一帧用于验证结果释放。</summary>
        private sealed class PoisoningDebugSession : IStudioDebugSession
        {
            private readonly StudioDebugSession _inner = new StudioDebugSession();

            public StudioDebugRunResult LastResult { get; private set; }

            public VisionFrameSnapshot LastFirstFrameSnapshot { get; private set; }

            public VisionFrameSnapshot LastPoisonedFrameSnapshot { get; private set; }

            public int LastCapturedFrameCount { get; private set; }

            public int LastRemainingGuards { get; private set; } = -1;

            public bool LastRunCompleted { get; private set; }

            public bool IsRunning => _inner.IsRunning;

            public long CurrentGenerationId => _inner.CurrentGenerationId;

            public async Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                StudioDebugRunResult result = await _inner.RunOnceAsync(flow, options, cancellationToken);
                LastResult = result;
                LastRemainingGuards = result.RemainingBusGuardCount;
                LastRunCompleted = true;
                LastCapturedFrameCount = result.RawOutputs.CapturedFrames.Count;
                if (LastCapturedFrameCount > 0)
                {
                    LastFirstFrameSnapshot = result.RawOutputs.CapturedFrames[0].Snapshot;
                    LastPoisonedFrameSnapshot = result.RawOutputs.CapturedFrames[LastCapturedFrameCount - 1].Snapshot;
                    // 先释放最后一帧源快照，迫使媒体适配器在已复制第一帧显示副本后克隆失败。
                    LastPoisonedFrameSnapshot.Dispose();
                }

                return result;
            }

            public void RequestCancelCurrent()
            {
                _inner.RequestCancelCurrent();
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                return _inner.StopAndDrainAsync(timeoutMs);
            }

            public void Dispose()
            {
                _inner.Dispose();
            }
            public bool InvalidateModelCache(string path)
            {
                return false;
            }

        }

        /// <summary>记录网关异步调用的装饰器：委托真实 <see cref="StudioProjectSessionGateway"/> 并写入共享事件序列。</summary>
        private sealed class RecordingAsyncGateway : IStudioAsyncProjectGateway
        {
            private readonly StudioProjectSessionGateway _inner;
            private readonly List<string> _events;

            public RecordingAsyncGateway(StudioProjectSessionGateway inner, List<string> events)
            {
                _inner = inner;
                _events = events;
            }

            public string NativeExtension => _inner.NativeExtension;

            public StudioProjectSessionData CreateNew()
            {
                return _inner.CreateNew();
            }

            public StudioProjectSessionData Open(string path)
            {
                return _inner.Open(path);
            }

            public StudioProjectSessionData ImportLegacyJson(string path)
            {
                return _inner.ImportLegacyJson(path);
            }

            public StudioProjectSessionData Save(StudioProjectSessionData session, string nativePath)
            {
                return _inner.Save(session, nativePath);
            }

            public bool HasUnsavedChanges(StudioProjectSessionData session)
            {
                return _inner.HasUnsavedChanges(session);
            }

            public Task<StudioProjectSessionData> CreateNewAsync(CancellationToken cancellationToken)
            {
                _events.Add("gateway.new");
                return _inner.CreateNewAsync(cancellationToken);
            }

            public Task<StudioProjectSessionData> OpenAsync(string path, CancellationToken cancellationToken)
            {
                _events.Add("gateway.open");
                return _inner.OpenAsync(path, cancellationToken);
            }

            public Task<StudioProjectSessionData> ImportLegacyJsonAsync(string path, CancellationToken cancellationToken)
            {
                _events.Add("gateway.import");
                return _inner.ImportLegacyJsonAsync(path, cancellationToken);
            }

            public Task<StudioProjectSessionData> SaveAsync(
                StudioProjectSessionData session,
                string nativePath,
                CancellationToken cancellationToken)
            {
                _events.Add("gateway.save");
                return _inner.SaveAsync(session, nativePath, cancellationToken);
            }

            public void Dispose()
            {
                _inner.Dispose();
            }
        }

        private static async Task<T> AwaitBounded<T>(Task<T> task, int timeoutMs, string message)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.AreSame(task, completed, "等待超时（" + timeoutMs + " ms）：" + message);
            return await task;
        }

        private static void PumpOnce()
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        #endregion
    }
}
