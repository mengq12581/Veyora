using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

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
using Veyora.Studio.Wpf.Services;

namespace Veyora.StudioB1b.Verification
{
    /// <summary>
    /// B-1 出关验证基座：平台级验收线 A 烟雾验证。
    /// 直接用真实 <see cref="PlatformToolRegistry"/> + <see cref="FlowExecutor"/> 验证合成夹具构造的
    /// Camera → MeasureCircle → LumaCheck → DataCompute → Condition 五算子通用 v3 流程可稳定跑通且数值可复现；
    /// 逐一验证缺图、断链、条件 NG 三类故障注入的精确失败语义与下游跳过；
    /// 并验证 .VY 打包保存 → 关闭 → 重新打开 → 复跑结果完全一致且全程 ActiveGuards == 0。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B1ExitPlatformFlowSmokeTests
    {
        private static readonly string[] ExpectedTopLevelIds =
        {
            B1ExitSyntheticFixture.CameraNodeId,
            B1ExitSyntheticFixture.MeasureCircleNodeId,
            B1ExitSyntheticFixture.LumaCheckNodeId,
            B1ExitSyntheticFixture.DataComputeNodeId,
            B1ExitSyntheticFixture.ConditionNodeId
        };

        private static readonly string[] ExpectedToolTypeIds =
        {
            ToolTypeIds.Camera,
            ToolTypeIds.MeasureCircle,
            ToolTypeIds.LumaCheck,
            ToolTypeIds.DataCompute,
            ToolTypeIds.Condition
        };

        [TestMethod]
        public async Task AcceptanceLineA_GenericV3Flow_RunsOk_WithDeterministicCircleAndLuma()
        {
            using (var fixture = new B1ExitSyntheticFixture())
            {
                Assert.IsTrue(File.Exists(fixture.AbsoluteImagePath), "合成灰度图必须已落盘：" + fixture.AbsoluteImagePath);
                Assert.IsFalse(File.Exists(fixture.MissingImageAbsolutePath), "缺图故障目标不得预先存在");
                Assert.AreEqual(B1ExitSyntheticFixture.ImageWidth * B1ExitSyntheticFixture.ImageHeight, fixture.SyntheticPixels.Length);

                ProjectDocument<JObject> document = fixture.CreateAcceptanceDocument();
                Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, document.SchemaVersion, "夹具必须从空白通用 v3 工程出发");
                Assert.AreEqual(1, document.Flows.Count);
                ProjectFlow<JObject> flow = document.Flows[0];
                Assert.IsNull(flow.Station, "通用合成工程不得携带 6418 工站数据");
                Assert.AreEqual(5, flow.Nodes.Count, "验收线 A 顶层必须为 5 个算子");
                CollectionAssert.AreEqual(ExpectedTopLevelIds, flow.Nodes.Select(node => node.Id).ToArray());

                ConditionBlockNode condition = flow.Nodes[4] as ConditionBlockNode;
                Assert.IsNotNull(condition, "第 5 个顶层节点必须是条件块");
                Assert.AreEqual(1, condition.Then.Count, "条件块 Then 分支应挂载 1 个下游计算节点");
                Assert.AreEqual(B1ExitSyntheticFixture.DownstreamBranchNodeId, condition.Then[0].Id);
                Assert.AreEqual(0, condition.Else.Count);

                var allNodes = FlowNodeIdentity.WalkNodes(flow.Nodes);
                Assert.AreEqual(6, allNodes.Count, "含条件分支下游节点共 6 个节点");
                foreach (ProjectNode node in allNodes)
                {
                    Assert.IsTrue(NodeIds.IsValid(node.Id), "节点永久 ID 非法：" + node.Id);
                    Assert.IsTrue(ExpectedToolTypeIds.Contains(node.ToolTypeId), "验收线 A 只允许使用 5 类通用内置工具：" + node.ToolTypeId);
                }

                Assert.AreEqual("@n_0001:Image", (string)flow.Nodes[1].Parameters["mImages"], "测圆必须引用 Camera 的 @n_0001:Image");
                Assert.AreEqual("@n_0001:Image", (string)flow.Nodes[2].Parameters["mImages"], "亮度检查必须引用 Camera 的 @n_0001:Image");
                Assert.AreEqual("@n_0001:Image", (string)flow.Nodes[2].Parameters["mRoi"], "亮度检查 ROI 必须引用 Camera 的 @n_0001:Image");
                Assert.AreEqual("@n_0003:Mean + 1.5", (string)flow.Nodes[3].Parameters["expression"], "数据计算必须引用 @n_0003:Mean");
                Assert.AreEqual("@n_0004:Result", (string)flow.Nodes[4].Parameters["mFuncStr1"], "条件必须引用 @n_0004:Result");
                Assert.AreEqual("@n_0004:Result * 2", (string)condition.Then[0].Parameters["expression"], "下游计算必须引用 @n_0004:Result");

                using (var modelCache = new HalconModelCache())
                {
                    PlatformToolRegistry catalog = PlatformToolRegistry.Create(null, modelCache, fixture.ProjectDirectory);
                    foreach (string toolTypeId in ExpectedToolTypeIds)
                    {
                        Assert.IsTrue(catalog.TryGetDescriptor(toolTypeId, out _), "真实平台工具目录缺少工具描述：" + toolTypeId);
                        Assert.IsTrue(catalog.TryGetHandler(toolTypeId, out _), "真实平台工具目录缺少处理器：" + toolTypeId);
                    }
                }

                var tracker = new HalconGuardTracker();
                FlowRunObservation first = await RunOnceAsync(fixture, fixture.CreateAcceptanceFlow(), tracker, "b1exit-smoke-ok-1");
                AssertRunOk(fixture, first);
                Assert.AreEqual(0, tracker.ActiveGuards, "首轮运行结束后必须无活跃 HALCON 守卫");
                Assert.IsTrue(tracker.TotalTracked >= 1, "Camera 离线读图产生的 HalconObjectGuard 必须被跟踪到");
                Assert.AreEqual(1, first.ActiveGuardsBeforeReset, "总线未清零前 Camera 图像守卫应处于活跃状态");

                FlowRunObservation second = await RunOnceAsync(fixture, fixture.CreateAcceptanceFlow(), tracker, "b1exit-smoke-ok-2");
                AssertRunOk(fixture, second);
                Assert.AreEqual(0, tracker.ActiveGuards, "次轮运行结束后必须无活跃 HALCON 守卫");
                Assert.AreEqual(1, second.ActiveGuardsBeforeReset, "总线未清零前 Camera 图像守卫应处于活跃状态");

                Assert.AreEqual(first.CenterX, second.CenterX, "两次运行的测圆 CenterX 必须完全一致");
                Assert.AreEqual(first.CenterY, second.CenterY, "两次运行的测圆 CenterY 必须完全一致");
                Assert.AreEqual(first.Radius, second.Radius, "两次运行的测圆 Radius 必须完全一致");
                Assert.AreEqual(first.Mean, second.Mean, "两次运行的亮度均值必须完全一致");
                Assert.AreEqual(first.Computed, second.Computed, "两次运行的数据计算结果必须完全一致");
                Assert.AreEqual(first.DownstreamResult, second.DownstreamResult, "两次运行的下游分支结果必须完全一致");
            }
        }

