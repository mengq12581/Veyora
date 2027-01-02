using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Controls;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.Camera;
using Veyora.Studio.Wpf.Editors.CreateRoi;
using Veyora.Studio.Wpf.Editors.Matching;
using Veyora.Studio.Wpf.Editors.MeasureCircle;
using Veyora.Studio.Wpf.Editors.PositionCorrection;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;
using Veyora.Wpf.Common.Canvas;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2a 5 大核心视觉算子总装端到端验收测试：
    /// 真实 StudioWindowViewModel + StudioAppComposition 五算子组合根注册 + RightZoneControl / VisionCanvasControl +
    /// OperatorEditorHostControl + 真实 StudioProjectSessionGateway，端到端覆盖：
    /// 1) 5 大算子工厂自动解析打开与未注册工具降级只读；
    /// 2) 双阶段选源（ComputeInput 禁自绑 / DisplayOverlay 允许自绑）与草稿试算隔离不写运行历史；
    /// 3) 取消 / X / Esc 脏草稿零脏写并清空画布临时编辑几何；
    /// 4) Matching / MeasureCircle 显示配置变更仅触发画布重绘、绝不跑算子、绝不写历史；
    /// 5) PositionCorrection 一键从上游位姿创建基准（优先读最近主运行输出，缺失回退前缀试算）；
    /// 6) Matching 三级模板窗取消不损原 .shm、确认仅写二级草稿、工程保存原子替换并双会话调用 InvalidateModelCache；
    /// 7) MeasureCircle 圆卡尺画布双向同步与 DisplayOverlay 自绑定；
    /// 8) CreateROI 全 6 形状画布双向同步；
    /// 9) 1280x800 与 1920x1080 双分辨率 5 大算子编辑器离屏截图留证与无裁切/无重叠断言。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B2aEndToEndAcceptanceTests
    {
        private const string SharedShotsDirectory = @"E:\jst\6418-bot-work\B-2a\shots";

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_01_AllFiveCoreFactories_ResolveAndOpen_WithExpectedTabs_AndUnregisteredFallback()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2aE2EHarness())
                {
                    h.OpenCleanProject(h.CreateFiveOperatorsProjectFile("b2a-e2e-01.VY"));

                    AssertOperatorOpens(h, "图像采集0", typeof(CameraOperatorEditorViewModel), new[] { "basic", "device" });
                    AssertOperatorOpens(h, "模板匹配0", typeof(MatchingOperatorEditorViewModel), new[] { "basic", "run", "display" });
                    AssertOperatorOpens(h, "位置修正0", typeof(PositionCorrectionOperatorEditorViewModel), new[] { "basic", "limits" });
                    AssertOperatorOpens(h, "测圆0", typeof(MeasureCircleOperatorEditorViewModel), new[] { "basic", "caliper", "display" });
                    AssertOperatorOpens(h, "创建ROI0", typeof(CreateRoiOperatorEditorViewModel), new[] { "basic", "geometry" });

                    // B-2b 完成后 15 个内置工具均已有正式编辑器；使用未注册的自定义工具标识验证优雅降级只读兜底。
                    string unregisteredPath = h.CreateSingleUnregisteredToolProjectFile("b2a-e2e-01-unregistered.VY", "custom.unregistered.tool");
                    h.OpenCleanProject(unregisteredPath);
                    FlowNodeViewModel customNode = h.NodeByName("未注册工具0");
                    h.Vm.OpenNodeParametersCommand.Execute(customNode);
                    var customHost = h.Vm.ActiveEditorHost as StudioOperatorEditorHostViewModel;
                    Assert.IsNotNull(customHost);
                    Assert.IsTrue(customHost.IsReadOnlyFallback, "未注册工厂的自定义工具必须优雅降级为只读兜底视图");
                    Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_02_DualPhaseLinkSelection_AndDraftTrialIsolation_WithoutPollutingRunHistory()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2aE2EHarness())
                {
                    h.OpenCleanProject(h.CreateFiveOperatorsProjectFile("b2a-e2e-02.VY"));
                    Assert.AreEqual(0, h.Vm.RunHistory.Count);

                    // 打开测圆编辑器验证双阶段选源：ComputeInput 候选不含自身，DisplayOverlay 候选包含自身输出。
                    FlowNodeViewModel circleNode = h.NodeByName("测圆0");
                    h.Vm.OpenNodeParametersCommand.Execute(circleNode);
                    var circleHost = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var circleEditor = (MeasureCircleOperatorEditorViewModel)circleHost.Session.Editor;

                    Assert.IsFalse(
                        circleEditor.ImageCandidates.Any(c => string.Equals(c.SourceNodeId, circleNode.NodeId, StringComparison.Ordinal) && c.Reachability != DataLinkReachability.Unreachable),
                        "ComputeInput 图像候选不得包含可达的自身节点（防循环引用）");
                    Assert.IsFalse(
                        circleEditor.CoordCandidates.Any(c => string.Equals(c.SourceNodeId, circleNode.NodeId, StringComparison.Ordinal) && c.Reachability != DataLinkReachability.Unreachable),
                        "ComputeInput 位姿候选不得包含可达的自身节点（防循环引用）");
                    Assert.IsTrue(
                        circleEditor.TextAnchorXCandidates.Any(c => c.Reachability == DataLinkReachability.SelfOutput
                            && (string.Equals(c.Expression, "@self:CenterX", StringComparison.Ordinal)
                                || (string.Equals(c.SourceNodeId, circleNode.NodeId, StringComparison.Ordinal) && string.Equals(c.PortName, "CenterX", StringComparison.Ordinal)))),
                        "DisplayOverlay 文本锚点 X 候选必须允许自绑定 @self:CenterX");
                    Assert.IsTrue(
                        circleEditor.TextAnchorYCandidates.Any(c => c.Reachability == DataLinkReachability.SelfOutput
                            && (string.Equals(c.Expression, "@self:CenterY", StringComparison.Ordinal)
                                || (string.Equals(c.SourceNodeId, circleNode.NodeId, StringComparison.Ordinal) && string.Equals(c.PortName, "CenterY", StringComparison.Ordinal)))),
                        "DisplayOverlay 文本锚点 Y 候选必须允许自绑定 @self:CenterY");
                    Assert.IsTrue(h.Vm.RequestCloseActiveEditor());

                    // 打开位置修正上游源节点执行一次真实草稿试算，验证主调试会话未运行且运行历史零污染。
                    FlowNodeViewModel poseSourceNode = h.NodeByName("基准位姿源0");
                    h.Vm.OpenNodeParametersCommand.Execute(poseSourceNode);
                    var poseHost = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var poseEditor = (PositionCorrectionOperatorEditorViewModel)poseHost.Session.Editor;
                    poseEditor.PositionXLiteralText = "135.5";

                    int mainRunsBefore = h.MainDebugSpy.RunCount;
                    int trialRunsBefore = h.TrialDebugSpy.RunCount;
                    poseHost.TrialRunCommand.Execute(null);
                    WaitUntil(() => !poseHost.IsTrialRunning && h.TrialDebugSpy.RunCount > trialRunsBefore, 15000, "等待草稿试算完成");

                    Assert.AreEqual(mainRunsBefore, h.MainDebugSpy.RunCount, "草稿试算绝不可占用主调试会话");
                    Assert.AreEqual(0, h.Vm.RunHistory.Count, "草稿试算绝不可写入主流程运行历史");
                    Assert.IsTrue(poseEditor.LastTrialGenerationId > 0, "试算结果必须回调到活跃编辑器");

                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                    Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_03_CancelCloseAndEsc_ZeroDirtyWrite_AndClearsCanvasEditingState()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2aE2EHarness())
                {
                    h.OpenCleanProject(h.CreateFiveOperatorsProjectFile("b2a-e2e-03.VY"));
                    FlowNodeViewModel roiNode = h.NodeByName("创建ROI0");
                    string originalJson = roiNode.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None);

                    MainWindow window = ShowOffscreenWindow(h.Vm, 1280, 800);
                    try
                    {
                        var rightZone = B20VisualTestSurface.FindDescendant<RightZoneControl>(window);
                        Assert.IsNotNull(rightZone);
                        var canvas = B20VisualTestSurface.FindDescendant<VisionCanvasControl>(rightZone);
                        Assert.IsNotNull(canvas);

                        // 1) 取消按钮：修改草稿 -> 取消放弃 -> 原节点零改动、画布临时 ROI 清空。
                        h.Vm.OpenNodeParametersCommand.Execute(roiNode);
                        StudioStaHelper.Pump(window);
                        var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                        var roiEditor = (CreateRoiOperatorEditorViewModel)host.Session.Editor;
                        Assert.IsNotNull(h.Vm.ActiveRoiShape, "打开 CreateROI 编辑器必须向画布推送初始编辑几何");

                        roiEditor.CircleRadiusText = "99.5";
                        StudioStaHelper.Pump(window);
                        Assert.IsTrue(host.IsDirty);

                        var hostControl = B20VisualTestSurface.FindDescendant<OperatorEditorHostControl>(window);
                        Assert.IsNotNull(hostControl);
                        var cancelButton = hostControl.FindName("CancelButton") as Button;
                        Assert.IsNotNull(cancelButton);
                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                        B20VisualTestSurface.InvokeButton(cancelButton);
                        StudioStaHelper.Pump(window);

                        Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                        Assert.IsNull(h.Vm.ActiveRoiShape, "取消编辑器后必须清空画布临时 ROI 编辑几何");
                        Assert.AreEqual(0, canvas.GetRois().Count, "取消后右侧画布临时 ROI 必须清空");
                        Assert.AreEqual(originalJson, roiNode.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None), "取消必须保持原节点零脏写");
                        Assert.IsFalse(h.Vm.IsDirty);

                        // 2) X 按钮关闭：修改草稿 -> 放弃 -> 原节点零改动。
                        h.Vm.OpenNodeParametersCommand.Execute(roiNode);
                        StudioStaHelper.Pump(window);
                        var roiEditor2 = (CreateRoiOperatorEditorViewModel)((StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost).Session.Editor;
                        roiEditor2.CircleRadiusText = "88.5";
                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                        h.Vm.CloseParameterPopupCommand.Execute(null);
                        StudioStaHelper.Pump(window);
                        Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                        Assert.IsNull(h.Vm.ActiveRoiShape);
                        Assert.AreEqual(originalJson, roiNode.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None));

                        // 3) Esc 关闭：修改草稿 -> 放弃 -> 原节点零改动。
                        h.Vm.OpenNodeParametersCommand.Execute(roiNode);
                        StudioStaHelper.Pump(window);
                        var roiEditor3 = (CreateRoiOperatorEditorViewModel)((StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost).Session.Editor;
                        roiEditor3.CircleRadiusText = "77.5";
                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                        B20VisualTestSurface.RaisePreviewKey(window, Key.Escape);
                        StudioStaHelper.Pump(window);
                        Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                        Assert.IsNull(h.Vm.ActiveRoiShape);
                        Assert.AreEqual(originalJson, roiNode.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None));
                        Assert.IsFalse(h.Vm.IsDirty);
                    }
                    finally
                    {
                        h.Vm.Dispose();
                        window.Close();
                    }
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_04_DisplayConfigChanges_RedrawCanvasOnly_NeverRunOperator_NeverWriteHistory()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2aE2EHarness())
                {
                    h.OpenCleanProject(h.CreateFiveOperatorsProjectFile("b2a-e2e-04.VY"));
                    MainWindow window = ShowOffscreenWindow(h.Vm, 1280, 800);
                    try
                    {
                        var rightZone = B20VisualTestSurface.FindDescendant<RightZoneControl>(window);
                        Assert.IsNotNull(rightZone);
                        var canvas = B20VisualTestSurface.FindDescendant<VisionCanvasControl>(rightZone);
                        Assert.IsNotNull(canvas);

                        // 1) MeasureCircle 显示配置切换 -> 立即同步到画布 OverlayRenderOptions，不运行任何算子、不写历史。
                        FlowNodeViewModel circleNode = h.NodeByName("测圆0");
                        h.Vm.OpenNodeParametersCommand.Execute(circleNode);
                        StudioStaHelper.Pump(window);
                        var circleEditor = (MeasureCircleOperatorEditorViewModel)((StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost).Session.Editor;

                        circleEditor.ShowCaliper = false;
                        circleEditor.OkColorHex = "#FF22AA66";
                        circleEditor.LineWidthPxText = "2.5";
                        StudioStaHelper.Pump(window);

                        Assert.IsFalse(h.Vm.OverlayRenderOptions.IsLayerVisible(OverlayLayer.Caliper), "VM OverlayRenderOptions 必须同步隐藏 Caliper 图层");
                        Assert.IsFalse(canvas.OverlayRenderOptions.IsLayerVisible(OverlayLayer.Caliper), "画布必须同步隐藏 Caliper 图层");
                        Assert.AreEqual("#FF22AA66", canvas.OverlayRenderOptions.OkColorHex, "画布必须同步 OK 颜色覆写");
                        Assert.AreEqual(0, h.MainDebugSpy.RunCount, "改显示配置绝不可触发主流程运行");
                        Assert.AreEqual(0, h.TrialDebugSpy.RunCount, "改显示配置绝不可触发草稿试算");
                        Assert.AreEqual(0, h.Vm.RunHistory.Count, "改显示配置绝不可写运行历史");

                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                        Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                        StudioStaHelper.Pump(window);
                        Assert.IsTrue(canvas.OverlayRenderOptions.IsLayerVisible(OverlayLayer.Caliper), "关闭编辑器后画布渲染配置应恢复默认");

                        // 2) Matching 显示配置切换 -> 同样仅更新画布渲染配置，零运行、零历史。
                        FlowNodeViewModel matchingNode = h.NodeByName("模板匹配0");
                        h.Vm.OpenNodeParametersCommand.Execute(matchingNode);
                        StudioStaHelper.Pump(window);
                        var matchingEditor = (MatchingOperatorEditorViewModel)((StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost).Session.Editor;

                        matchingEditor.ShowSearchRoi = false;
                        matchingEditor.NgColorHex = "#FFDD3344";
                        StudioStaHelper.Pump(window);

                        Assert.IsFalse(canvas.OverlayRenderOptions.IsLayerVisible(OverlayLayer.SearchRoi), "模板匹配显示配置必须同步隐藏搜索区图层");
                        Assert.AreEqual("#FFDD3344", canvas.OverlayRenderOptions.NgColorHex, "模板匹配显示配置必须同步 NG 颜色覆写");
                        Assert.AreEqual(0, h.MainDebugSpy.RunCount);
                        Assert.AreEqual(0, h.TrialDebugSpy.RunCount);
                        Assert.AreEqual(0, h.Vm.RunHistory.Count);

                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                        Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                    }
                    finally
                    {
                        h.Vm.Dispose();
                        window.Close();
                    }
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_05_PositionCorrection_CreateReferenceFromUpstream_TrialFallbackThenLastRunReuse()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2aE2EHarness())
                {
                    h.OpenCleanProject(h.CreateFiveOperatorsProjectFile("b2a-e2e-05.VY"));
                    // 仅启用确定性位姿源与目标位置修正节点，避免占位的虚拟 .shm 触发 StopOnFailure 中断前缀执行。
                    DisableOtherNodesExcept(h.Vm, new[] { "基准位姿源0", "位置修正0" });
                    SynchronizationContext previousSync = SynchronizationContext.Current;
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                    try
                    {
                        FlowNodeViewModel posCorrNode = h.NodeByName("位置修正0");

                        // 场景 A：尚未执行主流程，点击「从当前上游位姿创建基准」回退前缀试算提取上游 ImagePosePx。
                        h.Vm.OpenNodeParametersCommand.Execute(posCorrNode);
                        var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                        var posEditor = (PositionCorrectionOperatorEditorViewModel)host.Session.Editor;

                        int trialBefore = h.TrialDebugSpy.RunCount;
                        Task<bool> captureTask = posEditor.CreateReferenceFromUpstreamAsync();
                        WaitUntil(() => captureTask.IsCompleted, 15000, "等待从上游前缀试算捕获基准位姿");
                        Assert.IsTrue(captureTask.GetAwaiter().GetResult(), "前缀试算必须成功捕获上游位姿");
                        Assert.IsTrue(h.TrialDebugSpy.RunCount > trialBefore, "无主运行输出时必须通过试算会话跑前缀捕获");
                        Assert.AreEqual(0, h.Vm.RunHistory.Count, "前缀捕获试算绝不可污染运行历史");
                        Assert.IsTrue(posEditor.HasReference);
                        Assert.AreEqual("120.5", posEditor.ReferenceXText);
                        Assert.AreEqual("240.25", posEditor.ReferenceYText);
                        Assert.AreEqual("0.25", posEditor.ReferencePhiRadText);

                        // 确认提交后写入原节点 mReference 且 Status=true。
                        host.ConfirmCommand.Execute(null);
                        Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                        var savedRef = posCorrNode.Node.Parameters["mReference"] as JObject;
                        Assert.IsNotNull(savedRef);
                        Assert.AreEqual(120.5, (double)savedRef["X"], 1e-6);
                        Assert.AreEqual(240.25, (double)savedRef["Y"], 1e-6);
                        Assert.AreEqual(0.25, (double)savedRef["Phi"], 1e-6);
                        Assert.IsTrue((bool)savedRef["Status"]);

                        // 场景 B：先执行一次主流程运行产生 _lastRawRunOutputs，再打开位置修正节点捕获应直接复用主运行输出而不新增试算。
                        // 先把上游源节点移到新坐标，再跑主流程（仅启用基准位姿源0与位置修正0，确保主流程运行成功）。
                        FlowNodeViewModel srcNode = h.NodeByName("基准位姿源0");
                        srcNode.Node.Parameters["mPositionX"] = "188.25";
                        srcNode.Node.Parameters["mPositionY"] = "312.75";
                        srcNode.Node.Parameters["mPositionPhi"] = "0.5";
                        DisableOtherNodesExcept(h.Vm, new[] { "基准位姿源0", "位置修正0" });

                        h.Vm.RunFlowCommand.Execute(null);
                        WaitUntil(() => !h.Vm.IsRunning && h.Vm.HasRunResult, 15000, "等待主流程运行完成");
                        Assert.AreEqual(1, h.MainDebugSpy.RunCount);

                        h.Vm.OpenNodeParametersCommand.Execute(posCorrNode);
                        var posEditor2 = (PositionCorrectionOperatorEditorViewModel)((StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost).Session.Editor;
                        int trialCountAfterMainRun = h.TrialDebugSpy.RunCount;

                        Task<bool> captureFromLastRunTask = posEditor2.CreateReferenceFromUpstreamAsync();
                        WaitUntil(() => captureFromLastRunTask.IsCompleted, 10000, "等待从最近主运行输出捕获基准位姿");
                        Assert.IsTrue(captureFromLastRunTask.GetAwaiter().GetResult());
                        Assert.AreEqual(trialCountAfterMainRun, h.TrialDebugSpy.RunCount, "存在最近主运行上游输出时应直接读取而不重跑试算");
                        Assert.AreEqual("188.25", posEditor2.ReferenceXText);
                        Assert.AreEqual("312.75", posEditor2.ReferenceYText);
                        Assert.AreEqual("0.5", posEditor2.ReferencePhiRadText);

                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                        Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(previousSync);
                    }
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_06_Matching_TertiaryDraft_CancelZeroDamage_ConfirmAndSaveInvalidatesBothCaches()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2aE2EHarness())
                {
                    h.OpenCleanProject(h.CreateFiveOperatorsProjectFile("b2a-e2e-06.VY"));
                    string resourceRoot = h.Vm.ResolveMatchingStagingRoot();
                    Assert.IsFalse(string.IsNullOrWhiteSpace(resourceRoot), "打开工程后必须存在工程资源根目录");

                    string liveModelFullPath = Path.Combine(resourceRoot, "models", "live.shm");
                    Directory.CreateDirectory(Path.GetDirectoryName(liveModelFullPath));
                    File.WriteAllText(liveModelFullPath, "LIVE-SHM-V1", Encoding.UTF8);

                    FlowNodeViewModel matchingNode = h.NodeByName("模板匹配0");
                    h.Vm.OpenNodeParametersCommand.Execute(matchingNode);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var matchingEditor = (MatchingOperatorEditorViewModel)host.Session.Editor;

                    // 路径 A：三级模板窗修改后取消 -> 暂存文件删除、现网 .shm 零改动、二级草稿零改动。
                    MatchingTemplateDraftViewModel cancelDraft = matchingEditor.CreateTemplateDraft();
                    Assert.IsNotNull(cancelDraft);
                    string cancelledStagedPath = cancelDraft.StagedFilePath;
                    Assert.IsTrue(File.Exists(cancelledStagedPath));
                    File.WriteAllText(cancelledStagedPath, "SHOULD-BE-DELETED", Encoding.UTF8);
                    cancelDraft.Threshold = 55;
                    cancelDraft.ReferenceCenterX = 777.0;
                    cancelDraft.Cancel();

                    Assert.IsFalse(File.Exists(cancelledStagedPath), "三级模板窗取消必须立即删除本次暂存文件");
                    Assert.AreEqual("LIVE-SHM-V1", File.ReadAllText(liveModelFullPath, Encoding.UTF8), "三级模板窗取消绝不可损坏现网 .shm");
                    Assert.IsFalse(host.IsDirty, "三级模板窗取消不得标脏二级草稿");

                    // 路径 B：三级模板窗写入新模型并确认 -> 仅写二级草稿，仍不覆盖现网 .shm。
                    MatchingTemplateDraftViewModel confirmDraft = matchingEditor.CreateTemplateDraft();
                    Assert.IsNotNull(confirmDraft);
                    string confirmedStagedPath = confirmDraft.StagedFilePath;
                    File.WriteAllText(confirmedStagedPath, "TRAINED-SHM-V2", Encoding.UTF8);
                    confirmDraft.Threshold = 42;
                    confirmDraft.ReferenceCenterX = 210.5;
                    confirmDraft.ReferenceCenterY = 315.25;
                    confirmDraft.ReferenceCenterPhiRad = 0.125;
                    confirmDraft.ReferenceCenterStatus = true;
                    Assert.IsTrue(confirmDraft.TryConfirm(), "三级模板窗确认必须成功：" + confirmDraft.ValidationMessage);

                    Assert.IsTrue(host.IsDirty, "三级模板窗确认后二级草稿必须标脏");
                    Assert.AreEqual("LIVE-SHM-V1", File.ReadAllText(liveModelFullPath, Encoding.UTF8), "三级确认后、工程保存前绝不可提前覆写现网 .shm");
                    Assert.AreEqual(0, h.MainDebugSpy.InvalidatedPaths.Count, "工程保存前不得提前失效主缓存");
                    Assert.AreEqual(0, h.TrialDebugSpy.InvalidatedPaths.Count, "工程保存前不得提前失效试算缓存");

                    // 二级编辑器点击「确定」-> 原子写回节点、标脏工程，仍不覆盖现网 .shm（等待工程保存）。
                    host.ConfirmCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                    Assert.IsTrue(h.Vm.IsDirty);
                    Assert.AreEqual(42, (int)matchingNode.Node.Parameters["mThreshold"]);
                    Assert.AreEqual("LIVE-SHM-V1", File.ReadAllText(liveModelFullPath, Encoding.UTF8), "二级确定后、工程保存前仍不得覆盖现网 .shm");

                    // 工程保存 -> 原子替换现网 .shm，并向主调试会话与试算会话均调用 InvalidateModelCache(fullPath)。
                    h.Vm.SaveCommand.Execute(null);
                    Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count, "保存工程不应报错：" + string.Join("；", h.Dialogs.ErrorTitles));
                    Assert.AreEqual("TRAINED-SHM-V2", File.ReadAllText(liveModelFullPath, Encoding.UTF8), "工程保存后现网 .shm 必须原子替换为新模板");
                    Assert.IsTrue(
                        h.MainDebugSpy.InvalidatedPaths.Any(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(liveModelFullPath), StringComparison.OrdinalIgnoreCase)),
                        "工程保存后必须对主调试会话调用 InvalidateModelCache(fullPath)");
                    Assert.IsTrue(
                        h.TrialDebugSpy.InvalidatedPaths.Any(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(liveModelFullPath), StringComparison.OrdinalIgnoreCase)),
                        "工程保存后必须对试算调试会话调用 InvalidateModelCache(fullPath)");
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_07_MeasureCircle_CanvasBidirectionalSync_AndDisplayOverlaySelfBinding()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2aE2EHarness())
                {
                    h.OpenCleanProject(h.CreateFiveOperatorsProjectFile("b2a-e2e-07.VY"));
                    FlowNodeViewModel circleNode = h.NodeByName("测圆0");
                    MainWindow window = ShowOffscreenWindow(h.Vm, 1280, 800);
                    try
                    {
                        var rightZone = B20VisualTestSurface.FindDescendant<RightZoneControl>(window);
                        Assert.IsNotNull(rightZone);
                        var canvas = B20VisualTestSurface.FindDescendant<VisionCanvasControl>(rightZone);
                        Assert.IsNotNull(canvas);

                        h.Vm.OpenNodeParametersCommand.Execute(circleNode);
                        StudioStaHelper.Pump(window);
                        var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                        var circleEditor = (MeasureCircleOperatorEditorViewModel)host.Session.Editor;

                        // 打开时自动向右侧画布推送初始圆卡尺。
                        CircleCaliperHandleModel initialCaliper = canvas.GetCircleCaliper();
                        Assert.IsNotNull(initialCaliper, "打开测圆编辑器必须向画布推送圆卡尺手柄模型");
                        Assert.AreEqual(45.0, initialCaliper.RadiusPx, 1e-6);

                        // 方向 1：编辑器改半径 -> 画布圆卡尺同步更新。
                        circleEditor.RadiusText = "62.5";
                        StudioStaHelper.Pump(window);
                        CircleCaliperHandleModel updatedFromEditor = canvas.GetCircleCaliper();
                        Assert.IsNotNull(updatedFromEditor);
                        Assert.AreEqual(62.5, updatedFromEditor.RadiusPx, 1e-6);

                        // 方向 2：画布拖动回写 -> 编辑器圆心/半径/半长同步更新。
                        var dragged = new CircleCaliperHandleModel(
                            "measure-circle-caliper",
                            centerRowPx: 265.0,
                            centerColumnPx: 195.0,
                            radiusPx: 74.0,
                            halfLength1Px: 18.0,
                            halfLength2Px: 6.0,
                            startPhiRad: 0.0,
                            endPhiRad: Math.PI * 2.0,
                            caliperCount: 24);
                        h.Vm.NotifyCanvasCircleCaliperChanged(dragged);
                        StudioStaHelper.Pump(window);
                        Assert.AreEqual("195", circleEditor.CenterXText);
                        Assert.AreEqual("265", circleEditor.CenterYText);
                        Assert.AreEqual("74", circleEditor.RadiusText);
                        Assert.AreEqual("18", circleEditor.Length1Text);

                        // DisplayOverlay 自绑定：绑定 @self:CenterX / @self:CenterY 校验通过并成功提交。
                        circleEditor.TextAnchorX = "@self:CenterX";
                        circleEditor.TextAnchorY = "@self:CenterY";
                        host.ConfirmCommand.Execute(null);
                        StudioStaHelper.Pump(window);

                        Assert.IsFalse(h.Vm.IsParameterPopupVisible, "自绑定 DisplayOverlay 校验必须通过并提交");
                        Assert.IsNull(canvas.GetCircleCaliper(), "提交关闭后画布圆卡尺临时手柄应清空");
                        var overlay = circleNode.Node.Parameters[MeasureCircleDisplayConfig.DisplayOverlayKey] as JObject;
                        Assert.IsNotNull(overlay);
                        Assert.AreEqual("@self:CenterX", (string)overlay[MeasureCircleDisplayConfig.KeyTextAnchorX]);
                        Assert.AreEqual("@self:CenterY", (string)overlay[MeasureCircleDisplayConfig.KeyTextAnchorY]);
                        Assert.AreEqual(74.0, (double)circleNode.Node.Parameters["mIntCircle"]["Radius"], 1e-6);
                    }
                    finally
                    {
                        h.Vm.Dispose();
                        window.Close();
                    }
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_08_CreateRoi_SixShapes_CanvasBidirectionalSync()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2aE2EHarness())
                {
                    h.OpenCleanProject(h.CreateFiveOperatorsProjectFile("b2a-e2e-08.VY"));
                    FlowNodeViewModel roiNode = h.NodeByName("创建ROI0");
                    MainWindow window = ShowOffscreenWindow(h.Vm, 1280, 800);
                    try
                    {
                        var rightZone = B20VisualTestSurface.FindDescendant<RightZoneControl>(window);
                        Assert.IsNotNull(rightZone);
                        var canvas = B20VisualTestSurface.FindDescendant<VisionCanvasControl>(rightZone);
                        Assert.IsNotNull(canvas);

                        h.Vm.OpenNodeParametersCommand.Execute(roiNode);
                        StudioStaHelper.Pump(window);
                        var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                        var roiEditor = (CreateRoiOperatorEditorViewModel)host.Session.Editor;

                        var expectedKinds = new Dictionary<int, RoiShapeKind>
                        {
                            [0] = RoiShapeKind.Rectangle2,
                            [1] = RoiShapeKind.Circle,
                            [2] = RoiShapeKind.Rectangle1,
                            [3] = RoiShapeKind.Annulus,
                            [4] = RoiShapeKind.Line,
                            [5] = RoiShapeKind.Point
                        };

                        foreach (KeyValuePair<int, RoiShapeKind> pair in expectedKinds)
                        {
                            roiEditor.SelectedRoiType = pair.Key;
                            StudioStaHelper.Pump(window);
                            Assert.IsNotNull(h.Vm.ActiveRoiShape, "切换 ROI 类型 " + pair.Key + " 必须推送画布几何");
                            Assert.AreEqual(pair.Value, h.Vm.ActiveRoiShape.Kind, "ROI 类型 " + pair.Key + " 对应画布几何种类不匹配");
                            IReadOnlyList<RoiShape> canvasRois = canvas.GetRois();
                            Assert.AreEqual(1, canvasRois.Count);
                            Assert.AreEqual(pair.Value, canvasRois[0].Kind);
                        }

                        // 画布回写验证：Rectangle1 拖动后回填编辑器坐标。
                        roiEditor.SelectedRoiType = 2;
                        StudioStaHelper.Pump(window);
                        RoiShape draggedRect1 = new Rectangle1RoiShape("roi-drag", 15.0, 25.0, 115.0, 225.0);
                        h.Vm.NotifyCanvasRoiChanged(draggedRect1);
                        StudioStaHelper.Pump(window);
                        Assert.AreEqual("15", roiEditor.Rect1Row1Text);
                        Assert.AreEqual("25", roiEditor.Rect1Col1Text);
                        Assert.AreEqual("115", roiEditor.Rect1Row2Text);
                        Assert.AreEqual("225", roiEditor.Rect1Col2Text);

                        // 画布回写验证：Circle 拖动后回填编辑器坐标。
                        roiEditor.SelectedRoiType = 1;
                        StudioStaHelper.Pump(window);
                        RoiShape draggedCircle = new CircleRoiShape("roi-drag-c", 222.0, 111.0, 55.0);
                        h.Vm.NotifyCanvasRoiChanged(draggedCircle);
                        StudioStaHelper.Pump(window);
                        Assert.AreEqual("111", roiEditor.CircleCenterXText);
                        Assert.AreEqual("222", roiEditor.CircleCenterYText);
                        Assert.AreEqual("55", roiEditor.CircleRadiusText);

                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                        Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                        StudioStaHelper.Pump(window);
                        Assert.AreEqual(0, canvas.GetRois().Count, "取消后画布 ROI 必须清空");
                    }
                    finally
                    {
                        h.Vm.Dispose();
                        window.Close();
                    }
                }
            });
        }

        [TestMethod, Timeout(120000)]
        public void B2a_E2E_09_FiveOperators_OffscreenScreenshots_1280x800_And_1920x1080_NoClippingOrOverlap()
        {
            StudioStaHelper.Run(() =>
            {
                Directory.CreateDirectory(SharedShotsDirectory);
                Directory.CreateDirectory(StudioTestEnv.ShotsDirectory);

                var targets = new[]
                {
                    new KeyValuePair<string, string>("图像采集0", "camera"),
                    new KeyValuePair<string, string>("模板匹配0", "matching"),
                    new KeyValuePair<string, string>("位置修正0", "positioncorrection"),
                    new KeyValuePair<string, string>("测圆0", "measurecircle"),
                    new KeyValuePair<string, string>("创建ROI0", "createroi")
                };

                var sizes = new[]
                {
                    new KeyValuePair<int, int>(1280, 800),
                    new KeyValuePair<int, int>(1920, 1080)
                };

                foreach (KeyValuePair<int, int> size in sizes)
                {
                    using (var h = new B2aE2EHarness())
                    {
                        h.OpenCleanProject(h.CreateFiveOperatorsProjectFile("b2a-shots-" + size.Key + "x" + size.Value + ".VY"));
                        MainWindow window = ShowOffscreenWindow(h.Vm, size.Key, size.Value);
                        try
                        {
                            var rootVisual = window.Content as FrameworkElement;
                            Assert.IsNotNull(rootVisual);

                            foreach (KeyValuePair<string, string> target in targets)
                            {
                                FlowNodeViewModel node = h.NodeByName(target.Key);
                                h.Vm.OpenNodeParametersCommand.Execute(node);
                                StudioStaHelper.Pump(window);

                                var hostControl = B20VisualTestSurface.FindDescendant<OperatorEditorHostControl>(window);
                                Assert.IsNotNull(hostControl, target.Key + " 必须挂载 OperatorEditorHostControl");
                                var confirmButton = hostControl.FindName("ConfirmButton") as Button;
                                var cancelButton = hostControl.FindName("CancelButton") as Button;
                                var trialButton = hostControl.FindName("TrialButton") as Button;
                                var tabsControl = hostControl.FindName("EditorTabs") as FrameworkElement
                                    ?? B20VisualTestSurface.FindDescendant<TabControl>(hostControl);

                                B20VisualTestSurface.AssertWithinBounds(hostControl, rootVisual, target.Key + " 编辑器宿主(" + size.Key + "x" + size.Value + ")");
                                B20VisualTestSurface.AssertWithinBounds(confirmButton, hostControl, target.Key + " 确定按钮");
                                B20VisualTestSurface.AssertWithinBounds(cancelButton, hostControl, target.Key + " 取消按钮");
                                if (trialButton != null && trialButton.Visibility == Visibility.Visible)
                                {
                                    B20VisualTestSurface.AssertWithinBounds(trialButton, hostControl, target.Key + " 试算按钮");
                                    AssertNoOverlap(trialButton, confirmButton, hostControl, target.Key + " 试算与确定按钮不得重叠");
                                    AssertNoOverlap(trialButton, cancelButton, hostControl, target.Key + " 试算与取消按钮不得重叠");
                                }

                                AssertNoOverlap(confirmButton, cancelButton, hostControl, target.Key + " 确定与取消按钮不得重叠");
                                if (tabsControl != null && tabsControl.Visibility == Visibility.Visible)
                                {
                                    B20VisualTestSurface.AssertWithinBounds(tabsControl, hostControl, target.Key + " 页签区");
                                }

                                string fileName = "b2a-e2e-" + target.Value + "-" + size.Key + "x" + size.Value + ".png";
                                string runShotPath = B20VisualTestSurface.CaptureToPng(window, size.Key, size.Value, fileName);
                                string sharedShotPath = Path.Combine(SharedShotsDirectory, fileName);
                                File.Copy(runShotPath, sharedShotPath, overwrite: true);
                                var sharedInfo = new FileInfo(sharedShotPath);
                                Assert.IsTrue(sharedInfo.Exists && sharedInfo.Length > 6000, "共享截图未落盘或过小：" + sharedShotPath);

                                Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                                StudioStaHelper.Pump(window);
                            }
                        }
                        finally
                        {
                            h.Vm.Dispose();
                            window.Close();
                        }
                    }
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_10_PositionCorrection_DisposeCancelsInFlightUpstreamCapture_WithoutMutatingDiscardedDraft()
        {
            var draftNode = new ProjectNode
            {
                Id = "n_poscorr_cancel",
                Name = "位置修正取消回归0",
                ToolTypeId = ToolTypeIds.PositionCorrection,
                IsEnabled = true,
                Parameters = new JObject
                {
                    ["mImages"] = "@n_cam:Image",
                    ["mUseCoord"] = true,
                    ["mCoordName"] = "@n_pose_src:Pose",
                    ["mReference"] = new JObject
                    {
                        ["X"] = 100.0,
                        ["Y"] = 200.0,
                        ["Phi"] = 0.25,
                        ["Status"] = true
                    }
                }
            };
            string originalReferenceJson = draftNode.Parameters["mReference"].ToString(Newtonsoft.Json.Formatting.None);

            int draftMutatedCount = 0;
            var context = new OperatorEditorContext(
                flowName: "流程1",
                nodeId: draftNode.Id,
                nodeName: draftNode.Name,
                toolTypeId: draftNode.ToolTypeId,
                toolDisplayName: "位置修正",
                isReadOnly: false,
                readOnlyReason: string.Empty,
                draftNode: draftNode,
                descriptor: null,
                notifyDraftMutated: () => Interlocked.Increment(ref draftMutatedCount),
                resolveLinkCandidates: null);

            var tcs = new TaskCompletionSource<ImagePosePx?>();
            CancellationToken observedToken = CancellationToken.None;
            bool callbackEntered = false;
            var editor = new PositionCorrectionOperatorEditorViewModel(
                context,
                ct =>
                {
                    observedToken = ct;
                    callbackEntered = true;
                    return tcs.Task;
                });

            int propertyChangedAfterDispose = 0;
            bool disposed = false;
            editor.PropertyChanged += (s, e) =>
            {
                if (disposed)
                {
                    Interlocked.Increment(ref propertyChangedAfterDispose);
                }
            };

            Task<bool> captureTask = editor.CreateReferenceFromUpstreamAsync();
            Assert.IsTrue(callbackEntered, "必须进入上游位姿捕获回调");
            Assert.IsTrue(observedToken.CanBeCanceled, "捕获回调必须收到可取消的 CancellationToken");
            Assert.IsFalse(observedToken.IsCancellationRequested, "释放前令牌不应提前取消");

            // 模拟在途试算尚未返回时用户取消/关闭编辑器。
            disposed = true;
            editor.Dispose();
            Assert.IsTrue(observedToken.IsCancellationRequested, "编辑器 Dispose 时必须立即取消在途捕获令牌");

            // 即使在途任务忽略取消并返回新位姿，也不得改写已丢弃草稿或触发释放后属性通知。
            tcs.TrySetResult(new ImagePosePx(999.0, 888.0, 1.25));
            bool result = captureTask.GetAwaiter().GetResult();

            Assert.IsFalse(result, "编辑器已释放后在途捕获不得返回成功");
            Assert.AreEqual(0, Volatile.Read(ref draftMutatedCount), "已释放编辑器绝不可再标脏草稿");
            Assert.AreEqual(0, Volatile.Read(ref propertyChangedAfterDispose), "已释放编辑器绝不可再触发 PropertyChanged");
            Assert.AreEqual(originalReferenceJson, draftNode.Parameters["mReference"].ToString(Newtonsoft.Json.Formatting.None), "已丢弃草稿的 mReference 必须保持原值");
            Assert.AreEqual("100", editor.ReferenceXText);
            Assert.AreEqual("200", editor.ReferenceYText);
            Assert.AreEqual("0.25", editor.ReferencePhiRadText);
        }

        [TestMethod, Timeout(60000)]
        public void B2a_E2E_11_CreateRoi_ReadOnlySession_IgnoresCanvasRoiDrag_WithoutDirtyingSession()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2aE2EHarness())
                {
                    // 在五算子工程中追加一个未识别工具节点，使工程以只读保护模式打开。
                    string editableVy = h.CreateFiveOperatorsProjectFile("b2a-e2e-11-src.VY");
                    string readOnlyVy = Path.Combine(h.WorkDirectory, "b2a-e2e-11-readonly.VY");
                    using (var seed = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(Path.Combine(h.WorkDirectory, "seed-ro-" + Guid.NewGuid().ToString("N").Substring(0, 8)))))
                    {
                        StudioProjectSessionData loaded = seed.Open(editableVy);
                        loaded.Document.Flows[0].Nodes.Add(new ProjectNode
                        {
                            Id = "n_unknown_ro",
                            Name = "未知只读触发0",
                            ToolTypeId = "UnrecognizedCustomToolForReadOnly",
                            IsEnabled = true,
                            Parameters = new JObject()
                        });
                        seed.Save(loaded, readOnlyVy);
                    }

                    h.OpenCleanProject(readOnlyVy);
                    Assert.IsTrue(h.Vm.IsReadOnlyProtected, "前置：含未识别工具的工程必须进入只读保护");

                    FlowNodeViewModel roiNode = h.NodeByName("创建ROI0");
                    string originalParamsJson = roiNode.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None);

                    h.Vm.OpenNodeParametersCommand.Execute(roiNode);
                    var host = h.Vm.ActiveEditorHost as StudioOperatorEditorHostViewModel;
                    Assert.IsNotNull(host);
                    Assert.IsTrue(host.IsReadOnly, "只读保护工程打开 CreateROI 编辑器必须处于只读模式");
                    Assert.IsFalse(host.IsDirty, "打开只读编辑器初始不得标脏");
                    var roiEditor = host.Session.Editor as CreateRoiOperatorEditorViewModel;
                    Assert.IsNotNull(roiEditor);

                    string originalCircleX = roiEditor.CircleCenterXText;
                    string originalCircleY = roiEditor.CircleCenterYText;
                    string originalRadius = roiEditor.CircleRadiusText;

                    // 1) 经由 StudioWindowViewModel 画布回写入口拖动 ROI：必须被只读守卫拦截。
                    var draggedFromCanvas = new CircleRoiShape("roi-ro-drag", 333.0, 222.0, 88.0);
                    h.Vm.NotifyCanvasRoiChanged(draggedFromCanvas);
                    Assert.IsFalse(host.IsDirty, "只读模式下 NotifyCanvasRoiChanged 绝不可将只读会话标脏");
                    Assert.AreEqual(originalCircleX, roiEditor.CircleCenterXText);
                    Assert.AreEqual(originalCircleY, roiEditor.CircleCenterYText);
                    Assert.AreEqual(originalRadius, roiEditor.CircleRadiusText);

                    // 2) 直接调用编辑器 ApplyRoiFromCanvas：同样必须被只读守卫拦截。
                    roiEditor.ApplyRoiFromCanvas(draggedFromCanvas);
                    Assert.IsFalse(host.IsDirty, "只读模式下 ApplyRoiFromCanvas 绝不可将只读会话标脏");
                    Assert.AreEqual(originalCircleX, roiEditor.CircleCenterXText);
                    Assert.AreEqual(originalCircleY, roiEditor.CircleCenterYText);
                    Assert.AreEqual(originalRadius, roiEditor.CircleRadiusText);

                    // 3) 关闭只读编辑器应直接成功且绝不弹出「放弃未保存修改」确认框。
                    Assert.IsTrue(h.Vm.RequestCloseActiveEditor(), "只读编辑器关闭不应被脏草稿确认阻塞");
                    Assert.AreEqual(originalParamsJson, roiNode.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None));
                }
            });
        }

        private static void AssertOperatorOpens(
            B2aE2EHarness h,
            string nodeName,
            Type expectedEditorType,
            string[] expectedTabKeys)
        {
            FlowNodeViewModel node = h.NodeByName(nodeName);
            h.Vm.OpenNodeParametersCommand.Execute(node);
            Assert.IsTrue(h.Vm.IsParameterPopupVisible, nodeName + " 编辑器浮窗必须可见");
            var host = h.Vm.ActiveEditorHost as StudioOperatorEditorHostViewModel;
            Assert.IsNotNull(host, nodeName + " 必须创建编辑器宿主");
            Assert.IsFalse(host.IsReadOnlyFallback, nodeName + " 必须命中真实工厂，不得降级兜底");
            Assert.IsInstanceOfType(host.Session.Editor, expectedEditorType, nodeName + " 编辑器视图模型类型不匹配");
            CollectionAssert.AreEqual(expectedTabKeys, host.Tabs.Select(t => t.TabKey).ToArray(), nodeName + " 页签键集合不匹配");
            Assert.IsTrue(h.Vm.RequestCloseActiveEditor(), nodeName + " 干净关闭必须成功");
        }

        private static void AssertNoOverlap(FrameworkElement first, FrameworkElement second, FrameworkElement container, string message)
        {
            Rect rectA = B20VisualTestSurface.BoundsRelativeTo(first, container);
            Rect rectB = B20VisualTestSurface.BoundsRelativeTo(second, container);
            Rect intersection = Rect.Intersect(rectA, rectB);
            bool overlaps = !intersection.IsEmpty && intersection.Width > 0.5 && intersection.Height > 0.5;
            Assert.IsFalse(overlaps, message + "：A=" + rectA + "，B=" + rectB);
        }

        private static void DisableOtherNodesExcept(StudioWindowViewModel vm, string[] enabledNodeNames)
        {
            var allow = new HashSet<string>(enabledNodeNames, StringComparer.Ordinal);
            foreach (FlowNodeViewModel node in vm.Nodes)
            {
                node.Node.IsEnabled = allow.Contains(node.Name);
            }
        }

        private static MainWindow ShowOffscreenWindow(StudioWindowViewModel vm, double width, double height)
        {
            var window = new MainWindow(vm)
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4200,
                Top = -3200,
                Width = width,
                Height = height
            };
            window.Show();
            StudioStaHelper.Pump(window);
            return window;
        }

        private static void WaitUntil(Func<bool> predicate, int timeoutMs, string label)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (!predicate())
            {
                if (watch.ElapsedMilliseconds > timeoutMs)
                {
                    Assert.Fail(label + " 超时（" + timeoutMs + " ms）");
                }

                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                Thread.Sleep(10);
            }
        }

        /// <summary>B-2a 总装端到端测试夹具：与 App.xaml.cs 等价的 5 算子组合根接线 + 双会话 Spy。</summary>
        private sealed class B2aE2EHarness : IDisposable
        {
            private bool _disposed;

            public B2aE2EHarness()
            {
                WorkDirectory = StudioTestEnv.CreateTempDirectory("b2a-e2e");
                Dialogs = new FakeDialogService();
                Gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(WorkDirectory));
                Descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                MainDebugSpy = new SpyDebugSession(new StudioDebugSession());
                TrialDebugSpy = new SpyDebugSession(new StudioDebugSession());

                StudioWindowViewModel viewModel = null;
                var bindings = new StudioOperatorEditorHostBindings
                {
                    PickImageFile = initialDirectory => Dialogs.ShowOpenImageFileDialog(initialDirectory),
                    PickFolder = initialDirectory => Dialogs.ShowSelectFolderDialog(initialDirectory),
                    PreviewFrameProvider = () =>
                    {
                        VisionFrameSnapshot copy;
                        return viewModel != null && viewModel.TryCreateDisplayFrameCopy(out copy) ? copy : null;
                    },
                    StagingRootProvider = () => viewModel != null ? viewModel.ResolveMatchingStagingRoot() : null,
                    RegisterStagedModel = (staged, target) =>
                    {
                        if (viewModel != null)
                        {
                            viewModel.RegisterStagedModel(staged, target);
                        }
                    },
                    OnMatchingDisplayConfigChanged = overlay =>
                    {
                        if (viewModel != null)
                        {
                            viewModel.ApplyMatchingDisplayConfig(overlay);
                        }
                    },
                    CaptureUpstreamPoseAsync = ct =>
                        viewModel != null
                            ? viewModel.CaptureUpstreamPoseForActiveEditorAsync(ct)
                            : Task.FromResult<ImagePosePx?>(null),
                    OnMeasureCircleDisplayConfigChanged = config =>
                    {
                        if (viewModel != null)
                        {
                            viewModel.ApplyMeasureCircleDisplayConfig(config);
                        }
                    },
                    OnMeasureCircleDraftCaliperChanged = geometry =>
                    {
                        if (viewModel != null)
                        {
                            viewModel.ApplyMeasureCircleDraftCaliper(geometry);
                        }
                    },
                    OnCreateRoiDraftRoiChanged = shape =>
                    {
                        if (viewModel != null)
                        {
                            viewModel.ApplyCreateRoiDraftRoi(shape);
                        }
                    }
                };

                OperatorEditorFactoryRegistry registry = StudioAppComposition.CreateOperatorEditorFactoryRegistry(bindings);
                viewModel = new StudioWindowViewModel(
                    Gateway,
                    Dialogs,
                    Descriptors,
                    MainDebugSpy,
                    session => new StudioDebugRunOptions(
                        session != null && !string.IsNullOrWhiteSpace(session.ResourceRoot) ? session.ResourceRoot : WorkDirectory,
                        NodeFailurePolicy.StopOnFailure),
                    registry,
                    TrialDebugSpy);
                Vm = viewModel;
            }

            public string WorkDirectory { get; }

            public FakeDialogService Dialogs { get; }

            public StudioProjectSessionGateway Gateway { get; }

            public IReadOnlyList<VisionToolDescriptor> Descriptors { get; }

            public SpyDebugSession MainDebugSpy { get; }

            public SpyDebugSession TrialDebugSpy { get; }

            public StudioWindowViewModel Vm { get; }

            public FlowNodeViewModel NodeByName(string name)
            {
                return Vm.Nodes.First(node => string.Equals(node.Name, name, StringComparison.Ordinal));
            }

            public void OpenCleanProject(string path)
            {
                Dialogs.OpenPaths.Enqueue(path);
                Vm.OpenProjectCommand.Execute(null);
                Assert.IsTrue(Vm.HasProject, "前置：工程必须成功打开");
                Assert.AreEqual(0, Dialogs.ErrorTitles.Count, "打开工程不应出现错误：" + string.Join("；", Dialogs.ErrorTitles));
                Assert.IsFalse(Vm.IsDirty, "前置：新打开工程应为干净状态");
            }

            public string CreateFiveOperatorsProjectFile(string fileName)
            {
                string sampleImagePath = Path.Combine(WorkDirectory, "sample.png");
                if (!File.Exists(sampleImagePath))
                {
                    CreateSamplePng(sampleImagePath, 320, 240);
                }

                string targetPath = Path.Combine(WorkDirectory, fileName);
                using (var seed = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(Path.Combine(WorkDirectory, "seed-" + Guid.NewGuid().ToString("N").Substring(0, 8)))))
                {
                    StudioProjectSessionData created = seed.CreateNew();
                    ProjectFlow<JObject> flow = created.Document.Flows[0];
                    flow.Name = "流程1";

                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_cam",
                        Name = "图像采集0",
                        ToolTypeId = ToolTypeIds.Camera,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mImageSource"] = "指定图像",
                            ["mImagePath"] = sampleImagePath,
                            ["mFilePath"] = string.Empty,
                            ["mCameraNo"] = "None",
                            ["mForRead"] = true,
                            ["index"] = 0,
                            ["mScreen"] = 0,
                            ["mShowHText"] = false,
                            ["mLikeDistCal"] = "数据链接",
                            ["mLikeMeasCal"] = "数据链接"
                        }
                    });

                    // 确定性上游位姿源（不依赖真实 .shm 即可稳定输出 ImagePosePx(240.25, 120.5, 0.25)）。
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_pose_src",
                        Name = "基准位姿源0",
                        ToolTypeId = ToolTypeIds.PositionCorrection,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mImages"] = string.Empty,
                            ["mUseCoord"] = false,
                            ["mCoordName"] = "数据链接",
                            ["mPositionX"] = "120.5",
                            ["mPositionY"] = "240.25",
                            ["mPositionPhi"] = "0.25",
                            ["mAngleInDegrees"] = false,
                            ["mCorrectImage"] = false,
                            ["mReference"] = new JObject
                            {
                                ["X"] = 100.0,
                                ["Y"] = 200.0,
                                ["Phi"] = 0.0,
                                ["Status"] = true
                            },
                            ["mMaxOffsetX"] = 0.0,
                            ["mMaxOffsetY"] = 0.0,
                            ["mMaxOffsetPhi"] = 0.0
                        }
                    });

                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_poscorr",
                        Name = "位置修正0",
                        ToolTypeId = ToolTypeIds.PositionCorrection,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mImages"] = "@n_cam:Image",
                            ["mUseCoord"] = true,
                            ["mCoordName"] = "@n_pose_src:Coord",
                            ["mPositionX"] = "0",
                            ["mPositionY"] = "0",
                            ["mPositionPhi"] = "0",
                            ["mAngleInDegrees"] = true,
                            ["mCorrectImage"] = false,
                            ["mReference"] = null,
                            ["mMaxOffsetX"] = 0.0,
                            ["mMaxOffsetY"] = 0.0,
                            ["mMaxOffsetPhi"] = 0.0
                        }
                    });

                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_circle",
                        Name = "测圆0",
                        ToolTypeId = ToolTypeIds.MeasureCircle,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mImages"] = "@n_cam:Image",
                            ["mCoordName"] = "数据链接",
                            ["m_IsCorrect"] = false,
                            ["mIntCircle"] = new JObject
                            {
                                ["CenterX"] = 150.0,
                                ["CenterY"] = 120.0,
                                ["Radius"] = 45.0,
                                ["StartPhi"] = 0.0,
                                ["EndPhi"] = Math.PI * 2.0,
                                ["PointOrder"] = "positive",
                                ["Status"] = true,
                                ["Type"] = "Circle",
                                ["Color"] = "green"
                            },
                            ["mMeasInfo"] = new JObject
                            {
                                ["Length1"] = 12.0,
                                ["Length2"] = 5.0,
                                ["MeasDis"] = 10.0,
                                ["PointsOrder"] = 0,
                                ["Threshold"] = 20.0
                            }
                        }
                    });

                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_roi",
                        Name = "创建ROI0",
                        ToolTypeId = ToolTypeIds.CreateROI,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mImages"] = "@n_cam:Image",
                            ["mCoordName"] = "数据链接",
                            ["mROIType"] = 1,
                            ["mCropImage"] = true,
                            ["mCentreX"] = "数据链接",
                            ["mCentreY"] = "数据链接",
                            ["mIntCircle"] = new JObject
                            {
                                ["CenterX"] = 120.0,
                                ["CenterY"] = 100.0,
                                ["Radius"] = 40.0
                            },
                            ["mIntRect2"] = new JObject
                            {
                                ["CenterX"] = 120.0,
                                ["CenterY"] = 100.0,
                                ["Phi"] = 0.0,
                                ["Length1"] = 50.0,
                                ["Length2"] = 30.0
                            },
                            ["mIntRect1"] = new JObject
                            {
                                ["Row1"] = 20.0,
                                ["Col1"] = 30.0,
                                ["Row2"] = 120.0,
                                ["Col2"] = 180.0
                            },
                            ["mIntAnnulus"] = new JObject
                            {
                                ["CenterX"] = 120.0,
                                ["CenterY"] = 100.0,
                                ["InnerRadius"] = 20.0,
                                ["OuterRadius"] = 50.0
                            },
                            ["mIntLine"] = new JObject
                            {
                                ["StartRow"] = 20.0,
                                ["StartCol"] = 20.0,
                                ["EndRow"] = 120.0,
                                ["EndCol"] = 160.0
                            },
                            ["mIntPoint"] = new JObject
                            {
                                ["Row"] = 80.0,
                                ["Col"] = 90.0
                            }
                        }
                    });

                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_delay",
                        Name = "延时0",
                        ToolTypeId = ToolTypeIds.Delay,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mDelayTime"] = 10
                        }
                    });

                    seed.Save(created, targetPath);
                    StudioProjectSessionData reopened = seed.Open(targetPath);
                    string liveModelDir = Path.Combine(reopened.ResourceRoot, "models");
                    Directory.CreateDirectory(liveModelDir);
                    File.WriteAllText(Path.Combine(liveModelDir, "live.shm"), "LIVE-SHM-V1", Encoding.UTF8);
                    reopened.Document.Flows[0].Nodes.Insert(1, new ProjectNode
                    {
                        Id = "n_match",
                        Name = "模板匹配0",
                        ToolTypeId = ToolTypeIds.Matching,
                        ModelPath = "models/live.shm",
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mImages"] = "@n_cam:Image",
                            ["mModelType"] = "形状模板",
                            ["mModeCoord"] = new JObject
                            {
                                ["X"] = 100.0,
                                ["Y"] = 120.0,
                                ["Phi"] = 0.0,
                                ["Status"] = true
                            },
                            ["mModeCoordLocked"] = false,
                            ["mRoiList"] = new JObject
                            {
                                ["模板匹配0Search"] = new JObject
                                {
                                    ["Type"] = "Rectangle1",
                                    ["row1"] = 10.0,
                                    ["col1"] = 10.0,
                                    ["row2"] = 200.0,
                                    ["col2"] = 260.0,
                                    ["midR"] = 105.0,
                                    ["midC"] = 135.0,
                                    ["Color"] = "green"
                                },
                                ["模板匹配0Template"] = new JObject
                                {
                                    ["Type"] = "Rectangle1",
                                    ["row1"] = 40.0,
                                    ["col1"] = 50.0,
                                    ["row2"] = 120.0,
                                    ["col2"] = 160.0,
                                    ["midR"] = 80.0,
                                    ["midC"] = 105.0,
                                    ["Color"] = "blue"
                                }
                            },
                            ["mMinScore"] = 0.6,
                            ["mMathNumb"] = 1,
                            ["mMaxOverl"] = 0.5,
                            ["mGreedDeg"] = 0.7,
                            ["mMinScale"] = 1.0,
                            ["mMaxScale"] = 1.0,
                            ["mStarPhi"] = -180.0,
                            ["mOverPhi"] = 180.0,
                            ["mThreshold"] = 30,
                            ["mStarLevels"] = 0,
                            ["mOverLevels"] = 0,
                            ["mMinLenght"] = 0.0,
                            ["mSubPixel"] = "least_squares"
                        }
                    });
                    seed.Save(reopened, targetPath);
                }

                return targetPath;
            }

            public string CreateSingleUnregisteredToolProjectFile(string fileName, string customToolTypeId)
            {
                string targetPath = Path.Combine(WorkDirectory, fileName);
                string seedDir = Path.Combine(WorkDirectory, "seed-unreg-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                Directory.CreateDirectory(seedDir);
                using (var seed = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(seedDir)))
                {
                    StudioProjectSessionData created = seed.CreateNew();
                    ProjectFlow<JObject> flow = created.Document.Flows[0];
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_custom",
                        Name = "未注册工具0",
                        ToolTypeId = customToolTypeId,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["note"] = "unregistered-fallback-check"
                        }
                    });
                    seed.Save(created, targetPath);
                }

                return targetPath;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                Vm.Dispose();
                MainDebugSpy.Dispose();
                TrialDebugSpy.Dispose();
                StudioTestEnv.DeleteDirectoryQuietly(WorkDirectory);
            }

            private static void CreateSamplePng(string path, int width, int height)
            {
                byte[] pixels = new byte[width * height];
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int dx = x - (width / 2);
                        int dy = y - (height / 2);
                        pixels[(y * width) + x] = (dx * dx) + (dy * dy) <= 45 * 45 ? (byte)220 : (byte)40;
                    }
                }

                BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                using (FileStream fs = File.Create(path))
                {
                    encoder.Save(fs);
                }
            }
        }

        /// <summary>包装真实 StudioDebugSession 的监控替身：统计运行次数并记录 InvalidateModelCache 调用路径。</summary>
        private sealed class SpyDebugSession : IStudioDebugSession
        {
            private readonly IStudioDebugSession _inner;
            private readonly object _sync = new object();
            private readonly List<string> _invalidatedPaths = new List<string>();
            private int _runCount;

            public SpyDebugSession(IStudioDebugSession inner)
            {
                _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            }

            public int RunCount
            {
                get { return Volatile.Read(ref _runCount); }
            }

            public IReadOnlyList<string> InvalidatedPaths
            {
                get
                {
                    lock (_sync)
                    {
                        return _invalidatedPaths.ToArray();
                    }
                }
            }

            public bool IsRunning => _inner.IsRunning;

            public long CurrentGenerationId => _inner.CurrentGenerationId;

            public Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _runCount);
                return _inner.RunOnceAsync(flow, options, cancellationToken);
            }

            public void RequestCancelCurrent()
            {
                _inner.RequestCancelCurrent();
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                return _inner.StopAndDrainAsync(timeoutMs);
            }

            public bool InvalidateModelCache(string path)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    lock (_sync)
                    {
                        _invalidatedPaths.Add(path);
                    }
                }

                return _inner.InvalidateModelCache(path);
            }

            public void Dispose()
            {
                _inner.Dispose();
            }
        }
    }
}
