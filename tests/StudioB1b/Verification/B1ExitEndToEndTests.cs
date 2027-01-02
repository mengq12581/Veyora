using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
using Veyora.Devices;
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
using Veyora.Studio.Wpf.Editing.Flows;
using Veyora.Studio.Wpf.Editing.Links;
using Veyora.Studio.Wpf.Editing.Nodes;
using Veyora.Studio.Wpf.Media;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.StudioB1b.Verification
{
    /// <summary>
    /// B-1d 总装端到端验收测试（B-1 出关门禁 G-05～G-09）：
    /// 1) 验收线 A 全链路：空白工程拖入 5 算子 → 手动连线调整顺序 → 合成图运行 OK → 缺图/断链/条件 NG 三类故障 7 态与首错定位 → 修复重跑 → 异步保存 .VY → 关闭重开 → 复跑数值与状态逐项一致；
    /// 2) 独立图像选源与结果回填：点选节点不覆盖选源、真实输出回填、未执行/跳过/失败保持“—”；
    /// 3) 流程页签重命名同步迁移 layout、删除前确认与唯一流程保护；
    /// 4) 异步工程 I/O 中途取消零现场污染（原会话/文档/原件哈希不变）；
    /// 5) 运行中途取消（节点 Canceled + 下游 Skipped）与运行中途关窗有界退出、ActiveGuards == 0；
    /// 6) 复用 <see cref="StudioReloadStressTests"/> 的 12 次重载钩子接入真实运行与帧展示，输出 CSV/JSON 遥测并过资源门禁。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B1ExitEndToEndTests
    {
        private const double HostWidth = 900.0;
        private const double HostHeight = 640.0;

        #region 夹具与公共辅助

        private sealed class AcceptanceFlowNodes
        {
            public FlowNodeViewModel Camera { get; set; }

            public FlowNodeViewModel MeasureCircle { get; set; }

            public FlowNodeViewModel LumaCheck { get; set; }

            public FlowNodeViewModel DataCompute { get; set; }

            public FlowNodeViewModel Condition { get; set; }

            public IReadOnlyList<FlowNodeViewModel> InExecutionOrder
            {
                get { return new[] { Camera, MeasureCircle, LumaCheck, DataCompute, Condition }; }
            }
        }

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

        private static void ConfigureAcceptanceParameters(AcceptanceFlowNodes nodes, string imagePath)
        {
            ConfigureCamera(nodes.Camera, imagePath);
            string cameraRef = NodeIds.FormatReference(nodes.Camera.NodeId, PlatformFlowPorts.Image);

            JObject measure = nodes.MeasureCircle.Node.Parameters;
            measure["mImages"] = cameraRef;
            measure["mCoordName"] = PlatformFlowHelpers.LinkSentinel;
            measure["mIntCircle"] = new JObject
            {
                ["CenterX"] = B1ExitSyntheticFixture.CircleCenterXPx,
                ["CenterY"] = B1ExitSyntheticFixture.CircleCenterYPx,
                ["Radius"] = B1ExitSyntheticFixture.CircleRadiusPx,
                ["StartPhi"] = 0.0,
                ["EndPhi"] = 360.0,
                ["PointOrder"] = "positive",
                ["Color"] = "cyan",
                ["Status"] = true,
                ["Type"] = 0
            };
            measure["mMeasInfo"] = new JObject
            {
                ["Length1"] = 10.0,
                ["Length2"] = 3.0,
                ["MeasDis"] = 5.0,
                ["PointsOrder"] = 0,
                ["Threshold"] = 18.0
            };
            measure["m_IsCorrect"] = false;

            JObject luma = nodes.LumaCheck.Node.Parameters;
            luma["mImages"] = cameraRef;
            luma["mRoi"] = cameraRef;
            luma["mMinThreshod"] = 0.0;
            luma["mMaxThreshod"] = 255.0;

            string lumaMeanRef = NodeIds.FormatReference(nodes.LumaCheck.NodeId, PlatformFlowPorts.Mean);
            nodes.DataCompute.Node.Parameters["expression"] = lumaMeanRef + " + "
                + B1ExitSyntheticFixture.DataComputeOffset.ToString("0.0", CultureInfo.InvariantCulture);

            string dataResultRef = NodeIds.FormatReference(nodes.DataCompute.NodeId, PlatformFlowPorts.Result);
            JObject condition = nodes.Condition.Node.Parameters;
            condition["mFuncStr1"] = dataResultRef;
            condition["mFuncType1"] = "大于";
            condition["mFuncData1"] = B1ExitSyntheticFixture.ConditionThresholdOk.ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>通过真实工具目录与工作台拖入 5 算子、以手动连线修正执行顺序，并绑定离线合成图参数。</summary>
        private static AcceptanceFlowNodes BuildAcceptanceFlowViaVm(
            StudioWindowViewModel vm,
            ToolNodeCreationService dropService,
            B1ExitSyntheticFixture fixture,
            FakeDialogService dialogs)
        {
            vm.NewProject();
            Assert.IsTrue(vm.HasProject, "新建空白通用工程失败");
            Assert.AreEqual(0, vm.Nodes.Count);

            // 故意以“亮度检查先于测圆”的顺序拖入，再用手动连线把测圆移到亮度检查之前，真实覆盖手动连线顺序调整。
            FlowNodeViewModel camera = DropAndApply(vm, dropService, ToolTypeIds.Camera, 0);
            FlowNodeViewModel luma = DropAndApply(vm, dropService, ToolTypeIds.LumaCheck, 1);
            FlowNodeViewModel measure = DropAndApply(vm, dropService, ToolTypeIds.MeasureCircle, 2);
            FlowNodeViewModel data = DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 3);
            FlowNodeViewModel condition = DropAndApply(vm, dropService, ToolTypeIds.Condition, 4);
            Assert.AreEqual(5, vm.Nodes.Count);

            dialogs.LinkOrderConfirmChoices.Enqueue(true);
            StudioLinkRequestOutcome outcome = vm.RequestLinkNodes(measure, luma);
            Assert.AreEqual(StudioLinkRequestOutcome.Applied, outcome, "手动连线应调整执行顺序：测圆 → 亮度检查");
            CollectionAssert.AreEqual(
                new[] { ToolTypeIds.Camera, ToolTypeIds.MeasureCircle, ToolTypeIds.LumaCheck, ToolTypeIds.DataCompute, ToolTypeIds.Condition },
                vm.Nodes.Select(node => node.ToolTypeId).ToArray(),
                "手动连线后顶层执行顺序应为 Camera → MeasureCircle → LumaCheck → DataCompute → Condition");

            var nodes = new AcceptanceFlowNodes
            {
                Camera = camera,
                MeasureCircle = measure,
                LumaCheck = luma,
                DataCompute = data,
                Condition = condition
            };
            ConfigureAcceptanceParameters(nodes, fixture.AbsoluteImagePath);
            return nodes;
        }

        private static double ParseValue(StudioWindowViewModel vm, string portName)
        {
            PortRowViewModel row = vm.SelectedNodeOutputRows.FirstOrDefault(
                item => string.Equals(item.Name, portName, StringComparison.Ordinal));
            Assert.IsNotNull(row, "选中节点输出端口缺失：" + portName);
            Assert.IsTrue(row.HasValue, "端口 " + portName + " 应有真实输出值，实际为 “" + row.ValueText + "”");
            double value;
            Assert.IsTrue(
                double.TryParse(row.ValueText, NumberStyles.Float, CultureInfo.InvariantCulture, out value),
                "端口 " + portName + " 输出值不是数值：" + row.ValueText);
            return value;
        }

        private static List<string> SnapshotOutputs(StudioWindowViewModel vm, IEnumerable<FlowNodeViewModel> nodes)
        {
            var snapshot = new List<string>();
            foreach (FlowNodeViewModel node in nodes)
            {
                vm.SelectNode(node);
                foreach (PortRowViewModel row in vm.SelectedNodeOutputRows)
                {
                    snapshot.Add(node.NodeId + ":" + row.Name + "=" + row.ValueText);
                }
            }

            snapshot.Sort(StringComparer.Ordinal);
            return snapshot;
        }

        private static List<string> SnapshotStates(IEnumerable<FlowNodeViewModel> nodes)
        {
            return nodes.Select(node => node.NodeId + ":" + node.RunState.ToString()).ToList();
        }

        private static List<string> SnapshotNodeErrorHints(IEnumerable<FlowNodeViewModel> nodes)
        {
            return nodes.Select(node => node.NodeId + ":" + node.RunStateText + ":" + node.RunElapsedText + ":" + node.IsFirstIssue).ToList();
        }

        private static async Task<T> AwaitBounded<T>(Task<T> task, int timeoutMs, string message)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.AreSame(task, completed, message);
            return await task;
        }

        private static async Task AwaitBounded(Task task, int timeoutMs, string message)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.AreSame(task, completed, message);
            await task;
        }

        /// <summary>记录最近一轮调试运行完成结果与总线残留守卫数的会话装饰器（不改变真实执行语义）。</summary>
        private sealed class RecordingDebugSession : IStudioDebugSession
        {
            private readonly StudioDebugSession _inner = new StudioDebugSession();

            public int LastRemainingGuards { get; private set; } = -1;

            public bool LastRunCompleted { get; private set; }

            public int CompletedRunCount { get; private set; }

            public bool IsRunning => _inner.IsRunning;

            public long CurrentGenerationId => _inner.CurrentGenerationId;

            public async Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                StudioDebugRunResult result = await _inner.RunOnceAsync(flow, options, cancellationToken);
                LastRemainingGuards = result.RemainingBusGuardCount;
                LastRunCompleted = true;
                CompletedRunCount++;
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

        /// <summary>可注入闸门阻止/取消的异步工程网关装饰器：委托真实网关，仅用于验证 UI 忙碌态与取消零污染。</summary>
        private sealed class GatedAsyncGateway : IStudioAsyncProjectGateway
        {
            private readonly StudioProjectSessionGateway _inner;

            public GatedAsyncGateway(StudioProjectSessionGateway inner)
            {
                _inner = inner;
            }

            public TaskCompletionSource<bool> OpenEntered { get; set; }

            public TaskCompletionSource<bool> OpenRelease { get; set; }

            public TaskCompletionSource<bool> SaveEntered { get; set; }

            public TaskCompletionSource<bool> SaveRelease { get; set; }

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
                return _inner.CreateNewAsync(cancellationToken);
            }

            public async Task<StudioProjectSessionData> OpenAsync(string path, CancellationToken cancellationToken)
            {
                TaskCompletionSource<bool> entered = OpenEntered;
                TaskCompletionSource<bool> release = OpenRelease;
                if (entered != null)
                {
                    entered.TrySetResult(true);
                }

                if (release != null)
                {
                    await WaitGateAsync(release, cancellationToken);
                }

                return await _inner.OpenAsync(path, cancellationToken);
            }

            public Task<StudioProjectSessionData> ImportLegacyJsonAsync(string path, CancellationToken cancellationToken)
            {
                return _inner.ImportLegacyJsonAsync(path, cancellationToken);
            }

            public async Task<StudioProjectSessionData> SaveAsync(
                StudioProjectSessionData session,
                string nativePath,
                CancellationToken cancellationToken)
            {
                TaskCompletionSource<bool> entered = SaveEntered;
                TaskCompletionSource<bool> release = SaveRelease;
                if (entered != null)
                {
                    entered.TrySetResult(true);
                }

                if (release != null)
                {
                    await WaitGateAsync(release, cancellationToken);
                }

                return await _inner.SaveAsync(session, nativePath, cancellationToken);
            }

            public void Dispose()
            {
                _inner.Dispose();
            }

            private static async Task WaitGateAsync(TaskCompletionSource<bool> release, CancellationToken cancellationToken)
            {
                var canceled = new TaskCompletionSource<bool>();
                using (cancellationToken.Register(() => canceled.TrySetResult(true)))
                {
                    await Task.WhenAny(release.Task, canceled.Task);
                }

                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        #endregion

        #region 1. 验收线 A 全链路（含 3 类故障、首错定位、异步保存重开复跑一致）

        [TestMethod, Timeout(180000)]
        public async Task AcceptanceLineA_EndToEnd_FaultsFixed_AsyncSaveReopen_RerunIdentical()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("e2e-linea");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dropService = new ToolNodeCreationService(descriptors);
                var dialogs = new FakeDialogService();
                gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                vm = new StudioWindowViewModel(gateway, dialogs, descriptors);
                using (var fixture = new B1ExitSyntheticFixture())
                {
                    AcceptanceFlowNodes nodes = BuildAcceptanceFlowViaVm(vm, dropService, fixture, dialogs);
                    Assert.IsTrue(vm.IsDirty, "拖入与手动连线后工程应为脏状态");

                    // ---------- 首次运行 OK ----------
                    StudioRunHistoryEntry okEntry = await vm.RunFlowAsync();
                    Assert.IsNotNull(okEntry, "首次运行应成功返回历史记录");
                    Assert.AreEqual(StudioNodeRunState.Ok, okEntry.OverallState, "验收线 A 首次运行应全部通过");
                    Assert.IsNull(okEntry.FirstIssue);
                    Assert.AreEqual("全部通过", okEntry.FirstIssueSummary);
                    Assert.AreEqual(5, okEntry.ExecutedNodeCount, "应执行全部 5 个顶层算子");
                    Assert.AreEqual(5, okEntry.TotalNodeCount);
                    Assert.IsTrue(vm.HasRunResult);
                    Assert.AreEqual(StudioNodeRunState.Ok, vm.LastRunOverallState);
                    Assert.IsFalse(vm.HasFirstIssue);
                    Assert.AreEqual("全部通过", vm.FirstIssueBannerText);
                    StringAssert.EndsWith(vm.RunElapsedText, " ms");
                    Assert.AreEqual(0, vm.LastRunBusGuardCount, "运行返回后 ActiveGuards 必须为 0");
                    Assert.IsTrue(okEntry.GenerationId >= 1, "运行代际号应从 1 起单调递增");

                    foreach (FlowNodeViewModel node in nodes.InExecutionOrder)
                    {
                        Assert.AreEqual(StudioNodeRunState.Ok, node.RunState, "节点应 OK：" + node.Name);
                        Assert.AreEqual("OK", node.RunStateText);
                        Assert.IsFalse(node.IsFirstIssue);
                        Assert.IsTrue(node.RunElapsedText.EndsWith(" ms", StringComparison.Ordinal), "节点耗时应已填充：" + node.Name);
                        Assert.AreEqual(string.Empty, node.RunErrorSummary);
                    }

                    Assert.AreEqual(1, vm.ImageSources.Count, "验收线 A 应提供 1 个 Camera 图像源");
                    StudioImageSourceItem cameraSource = vm.SelectedImageSource;
                    Assert.IsNotNull(cameraSource, "运行后应默认选中首个图像源");
                    Assert.AreEqual(nodes.Camera.NodeId, cameraSource.Key.NodeKey);
                    Assert.AreEqual(PlatformFlowPorts.Image, cameraSource.Key.PortName);
                    Assert.AreEqual(320, cameraSource.WidthPx);
                    Assert.AreEqual(240, cameraSource.HeightPx);
                    Assert.AreEqual(1, vm.RunHistory.Count);
                    Assert.AreSame(okEntry, vm.RunHistory[0]);

                    vm.SelectNode(nodes.MeasureCircle);
                    Assert.AreEqual(B1ExitSyntheticFixture.CircleRadiusPx, ParseValue(vm, PlatformFlowPorts.Radius), 1.5, "测圆半径应接近合成圆半径");
                    Assert.AreEqual(B1ExitSyntheticFixture.CircleCenterXPx, ParseValue(vm, PlatformFlowPorts.CenterX), 1.5, "测圆 CenterX 应接近合成图圆心列");
                    Assert.AreEqual(B1ExitSyntheticFixture.CircleCenterYPx, ParseValue(vm, PlatformFlowPorts.CenterY), 1.5, "测圆 CenterY 应接近合成图圆心行");

                    vm.SelectNode(nodes.LumaCheck);
                    double mean = ParseValue(vm, PlatformFlowPorts.Mean);
                    Assert.AreEqual(fixture.ExpectedMeanGray, mean, 1e-3, "亮度均值应等于合成图确定性均值");
                    vm.SelectNode(nodes.DataCompute);
                    Assert.AreEqual(mean + B1ExitSyntheticFixture.DataComputeOffset, ParseValue(vm, PlatformFlowPorts.Result), 1e-3, "数据计算应等于亮度均值 + 1.5");
                    vm.SelectNode(nodes.Condition);
                    PortRowViewModel conditionResultRow = vm.SelectedNodeOutputRows.First(row => row.Name == PlatformFlowPorts.Result);
                    Assert.AreEqual("true", conditionResultRow.ValueText, "条件命中时 Result 应为 true");

                    // ---------- 故障 1：缺图（CAM_FILE_NOT_FOUND） ----------
                    nodes.Camera.Node.Parameters["mImagePath"] = fixture.MissingImageAbsolutePath;
                    StudioRunHistoryEntry missingEntry = await vm.RunFlowAsync();
                    Assert.IsNotNull(missingEntry);
                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, missingEntry.OverallState, "缺图应映射为算法失败");
                    Assert.IsNotNull(missingEntry.FirstIssue);
                    Assert.AreEqual(nodes.Camera.NodeId, missingEntry.FirstIssue.NodeId);
                    Assert.AreEqual(nodes.Camera.NodeId, missingEntry.FirstIssue.TopLevelNodeId);
                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, missingEntry.FirstIssue.State);
                    Assert.AreEqual(OperationFailureKind.DeviceFault, missingEntry.FirstIssue.FailureKind);
                    Assert.AreEqual(B1ExitSyntheticFixture.MissingImageErrorCode, missingEntry.FirstIssue.ErrorCode);
                    Assert.AreEqual("CAM_FILE_NOT_FOUND", missingEntry.FirstIssue.ErrorCode);
                    Assert.AreEqual(nodes.Camera.Name, missingEntry.FirstIssue.NodePathText);
                    Assert.AreEqual(0, vm.LastRunBusGuardCount, "缺图失败后 ActiveGuards 必须为 0");

                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, nodes.Camera.RunState);
                    Assert.IsTrue(nodes.Camera.IsFirstIssue, "缺图的 Camera 节点应为首错高亮节点");
                    StringAssert.Contains(nodes.Camera.RunErrorSummary, "CAM_FILE_NOT_FOUND");
                    Assert.IsFalse(nodes.Camera.RunElapsedText.Length == 0, "已执行节点应显示耗时");
                    foreach (FlowNodeViewModel skipped in new[] { nodes.MeasureCircle, nodes.LumaCheck, nodes.DataCompute, nodes.Condition })
                    {
                        Assert.AreEqual(StudioNodeRunState.Skipped, skipped.RunState, "缺图止损后下游节点应跳过：" + skipped.Name);
                        Assert.AreEqual("已跳过", skipped.RunStateText);
                        Assert.IsFalse(skipped.IsFirstIssue);
                        Assert.AreEqual(string.Empty, skipped.RunElapsedText, "跳过节点不得残留上一轮耗时");
                        Assert.AreEqual(string.Empty, skipped.RunErrorSummary);
                    }

                    Assert.AreEqual(0, vm.ImageSources.Count, "缺图未采集到图像，应清空旧图像源");
                    Assert.IsNull(vm.SelectedImageSource);
                    Assert.AreEqual("无图像 · 尚未执行", vm.ImageStatusText);
                    VisionFrameSnapshot staleCopy;
                    Assert.IsFalse(vm.TryCreateDisplayFrameCopy(out staleCopy), "无可用图像源时不得返回显示帧副本");
                    Assert.IsNull(staleCopy);

                    // 跳过节点输出必须保持“—”，绝不残留上一轮 OK 数值。
                    vm.SelectNode(nodes.MeasureCircle);
                    Assert.IsTrue(vm.SelectedNodeOutputRows.All(row => !row.HasValue && row.ValueText == "—"),
                        "本轮跳过的节点输出行必须保持空态“—”，不得残留上轮数值");

                    Assert.IsTrue(vm.FirstIssueBannerText.Contains("CAM_FILE_NOT_FOUND"), "首错定位条应显示真实错误码：" + vm.FirstIssueBannerText);
                    vm.ClearSelectionCommand.Execute(null);
                    Assert.IsNull(vm.SelectedNode);
                    Assert.IsTrue(vm.JumpToFirstIssueCommand.CanExecute(null));
                    vm.JumpToFirstIssueCommand.Execute(null);
                    Assert.AreSame(nodes.Camera, vm.SelectedNode, "点击首错定位应选中顶层出错节点");
                    Assert.IsTrue(nodes.Camera.IsSelected);

                    // 修复缺图，进入故障 2。
                    nodes.Camera.Node.Parameters["mImagePath"] = fixture.AbsoluteImagePath;

                    // ---------- 故障 2：断链（PARAM_NODE_REF_UNRESOLVED） ----------
                    string originalMeasureRef = (string)nodes.MeasureCircle.Node.Parameters["mImages"];
                    nodes.MeasureCircle.Node.Parameters["mImages"] = B1ExitSyntheticFixture.BrokenReferenceLink;
                    StudioRunHistoryEntry brokenEntry = await vm.RunFlowAsync();
                    Assert.IsNotNull(brokenEntry);
                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, brokenEntry.OverallState);
                    Assert.IsNotNull(brokenEntry.FirstIssue);
                    Assert.AreEqual(nodes.MeasureCircle.NodeId, brokenEntry.FirstIssue.NodeId);
                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, brokenEntry.FirstIssue.State);
                    Assert.AreEqual(OperationFailureKind.ValidationError, brokenEntry.FirstIssue.FailureKind);
                    Assert.AreEqual(B1ExitSyntheticFixture.NodeRefUnresolvedErrorCode, brokenEntry.FirstIssue.ErrorCode);
                    Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", brokenEntry.FirstIssue.ErrorCode);
                    Assert.AreEqual(0, vm.LastRunBusGuardCount);

                    Assert.AreEqual(StudioNodeRunState.Ok, nodes.Camera.RunState, "断链节点上游 Camera 应已成功执行");
                    Assert.IsFalse(nodes.Camera.IsFirstIssue);
                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, nodes.MeasureCircle.RunState);
                    Assert.IsTrue(nodes.MeasureCircle.IsFirstIssue, "断链的测圆节点应为首错高亮节点");
                    StringAssert.Contains(nodes.MeasureCircle.RunErrorSummary, "PARAM_NODE_REF_UNRESOLVED");
                    foreach (FlowNodeViewModel skipped in new[] { nodes.LumaCheck, nodes.DataCompute, nodes.Condition })
                    {
                        Assert.AreEqual(StudioNodeRunState.Skipped, skipped.RunState, "断链止损后下游应跳过：" + skipped.Name);
                    }

                    // Camera 已成功采图：即使流程中途失败，仍应展示已捕获的 Camera 图像帧。
                    Assert.AreEqual(1, vm.ImageSources.Count, "断链前 Camera 已成功采图，应保留 1 个图像源");
                    Assert.IsNotNull(vm.SelectedImageSource);
                    Assert.AreEqual(nodes.Camera.NodeId, vm.SelectedImageSource.Key.NodeKey);
                    VisionFrameSnapshot partialCopy;
                    Assert.IsTrue(vm.TryCreateDisplayFrameCopy(out partialCopy), "流程中途失败时已捕获帧仍应可展示");
                    Assert.AreEqual(320, partialCopy.WidthPx);
                    Assert.AreEqual(240, partialCopy.HeightPx);
                    partialCopy.Dispose();

                    vm.SelectNode(nodes.MeasureCircle);
                    Assert.IsTrue(vm.SelectedNodeOutputRows.All(row => !row.HasValue && row.ValueText == "—"),
                        "失败的测圆节点输出必须保持空态“—”");
                    vm.ClearSelectionCommand.Execute(null);
                    vm.JumpToFirstIssueCommand.Execute(null);
                    Assert.AreSame(nodes.MeasureCircle, vm.SelectedNode, "断链首错跳转应选中测圆节点");

                    // 用历史列表中的断链记录反向跳转验证：先清空选择，再点击历史首错定位。
                    StudioRunHistoryEntry brokenHistory = vm.RunHistory.First(entry => entry.FirstIssue != null
                        && string.Equals(entry.FirstIssue.ErrorCode, B1ExitSyntheticFixture.NodeRefUnresolvedErrorCode, StringComparison.Ordinal));
                    vm.ClearSelectionCommand.Execute(null);
                    Assert.IsTrue(vm.JumpToHistoryIssueCommand.CanExecute(brokenHistory));
                    vm.JumpToHistoryIssueCommand.Execute(brokenHistory);
                    Assert.AreSame(nodes.MeasureCircle, vm.SelectedNode, "历史记录首错定位应选中对应顶层出错节点");

                    // 修复断链，进入故障 3。
                    nodes.MeasureCircle.Node.Parameters["mImages"] = originalMeasureRef;

                    // ---------- 故障 3：条件 NG（ConditionOutcome == false → BusinessNg） ----------
                    string originalThreshold = (string)nodes.Condition.Node.Parameters["mFuncData1"];
                    nodes.Condition.Node.Parameters["mFuncData1"] = B1ExitSyntheticFixture.ConditionThresholdNg.ToString("0", CultureInfo.InvariantCulture);
                    StudioRunHistoryEntry ngEntry = await vm.RunFlowAsync();
                    Assert.IsNotNull(ngEntry);
                    Assert.AreEqual(StudioNodeRunState.BusinessNg, ngEntry.OverallState, "条件不满足应映射为业务 NG");
                    Assert.IsNotNull(ngEntry.FirstIssue);
                    Assert.AreEqual(nodes.Condition.NodeId, ngEntry.FirstIssue.NodeId);
                    Assert.AreEqual(StudioNodeRunState.BusinessNg, ngEntry.FirstIssue.State);
                    Assert.AreEqual(OperationFailureKind.BusinessNg, ngEntry.FirstIssue.FailureKind);
                    Assert.AreEqual("CONDITION_NOT_MATCHED", ngEntry.FirstIssue.ErrorCode);
                    Assert.AreEqual(0, vm.LastRunBusGuardCount, "条件 NG 运行后 ActiveGuards 必须为 0");

                    foreach (FlowNodeViewModel upstream in new[] { nodes.Camera, nodes.MeasureCircle, nodes.LumaCheck, nodes.DataCompute })
                    {
                        Assert.AreEqual(StudioNodeRunState.Ok, upstream.RunState, "条件 NG 不影响上游节点：" + upstream.Name);
                        Assert.IsFalse(upstream.IsFirstIssue);
                    }

                    Assert.AreEqual(StudioNodeRunState.BusinessNg, nodes.Condition.RunState);
                    Assert.IsTrue(nodes.Condition.IsFirstIssue, "条件 NG 的条件节点应为首错高亮");
                    Assert.AreEqual("业务 NG", nodes.Condition.RunStateText);
                    StringAssert.Contains(nodes.Condition.RunErrorSummary, "条件不满足");
                    StringAssert.Contains(vm.FirstIssueBannerText, "CONDITION_NOT_MATCHED");

                    vm.SelectNode(nodes.Condition);
                    PortRowViewModel ngResultRow = vm.SelectedNodeOutputRows.First(row => row.Name == PlatformFlowPorts.Result);
                    Assert.AreEqual("false", ngResultRow.ValueText, "条件 NG 时 Condition.Result 应为 false");
                    vm.SelectNode(nodes.MeasureCircle);
                    Assert.AreEqual(B1ExitSyntheticFixture.CircleRadiusPx, ParseValue(vm, PlatformFlowPorts.Radius), 1.5, "条件 NG 时上游测圆结果仍应真实回填");
                    vm.ClearSelectionCommand.Execute(null);
                    vm.JumpToFirstIssueCommand.Execute(null);
                    Assert.AreSame(nodes.Condition, vm.SelectedNode, "条件 NG 首错跳转应选中条件节点");

                    // 修复条件阈值，确认复跑恢复。
                    nodes.Condition.Node.Parameters["mFuncData1"] = originalThreshold;

                    // ---------- 修复重跑 OK 并记录逐项数值/状态 ----------
                    StudioRunHistoryEntry fixedEntry = await vm.RunFlowAsync();
                    Assert.IsNotNull(fixedEntry);
                    Assert.AreEqual(StudioNodeRunState.Ok, fixedEntry.OverallState, "三类故障修复后应恢复全部通过");
                    Assert.IsNull(fixedEntry.FirstIssue);
                    Assert.AreEqual(0, vm.LastRunBusGuardCount);
                    List<string> outputsBefore = SnapshotOutputs(vm, nodes.InExecutionOrder);
                    List<string> statesBefore = SnapshotStates(nodes.InExecutionOrder);
                    List<string> hintsBefore = SnapshotNodeErrorHints(nodes.InExecutionOrder);
                    Assert.IsTrue(outputsBefore.Count > 0, "应采集到真实节点输出快照");
                    Assert.IsTrue(outputsBefore.Any(item => item.StartsWith(nodes.MeasureCircle.NodeId + ":Radius=", StringComparison.Ordinal) && !item.EndsWith("=—", StringComparison.Ordinal)),
                        "快照应包含真实测圆半径值");

                    // 历史应记录全部运行（OK + 缺图 + 断链 + 条件 NG + 修复 OK）且最新在前。
                    Assert.AreEqual(5, vm.RunHistory.Count, "验收线 A 应记录 5 条不可变历史");
                    Assert.AreEqual(StudioNodeRunState.Ok, vm.RunHistory[0].OverallState);
                    Assert.AreEqual(StudioNodeRunState.BusinessNg, vm.RunHistory[1].OverallState);
                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, vm.RunHistory[2].OverallState);
                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, vm.RunHistory[3].OverallState);
                    Assert.AreEqual(StudioNodeRunState.Ok, vm.RunHistory[4].OverallState);

                    // ---------- 异步保存 .VY → 关闭重开 → 复跑逐项一致 ----------
                    string vyPath = Path.Combine(workDirectory, "B1ExitLineA.VY");
                    dialogs.SaveAsPaths.Enqueue(vyPath);
                    StudioWindowViewModel.SaveOutcome outcome = await vm.SaveAsync();
                    Assert.AreEqual(StudioWindowViewModel.SaveOutcome.Saved, outcome, "异步保存应成功");
                    Assert.IsTrue(File.Exists(vyPath), "应生成 .VY 单文件");
                    Assert.IsFalse(vm.IsDirty, "保存后应为干净状态");
                    Assert.AreEqual(vyPath, vm.Session.NativePath);
                    string packageHash = StudioTestEnv.Sha256File(vyPath);

                    vm.Dispose();
                    vm = null;
                    gateway.Dispose();
                    gateway = null;

                    // 重开 .VY（新网关 + 新工作台实例）。
                    var reopenDialogs = new FakeDialogService();
                    gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                    vm = new StudioWindowViewModel(gateway, reopenDialogs, descriptors);
                    reopenDialogs.OpenPaths.Enqueue(vyPath);
                    await vm.OpenProjectAsync();

                    Assert.IsTrue(vm.HasProject, "重开 .VY 失败：" + string.Join(" | ", reopenDialogs.ErrorMessages));
                    Assert.IsFalse(vm.IsDirty, "刚重开的工程应为干净状态");
                    Assert.AreEqual(1, vm.Flows.Count);
                    Assert.AreEqual("流程1", vm.SelectedFlow.Name);
                    Assert.AreEqual(5, vm.Nodes.Count, "重开后应保持 5 个顶层算子");
                    CollectionAssert.AreEqual(
                        new[] { ToolTypeIds.Camera, ToolTypeIds.MeasureCircle, ToolTypeIds.LumaCheck, ToolTypeIds.DataCompute, ToolTypeIds.Condition },
                        vm.Nodes.Select(node => node.ToolTypeId).ToArray(),
                        "重开后保持手动连线调整后的执行顺序");
                    Assert.IsFalse(vm.HasRunResult, "重开后尚未运行");
                    Assert.AreEqual(0, vm.RunHistory.Count, "重开新会话历史应为空");
                    Assert.AreEqual(0, vm.ImageSources.Count);
                    Assert.IsNull(vm.SelectedImageSource);
                    Assert.IsTrue(vm.Nodes.All(node => node.RunState == StudioNodeRunState.NotRun), "重开后全部节点应回到未运行态");

                    StudioRunHistoryEntry reopenedEntry = await vm.RunFlowAsync();
                    Assert.IsNotNull(reopenedEntry);
                    Assert.AreEqual(StudioNodeRunState.Ok, reopenedEntry.OverallState, "重开复跑应全部通过");
                    Assert.AreEqual(0, vm.LastRunBusGuardCount, "重开复跑后 ActiveGuards 必须为 0");
                    Assert.AreEqual(5, reopenedEntry.ExecutedNodeCount);

                    List<string> outputsAfter = SnapshotOutputs(vm, vm.Nodes);
                    List<string> statesAfter = SnapshotStates(vm.Nodes);
                    List<string> hintsAfter = SnapshotNodeErrorHints(vm.Nodes);
                    CollectionAssert.AreEqual(outputsBefore, outputsAfter, "重开复跑后全部节点输出端口数值应逐项一致");
                    CollectionAssert.AreEqual(statesBefore, statesAfter, "重开复跑后全部节点运行态应逐项一致");
                    CollectionAssert.AreEqual(
                        hintsBefore.Select(item => item.Split(':')[0] + ":" + item.Split(':')[1]).ToList(),
                        hintsAfter.Select(item => item.Split(':')[0] + ":" + item.Split(':')[1]).ToList(),
                        "重开复跑后各节点状态文案应一致");
                    Assert.AreEqual(fixedEntry.KeyMetricsSummary, reopenedEntry.KeyMetricsSummary, "重开复跑关键输出摘要应一致");
                    Assert.AreEqual(fixedEntry.FirstIssueSummary, reopenedEntry.FirstIssueSummary);
                    Assert.AreEqual(packageHash, StudioTestEnv.Sha256File(vyPath), "打开与复跑不得修改既有 .VY 原件字节");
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

        #endregion

        #region 2. 独立图像选源与结果回填

        [TestMethod, Timeout(120000)]
        public async Task RightZone_IndependentImageSelection_AndRealResultProjection()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("e2e-media");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dropService = new ToolNodeCreationService(descriptors);
                var dialogs = new FakeDialogService();
                gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                vm = new StudioWindowViewModel(gateway, dialogs, descriptors);
                using (var fixture = new B1ExitSyntheticFixture())
                {
                    AcceptanceFlowNodes nodes = BuildAcceptanceFlowViaVm(vm, dropService, fixture, dialogs);
                    StudioRunHistoryEntry entry = await vm.RunFlowAsync();
                    Assert.IsNotNull(entry);
                    Assert.AreEqual(StudioNodeRunState.Ok, entry.OverallState);

                    StudioImageSourceItem initialSource = vm.SelectedImageSource;
                    Assert.IsNotNull(initialSource);
                    Assert.AreEqual(nodes.Camera.NodeId, initialSource.Key.NodeKey);

                    // 点选其他节点绝不覆盖当前图像源，且输出行按节点真实回填。
                    vm.SelectNode(nodes.MeasureCircle);
                    Assert.AreSame(initialSource, vm.SelectedImageSource, "点选测圆节点不得改变当前图像源");
                    Assert.AreEqual(B1ExitSyntheticFixture.CircleRadiusPx, ParseValue(vm, PlatformFlowPorts.Radius), 1.5);

                    vm.SelectNode(nodes.LumaCheck);
                    Assert.AreSame(initialSource, vm.SelectedImageSource, "点选亮度检查节点不得改变当前图像源");
                    Assert.AreEqual(fixture.ExpectedMeanGray, ParseValue(vm, PlatformFlowPorts.Mean), 1e-3);

                    vm.SelectNode(nodes.DataCompute);
                    Assert.AreSame(initialSource, vm.SelectedImageSource, "点选数据计算节点不得改变当前图像源");
                    Assert.IsTrue(ParseValue(vm, PlatformFlowPorts.Result) > B1ExitSyntheticFixture.ConditionThresholdOk);

                    vm.SelectNode(nodes.Condition);
                    Assert.AreSame(initialSource, vm.SelectedImageSource, "点选条件节点不得改变当前图像源");
                    Assert.AreEqual("true", vm.SelectedNodeOutputRows.First(row => row.Name == PlatformFlowPorts.Result).ValueText);

                    // 未执行/跳过/失败节点结果列保持“—”，不残留上轮数值。
                    nodes.Camera.Node.Parameters["mImagePath"] = fixture.MissingImageAbsolutePath;
                    StudioRunHistoryEntry faultEntry = await vm.RunFlowAsync();
                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, faultEntry.OverallState);
                    vm.SelectNode(nodes.MeasureCircle);
                    Assert.IsTrue(vm.SelectedNodeOutputRows.All(row => !row.HasValue && row.ValueText == "—"),
                        "缺图跳过后的测圆输出行必须保持空态“—”");
                    vm.SelectNode(nodes.Camera);
                    Assert.IsTrue(vm.SelectedNodeOutputRows.All(row => !row.HasValue && row.ValueText == "—"),
                        "缺图失败节点输出行必须保持空态“—”");
                    Assert.AreEqual(0, vm.ImageSources.Count);
                    Assert.IsNull(vm.SelectedImageSource);

                    // 修复后重新运行：真实值回填恢复。
                    nodes.Camera.Node.Parameters["mImagePath"] = fixture.AbsoluteImagePath;
                    StudioRunHistoryEntry recovered = await vm.RunFlowAsync();
                    Assert.AreEqual(StudioNodeRunState.Ok, recovered.OverallState);
                    vm.SelectNode(nodes.MeasureCircle);
                    Assert.AreEqual(B1ExitSyntheticFixture.CircleRadiusPx, ParseValue(vm, PlatformFlowPorts.Radius), 1.5);

                    // 禁用/重启用与 7 态联动：禁用立即显示“已禁用”，重新启用回到“未运行”（需重跑）。
                    NodeEditResult disableResult = vm.ExecuteNodeEdit(
                        nodes.MeasureCircle,
                        new SetNodeEnabledEditRequest(nodes.MeasureCircle.NodeId, false));
                    Assert.IsNotNull(disableResult, "禁用节点应成功");
                    Assert.AreEqual(StudioNodeRunState.Disabled, nodes.MeasureCircle.RunState);
                    Assert.AreEqual("已禁用", nodes.MeasureCircle.RunStateText);
                    Assert.AreEqual(string.Empty, nodes.MeasureCircle.RunElapsedText, "禁用节点不得显示耗时");
                    Assert.IsTrue(vm.SelectedNodeOutputRows.All(row => !row.HasValue && row.ValueText == "—"),
                        "节点被禁用后输出行必须回落空态“—”，不得残留上轮数值");
                    NodeEditResult enableResult = vm.ExecuteNodeEdit(
                        nodes.MeasureCircle,
                        new SetNodeEnabledEditRequest(nodes.MeasureCircle.NodeId, true));
                    Assert.IsNotNull(enableResult, "重新启用节点应成功");
                    Assert.AreEqual(StudioNodeRunState.NotRun, nodes.MeasureCircle.RunState, "重新启用后应回到未运行等待重跑");
                    Assert.AreEqual("未运行", nodes.MeasureCircle.RunStateText);
                    Assert.IsTrue(vm.SelectedNodeOutputRows.All(row => !row.HasValue && row.ValueText == "—"),
                        "重新启用后尚未重跑，输出行仍应保持空态“—”");

                    // ---------- 多图像源：选源切换与节点选择完全独立 ----------
                    vm.AddFlowCommand.Execute(null);
                    FlowNodeViewModel cameraA = DropAndApply(vm, dropService, ToolTypeIds.Camera, 0);
                    FlowNodeViewModel cameraB = DropAndApply(vm, dropService, ToolTypeIds.Camera, 1);
                    ConfigureCamera(cameraA, fixture.AbsoluteImagePath);
                    ConfigureCamera(cameraB, fixture.AbsoluteImagePath);

                    StudioRunHistoryEntry twoSourceEntry = await vm.RunFlowAsync();
                    Assert.IsNotNull(twoSourceEntry);
                    Assert.AreEqual(StudioNodeRunState.Ok, twoSourceEntry.OverallState, "双相机流程应运行成功");
                    Assert.AreEqual(2, vm.ImageSources.Count, "双相机流程应提供 2 个独立图像源");
                    StudioImageSourceItem sourceA = vm.ImageSources.First(item => item.Key.NodeKey == cameraA.NodeId);
                    StudioImageSourceItem sourceB = vm.ImageSources.First(item => item.Key.NodeKey == cameraB.NodeId);

                    long versionBeforeSelect = vm.DisplayFrameVersion;
                    vm.SelectedImageSource = sourceB;
                    Assert.IsTrue(vm.DisplayFrameVersion > versionBeforeSelect, "切换图像源应触发显示帧刷新版本");
                    Assert.AreEqual(sourceB.Key, vm.SelectedImageSource.Key, "应切换到第二个相机图像源");
                    Assert.AreEqual(cameraB.Name, vm.SelectedImageSource.NodeName);
                    StringAssert.Contains(vm.ImageStatusText, "320");
                    StringAssert.Contains(vm.ImageStatusText, "240");

                    // 切换图像源后再点选画布节点：选源必须保持不变。
                    vm.SelectNode(cameraA);
                    Assert.AreEqual(sourceB.Key, vm.SelectedImageSource.Key, "切换选源后点选其他节点不得覆盖选源");
                    PortRowViewModel widthRow = vm.SelectedNodeOutputRows.First(row => row.Name == PlatformFlowPorts.Width);
                    Assert.AreEqual("320", widthRow.ValueText, "选中相机节点应回填真实宽度输出");

                    VisionFrameSnapshot copyB;
                    Assert.IsTrue(vm.TryCreateDisplayFrameCopy(out copyB), "应能从选中图像源生成独立显示副本");
                    try
                    {
                        Assert.AreEqual(320, copyB.WidthPx);
                        Assert.AreEqual(240, copyB.HeightPx);
                        Assert.AreEqual(cameraB.Name, copyB.SourceNodeName, "显示副本应来自当前选中的第二个相机图像源");
                    }
                    finally
                    {
                        copyB.Dispose();
                    }

                    // 再切回第一个图像源：节点选中状态不被改变。
                    FlowNodeViewModel selectedNodeBefore = vm.SelectedNode;
                    long versionBeforeSwitchBack = vm.DisplayFrameVersion;
                    vm.SelectedImageSource = sourceA;
                    Assert.AreSame(selectedNodeBefore, vm.SelectedNode, "切换图像源不得改变画布当前选中节点");
                    Assert.IsTrue(vm.DisplayFrameVersion > versionBeforeSwitchBack);
                    Assert.AreEqual(sourceA.Key, vm.SelectedImageSource.Key);
                    VisionFrameSnapshot copyA;
                    Assert.IsTrue(vm.TryCreateDisplayFrameCopy(out copyA));
                    try
                    {
                        Assert.AreEqual(cameraA.Name, copyA.SourceNodeName);
                    }
                    finally
                    {
                        copyA.Dispose();
                    }

                    // 流程切换后媒体快照与运行态应全部清空（切流程有界收敛）。
                    vm.SelectFlowCommand.Execute(vm.Flows[0]);
                    Assert.AreEqual(0, vm.ImageSources.Count, "切换流程后应释放全部帧快照并清空图像源");
                    Assert.IsNull(vm.SelectedImageSource);
                    Assert.AreEqual(StudioNodeRunState.NotRun, vm.LastRunOverallState);
                    Assert.IsFalse(vm.HasRunResult);
                    Assert.IsTrue(vm.Nodes.All(node => node.RunState == StudioNodeRunState.NotRun), "切流程后节点状态应回到未运行");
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

        #endregion

        #region 3. 流程页签重命名/删除 + 布局迁移 + 异步 I/O 取消零污染

        [TestMethod, Timeout(120000)]
        public async Task FlowTabs_RenameMigratesLayout_DeleteConfirms_LastFlowProtected_ReopenConsistent()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("e2e-flowtabs");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dropService = new ToolNodeCreationService(descriptors);
                var dialogs = new FakeDialogService();
                gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                vm = new StudioWindowViewModel(gateway, dialogs, descriptors);
                using (var fixture = new B1ExitSyntheticFixture())
                {
                    vm.NewProject();
                    FlowNodeViewModel flow1Node = DropAndApply(vm, dropService, ToolTypeIds.Camera, 0);
                    ConfigureCamera(flow1Node, fixture.AbsoluteImagePath);
                    Assert.IsTrue(vm.MoveNodeTo(flow1Node, 123.5, 45.25), "流程 1 节点布局应写入 studio.layout");
                    string flow1NodeId = flow1Node.NodeId;

                    vm.AddFlowCommand.Execute(null);
                    Assert.AreEqual(2, vm.Flows.Count);
                    FlowNodeViewModel flow2Node = DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 0);
                    flow2Node.Node.Parameters["expression"] = "1 + 2";
                    Assert.IsTrue(vm.MoveNodeTo(flow2Node, 33.0, 44.0), "流程 2 节点布局应写入 studio.layout");
                    string flow2NodeId = flow2Node.NodeId;
                    Assert.AreEqual("流程2", vm.SelectedFlow.Name);

                    // 重命名流程 1：同步迁移 studio.layout 流程键并更新页签显示名。
                    vm.SelectFlowCommand.Execute(vm.Flows[0]);
                    dialogs.FlowRenameAnswers.Enqueue("定位流程");
                    vm.RenameFlowCommand.Execute(vm.Flows[0]);
                    Assert.AreEqual(1, dialogs.FlowRenameRequests.Count);
                    Assert.AreEqual("流程1", dialogs.FlowRenameRequests[0]);
                    Assert.AreEqual("定位流程", vm.Flows[0].Name, "重命名后页签名称应更新");
                    Assert.AreEqual("定位流程", vm.SelectedFlowName);
                    Assert.AreEqual("定位流程", vm.BreadcrumbFlowName);
                    NodeLayoutEntry migrated;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(vm.Session.Document, "定位流程", flow1NodeId, out migrated), "布局键应迁移到新流程名");
                    Assert.AreEqual(123.5, migrated.X, 1e-9);
                    Assert.AreEqual(45.25, migrated.Y, 1e-9);
                    NodeLayoutEntry oldEntry;
                    Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(vm.Session.Document, "流程1", flow1NodeId, out oldEntry), "旧流程布局键必须移除");
                    Assert.IsTrue(vm.IsDirty);
                    StringAssert.Contains(vm.StatusMessage, "重命名为「定位流程」");

                    // 重命名取消：文档零修改。
                    vm.SelectFlowCommand.Execute(vm.Flows[1]);
                    string documentBeforeCancel = ProjectJson.Write(vm.Session.Document);
                    dialogs.FlowRenameAnswers.Enqueue(null);
                    vm.RenameFlowCommand.Execute(vm.Flows[1]);
                    Assert.AreEqual("流程2", vm.Flows[1].Name);
                    Assert.AreEqual(documentBeforeCancel, ProjectJson.Write(vm.Session.Document), "取消重命名不得修改文档");
                    StringAssert.Contains(vm.StatusMessage, "已取消重命名流程");

                    // 重命名冲突（重复名称）：显式拒绝且文档零修改。
                    int errorCountBeforeDuplicate = dialogs.ErrorTitles.Count;
                    string documentBeforeDuplicate = ProjectJson.Write(vm.Session.Document);
                    dialogs.FlowRenameAnswers.Enqueue("定位流程");
                    vm.RenameFlowCommand.Execute(vm.Flows[1]);
                    Assert.AreEqual("流程2", vm.Flows[1].Name, "重名冲突时流程名不得修改");
                    Assert.AreEqual(documentBeforeDuplicate, ProjectJson.Write(vm.Session.Document), "重名冲突不得修改文档");
                    Assert.AreEqual(errorCountBeforeDuplicate + 1, dialogs.ErrorTitles.Count);
                    Assert.AreEqual("重命名流程失败", dialogs.ErrorTitles[dialogs.ErrorTitles.Count - 1]);
                    StringAssert.Contains(dialogs.ErrorMessages[dialogs.ErrorMessages.Count - 1], "同名流程");

                    // 删除前取消确认：零修改。
                    string documentBeforeDeleteCancel = ProjectJson.Write(vm.Session.Document);
                    dialogs.FlowDeleteConfirmChoices.Enqueue(false);
                    vm.DeleteFlowCommand.Execute(vm.Flows[1]);
                    Assert.AreEqual(1, dialogs.FlowDeleteConfirmRequests.Count);
                    StringAssert.StartsWith(dialogs.FlowDeleteConfirmRequests[0], "流程2:");
                    Assert.AreEqual(2, vm.Flows.Count, "取消删除确认必须保持流程数量不变");
                    Assert.AreEqual(documentBeforeDeleteCancel, ProjectJson.Write(vm.Session.Document), "取消删除流程不得修改文档");
                    StringAssert.Contains(vm.StatusMessage, "已取消删除流程");

                    // 确认删除流程 2：移除流程并清理 studio.layout 流程键。
                    dialogs.FlowDeleteConfirmChoices.Enqueue(true);
                    vm.DeleteFlowCommand.Execute(vm.Flows[1]);
                    Assert.AreEqual(1, vm.Flows.Count, "确认删除后应仅保留 1 个流程");
                    Assert.AreEqual("定位流程", vm.Flows[0].Name);
                    Assert.AreEqual(0, vm.Flows[0].Index, "删除后页签索引应重排为 0");
                    Assert.AreSame(vm.Flows[0], vm.SelectedFlow, "删除当前流程后应回退选中推荐页签");
                    NodeLayoutEntry removedFlowLayout;
                    Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(vm.Session.Document, "流程2", flow2NodeId, out removedFlowLayout), "被删流程的布局键必须清理");
                    StringAssert.Contains(vm.StatusMessage, "已删除流程");

                    // 唯一流程保护：最后一个流程不可删除。
                    Assert.AreEqual(1, vm.Flows.Count);
                    Assert.IsFalse(vm.DeleteFlowCommand.CanExecute(vm.Flows[0]), "仅剩一个流程时删除命令应不可用");
                    int confirmRequestsBeforeLast = dialogs.FlowDeleteConfirmRequests.Count;
                    int errorCountBeforeLast = dialogs.ErrorTitles.Count;
                    string documentBeforeLast = ProjectJson.Write(vm.Session.Document);
                    vm.DeleteFlowCommand.Execute(vm.Flows[0]);
                    Assert.AreEqual(1, vm.Flows.Count, "最后一个流程不得被删除");
                    Assert.AreEqual(documentBeforeLast, ProjectJson.Write(vm.Session.Document), "唯一流程保护拒绝后文档必须零修改");
                    Assert.AreEqual(confirmRequestsBeforeLast, dialogs.FlowDeleteConfirmRequests.Count, "唯一流程保护应直接拒绝，不弹删除确认");
                    Assert.AreEqual(errorCountBeforeLast + 1, dialogs.ErrorTitles.Count);
                    Assert.AreEqual("删除流程失败", dialogs.ErrorTitles[dialogs.ErrorTitles.Count - 1]);
                    StringAssert.Contains(dialogs.ErrorMessages[dialogs.ErrorMessages.Count - 1], "至少保留一个流程");
                    StringAssert.Contains(dialogs.ErrorMessages[dialogs.ErrorMessages.Count - 1], StudioFlowEditErrorCodes.CannotDeleteLastFlow);

                    // 异步保存 → 关闭重开：迁移后的流程名与节点布局保持一致。
                    string vyPath = Path.Combine(workDirectory, "流程页签.VY");
                    dialogs.SaveAsPaths.Enqueue(vyPath);
                    StudioWindowViewModel.SaveOutcome outcome = await vm.SaveAsync();
                    Assert.AreEqual(StudioWindowViewModel.SaveOutcome.Saved, outcome);
                    Assert.IsFalse(vm.IsDirty);

                    vm.Dispose();
                    vm = null;
                    gateway.Dispose();
                    gateway = null;

                    var reopenDialogs = new FakeDialogService();
                    gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                    vm = new StudioWindowViewModel(gateway, reopenDialogs, descriptors);
                    reopenDialogs.OpenPaths.Enqueue(vyPath);
                    await vm.OpenProjectAsync();
                    Assert.IsTrue(vm.HasProject, "重开失败：" + string.Join(" | ", reopenDialogs.ErrorMessages));
                    Assert.AreEqual(1, vm.Flows.Count);
                    Assert.AreEqual("定位流程", vm.Flows[0].Name, "重开后流程名应保持重命名结果");
                    Assert.AreEqual(1, vm.Nodes.Count);
                    Assert.AreEqual(flow1NodeId, vm.Nodes[0].NodeId);
                    Assert.AreEqual(123.5, vm.Nodes[0].X, 1e-9, "重开后应还原迁移键下的节点 X 坐标");
                    Assert.AreEqual(45.25, vm.Nodes[0].Y, 1e-9, "重开后应还原迁移键下的节点 Y 坐标");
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

        [TestMethod, Timeout(60000)]
        public async Task AsyncProjectIo_CancelMidOpenAndSave_KeepsSceneAndOriginalUntouched()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("e2e-async-cancel");
            StudioProjectSessionGateway innerGateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dialogs = new FakeDialogService();
                string vyA = FixtureDocuments.CreateCleanVyFile(workDirectory, "原现场甲.VY", "甲流程");
                string vyB = FixtureDocuments.CreateCleanVyFile(workDirectory, "待打开乙.VY", "乙流程");
                string vyWorkRoot = Path.Combine(workDirectory, "vy-work");

                innerGateway = new StudioProjectSessionGateway(new VyPackageOptions { WorkRootDirectory = vyWorkRoot });
                var gated = new GatedAsyncGateway(innerGateway);
                vm = new StudioWindowViewModel(gated, dialogs, descriptors);

                // 先同步打开工程甲作为当前现场。
                dialogs.OpenPaths.Enqueue(vyA);
                vm.OpenProjectCommand.Execute(null);
                Assert.IsTrue(vm.HasProject);
                StudioProjectSessionData originalSession = vm.Session;
                Assert.IsNotNull(originalSession);
                string originalDocument = ProjectJson.Write(originalSession.Document);
                Assert.AreEqual(1, CountExtractionRoots(vyWorkRoot), "当前打开工程应独占 1 个解压资源根");

                // ---------- 打开中途取消：忙碌态可取消，现场零污染 ----------
                gated.OpenEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                gated.OpenRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                dialogs.OpenPaths.Enqueue(vyB);
                Task openTask = vm.OpenProjectCommand.ExecuteAsync(null);
                await AwaitBounded(gated.OpenEntered.Task, 5000, "打开任务应进入网关等待闸门");
                Assert.IsTrue(vm.IsProjectBusy, "打开期间应处于忙碌态");
                Assert.AreEqual("正在打开工程…", vm.BusyMessage);
                Assert.IsTrue(vm.IsProjectBusy);
                Assert.IsTrue(vm.CancelProjectIoCommand.CanExecute(null), "忙碌期间应允许取消工程 I/O");
                Assert.IsFalse(vm.OpenProjectCommand.CanExecute(null), "忙碌期间打开命令应禁用防重入");
                Assert.IsFalse(vm.NewProjectCommand.CanExecute(null), "忙碌期间新建命令应禁用防重入");
                Assert.IsFalse(vm.SaveCommand.CanExecute(null), "忙碌期间保存命令应禁用防重入");
                Assert.IsFalse(vm.AddFlowCommand.CanExecute(null), "忙碌期间新增流程命令应禁用");
                Assert.IsFalse(vm.RunFlowCommand.CanExecute(null), "忙碌期间运行流程命令应禁用");

                vm.CancelProjectIoCommand.Execute(null);
                await AwaitBounded(openTask, 4000, "取消打开后应在有界时间内收敛");
                Assert.IsFalse(vm.IsProjectBusy, "取消后忙碌态必须复位");
                Assert.AreEqual(string.Empty, vm.BusyMessage);
                Assert.AreSame(originalSession, vm.Session, "取消打开必须保留原工程会话引用");
                Assert.AreEqual(originalDocument, ProjectJson.Write(vm.Session.Document), "取消打开不得污染原文档");
                Assert.AreEqual(vyA, vm.Session.NativePath);
                Assert.AreEqual(1, CountExtractionRoots(vyWorkRoot), "取消打开不得释放或残留额外解压资源根");
                Assert.AreEqual(0, dialogs.ErrorTitles.Count, "用户取消工程操作不得弹出错误对话框");
                StringAssert.Contains(vm.StatusMessage, "已取消打开工程");
                Assert.IsTrue(vm.SaveCommand.CanExecute(null), "取消后命令可用态应恢复");

                gated.OpenEntered = null;
                gated.OpenRelease = null;

                // ---------- 保存中途取消：目标原件哈希不变，当前现场零污染 ----------
                dialogs.SaveAsPaths.Enqueue(vyA);
                vm.Save();
                Assert.IsFalse(vm.IsDirty);
                string packageHashBefore = StudioTestEnv.Sha256File(vyA);
                vm.AddFlowCommand.Execute(null);
                Assert.IsTrue(vm.IsDirty, "新增流程后应标脏");
                StudioProjectSessionData beforeSaveSession = vm.Session;
                string beforeSaveDocument = ProjectJson.Write(beforeSaveSession.Document);
                int flowsBeforeSave = vm.Flows.Count;

                gated.SaveEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                gated.SaveRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<StudioWindowViewModel.SaveOutcome> saveTask = vm.SaveAsync();
                await AwaitBounded(gated.SaveEntered.Task, 5000, "保存任务应进入网关等待闸门");
                Assert.IsTrue(vm.IsProjectBusy, "保存期间应处于忙碌态");
                Assert.AreEqual("正在保存工程…", vm.BusyMessage);
                Assert.IsTrue(vm.CancelProjectIoCommand.CanExecute(null));
                Assert.IsFalse(vm.SaveCommand.CanExecute(null), "忙碌期间保存命令应禁用防重入");
                Assert.IsFalse(vm.RunFlowCommand.CanExecute(null), "忙碌期间运行命令应禁用");

                vm.CancelProjectIoCommand.Execute(null);
                StudioWindowViewModel.SaveOutcome saveOutcome = await AwaitBounded(saveTask, 4000, "取消保存后应在有界时间内收敛");
                Assert.AreEqual(StudioWindowViewModel.SaveOutcome.Cancelled, saveOutcome, "取消保存应回传已取消结果");
                Assert.IsFalse(vm.IsProjectBusy);
                Assert.AreSame(beforeSaveSession, vm.Session, "取消保存必须保留原会话");
                Assert.AreEqual(beforeSaveDocument, ProjectJson.Write(vm.Session.Document), "取消保存不得修改内存文档");
                Assert.AreEqual(flowsBeforeSave, vm.Flows.Count);
                Assert.IsTrue(vm.IsDirty, "取消保存后未保存改动标记必须保持");
                Assert.AreEqual(vyA, vm.Session.NativePath);
                Assert.AreEqual(packageHashBefore, StudioTestEnv.Sha256File(vyA), "取消保存不得破坏既有目标 .VY 原件字节");
                Assert.AreEqual(0, dialogs.ErrorTitles.Count, "用户取消保存不得弹出错误对话框");
                StringAssert.Contains(vm.StatusMessage, "已取消保存工程");

                gated.SaveEntered = null;
                gated.SaveRelease = null;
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

        private static int CountExtractionRoots(string workRoot)
        {
            if (string.IsNullOrWhiteSpace(workRoot) || !Directory.Exists(workRoot))
            {
                return 0;
            }

            return Directory.GetDirectories(workRoot).Length;
        }

        #endregion

        #region 4. 运行中途取消与运行中途关窗有界收敛

        [TestMethod, Timeout(60000)]
        public async Task RunMidFlow_Cancel_MarksCanceledAndDownstreamSkipped_WithZeroGuards()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("e2e-cancel-run");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dropService = new ToolNodeCreationService(descriptors);
                var dialogs = new FakeDialogService();
                var recording = new RecordingDebugSession();
                using (var fixture = new B1ExitSyntheticFixture())
                {
                    gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                    vm = new StudioWindowViewModel(gateway, dialogs, descriptors, recording);
                    vm.NewProject();
                    FlowNodeViewModel camera = DropAndApply(vm, dropService, ToolTypeIds.Camera, 0);
                    ConfigureCamera(camera, fixture.AbsoluteImagePath);
                    FlowNodeViewModel delay = DropAndApply(vm, dropService, ToolTypeIds.Delay, 1);
                    delay.Node.Parameters["durationMs"] = 6000;
                    FlowNodeViewModel compute = DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 2);
                    compute.Node.Parameters["expression"] = "1 + 2";

                    Assert.IsTrue(vm.RunFlowCommand.CanExecute(null), "运行前应允许运行当前流程");
                    Assert.IsFalse(vm.StopFlowCommand.CanExecute(null), "运行前停止命令应不可用");
                    Task<StudioRunHistoryEntry> runTask = vm.RunFlowAsync();
                    Assert.IsTrue(vm.IsRunning, "发起运行后应立刻进入运行态");
                    Assert.IsFalse(vm.RunFlowCommand.CanExecute(null), "运行中不得重入再次运行");
                    Assert.IsTrue(vm.StopFlowCommand.CanExecute(null), "运行中应允许请求停止");

                    // 等待 Camera 采图完成、流程进入长延时节点的确定性窗口。
                    await Task.Delay(900);
                    Assert.IsTrue(vm.IsRunning, "长延时节点运行期间应仍在运行态");
                    vm.StopFlowCommand.Execute(null);
                    StringAssert.Contains(vm.StatusMessage, "正在停止");

                    StudioRunHistoryEntry entry = await AwaitBounded(runTask, 4500, "取消后应在有界时间内返回取消结果");
                    Assert.IsNotNull(entry, "取消运行仍应返回不可变历史记录");
                    Assert.AreEqual(StudioNodeRunState.Canceled, entry.OverallState, "运行中途取消应汇总为已取消");
                    Assert.IsFalse(vm.IsRunning, "取消返回后应退出运行态");
                    Assert.IsFalse(vm.StopFlowCommand.CanExecute(null));
                    Assert.IsTrue(vm.RunFlowCommand.CanExecute(null), "取消后应可再次运行");
                    Assert.AreEqual(0, vm.LastRunBusGuardCount, "取消路径 ActiveGuards 必须为 0");
                    Assert.IsTrue(recording.LastRunCompleted, "取消运行应完成并返回结果");
                    Assert.AreEqual(0, recording.LastRemainingGuards, "取消运行完成后不得残留总线图像守卫");

                    Assert.AreEqual(StudioNodeRunState.Ok, camera.RunState, "取消前已完成的 Camera 应保持 OK");
                    Assert.AreEqual(StudioNodeRunState.Canceled, delay.RunState, "取消时执行中的延时节点应标已取消");
                    Assert.AreEqual("已取消", delay.RunStateText);
                    Assert.AreEqual(StudioNodeRunState.Skipped, compute.RunState, "取消后下游节点应标已跳过");
                    Assert.IsTrue(delay.IsFirstIssue, "取消节点应作为首错定位目标");
                    Assert.IsFalse(camera.IsFirstIssue);
                    Assert.IsFalse(compute.IsFirstIssue);
                    Assert.AreEqual(string.Empty, compute.RunElapsedText);

                    Assert.AreEqual(1, vm.ImageSources.Count, "取消前 Camera 已成功采图，应保留图像源");
                    Assert.AreEqual(1, vm.RunHistory.Count);
                    Assert.AreEqual(StudioNodeRunState.Canceled, vm.RunHistory[0].OverallState);
                    Assert.IsTrue(vm.FirstIssueBannerText.Contains("已取消"), "首错定位条应显示取消状态");
                    vm.ClearSelectionCommand.Execute(null);
                    vm.JumpToFirstIssueCommand.Execute(null);
                    Assert.AreSame(delay, vm.SelectedNode, "取消首错跳转应选中被取消的节点");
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

        [TestMethod, Timeout(60000)]
        public void MainWindow_CloseWhileRunning_BoundedExit_NoException_DisposesEverything()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("e2e-close-running");
                var dialogs = new FakeDialogService();
                StudioProjectSessionGateway gateway = null;
                StudioWindowViewModel vm = null;
                MainWindow window = null;
                try
                {
                    IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                    var dropService = new ToolNodeCreationService(descriptors);
                    var recording = new RecordingDebugSession();
                    gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                    vm = new StudioWindowViewModel(gateway, dialogs, descriptors, recording);

                    using (var fixture = new B1ExitSyntheticFixture())
                    {
                        vm.NewProject();
                        FlowNodeViewModel camera = DropAndApply(vm, dropService, ToolTypeIds.Camera, 0);
                        ConfigureCamera(camera, fixture.AbsoluteImagePath);
                        FlowNodeViewModel delay = DropAndApply(vm, dropService, ToolTypeIds.Delay, 1);
                        delay.Node.Parameters["durationMs"] = 8000;
                        FlowNodeViewModel compute = DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 2);
                        compute.Node.Parameters["expression"] = "1 + 2";

                        dialogs.SaveAsPaths.Enqueue(Path.Combine(workDirectory, "关窗前运行.VY"));
                        vm.Save();
                        Assert.IsFalse(vm.IsDirty);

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
                        var rightZone = FindDescendant<RightZoneControl>(window);
                        var imageViewer = FindDescendant<VisionCanvasControl>(window);
                        Assert.IsNotNull(rightZone, "主窗口必须挂载右侧区域");
                        Assert.IsNotNull(imageViewer, "主窗口必须挂载公共图像画布");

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
                            // 以真实 WPF Dispatcher 同步上下文触发命令，使异步运行/关闭续体回到 UI 线程。
                            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                            vm.RunFlowCommand.Execute(null);
                            PumpUntil(() => vm.IsRunning, 3000, "点击运行后应进入运行态");
                            PumpFor(900);
                            Assert.IsTrue(vm.IsRunning, "长延时节点运行期间窗口应保持运行态");

                            var watch = Stopwatch.StartNew();
                            window.Close();
                            PumpUntil(() => !window.IsVisible, 6000, "运行中关窗应在有界时间内完成关闭");
                            watch.Stop();

                            Assert.IsFalse(window.IsVisible, "运行中关窗应最终关闭窗口");
                            Assert.IsTrue(watch.ElapsedMilliseconds < 4500, "运行中关窗应保持有界（< 4.5s），实际 " + watch.ElapsedMilliseconds + " ms");
                            Assert.IsFalse(vm.IsRunning, "关窗排空后运行态必须复位");
                            Assert.IsTrue(vm.IsDisposed, "窗口关闭后必须释放视图模型");
                            Assert.IsTrue(recording.LastRunCompleted, "关窗排空后运行任务应已完成取消");
                            Assert.AreEqual(0, recording.LastRemainingGuards, "运行中途关窗 ActiveGuards 必须为 0");
                            Assert.AreEqual(0, unhandled.Count, "运行中关窗全过程不得出现未捕获异常：" + string.Join(" | ", unhandled.Select(item => item.Message)));
                            Assert.AreEqual(0, dialogs.ErrorTitles.Count, "运行中关窗不得弹出错误对话框");

                            Assert.IsNull(GetPrivateField<object>(rightZone, "_viewModel"), "关窗后右侧区域必须已退订视图模型");
                            Assert.IsFalse(imageViewer.HasFrame, "关窗释放图像画布后不应残留显示帧");
                        }
                        finally
                        {
                            dispatcher.UnhandledException -= tracker;
                            SynchronizationContext.SetSynchronizationContext(null);
                        }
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

        #region 5. 真实窗口右侧画布喂帧（RightZoneControl → VisionCanvasControl）与首错定位条

        [TestMethod, Timeout(60000)]
        public void MainWindow_RightZoneControl_FeedsOwnedDisplayFrame_AndClearsOnFlowSwitch()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("e2e-rightzone-frame");
                var dialogs = new FakeDialogService();
                StudioProjectSessionGateway gateway = null;
                StudioWindowViewModel vm = null;
                MainWindow window = null;
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                try
                {
                    IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                    var dropService = new ToolNodeCreationService(descriptors);
                    gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                    vm = new StudioWindowViewModel(gateway, dialogs, descriptors);
                    using (var fixture = new B1ExitSyntheticFixture())
                    {
                        AcceptanceFlowNodes nodes = BuildAcceptanceFlowViaVm(vm, dropService, fixture, dialogs);

                        // 先在无窗口状态下完成一次运行（验证后续窗口挂载时可同步已有帧）。
                        Task<StudioRunHistoryEntry> firstRun = vm.RunFlowAsync();
                        PumpUntil(() => firstRun.IsCompleted, 8000, "首次运行应在有界时间内完成");
                        StudioRunHistoryEntry firstEntry = firstRun.GetAwaiter().GetResult();
                        Assert.IsNotNull(firstEntry);
                        Assert.AreEqual(StudioNodeRunState.Ok, firstEntry.OverallState);
                        Assert.IsNotNull(vm.SelectedImageSource, "运行完成后应默认选中图像源");

                        window = new MainWindow(vm, dropService)
                        {
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = -4000,
                            Top = -3000,
                            Width = 1366,
                            Height = 860,
                            ShowInTaskbar = false,
                            ShowActivated = false
                        };
                        window.Show();
                        StudioStaHelper.Pump(window);
                        var imageViewer = FindDescendant<VisionCanvasControl>(window);
                        var flowCanvas = FindDescendant<FlowCanvasControl>(window);
                        Assert.IsNotNull(imageViewer);
                        Assert.IsNotNull(flowCanvas);

                        // 等待显示帧副本提交并完成渲染（节流 60–80ms）。
                        var frameWatch = Stopwatch.StartNew();
                        while (!imageViewer.HasFrame && frameWatch.ElapsedMilliseconds < 3000)
                        {
                            PumpFor(50);
                        }

                        Assert.IsTrue(imageViewer.HasFrame, "窗口挂载后右侧公共图像画布应显示当前运行帧");
                        Assert.AreEqual(320, imageViewer.ImageWidthPx, "图像画布帧宽应为 320");
                        Assert.AreEqual(240, imageViewer.ImageHeightPx, "图像画布帧高应为 240");
                        Assert.IsNotNull(imageViewer.FrameSnapshot);
                        Assert.AreEqual(nodes.Camera.Name, imageViewer.FrameSnapshot.SourceNodeName);
                        StringAssert.Contains(imageViewer.ImageResolutionText, "320");
                        var okBanner = flowCanvas.FindName("FirstIssueBanner") as System.Windows.Controls.Button;
                        Assert.IsNotNull(okBanner, "流程画布必须提供首错定位条 FirstIssueBanner");
                        Assert.AreEqual(Visibility.Visible, okBanner.Visibility, "运行完成后定位条应可见");
                        Assert.AreEqual("全部通过", vm.FirstIssueBannerText, "全部通过时定位条应显示通过文案");
                        Assert.IsFalse(vm.JumpToFirstIssueCommand.CanExecute(null), "全部通过时首错跳转命令应不可用");

                        // 点选其他节点：选源不变，画布帧保持显示。
                        StudioImageSourceItem sourceBefore = vm.SelectedImageSource;
                        vm.SelectNode(nodes.MeasureCircle);
                        PumpFor(80);
                        Assert.AreSame(sourceBefore, vm.SelectedImageSource, "点选节点不得覆盖图像源");
                        Assert.IsTrue(imageViewer.HasFrame, "点选节点不得清空图像画布");

                        // 切流程：帧快照全部释放，画布回到空态。
                        vm.AddFlowCommand.Execute(null);
                        PumpFor(180);
                        Assert.IsFalse(imageViewer.HasFrame, "切流程清空帧快照后画布应回到空态");
                        Assert.IsNull(vm.SelectedImageSource);

                        // 切回验收线 A 流程并再次运行 → 画布重新显示帧。
                        vm.SelectFlowCommand.Execute(vm.Flows[0]);
                        vm.RunFlowCommand.Execute(null);
                        PumpUntil(() => !vm.IsRunning && vm.RunHistory.Count >= 2, 8000, "再次运行应在有界时间内完成");
                        var redrawWatch = Stopwatch.StartNew();
                        while (!imageViewer.HasFrame && redrawWatch.ElapsedMilliseconds < 3000)
                        {
                            PumpFor(50);
                        }

                        Assert.IsTrue(imageViewer.HasFrame, "再次运行完成后画布应重新显示帧");

                        // 制造缺图故障并运行：首错定位条显示真实错误码，点击后选中顶层出错节点。
                        nodes.Camera.Node.Parameters["mImagePath"] = fixture.MissingImageAbsolutePath;
                        vm.RunFlowCommand.Execute(null);
                        PumpUntil(() => !vm.IsRunning && vm.HasFirstIssue, 8000, "缺图故障运行应在有界时间内完成");
                        PumpFor(200);
                        var faultBanner = flowCanvas.FindName("FirstIssueBanner") as System.Windows.Controls.Button;
                        Assert.IsNotNull(faultBanner, "流程画布必须提供首错定位条 FirstIssueBanner");
                        Assert.AreEqual(Visibility.Visible, faultBanner.Visibility, "存在首错时定位条必须可见");
                        Assert.IsTrue(vm.JumpToFirstIssueCommand.CanExecute(null), "存在首错时首错跳转命令应可用");
                        Assert.IsTrue(vm.FirstIssueBannerText.Contains("CAM_FILE_NOT_FOUND"));
                        Assert.IsFalse(imageViewer.HasFrame, "缺图故障清空图像源后画布应回到空态");
                        vm.ClearSelectionCommand.Execute(null);
                        Assert.IsTrue(vm.JumpToFirstIssueCommand.CanExecute(null));
                        vm.JumpToFirstIssueCommand.Execute(null);
                        Assert.AreSame(nodes.Camera, vm.SelectedNode, "首错跳转应选中顶层出错节点 Camera");
                    }
                }
                finally
                {
                    try
                    {
                        if (window != null && window.IsVisible)
                        {
                            dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                            window.Close();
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

                        SynchronizationContext.SetSynchronizationContext(null);
                        StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
                    }
                }
            });
        }

        #endregion

        #region 5. 12 次工程重载 + 运行 + 帧展示完整压测

        [TestMethod, Timeout(240000)]
        public async Task TwelveReloadCycles_WithRealRunAndFrameDisplay_PassesResourceGatesAndEmitsTelemetry()
        {
            int hookInvocations = 0;
            int maxObservedGuards = 0;
            StudioReloadStressSummary summary = await StudioReloadStressTests.RunReloadStressAsync(
                "b1exit-e2e-reload-telemetry",
                async vm =>
                {
                    hookInvocations++;
                    Assert.IsTrue(vm.HasProject, "重载钩子调用时工程必须已打开");
                    Assert.AreEqual(StudioNodeRunState.NotRun, vm.LastRunOverallState, "重载后尚未运行");
                    Assert.IsFalse(vm.HasRunResult);

                    StudioRunHistoryEntry entry = await vm.RunFlowAsync();
                    Assert.IsNotNull(entry, "第 " + hookInvocations + " 轮运行应返回历史记录");
                    Assert.AreEqual(StudioNodeRunState.Ok, entry.OverallState, "第 " + hookInvocations + " 轮验收线 A 应全部通过");
                    // 验收线 A 夹具含 Condition.Then 分支内 1 个下游计算节点：共 6 个节点（5 顶层 + 1 嵌套）全部执行。
                    Assert.AreEqual(6, entry.ExecutedNodeCount, "第 " + hookInvocations + " 轮应执行 5 顶层 + 1 嵌套共 6 个节点");
                    Assert.AreEqual(6, entry.TotalNodeCount);
                    Assert.AreEqual(0, vm.LastRunBusGuardCount, "第 " + hookInvocations + " 轮运行后 ActiveGuards 必须为 0");
                    maxObservedGuards = Math.Max(maxObservedGuards, vm.LastRunBusGuardCount);
                    Assert.AreEqual(1, vm.RunHistory.Count, "每轮新会话历史应为 1 条");
                    Assert.AreSame(entry, vm.RunHistory[0]);

                    // 帧展示：默认选源 → 生成独立显示副本（与 RightZoneControl 喂帧同源路径）并释放。
                    Assert.AreEqual(1, vm.ImageSources.Count, "第 " + hookInvocations + " 轮应捕获 1 个 Camera 图像源");
                    StudioImageSourceItem selected = vm.SelectedImageSource;
                    Assert.IsNotNull(selected, "第 " + hookInvocations + " 轮运行后应自动选中图像源");
                    Assert.AreEqual(B1ExitSyntheticFixture.CameraNodeId, selected.Key.NodeKey);
                    Assert.AreEqual(320, selected.WidthPx);
                    Assert.AreEqual(240, selected.HeightPx);
                    VisionFrameSnapshot displayCopy;
                    Assert.IsTrue(vm.TryCreateDisplayFrameCopy(out displayCopy), "第 " + hookInvocations + " 轮应能生成独立显示帧副本");
                    try
                    {
                        Assert.AreEqual(320, displayCopy.WidthPx);
                        Assert.AreEqual(240, displayCopy.HeightPx);
                        Assert.AreEqual(B1ExitSyntheticFixture.CameraNodeName, displayCopy.SourceNodeName);
                    }
                    finally
                    {
                        displayCopy.Dispose();
                    }

                    // 选源独立性 + 真实结果回填：点选测圆节点不覆盖选源，输出行回填真实半径。
                    FlowNodeViewModel measure = vm.Nodes.First(node => node.NodeId == B1ExitSyntheticFixture.MeasureCircleNodeId);
                    Assert.AreEqual(StudioNodeRunState.Ok, measure.RunState, "测圆节点应 OK");
                    vm.SelectNode(measure);
                    Assert.AreSame(selected, vm.SelectedImageSource, "点选画布节点不得覆盖当前图像源");
                    PortRowViewModel radiusRow = vm.SelectedNodeOutputRows.First(row => row.Name == PlatformFlowPorts.Radius);
                    Assert.IsTrue(radiusRow.HasValue, "测圆半径应回填真实值");
                    double radius = double.Parse(radiusRow.ValueText, NumberStyles.Float, CultureInfo.InvariantCulture);
                    Assert.AreEqual(B1ExitSyntheticFixture.CircleRadiusPx, radius, 1.5, "第 " + hookInvocations + " 轮测圆半径应接近合成圆半径");
                    vm.ClearSelectionCommand.Execute(null);
                },
                () => maxObservedGuards);

            Assert.AreEqual(StudioResourceTelemetry.ReloadCycleCount, hookInvocations, "onCycleAction 钩子必须每轮执行一次");
            Assert.AreEqual(12, summary.CompletedCycles, "必须完整执行 12 轮重载压测");
            Assert.AreEqual(0, maxObservedGuards, "12 轮运行全程 ActiveGuards 必须恒为 0");
            Assert.AreEqual(0, summary.FinalActiveGuards, "压测收尾后活跃 HALCON 守卫必须为 0");
            Assert.AreEqual(0, summary.RemainingExtractionRootCount, "压测收尾后 .VY 解压资源根必须清零");
            Assert.IsNotNull(summary.GateResult);
            Assert.IsTrue(summary.GateResult.Passed, "12 次重载压测资源门禁未通过：" + string.Join("；", summary.GateResult.Failures));
            Assert.IsTrue(summary.GateResult.ActiveGuardsAllZero);
            Assert.IsTrue(summary.GateResult.GdiDelta <= StudioResourceTelemetry.MaxGdiDelta, "GDI 增量应 <= 5，实际 " + summary.GateResult.GdiDelta);
            Assert.IsTrue(summary.GateResult.UserDelta <= StudioResourceTelemetry.MaxUserDelta, "USER 增量应 <= 5，实际 " + summary.GateResult.UserDelta);
            Assert.IsTrue(summary.GateResult.TailHandleNetIncrease <= StudioResourceTelemetry.MaxTailHandleNetIncrease,
                "后 6 轮句柄净增应 <= 10，实际 " + summary.GateResult.TailHandleNetIncrease);

            // 遥测证据落盘校验（本次 RunRoot 下 CSV + JSON）。
            Assert.IsTrue(File.Exists(summary.TelemetryCsvPath), "缺少遥测 CSV 证据：" + summary.TelemetryCsvPath);
            Assert.IsTrue(File.Exists(summary.TelemetryJsonPath), "缺少遥测 JSON 证据：" + summary.TelemetryJsonPath);
            string runRoot = StudioTestEnv.RunRoot;
            Assert.IsTrue(summary.TelemetryCsvPath.StartsWith(runRoot + "\\", StringComparison.OrdinalIgnoreCase), "CSV 遥测应位于本次运行根下");
            Assert.IsTrue(summary.TelemetryJsonPath.StartsWith(runRoot + "\\", StringComparison.OrdinalIgnoreCase), "JSON 遥测应位于本次运行根下");
            Assert.AreEqual("b1exit-e2e-reload-telemetry.csv", Path.GetFileName(summary.TelemetryCsvPath));
            Assert.AreEqual("b1exit-e2e-reload-telemetry.json", Path.GetFileName(summary.TelemetryJsonPath));
            string[] csvLines = File.ReadAllLines(summary.TelemetryCsvPath);
            Assert.AreEqual(15, csvLines.Length, "CSV 应为 1 行表头 + 基线 + 12 轮逐轮 + 1 行收尾采样");
            StringAssert.Contains(File.ReadAllText(summary.TelemetryJsonPath), "\"passed\": true");
        }

        #endregion

        #region 窗口/STA 测试辅助

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null)
            {
                return null;
            }

            var self = root as T;
            if (self != null)
            {
                return self;
            }

            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                T found = FindDescendant<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static T GetPrivateField<T>(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, target.GetType().Name + " 缺少预期字段 " + fieldName);
            return (T)field.GetValue(target);
        }

        private static void PumpUntil(Func<bool> condition, int timeoutMs, string message)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > timeoutMs)
                {
                    Assert.Fail("等待条件超时（" + timeoutMs + " ms）：" + message);
                }

                PumpOnce();
                Thread.Sleep(10);
            }
        }

        private static void PumpFor(int milliseconds)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < milliseconds)
            {
                PumpOnce();
                Thread.Sleep(10);
            }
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