        [TestMethod]
        public async Task Fault1_MissingImage_CameraFailsDeviceFaultWithFileNotFound_AndDownstreamSkipped()
        {
            using (var fixture = new B1ExitSyntheticFixture())
            {
                var tracker = new HalconGuardTracker();
                FlowRunObservation observation = await RunOnceAsync(
                    fixture,
                    fixture.CreateMissingImageFlow(),
                    tracker,
                    "b1exit-fault-missing-image");

                Assert.AreEqual(0, observation.ActiveGuardsBeforeReset, "缺图时 Camera 未成功读入图像，不应产生活跃守卫");
                Assert.AreEqual(0, tracker.ActiveGuards, "缺图失败退出后不得残留 HALCON 守卫");
                Assert.IsNotNull(observation.Report, "失败运行仍必须返回节点报告");
                Assert.IsFalse(observation.Run.IsSuccess, "缺图必须导致流程失败");
                Assert.AreEqual(OperationFailureKind.DeviceFault, observation.Run.FailureKind);
                Assert.AreEqual(CameraErrorCodes.FileNotFound, observation.Run.ErrorCode);
                // 仓库真实错误码常量为 CAM_FILE_NOT_FOUND（CameraErrorCodes.FileNotFound）。
                Assert.AreEqual("CAM_FILE_NOT_FOUND", observation.Run.ErrorCode);
                Assert.AreEqual(OperationFailureKind.DeviceFault, observation.Report.OverallResult.FailureKind);
                Assert.AreEqual(B1ExitSyntheticFixture.MissingImageErrorCode, observation.Report.OverallResult.ErrorCode);

                NodeExecutionReport camera = RequireReport(observation.Report, B1ExitSyntheticFixture.CameraNodeId);
                Assert.IsTrue(camera.WasExecuted, "Camera 节点应已执行");
                Assert.IsFalse(camera.Result.IsSuccess, "Camera 节点应因缺图失败");
                Assert.AreEqual(OperationFailureKind.DeviceFault, camera.Result.FailureKind);
                Assert.AreEqual(CameraErrorCodes.FileNotFound, camera.Result.ErrorCode);
                StringAssert.Contains(camera.Result.Message, B1ExitSyntheticFixture.MissingImageFileName);

                AssertDownstreamSkipped(
                    observation.Report,
                    B1ExitSyntheticFixture.MeasureCircleNodeId,
                    B1ExitSyntheticFixture.LumaCheckNodeId,
                    B1ExitSyntheticFixture.DataComputeNodeId,
                    B1ExitSyntheticFixture.ConditionNodeId,
                    B1ExitSyntheticFixture.DownstreamBranchNodeId);

                // 故障注入不得损坏原流程与原始合成图：重新生成的规范流程仍应跑通。
                Assert.IsTrue(File.Exists(fixture.AbsoluteImagePath), "故障注入不得影响原始合成图");
                FlowRunObservation canonical = await RunOnceAsync(
                    fixture,
                    fixture.CreateAcceptanceFlow(),
                    tracker,
                    "b1exit-fault-missing-image-canonical");
                AssertRunOk(fixture, canonical);
                Assert.AreEqual(0, tracker.ActiveGuards, "故障后规范流程复跑结束必须无活跃 HALCON 守卫");
            }
        }

        [TestMethod]
        public async Task Fault2_BrokenLink_MeasureCircleFailsValidationWithNodeRefUnresolved_AndDownstreamSkipped()
        {
            using (var fixture = new B1ExitSyntheticFixture())
            {
                var tracker = new HalconGuardTracker();
                FlowRunObservation observation = await RunOnceAsync(
                    fixture,
                    fixture.CreateBrokenLinkFlow(),
                    tracker,
                    "b1exit-fault-broken-link");

                Assert.AreEqual(1, observation.ActiveGuardsBeforeReset, "Camera 已成功采图，断链止损前总线应仍持有 1 个活跃守卫");
                Assert.AreEqual(0, tracker.ActiveGuards, "断链失败退出后不得残留 HALCON 守卫");
                Assert.IsNotNull(observation.Report, "失败运行仍必须返回节点报告");
                Assert.IsFalse(observation.Run.IsSuccess, "断链必须导致流程失败");
                Assert.AreEqual(OperationFailureKind.ValidationError, observation.Run.FailureKind);
                Assert.AreEqual(B1ExitSyntheticFixture.NodeRefUnresolvedErrorCode, observation.Run.ErrorCode);
                Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", observation.Report.OverallResult.ErrorCode);
                Assert.AreEqual(OperationFailureKind.ValidationError, observation.Report.OverallResult.FailureKind);

                NodeExecutionReport camera = RequireReport(observation.Report, B1ExitSyntheticFixture.CameraNodeId);
                Assert.IsTrue(camera.WasExecuted, "Camera 位于断链节点上游，应已成功执行");
                Assert.IsTrue(camera.Result.IsSuccess, "Camera 节点必须成功：" + camera.Result.ErrorCode + " " + camera.Result.Message);

                NodeExecutionReport measure = RequireReport(observation.Report, B1ExitSyntheticFixture.MeasureCircleNodeId);
                Assert.IsTrue(measure.WasExecuted, "MeasureCircle 节点应已尝试执行并触发参数绑定校验失败");
                Assert.IsFalse(measure.Result.IsSuccess, "MeasureCircle 节点应因悬空引用失败");
                Assert.AreEqual(OperationFailureKind.ValidationError, measure.Result.FailureKind);
                Assert.AreEqual(B1ExitSyntheticFixture.NodeRefUnresolvedErrorCode, measure.Result.ErrorCode);
                StringAssert.Contains(measure.Result.Message, B1ExitSyntheticFixture.BrokenReferenceNodeId);

                AssertDownstreamSkipped(
                    observation.Report,
                    B1ExitSyntheticFixture.LumaCheckNodeId,
                    B1ExitSyntheticFixture.DataComputeNodeId,
                    B1ExitSyntheticFixture.ConditionNodeId,
                    B1ExitSyntheticFixture.DownstreamBranchNodeId);

                // 故障注入不得损坏原流程：重新生成的规范流程仍应跑通。
                FlowRunObservation canonical = await RunOnceAsync(
                    fixture,
                    fixture.CreateAcceptanceFlow(),
                    tracker,
                    "b1exit-fault-broken-link-canonical");
                AssertRunOk(fixture, canonical);
                Assert.AreEqual(0, tracker.ActiveGuards, "故障后规范流程复跑结束必须无活跃 HALCON 守卫");
            }
        }

        [TestMethod]
        public async Task Fault3_ConditionNg_ConditionOutcomeFalse_AndThenBranchSkipped()
        {
            using (var fixture = new B1ExitSyntheticFixture())
            {
                var tracker = new HalconGuardTracker();
                FlowRunObservation observation = await RunOnceAsync(
                    fixture,
                    fixture.CreateConditionNgFlow(),
                    tracker,
                    "b1exit-fault-condition-ng");

                Assert.AreEqual(1, observation.ActiveGuardsBeforeReset, "运行结束总线未清零前应持有 1 个活跃 Camera 图像守卫");
                Assert.AreEqual(0, tracker.ActiveGuards, "条件 NG 运行结束必须无活跃 HALCON 守卫");
                Assert.IsNotNull(observation.Report);
                Assert.IsTrue(observation.Run.IsSuccess, "条件求值为 false 在引擎侧仍为 IsSuccess（由 Studio 7 态映射为业务 NG）");
                Assert.IsTrue(observation.Report.OverallResult.IsSuccess);

                foreach (string nodeId in ExpectedTopLevelIds)
                {
                    NodeExecutionReport nodeReport = RequireReport(observation.Report, nodeId);
                    Assert.IsTrue(nodeReport.WasExecuted, "顶层节点应已执行：" + nodeId);
                    Assert.IsTrue(nodeReport.Result.IsSuccess, "顶层节点应执行成功：" + nodeId + " " + nodeReport.Result.ErrorCode + " " + nodeReport.Result.Message);
                }

                NodeExecutionReport condition = RequireReport(observation.Report, B1ExitSyntheticFixture.ConditionNodeId);
                Assert.IsTrue(condition.ConditionOutcome.HasValue, "条件节点必须产出 ConditionOutcome");
                Assert.AreEqual(false, condition.ConditionOutcome, "抬高阈值后条件必须求值为 false");
                Assert.AreEqual(OperationFailureKind.None, condition.Result.FailureKind);

                NodeExecutionReport downstream = RequireReport(observation.Report, B1ExitSyntheticFixture.DownstreamBranchNodeId);
                Assert.IsFalse(downstream.WasExecuted, "条件为 false 时 Then 分支下游节点必须未执行");
                Assert.IsTrue(downstream.IsEnabled, "Then 分支下游节点配置应为启用");

                Assert.IsTrue(observation.HasComputed, "条件 NG 不应影响上游数据计算输出");
                Assert.IsTrue(observation.HasMean, "条件 NG 不应影响上游亮度检查输出");
                Assert.AreEqual(observation.Mean + B1ExitSyntheticFixture.DataComputeOffset, observation.Computed, 1e-9);

                // 故障注入不得损坏原流程：重新生成的规范流程仍应条件命中并跑通。
                FlowRunObservation canonical = await RunOnceAsync(
                    fixture,
                    fixture.CreateAcceptanceFlow(),
                    tracker,
                    "b1exit-fault-condition-ng-canonical");
                AssertRunOk(fixture, canonical);
                Assert.AreEqual(0, tracker.ActiveGuards, "故障后规范流程复跑结束必须无活跃 HALCON 守卫");
            }
        }

        [TestMethod]
        public async Task PackSaveCloseReopen_Rerun_ProducesIdenticalResults_AndZeroGuards()
        {
            using (var fixture = new B1ExitSyntheticFixture())
            {
                var trackerBefore = new HalconGuardTracker();
                FlowRunObservation before = await RunOnceAsync(
                    fixture,
                    fixture.CreateAcceptanceFlow(),
                    trackerBefore,
                    "b1exit-pack-before");
                AssertRunOk(fixture, before);
                Assert.AreEqual(1, before.ActiveGuardsBeforeReset, "保存前运行在总线清零前应持有 1 个活跃 Camera 图像守卫");
                Assert.AreEqual(0, trackerBefore.ActiveGuards, "保存前运行结束必须无活跃 HALCON 守卫");

                string packDirectory = StudioTestEnv.CreateTempDirectory("b1exit-pack");
                try
                {
                    string vyPath = Path.Combine(packDirectory, "b1exit-acceptance.VY");
                    string saveWorkRoot = Path.Combine(packDirectory, "vy-work-save");
                    using (var saveGateway = new StudioProjectSessionGateway(new VyPackageOptions { WorkRootDirectory = saveWorkRoot }))
                    {
                        StudioProjectSessionData session = fixture.CreateGatewaySession(saveGateway, false);
                        saveGateway.Save(session, vyPath);
                    }

                    Assert.IsTrue(File.Exists(vyPath), "打包保存 .VY 未生成目标文件");
                    string packageHash = StudioTestEnv.Sha256File(vyPath);
                    Assert.AreEqual(0, CountExtractionRoots(saveWorkRoot), "保存并关闭会话后临时解压资源根必须清零");

                    string openWorkRoot = Path.Combine(packDirectory, "vy-work-open");
                    using (var openGateway = new StudioProjectSessionGateway(new VyPackageOptions { WorkRootDirectory = openWorkRoot }))
                    {
                        StudioProjectSessionData reopened = openGateway.Open(vyPath);
                        Assert.IsFalse(
                            reopened.IsReadOnlyProtected,
                            "通用验收线 A 工程不得触发只读保护：" + reopened.ProtectionReason);
                        Assert.AreEqual(StudioProjectOrigin.NativePackage, reopened.Origin);
                        Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, reopened.Document.SchemaVersion);
                        Assert.AreEqual(1, reopened.Document.Flows.Count);
                        ProjectFlow<JObject> reopenedFlow = reopened.Document.Flows[0];
                        Assert.AreEqual(B1ExitSyntheticFixture.AcceptanceFlowName, reopenedFlow.Name);
                        Assert.AreEqual(5, reopenedFlow.Nodes.Count, "重开后验收线 A 顶层节点数必须保持 5 个");
                        Assert.AreEqual(1, CountExtractionRoots(openWorkRoot), "打开 .VY 后应存在 1 个会话独占解压资源根");

                        var trackerAfter = new HalconGuardTracker();
                        FlowRunObservation after = await RunOnceAsync(fixture, reopenedFlow, trackerAfter, "b1exit-pack-after");
                        AssertRunOk(fixture, after);
                        Assert.AreEqual(1, after.ActiveGuardsBeforeReset, "重开后复跑在总线清零前应持有 1 个活跃 Camera 图像守卫");
                        Assert.AreEqual(0, trackerAfter.ActiveGuards, "重开后复跑结束必须无活跃 HALCON 守卫");

                        Assert.AreEqual(before.CenterX, after.CenterX, "重开复跑 CenterX 必须与保存前完全一致");
                        Assert.AreEqual(before.CenterY, after.CenterY, "重开复跑 CenterY 必须与保存前完全一致");
                        Assert.AreEqual(before.Radius, after.Radius, "重开复跑 Radius 必须与保存前完全一致");
                        Assert.AreEqual(before.Mean, after.Mean, "重开复跑亮度均值必须与保存前完全一致");
                        Assert.AreEqual(before.Computed, after.Computed, "重开复跑数据计算结果必须与保存前完全一致");
                        Assert.AreEqual(before.DownstreamResult, after.DownstreamResult, "重开复跑下游分支结果必须与保存前完全一致");
                    }

                    Assert.AreEqual(0, CountExtractionRoots(openWorkRoot), "关闭重开工程会话后解压资源根必须清零");
                    Assert.AreEqual(packageHash, StudioTestEnv.Sha256File(vyPath), "打开与复跑不得修改既有 .VY 文件字节");
                }
                finally
                {
                    StudioTestEnv.DeleteDirectoryQuietly(packDirectory);
                }
            }
        }

        private static async Task<FlowRunObservation> RunOnceAsync(
            B1ExitSyntheticFixture fixture,
            ProjectFlow<JObject> flow,
            HalconGuardTracker tracker,
            string sessionId)
        {
            using (var modelCache = new HalconModelCache())
            {
                // 生产同源装配：使用真实 PlatformToolRegistry 默认 HALCON 图像服务，不替换为替身。
                PlatformToolRegistry registry = PlatformToolRegistry.Create(null, modelCache, fixture.ProjectDirectory);
                using (var executor = new FlowExecutor(registry.Handlers, null))
                {
                    var options = new FlowExecutionOptions(
                        NodeFailurePolicy.StopOnFailure,
                        fixture.CreateFlowRunOverrides(),
                        sessionId);
                    try
                    {
                        OperationResult<FlowRunReport> run = await executor.ExecuteFlowAsync(flow, options, CancellationToken.None);
                        tracker.TrackFromDataBus(
                            executor.DataBus,
                            B1ExitSyntheticFixture.CameraNodeId,
                            PlatformFlowPorts.Image);
                        var observation = new FlowRunObservation
                        {
                            Run = run,
                            Report = run.Value,
                            ActiveGuardsBeforeReset = tracker.ActiveGuards
                        };

                        double number;
                        observation.HasCenterX = executor.DataBus.TryGet<double>(
                            B1ExitSyntheticFixture.MeasureCircleNodeId, PlatformFlowPorts.CenterX, out number);
                        observation.CenterX = number;

                        observation.HasCenterY = executor.DataBus.TryGet<double>(
                            B1ExitSyntheticFixture.MeasureCircleNodeId, PlatformFlowPorts.CenterY, out number);
                        observation.CenterY = number;

                        observation.HasRadius = executor.DataBus.TryGet<double>(
                            B1ExitSyntheticFixture.MeasureCircleNodeId, PlatformFlowPorts.Radius, out number);
                        observation.Radius = number;

                        observation.HasMean = executor.DataBus.TryGet<double>(
                            B1ExitSyntheticFixture.LumaCheckNodeId, PlatformFlowPorts.Mean, out number);
                        observation.Mean = number;

                        observation.HasComputed = executor.DataBus.TryGet<double>(
                            B1ExitSyntheticFixture.DataComputeNodeId, PlatformFlowPorts.Result, out number);
                        observation.Computed = number;

                        observation.HasDownstreamResult = executor.DataBus.TryGet<double>(
                            B1ExitSyntheticFixture.DownstreamBranchNodeId, PlatformFlowPorts.Result, out number);
                        observation.DownstreamResult = number;

                        bool flag;
                        observation.HasConditionResult = executor.DataBus.TryGet<bool>(
                            B1ExitSyntheticFixture.ConditionNodeId, PlatformFlowPorts.Result, out flag);
                        observation.ConditionResultValue = flag;

                        return observation;
                    }
                    finally
                    {
                        // 与 StudioDebugSession 同口径：单轮结束后立即清零总线并释放全部 HalconObjectGuard。
                        executor.DataBus.ResetCycle();
                    }
                }
            }
        }

        private static void AssertRunOk(B1ExitSyntheticFixture fixture, FlowRunObservation observation)
        {
            Assert.IsTrue(observation.Run.IsSuccess, "验收线 A 流程应执行成功：" + observation.Run.Message);
            Assert.IsNotNull(observation.Report, "成功运行必须返回节点报告");
            Assert.IsTrue(observation.Report.OverallResult.IsSuccess, "运行整体结果应为成功");

            foreach (string nodeId in ExpectedTopLevelIds)
            {
                NodeExecutionReport report = RequireReport(observation.Report, nodeId);
                Assert.IsTrue(report.WasExecuted, "顶层节点应已执行：" + nodeId + " " + report.NodeName);
                Assert.IsTrue(report.Result.IsSuccess, "顶层节点应执行成功：" + nodeId + " " + report.Result.ErrorCode + " " + report.Result.Message);
            }

            NodeExecutionReport condition = RequireReport(observation.Report, B1ExitSyntheticFixture.ConditionNodeId);
            Assert.AreEqual(true, condition.ConditionOutcome, "默认阈值下条件必须求值为 true");

            NodeExecutionReport downstream = RequireReport(observation.Report, B1ExitSyntheticFixture.DownstreamBranchNodeId);
            Assert.IsTrue(downstream.WasExecuted, "条件命中时 Then 分支下游节点应已执行");
            Assert.IsTrue(downstream.Result.IsSuccess, "下游节点应执行成功：" + downstream.Result.ErrorCode + " " + downstream.Result.Message);

            Assert.IsTrue(observation.HasCenterX, "测圆必须输出 CenterX");
            Assert.IsTrue(observation.HasCenterY, "测圆必须输出 CenterY");
            Assert.IsTrue(observation.HasRadius, "测圆必须输出 Radius");
            Assert.AreEqual(B1ExitSyntheticFixture.CircleCenterXPx, observation.CenterX, 1.0, "测圆圆心列坐标应接近合成图圆心");
            Assert.AreEqual(B1ExitSyntheticFixture.CircleCenterYPx, observation.CenterY, 1.0, "测圆圆心行坐标应接近合成图圆心");
            Assert.AreEqual(B1ExitSyntheticFixture.CircleRadiusPx, observation.Radius, 1.0, "测圆半径应接近合成图标称半径");

            Assert.IsTrue(observation.HasMean, "亮度检查必须输出 Mean");
            Assert.AreEqual(fixture.ExpectedMeanGray, observation.Mean, 1e-6, "亮度均值必须等于合成图确定性均值");
            Assert.IsTrue(
                observation.Mean > B1ExitSyntheticFixture.BackgroundGray && observation.Mean < B1ExitSyntheticFixture.ForegroundGray,
                "亮度均值应处于背景灰度与前景灰度之间");

            Assert.IsTrue(observation.HasComputed, "数据计算必须输出 Result");
            Assert.AreEqual(
                observation.Mean + B1ExitSyntheticFixture.DataComputeOffset,
                observation.Computed,
                1e-9,
                "数据计算应等于亮度均值 + 1.5");

            Assert.IsTrue(observation.HasDownstreamResult, "条件 Then 分支下游节点必须输出 Result");
            Assert.AreEqual(observation.Computed * 2.0, observation.DownstreamResult, 1e-9, "下游计算应等于数据计算结果 × 2");
            Assert.IsTrue(observation.HasConditionResult, "条件节点必须发布 Result 布尔输出");
            Assert.AreEqual(true, observation.ConditionResultValue);
        }

        private static NodeExecutionReport RequireReport(FlowRunReport report, string nodeId)
        {
            Assert.IsNotNull(report, "运行报告不能为空");
            NodeExecutionReport nodeReport;
            Assert.IsTrue(report.TryGetNodeReportById(nodeId, out nodeReport), "运行报告缺少节点：" + nodeId);
            return nodeReport;
        }

        private static void AssertDownstreamSkipped(FlowRunReport report, params string[] nodeIds)
        {
            for (int i = 0; i < nodeIds.Length; i++)
            {
                NodeExecutionReport nodeReport;
                Assert.IsTrue(report.TryGetNodeReportById(nodeIds[i], out nodeReport), "失败止损后报告应包含被跳过节点：" + nodeIds[i]);
                Assert.IsFalse(nodeReport.WasExecuted, "下游节点必须被跳过（WasExecuted=false）：" + nodeIds[i] + " " + nodeReport.NodeName);
                Assert.IsTrue(nodeReport.IsEnabled, "被跳过节点配置应为启用：" + nodeIds[i]);
            }
        }

        private static int CountExtractionRoots(string vyWorkRoot)
        {
            if (string.IsNullOrWhiteSpace(vyWorkRoot) || !Directory.Exists(vyWorkRoot))
            {
                return 0;
            }

            return Directory.GetDirectories(vyWorkRoot).Length;
        }

        private sealed class FlowRunObservation
        {
            public OperationResult<FlowRunReport> Run { get; set; }

            public FlowRunReport Report { get; set; }

            /// <summary>单轮执行返回后、总线 ResetCycle 之前的活跃 HALCON 守卫数（反映 Camera 是否真实产出图像守卫）。</summary>
            public int ActiveGuardsBeforeReset { get; set; }

            public bool HasCenterX { get; set; }

            public double CenterX { get; set; }

            public bool HasCenterY { get; set; }

            public double CenterY { get; set; }

            public bool HasRadius { get; set; }

            public double Radius { get; set; }

            public bool HasMean { get; set; }

            public double Mean { get; set; }

            public bool HasComputed { get; set; }

            public double Computed { get; set; }

            public bool HasDownstreamResult { get; set; }

            public double DownstreamResult { get; set; }

            public bool HasConditionResult { get; set; }

            public bool ConditionResultValue { get; set; }
        }
    }
}
