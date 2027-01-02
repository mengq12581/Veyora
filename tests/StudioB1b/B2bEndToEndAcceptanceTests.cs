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
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core.Geometry;
using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Controls;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Editing.Flows;
using Veyora.Studio.Wpf.Editing.Links;
using Veyora.Studio.Wpf.Editing.Nodes;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.AffineTransform;
using Veyora.Studio.Wpf.Editors.Assign;
using Veyora.Studio.Wpf.Editors.BuildPp;
using Veyora.Studio.Wpf.Editors.CalibCoord;
using Veyora.Studio.Wpf.Editors.Camera;
using Veyora.Studio.Wpf.Editors.Condition;
using Veyora.Studio.Wpf.Editors.CreateRoi;
using Veyora.Studio.Wpf.Editors.DataCompute;
using Veyora.Studio.Wpf.Editors.Delay;
using Veyora.Studio.Wpf.Editors.Loop;
using Veyora.Studio.Wpf.Editors.LumaCheck;
using Veyora.Studio.Wpf.Editors.Matching;
using Veyora.Studio.Wpf.Editors.MeasureCalib;
using Veyora.Studio.Wpf.Editors.MeasureCircle;
using Veyora.Studio.Wpf.Editors.PositionCorrection;
using Veyora.Studio.Wpf.Managers;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2b 总装端到端验收测试：
    /// 1) 15/15 内置通用工具工厂全注册与打开核验（零降级）；
    /// 2) 验收线 A 全图形化配参零手写 JSON（新建空白工程 -> 拖入 5 算子 -> 真实图形化编辑器配参提交 -> 运行 OK -> 异步保存 .VY -> 关闭重开 -> 复跑一致）；
    /// 3) 其余 10 个通用算子往返与取消零脏写（含 Delay 清理 mDelayTime 别名防遮蔽）；
    /// 4) CalibCoord 独立标定草稿：无效/共线点计算失败绝不覆盖既有有效标定数据；
    /// 5) 3 个管理弹窗（相机/通信/变量）增删改、引用扫描、取消零脏写、只读保护与含 studio.comms 保存重开不误报只读保护；
    /// 6) 1280x800 与 1920x1080 双分辨率离屏截图留证（代表性算子编辑器 + 3 个管理弹窗）及无裁切/无重叠断言。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B2bEndToEndAcceptanceTests
    {
        private const string SharedShotsDirectory = @"E:\jst\6418-bot-work\B-2b\shots";

        [TestMethod, Timeout(60000)]
        public void B2b_E2E_01_All15BuiltInTools_RegisteredAndOpen_WithoutFallback()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2bE2EHarness())
                {
                    var expectedTypes = new Dictionary<string, Type>(StringComparer.Ordinal)
                    {
                        [ToolTypeIds.Camera] = typeof(CameraOperatorEditorViewModel),
                        [ToolTypeIds.Matching] = typeof(MatchingOperatorEditorViewModel),
                        [ToolTypeIds.PositionCorrection] = typeof(PositionCorrectionOperatorEditorViewModel),
                        [ToolTypeIds.MeasureCircle] = typeof(MeasureCircleOperatorEditorViewModel),
                        [ToolTypeIds.CreateROI] = typeof(CreateRoiOperatorEditorViewModel),
                        [ToolTypeIds.BuildPp] = typeof(BuildPpOperatorEditorViewModel),
                        [ToolTypeIds.LumaCheck] = typeof(LumaCheckOperatorEditorViewModel),
                        [ToolTypeIds.AffineTransform] = typeof(AffineTransformOperatorEditorViewModel),
                        [ToolTypeIds.MeasureCalib] = typeof(MeasureCalibOperatorEditorViewModel),
                        [ToolTypeIds.CalibCoord] = typeof(CalibCoordOperatorEditorViewModel),
                        [ToolTypeIds.DataCompute] = typeof(DataComputeOperatorEditorViewModel),
                        [ToolTypeIds.Delay] = typeof(DelayOperatorEditorViewModel),
                        [ToolTypeIds.Condition] = typeof(ConditionOperatorEditorViewModel),
                        [ToolTypeIds.Loop] = typeof(LoopOperatorEditorViewModel),
                        [ToolTypeIds.Assign] = typeof(AssignOperatorEditorViewModel)
                    };

                    Assert.AreEqual(15, ToolTypeIds.BuiltInToolIds.Count, "内置通用工具应为 15 个");
                    Assert.AreEqual(15, expectedTypes.Count);

                    h.Vm.NewProjectCommand.Execute(null);
                    Assert.IsTrue(h.Vm.HasProject);

                    int index = 0;
                    foreach (string toolTypeId in ToolTypeIds.BuiltInToolIds)
                    {
                        FlowNodeViewModel node = h.DropTool(toolTypeId, 80 + (index % 5) * 180, 80 + (index / 5) * 140);
                        index++;

                        h.Vm.OpenNodeParametersCommand.Execute(node);
                        var host = h.Vm.ActiveEditorHost as StudioOperatorEditorHostViewModel;
                        Assert.IsNotNull(host, toolTypeId + " 必须打开编辑器宿主");
                        Assert.IsFalse(host.IsReadOnlyFallback, toolTypeId + " 必须命中正式图形化工厂，不得降级兜底");
                        Assert.IsInstanceOfType(host.Session.Editor, expectedTypes[toolTypeId], toolTypeId + " 编辑器类型不匹配");
                        Assert.IsTrue(h.Vm.RequestCloseActiveEditor(), toolTypeId + " 干净关闭必须成功");
                    }
                }
            });
        }

        [TestMethod, Timeout(90000)]
        public void B2b_E2E_02_AcceptanceLineA_FullGraphicalZeroHandwrittenJson_RunSaveReopenRerun()
        {
            StudioStaHelper.Run(() =>
            {
                string savedVyPath;
                double firstCircleRadius = 0.0;
                double firstLumaMean = 0.0;
                double firstComputeResult = 0.0;
                bool firstConditionPassed = false;

                using (var h = new B2bE2EHarness())
                {
                    savedVyPath = Path.Combine(h.WorkDirectory, "b2b-acceptance-line-a.VY");
                    string sampleImagePath = Path.Combine(h.WorkDirectory, "line-a-circle.png");
                    CreateCircleSamplePng(sampleImagePath, 320, 240, 160, 120, 45);

                    // 1) 新建空白工程（零手写 Parameters[...]）。
                    h.Vm.NewProjectCommand.Execute(null);
                    Assert.IsTrue(h.Vm.HasProject);
                    Assert.AreEqual(0, h.Vm.Nodes.Count);

                    // 2) 通过变量管理弹窗新建输出变量 score，验证 DataCompute 编辑器能读取当前流程变量候选。
                    h.Dialogs.VariableManagerHandler = req =>
                    {
                        var vm = new VariableManagerViewModel(req);
                        VariableRowViewModel row = vm.AddVariable();
                        row.Name = "score";
                        row.SelectedType = VariableTypeOption.FromKind(VariableValueKind.Number);
                        row.DefaultValueText = "0";
                        VariableTableSnapshot snapshot;
                        Assert.IsTrue(vm.TryBuildResult(out snapshot), "变量弹窗草稿必须通过校验");
                        return snapshot;
                    };
                    h.Vm.OpenVariableManagerCommand.Execute(null);
                    CollectionAssert.Contains(h.Vm.GetCurrentFlowVariableNames().ToList(), "score");

                    // 3) 依次拖入 5 个算子：Camera -> MeasureCircle -> LumaCheck -> DataCompute -> Condition。
                    FlowNodeViewModel camNode = h.DropTool(ToolTypeIds.Camera, 120, 100);
                    FlowNodeViewModel circleNode = h.DropTool(ToolTypeIds.MeasureCircle, 320, 100);
                    FlowNodeViewModel lumaNode = h.DropTool(ToolTypeIds.LumaCheck, 520, 100);
                    FlowNodeViewModel computeNode = h.DropTool(ToolTypeIds.DataCompute, 720, 100);
                    FlowNodeViewModel condNode = h.DropTool(ToolTypeIds.Condition, 920, 100);

                    // 4) 全程双击打开真实图形化编辑器完成配参并确定提交（零手写 Parameters[...]）。
                    // 4.1 Camera
                    h.Vm.OpenNodeParametersCommand.Execute(camNode);
                    var camHost = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var camEditor = (CameraOperatorEditorViewModel)camHost.Session.Editor;
                    camEditor.ImageSource = "指定图像";
                    camEditor.ImagePath = sampleImagePath;
                    camHost.ConfirmCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible, "Camera 编辑器确定提交必须关闭");

                    // 4.2 MeasureCircle
                    h.Vm.OpenNodeParametersCommand.Execute(circleNode);
                    var circleHost = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var circleEditor = (MeasureCircleOperatorEditorViewModel)circleHost.Session.Editor;
                    circleEditor.ImageLink = "@" + camNode.NodeId + ":Image";
                    circleEditor.CenterXText = "160";
                    circleEditor.CenterYText = "120";
                    circleEditor.RadiusText = "45";
                    circleEditor.Length1Text = "14";
                    circleEditor.Length2Text = "5";
                    circleEditor.MeasDisText = "8";
                    circleEditor.ThresholdText = "20";
                    circleHost.ConfirmCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible, "MeasureCircle 编辑器确定提交必须关闭");

                    // 4.3 LumaCheck
                    h.Vm.OpenNodeParametersCommand.Execute(lumaNode);
                    var lumaHost = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var lumaEditor = (LumaCheckOperatorEditorViewModel)lumaHost.Session.Editor;
                    lumaEditor.ImageLink = "@" + camNode.NodeId + ":Image";
                    lumaEditor.MinThresholdText = "0";
                    lumaEditor.MaxThresholdText = "255";
                    lumaHost.ConfirmCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible, "LumaCheck 编辑器确定提交必须关闭");

                    // 4.4 DataCompute
                    h.Vm.OpenNodeParametersCommand.Execute(computeNode);
                    var computeHost = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var computeEditor = (DataComputeOperatorEditorViewModel)computeHost.Session.Editor;
                    CollectionAssert.Contains(computeEditor.FlowVariableNames.ToList(), "score", "DataCompute 必须通过 FlowVariableNamesProvider 收到当前流程变量候选");
                    computeEditor.Expression = "@" + circleNode.NodeId + ":Radius + @" + lumaNode.NodeId + ":Mean";
                    computeEditor.OutputVariable = "score";
                    computeHost.ConfirmCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible, "DataCompute 编辑器确定提交必须关闭");

                    // 4.5 Condition
                    h.Vm.OpenNodeParametersCommand.Execute(condNode);
                    var condHost = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var condEditor = (ConditionOperatorEditorViewModel)condHost.Session.Editor;
                    condEditor.FirstLeftMode = ParameterValueMode.Link;
                    condEditor.FirstLeftLinkExpression = "@" + computeNode.NodeId + ":Result";
                    condEditor.FirstComparison = ConditionComparison.GreaterThan;
                    condEditor.FirstRightMode = ParameterValueMode.Literal;
                    condEditor.FirstRightLiteralText = "40";
                    condHost.ConfirmCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible, "Condition 编辑器确定提交必须关闭");

                    // 5) 首次运行全流程，验证 5 个节点全部 OK。
                    h.Vm.RunFlowCommand.Execute(null);
                    WaitUntil(() => !h.Vm.IsRunning && h.Vm.HasRunResult, 20000, "等待验收线 A 首次运行完成");
                    Assert.AreEqual(StudioNodeRunState.Ok, h.Vm.LastRunOverallState, "验收线 A 首次运行必须整体 OK：" + h.Vm.FirstIssueBannerText);
                    Assert.AreEqual(0, h.Vm.LastRunBusGuardCount, "运行后图像守卫必须归零");

                    firstCircleRadius = ReadNumericOutput(h.Vm, circleNode, "Radius");
                    firstLumaMean = ReadNumericOutput(h.Vm, lumaNode, "Mean");
                    firstComputeResult = ReadNumericOutput(h.Vm, computeNode, "Result");
                    firstConditionPassed = ReadConditionOutcome(h.Vm, condNode.NodeId);

                    Assert.IsTrue(Math.Abs(firstCircleRadius - 45.0) < 3.0, "测圆半径应在 45px 附近，实得=" + firstCircleRadius);
                    Assert.IsTrue(firstLumaMean > 30.0 && firstLumaMean < 220.0, "亮度均值应在合理区间，实得=" + firstLumaMean);
                    Assert.AreEqual(firstCircleRadius + firstLumaMean, firstComputeResult, 1e-4, "数据计算结果必须等于 Radius + Mean");
                    Assert.IsTrue(firstConditionPassed, "条件分支（Result > 40）必须为 true");

                    // 6) 异步保存 .VY。
                    h.Dialogs.SaveAsPaths.Enqueue(savedVyPath);
                    Task saveTask = h.Vm.SaveAsCommand.ExecuteAsync(null);
                    WaitUntil(() => saveTask.IsCompleted, 15000, "等待验收线 A 异步保存 .VY");
                    saveTask.GetAwaiter().GetResult();
                    Assert.IsTrue(File.Exists(savedVyPath), "保存的 .VY 文件必须存在");
                    Assert.IsFalse(h.Vm.IsDirty, "保存后脏状态必须清零");

                    // 7) 关闭并在新会话中异步重开 .VY，复跑并逐项核对结果一致。
                    using (var reopened = new B2bE2EHarness())
                    {
                        reopened.Dialogs.OpenPaths.Enqueue(savedVyPath);
                        Task openTask = reopened.Vm.OpenProjectCommand.ExecuteAsync(null);
                        WaitUntil(() => openTask.IsCompleted, 15000, "等待验收线 A 异步重开 .VY");
                        openTask.GetAwaiter().GetResult();

                        Assert.IsTrue(reopened.Vm.HasProject);
                        Assert.IsFalse(reopened.Vm.IsReadOnlyProtected, "重开自建 .VY 不得误报只读保护");
                        Assert.IsFalse(reopened.Vm.IsDirty);
                        Assert.AreEqual(5, reopened.Vm.Nodes.Count);

                        reopened.Vm.RunFlowCommand.Execute(null);
                        WaitUntil(() => !reopened.Vm.IsRunning && reopened.Vm.HasRunResult, 20000, "等待验收线 A 重开复跑完成");
                        Assert.AreEqual(StudioNodeRunState.Ok, reopened.Vm.LastRunOverallState, "重开复跑必须整体 OK：" + reopened.Vm.FirstIssueBannerText);

                        FlowNodeViewModel reopenedCircleNode = reopened.Vm.Nodes.First(n => string.Equals(n.NodeId, circleNode.NodeId, StringComparison.Ordinal));
                        FlowNodeViewModel reopenedLumaNode = reopened.Vm.Nodes.First(n => string.Equals(n.NodeId, lumaNode.NodeId, StringComparison.Ordinal));
                        FlowNodeViewModel reopenedComputeNode = reopened.Vm.Nodes.First(n => string.Equals(n.NodeId, computeNode.NodeId, StringComparison.Ordinal));
                        double secondCircleRadius = ReadNumericOutput(reopened.Vm, reopenedCircleNode, "Radius");
                        double secondLumaMean = ReadNumericOutput(reopened.Vm, reopenedLumaNode, "Mean");
                        double secondComputeResult = ReadNumericOutput(reopened.Vm, reopenedComputeNode, "Result");
                        bool secondConditionPassed = ReadConditionOutcome(reopened.Vm, condNode.NodeId);

                        Assert.AreEqual(firstCircleRadius, secondCircleRadius, 1e-6, "重开复跑测圆半径必须一致");
                        Assert.AreEqual(firstLumaMean, secondLumaMean, 1e-6, "重开复跑亮度均值必须一致");
                        Assert.AreEqual(firstComputeResult, secondComputeResult, 1e-6, "重开复跑计算结果必须一致");
                        Assert.AreEqual(firstConditionPassed, secondConditionPassed, "重开复跑条件真值必须一致");
                    }
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2b_E2E_03_TenNewOperators_RoundTrip_AndCancelZeroDirtyWrite()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2bE2EHarness())
                {
                    h.OpenCleanProject(h.CreateTenOperatorsProjectFile("b2b-e2e-03-ten.VY"));

                    VerifyCancelZeroDirtyThenCommit<BuildPpOperatorEditorViewModel>(
                        h,
                        "点点构建0",
                        e => e.PointX1LiteralText = "123.5",
                        n => Assert.AreEqual("123.5", (string)n.Parameters["mPointX1"]));

                    VerifyCancelZeroDirtyThenCommit<LumaCheckOperatorEditorViewModel>(
                        h,
                        "亮度检查0",
                        e =>
                        {
                            e.MinThresholdText = "12";
                            e.MaxThresholdText = "240";
                        },
                        n =>
                        {
                            Assert.AreEqual(12.0, (double)n.Parameters["mMinThreshod"], 1e-6);
                            Assert.AreEqual(240.0, (double)n.Parameters["mMaxThreshod"], 1e-6);
                        });

                    VerifyCancelZeroDirtyThenCommit<AffineTransformOperatorEditorViewModel>(
                        h,
                        "仿射变换0",
                        e =>
                        {
                            e.AngleDisplayUnit = "deg";
                            e.IsMatrixMode = false;
                        },
                        n => Assert.AreEqual("deg", (string)n.Parameters["mAngleDisplayUnit"]));

                    VerifyCancelZeroDirtyThenCommit<MeasureCalibOperatorEditorViewModel>(
                        h,
                        "测量标定0",
                        e =>
                        {
                            e.ThresholdText = "85";
                            e.DistanceText = "2.5";
                        },
                        n =>
                        {
                            Assert.AreEqual(85.0, (double)n.Parameters["Threshold"], 1e-6);
                            Assert.AreEqual(2.5, (double)n.Parameters["Distance"], 1e-6);
                        });

                    VerifyCancelZeroDirtyThenCommit<CalibCoordOperatorEditorViewModel>(
                        h,
                        "九点标定0",
                        e => e.CalibrationRef = "calibrations/station1.cal",
                        n => Assert.AreEqual("calibrations/station1.cal", n.CalibrationRef));

                    VerifyCancelZeroDirtyThenCommit<DataComputeOperatorEditorViewModel>(
                        h,
                        "数据计算0",
                        e => e.Expression = "10 + 25",
                        n => Assert.AreEqual("10 + 25", (string)n.Parameters["expression"]));

                    // Delay 专项：原节点带历史别名 mDelayTime=50，提交后必须写入 durationMs 并清理旧别名。
                    VerifyCancelZeroDirtyThenCommit<DelayOperatorEditorViewModel>(
                        h,
                        "延时0",
                        e => e.DurationText = "250",
                        n =>
                        {
                            Assert.AreEqual(250, (int)n.Parameters["durationMs"]);
                            Assert.IsNull(n.Parameters["mDelayTime"], "Delay 提交后必须清理 mDelayTime 别名防遮蔽");
                        });

                    VerifyCancelZeroDirtyThenCommit<ConditionOperatorEditorViewModel>(
                        h,
                        "条件分支0",
                        e =>
                        {
                            e.FirstLeftMode = ParameterValueMode.Literal;
                            e.FirstLeftLiteralText = "100";
                            e.FirstComparison = ConditionComparison.GreaterThanOrEqual;
                            e.FirstRightMode = ParameterValueMode.Literal;
                            e.FirstRightLiteralText = "50";
                        },
                        n =>
                        {
                            Assert.AreEqual("100", (string)n.Parameters["mFuncStr1"]);
                            Assert.AreEqual("大于等于", (string)n.Parameters["mFuncType1"]);
                        });

                    VerifyCancelZeroDirtyThenCommit<LoopOperatorEditorViewModel>(
                        h,
                        "循环块0",
                        e =>
                        {
                            e.StartLiteralText = "1";
                            e.EndLiteralText = "8";
                        },
                        n =>
                        {
                            Assert.AreEqual("1", (string)n.Parameters["mStarStr"]);
                            Assert.AreEqual("8", (string)n.Parameters["mOverStr"]);
                        });

                    VerifyCancelZeroDirtyThenCommit<AssignOperatorEditorViewModel>(
                        h,
                        "变量赋值0",
                        e =>
                        {
                            e.Target = "counter";
                            e.ValueLiteralText = "42";
                        },
                        n => Assert.AreEqual("counter", (string)n.Parameters["target"]));
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2b_E2E_04_CalibCoord_InvalidPoints_NeverOverwriteValidCalibration()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2bE2EHarness())
                {
                    h.OpenCleanProject(h.CreateTenOperatorsProjectFile("b2b-e2e-04-calib.VY"));
                    FlowNodeViewModel calibNode = h.NodeByName("九点标定0");

                    // 1) 录入非共线 4 点执行真实标定并提交。
                    h.Vm.OpenNodeParametersCommand.Execute(calibNode);
                    var host1 = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var editor1 = (CalibCoordOperatorEditorViewModel)host1.Session.Editor;
                    editor1.CalibrationRef = "calibrations/valid_nine_point.cal";
                    editor1.Points.Clear();
                    AddCalibPoint(editor1, 0, 0, 10, 20);
                    AddCalibPoint(editor1, 100, 0, 20, 20);
                    AddCalibPoint(editor1, 0, 100, 10, 30);
                    AddCalibPoint(editor1, 100, 100, 20, 30);

                    Assert.IsTrue(editor1.CalculateCalibration(), "有效非共线点必须标定成功");
                    Assert.IsTrue(editor1.LastCalculationSucceeded);
                    host1.ConfirmCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible);

                    JObject validSummary = calibNode.Node.Parameters["mValidCalibSummary"] as JObject;
                    Assert.IsNotNull(validSummary, "提交后节点必须保存 mValidCalibSummary");
                    string validSummaryJson = validSummary.ToString(Newtonsoft.Json.Formatting.None);
                    string validCalibRef = calibNode.Node.CalibrationRef;

                    // 2) 重新打开，把点表改成共线无效点，点击「计算/验证标定」：必须失败且绝不覆盖有效标定。
                    h.Vm.OpenNodeParametersCommand.Execute(calibNode);
                    var host2 = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    var editor2 = (CalibCoordOperatorEditorViewModel)host2.Session.Editor;
                    editor2.Points.Clear();
                    AddCalibPoint(editor2, 0, 0, 0, 0);
                    AddCalibPoint(editor2, 50, 50, 10, 10);
                    AddCalibPoint(editor2, 100, 100, 20, 20);

                    Assert.IsFalse(editor2.CalculateCalibration(), "共线无效点必须标定失败");
                    Assert.IsTrue(editor2.HasCalculationError);
                    Assert.IsTrue(editor2.HasEffectiveSummary, "失败后界面仍必须保留既有有效标定摘要");

                    // 即便此时点击确定保存点表草稿，既有 mValidCalibSummary 与 CalibrationRef 仍不可被覆盖。
                    host2.ConfirmCommand.Execute(null);
                    Assert.AreEqual(
                        validSummaryJson,
                        calibNode.Node.Parameters["mValidCalibSummary"].ToString(Newtonsoft.Json.Formatting.None),
                        "无效点计算失败后绝不可覆盖节点已有的有效标定快照");
                    Assert.AreEqual(validCalibRef, calibNode.Node.CalibrationRef);
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void B2b_E2E_05_ProjectManagers_CrudCancelReadOnly_AndStudioCommsReopenEditable()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2bE2EHarness())
                {
                    // 1) 未打开工程时，3 个管理弹窗命令均不可用。
                    Assert.IsFalse(h.Vm.OpenCameraManagerCommand.CanExecute(null));
                    Assert.IsFalse(h.Vm.OpenCommsManagerCommand.CanExecute(null));
                    Assert.IsFalse(h.Vm.OpenVariableManagerCommand.CanExecute(null));

                    h.OpenCleanProject(h.CreateTenOperatorsProjectFile("b2b-e2e-05-mgr.VY"));
                    Assert.IsTrue(h.Vm.OpenCameraManagerCommand.CanExecute(null));
                    Assert.IsTrue(h.Vm.OpenCommsManagerCommand.CanExecute(null));
                    Assert.IsTrue(h.Vm.OpenVariableManagerCommand.CanExecute(null));

                    // 2) 三个弹窗取消 -> 零脏写。
                    h.Vm.OpenCameraManagerCommand.Execute(null);
                    h.Vm.OpenCommsManagerCommand.Execute(null);
                    h.Vm.OpenVariableManagerCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsDirty, "取消管理弹窗必须零脏写");
                    Assert.AreEqual(1, h.Dialogs.CameraManagerRequests.Count);
                    Assert.AreEqual(1, h.Dialogs.CommsManagerRequests.Count);
                    Assert.AreEqual(1, h.Dialogs.VariableManagerRequests.Count);

                    // 3) 相机管理增改并提交。
                    h.Dialogs.CameraManagerHandler = req =>
                    {
                        Assert.IsFalse(req.IsReadOnly);
                        var vm = new CameraManagerViewModel(req);
                        CameraRowViewModel cam = vm.AddCamera();
                        cam.Id = "cam_main";
                        cam.Kind = "GigE";
                        cam.CameraNo = "CAM-01";
                        cam.ExposureUsText = "12000";
                        cam.GainDbText = "3.5";
                        IReadOnlyList<ProjectCameraConfig> result;
                        Assert.IsTrue(vm.TryBuildResult(out result));
                        return result;
                    };
                    h.Vm.OpenCameraManagerCommand.Execute(null);
                    Assert.IsTrue(h.Vm.IsDirty);
                    Assert.AreEqual(1, h.Vm.Session.Document.Cameras.Count);
                    Assert.AreEqual("cam_main", h.Vm.Session.Document.Cameras[0].Id);

                    // 4) 通信配置（离线）增改并提交到 extensions["studio.comms"]。
                    h.Dialogs.CommsManagerHandler = req =>
                    {
                        Assert.IsFalse(req.IsReadOnly);
                        var vm = new CommsManagerViewModel(req);
                        CommsChannelRowViewModel ch = vm.AddChannel();
                        ch.Id = "plc_main";
                        ch.Name = "主控 PLC";
                        ch.Protocol = StudioCommsConfigService.ProtocolTcpClient;
                        ch.Host = "127.0.0.1";
                        ch.PortText = "502";
                        ch.TimeoutMsText = "3000";
                        JObject result;
                        Assert.IsTrue(vm.TryBuildResult(out result));
                        return result;
                    };
                    h.Vm.OpenCommsManagerCommand.Execute(null);
                    Assert.IsTrue(h.Vm.Session.Document.Extensions.ContainsKey(StudioCommsConfigService.ExtensionKey));

                    // 5) 变量管理：新增变量 + 验证引用扫描对被引用变量触发删除确认，取消删除后变量保留。
                    h.Dialogs.VariableManagerHandler = req =>
                    {
                        Assert.IsFalse(req.IsReadOnly);
                        var vm = new VariableManagerViewModel(req);
                        VariableRowViewModel existingVar = vm.Variables.First(v => string.Equals(v.Name, "counter", StringComparison.Ordinal));
                        Assert.IsTrue(existingVar.ReferenceCount > 0, "counter 被 Assign 节点引用，引用计数必须 > 0");
                        vm.SelectedVariable = existingVar;
                        vm.RemoveVariableCommand.Execute(null);
                        Assert.IsTrue(vm.IsDeleteConfirmVisible, "删除被引用变量前必须弹出引用影响确认");
                        vm.CancelPendingDeleteCommand.Execute(null);
                        Assert.IsFalse(vm.IsDeleteConfirmVisible);

                        VariableRowViewModel added = vm.AddVariable();
                        added.Name = "offset_mm";
                        added.SelectedType = VariableTypeOption.FromKind(VariableValueKind.Number);
                        added.DefaultValueText = "1.25";
                        VariableTableSnapshot snapshot;
                        Assert.IsTrue(vm.TryBuildResult(out snapshot));
                        return snapshot;
                    };
                    h.Vm.OpenVariableManagerCommand.Execute(null);
                    CollectionAssert.Contains(h.Vm.GetCurrentFlowVariableNames().ToList(), "offset_mm");
                    CollectionAssert.Contains(h.Vm.GetCurrentFlowVariableNames().ToList(), "counter");

                    // 6) 保存含 Cameras + extensions["studio.comms"] + Variables 的 .VY 并重开，确认不误报只读保护且无损往返。
                    string savedPath = Path.Combine(h.WorkDirectory, "b2b-e2e-05-saved.VY");
                    h.Dialogs.SaveAsPaths.Enqueue(savedPath);
                    h.Vm.SaveAsCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsDirty);

                    using (var reopened = new B2bE2EHarness())
                    {
                        reopened.OpenCleanProject(savedPath);
                        Assert.IsFalse(reopened.Vm.IsReadOnlyProtected, "含 studio.comms 扩展键的 .VY 重开后必须保持可编辑，不得误报只读保护");
                        Assert.AreEqual(1, reopened.Vm.Session.Document.Cameras.Count);
                        Assert.AreEqual("cam_main", reopened.Vm.Session.Document.Cameras[0].Id);
                        Assert.IsTrue(reopened.Vm.Session.Document.Extensions.ContainsKey(StudioCommsConfigService.ExtensionKey));
                        StudioCommsDocument commsDoc = StudioCommsConfigService.Read(
                            reopened.Vm.Session.Document.Extensions[StudioCommsConfigService.ExtensionKey] as JObject);
                        Assert.AreEqual(1, commsDoc.Channels.Count);
                        Assert.AreEqual("plc_main", commsDoc.Channels[0].Id);
                        Assert.AreEqual(1.25, reopened.Vm.SelectedFlow.Flow.Variables.Numbers["offset_mm"], 1e-6);
                    }

                    // 7) 只读保护工程：3 个管理弹窗以 isReadOnly=true 打开，即便替身返回数据也绝不写回文档。
                    string readOnlyPath = h.CreateReadOnlyProtectedProjectFile("b2b-e2e-05-ro.VY");
                    h.OpenCleanProject(readOnlyPath);
                    Assert.IsTrue(h.Vm.IsReadOnlyProtected);
                    h.Dialogs.CameraManagerHandler = req =>
                    {
                        Assert.IsTrue(req.IsReadOnly, "只读工程打开相机管理必须传入 isReadOnly=true");
                        return new[] { new ProjectCameraConfig { Id = "should_not_write" } };
                    };
                    h.Dialogs.CommsManagerHandler = req =>
                    {
                        Assert.IsTrue(req.IsReadOnly, "只读工程打开通信配置必须传入 isReadOnly=true");
                        return StudioCommsConfigService.CreateEmptyExtension();
                    };
                    h.Dialogs.VariableManagerHandler = req =>
                    {
                        Assert.IsTrue(req.IsReadOnly, "只读工程打开变量管理必须传入 isReadOnly=true");
                        return VariableTableSnapshot.Empty();
                    };

                    h.Vm.OpenCameraManagerCommand.Execute(null);
                    h.Vm.OpenCommsManagerCommand.Execute(null);
                    h.Vm.OpenVariableManagerCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsDirty, "只读工程下管理弹窗绝不可写回或标脏");
                    Assert.IsTrue(h.Vm.Session.Document.Cameras == null || h.Vm.Session.Document.Cameras.Count == 0);
                }
            });
        }

        [TestMethod, Timeout(120000)]
        public void B2b_E2E_05b_ReopenedCommsProject_AllowsNodeFlowLinkEditing_AndUnknownExtensionStillBlocked()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new B2bE2EHarness())
                {
                    h.OpenCleanProject(h.CreateTenOperatorsProjectFile("b2b-e2e-05b-seed.VY"));

                    // 写入 studio.comms 扩展并另存为 .VY。
                    h.Dialogs.CommsManagerHandler = req =>
                    {
                        var doc = new StudioCommsDocument();
                        doc.Channels.Add(new CommsChannelConfig
                        {
                            Id = "plc_reopen",
                            Name = "复测 PLC",
                            Protocol = StudioCommsConfigService.ProtocolTcpClient,
                            Enabled = true,
                            Host = "127.0.0.1",
                            Port = 502,
                            TimeoutMs = 2000,
                            Framing = "CrLf"
                        });
                        return StudioCommsConfigService.Write(doc);
                    };
                    h.Vm.OpenCommsManagerCommand.Execute(null);
                    Assert.IsTrue(h.Vm.Session.Document.Extensions.ContainsKey(StudioCommsConfigService.ExtensionKey));

                    string savedPath = Path.Combine(h.WorkDirectory, "b2b-e2e-05b-comms.VY");
                    h.Dialogs.SaveAsPaths.Enqueue(savedPath);
                    h.Vm.SaveAsCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsDirty);

                    // 重开含 studio.comms 的工程，验证节点编辑、流程重命名、手动连线重排与再次保存全部畅通。
                    using (var reopened = new B2bE2EHarness())
                    {
                        reopened.OpenCleanProject(savedPath);
                        Assert.IsFalse(reopened.Vm.IsReadOnlyProtected, "含 studio.comms 的工程重开后不得误报只读保护");

                        ProjectDocument<JObject> doc = reopened.Vm.Session.Document;
                        ProjectFlow<JObject> flow = reopened.Vm.SelectedFlow.Flow;

                        var nodeEdit = new NodeEditService();
                        NodeRenameEditResult renamed = nodeEdit.RenameNode(doc, flow, "n_delay", "延时_改名");
                        Assert.AreEqual("延时_改名", renamed.NewName);

                        NodeCopyEditResult copied = nodeEdit.CopyNode(doc, flow, "n_delay");
                        Assert.IsFalse(string.IsNullOrWhiteSpace(copied.NewNodeId));

                        NodeEnabledEditResult disabled = nodeEdit.SetNodeEnabled(doc, flow, copied.NewNodeId, false);
                        Assert.IsFalse(disabled.IsEnabled);

                        NodeDeleteEditResult deleted = nodeEdit.DeleteNode(doc, flow, copied.NewNodeId, true);
                        Assert.AreEqual(copied.NewNodeId, deleted.NodeId);

                        var flowMgmt = new StudioFlowManagementService();
                        StudioFlowEditResult flowRenamed = flowMgmt.RenameFlow(reopened.Vm.Session, flow, "主检流程_通信");
                        Assert.IsTrue(flowRenamed.IsSuccess, "含 studio.comms 时流程重命名必须成功：" + flowRenamed.Message);
                        Assert.AreEqual("主检流程_通信", flow.Name);

                        var linkEdit = new StudioLinkEditService();
                        StudioLinkPrecheckResult precheck = linkEdit.Precheck(doc, flow, "n_delay", "n_compute");
                        Assert.IsTrue(precheck.CanApply, "含 studio.comms 时手动连线预检必须通过：" + precheck.ErrorMessage);
                        StudioLinkPlan applied = linkEdit.Apply(doc, flow, "n_delay", "n_compute");
                        Assert.IsNotNull(applied);

                        // 再次另存并确认 studio.comms 扩展键仍完整保留。
                        string resavedPath = Path.Combine(reopened.WorkDirectory, "b2b-e2e-05b-resaved.VY");
                        reopened.Dialogs.SaveAsPaths.Enqueue(resavedPath);
                        reopened.Vm.SaveAsCommand.Execute(null);
                        Assert.IsFalse(reopened.Vm.IsDirty);
                        Assert.IsTrue(File.Exists(resavedPath));
                        Assert.IsTrue(doc.Extensions.ContainsKey(StudioCommsConfigService.ExtensionKey));

                        // 负向保护：注入未知顶层扩展键 third.party 后，三类编辑服务仍必须全部拒绝保护。
                        doc.Extensions["third.party"] = new JObject { ["v"] = 1 };
                        NodeEditException nodeBlocked = Assert.ThrowsException<NodeEditException>(
                            () => nodeEdit.RenameNode(doc, flow, "n_delay", "不应成功"));
                        Assert.AreEqual(NodeEditErrorCodes.ProjectProtected, nodeBlocked.ErrorCode);

                        StudioFlowEditResult flowBlocked = flowMgmt.RenameFlow(reopened.Vm.Session, flow, "不应成功流程");
                        Assert.IsFalse(flowBlocked.IsSuccess);
                        Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, flowBlocked.ErrorCode);

                        StudioLinkPrecheckResult linkBlocked = linkEdit.Precheck(doc, flow, "n_compute", "n_delay");
                        Assert.IsFalse(linkBlocked.CanApply);
                        Assert.AreEqual(StudioLinkErrorCodes.UnsupportedExtensionData, linkBlocked.ErrorCode);
                    }
                }
            });
        }

        [TestMethod, Timeout(120000)]
        public void B2b_E2E_06_OffscreenScreenshots_1280x800_And_1920x1080_EditorsAndManagers_NoClippingOrOverlap()
        {
            StudioStaHelper.Run(() =>
            {
                Directory.CreateDirectory(SharedShotsDirectory);
                Directory.CreateDirectory(StudioTestEnv.ShotsDirectory);

                var editorTargets = new[]
                {
                    new KeyValuePair<string, string>("仿射变换0", "affine"),
                    new KeyValuePair<string, string>("九点标定0", "calibcoord"),
                    new KeyValuePair<string, string>("数据计算0", "datacompute"),
                    new KeyValuePair<string, string>("条件分支0", "condition"),
                    new KeyValuePair<string, string>("循环块0", "loop")
                };

                var sizes = new[]
                {
                    new KeyValuePair<int, int>(1280, 800),
                    new KeyValuePair<int, int>(1920, 1080)
                };

                foreach (KeyValuePair<int, int> size in sizes)
                {
                    using (var h = new B2bE2EHarness())
                    {
                        h.OpenCleanProject(h.CreateTenOperatorsProjectFile("b2b-shots-" + size.Key + "x" + size.Value + ".VY"));
                        MainWindow window = ShowOffscreenWindow(h.Vm, size.Key, size.Value);
                        try
                        {
                            var rootVisual = window.Content as FrameworkElement;
                            Assert.IsNotNull(rootVisual);

                            foreach (KeyValuePair<string, string> target in editorTargets)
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
                                AssertNoOverlap(confirmButton, cancelButton, hostControl, target.Key + " 确定与取消按钮不得重叠");
                                if (trialButton != null && trialButton.Visibility == Visibility.Visible)
                                {
                                    B20VisualTestSurface.AssertWithinBounds(trialButton, hostControl, target.Key + " 试算按钮");
                                    AssertNoOverlap(trialButton, confirmButton, hostControl, target.Key + " 试算与确定按钮不得重叠");
                                }

                                if (tabsControl != null && tabsControl.Visibility == Visibility.Visible)
                                {
                                    B20VisualTestSurface.AssertWithinBounds(tabsControl, hostControl, target.Key + " 页签区");
                                }

                                string fileName = "b2b-e2e-" + target.Value + "-" + size.Key + "x" + size.Value + ".png";
                                SaveDualShot(window, size.Key, size.Value, fileName);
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

                    // 3 个工程级管理弹窗在 1280x800 与 1920x1080 下的离屏渲染截图与无裁切/无重叠断言。
                    CaptureManagerDialogShot(
                        new CameraManagerDialog(new CameraManagerRequest(
                            new[]
                            {
                                new ProjectCameraConfig
                                {
                                    Id = "cam_main",
                                    Kind = "GigE",
                                    Settings = new JObject
                                    {
                                        ["cameraNo"] = "CAM-01",
                                        ["index"] = 0,
                                        ["exposureUs"] = 12000.0,
                                        ["gainDb"] = 2.0,
                                        ["triggerMode"] = "Software",
                                        ["note"] = "主定位相机"
                                    }
                                }
                            },
                            false)),
                        size.Key,
                        size.Value,
                        "b2b-e2e-camera-manager-" + size.Key + "x" + size.Value + ".png");

                    CaptureManagerDialogShot(
                        new CommsManagerDialog(new CommsManagerRequest(
                            new JObject
                            {
                                ["version"] = 1,
                                ["channels"] = new JArray
                                {
                                    new JObject
                                    {
                                        ["id"] = "plc_main",
                                        ["name"] = "主控 PLC",
                                        ["protocol"] = StudioCommsConfigService.ProtocolTcpClient,
                                        ["enabled"] = false,
                                        ["host"] = "127.0.0.1",
                                        ["port"] = 502,
                                        ["serialPort"] = "COM1",
                                        ["baudRate"] = 115200,
                                        ["timeoutMs"] = 3000,
                                        ["framing"] = "CrLf",
                                        ["note"] = "离线配置示例"
                                    }
                                }
                            },
                            false)),
                        size.Key,
                        size.Value,
                        "b2b-e2e-comms-manager-" + size.Key + "x" + size.Value + ".png");

                    var sampleVars = new VariableTable();
                    sampleVars.Numbers["score"] = 88.5;
                    sampleVars.Integers["counter"] = 3;
                    sampleVars.Flags["okFlag"] = true;
                    sampleVars.Text["partNo"] = "P-6418";
                    CaptureManagerDialogShot(
                        new VariableManagerDialog(new VariableManagerRequest("流程1", sampleVars, Array.Empty<ProjectNode>(), false)),
                        size.Key,
                        size.Value,
                        "b2b-e2e-variable-manager-" + size.Key + "x" + size.Value + ".png");
                }
            });
        }

        private static void CaptureManagerDialogShot(VeyoraDialogWindow dialog, int hostWidth, int hostHeight, string fileName)
        {
            dialog.WindowStyle = WindowStyle.None;
            dialog.ShowInTaskbar = false;
            dialog.ShowActivated = false;
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = -4200;
            dialog.Top = -3200;
            // 在 1280x800 下按弹窗默认尺寸渲染，在 1920x1080 下按宽松尺寸渲染并验证不越界、无重叠。
            double dialogWidth = Math.Min(hostWidth - 120, hostWidth >= 1920 ? 960 : 840);
            double dialogHeight = Math.Min(hostHeight - 120, hostHeight >= 1920 ? 640 : 560);
            dialog.Width = dialogWidth;
            dialog.Height = dialogHeight;

            dialog.Show();
            try
            {
                StudioStaHelper.Pump(dialog);
                var rootVisual = VisualTreeHelper.GetChild(dialog, 0) as FrameworkElement;
                Assert.IsNotNull(rootVisual, fileName + " 必须存在根可视元素");

                Button confirmButton = dialog.Template != null ? dialog.Template.FindName("ConfirmButton", dialog) as Button : null;
                Button cancelButton = dialog.Template != null ? dialog.Template.FindName("CancelButton", dialog) as Button : null;
                Assert.IsNotNull(confirmButton, fileName + " 必须存在 ConfirmButton");
                Assert.IsNotNull(cancelButton, fileName + " 必须存在 CancelButton");

                B20VisualTestSurface.AssertWithinBounds(confirmButton, rootVisual, fileName + " 确定按钮");
                B20VisualTestSurface.AssertWithinBounds(cancelButton, rootVisual, fileName + " 取消按钮");
                AssertNoOverlap(confirmButton, cancelButton, rootVisual, fileName + " 确定与取消按钮不得重叠");

                SaveDualShot(dialog, (int)dialogWidth, (int)dialogHeight, fileName);
            }
            finally
            {
                dialog.Close();
            }
        }

        private static void SaveDualShot(Window window, int width, int height, string fileName)
        {
            string runShotPath = B20VisualTestSurface.CaptureToPng(window, width, height, fileName);
            string sharedShotPath = Path.Combine(SharedShotsDirectory, fileName);
            File.Copy(runShotPath, sharedShotPath, overwrite: true);
            var info = new FileInfo(sharedShotPath);
            Assert.IsTrue(info.Exists && info.Length > 4096, "离屏截图文件必须有效且非空白：" + sharedShotPath);
        }

        private static void VerifyCancelZeroDirtyThenCommit<TEditor>(
            B2bE2EHarness h,
            string nodeName,
            Action<TEditor> mutate,
            Action<ProjectNode> assertCommitted)
            where TEditor : class, IStudioOperatorEditor
        {
            FlowNodeViewModel node = h.NodeByName(nodeName);
            string originalJson = node.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None);
            string originalCalibRef = node.Node.CalibrationRef;

            // 1) 修改后取消 -> 零脏写。
            h.Vm.OpenNodeParametersCommand.Execute(node);
            var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
            var editor = host.Session.Editor as TEditor;
            Assert.IsNotNull(editor, nodeName + " 编辑器类型不匹配");
            mutate(editor);
            h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
            Assert.IsTrue(h.Vm.RequestCloseActiveEditor(), nodeName + " 取消关闭必须成功");
            Assert.AreEqual(originalJson, node.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None), nodeName + " 取消后参数必须零改动");
            Assert.AreEqual(originalCalibRef, node.Node.CalibrationRef, nodeName + " 取消后 CalibrationRef 必须零改动");

            // 2) 重新打开修改并确定 -> 原子写回并标脏。
            h.Vm.OpenNodeParametersCommand.Execute(node);
            var host2 = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
            var editor2 = host2.Session.Editor as TEditor;
            Assert.IsNotNull(editor2);
            mutate(editor2);
            host2.ConfirmCommand.Execute(null);
            Assert.IsFalse(h.Vm.IsParameterPopupVisible, nodeName + " 确定提交后编辑器必须关闭");
            assertCommitted(node.Node);
        }

        private static void AddCalibPoint(CalibCoordOperatorEditorViewModel editor, double px, double py, double rx, double ry)
        {
            CalibCoordCalibrationPointRow row = editor.AddPoint();
            row.PixelX = px.ToString(System.Globalization.CultureInfo.InvariantCulture);
            row.PixelY = py.ToString(System.Globalization.CultureInfo.InvariantCulture);
            row.RobotX = rx.ToString(System.Globalization.CultureInfo.InvariantCulture);
            row.RobotY = ry.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static double ReadNumericOutput(StudioWindowViewModel vm, FlowNodeViewModel node, string portName)
        {
            StudioNodeRunSnapshot snap;
            Assert.IsTrue(vm.LastNodeSnapshots.TryGetValue(node.NodeId, out snap), "缺少节点运行快照：" + node.NodeId);
            Assert.AreEqual(StudioNodeRunState.Ok, snap.State, "节点未运行成功：" + node.NodeId);
            vm.SelectNodeCommand.Execute(node);
            PortRowViewModel port = vm.SelectedNodeOutputRows.FirstOrDefault(p => string.Equals(p.Name, portName, StringComparison.Ordinal));
            Assert.IsNotNull(port, "缺少输出端口：" + node.NodeId + ":" + portName);
            double parsed;
            Assert.IsTrue(
                double.TryParse(port.ValueText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsed),
                "端口值无法解析为数值：" + node.NodeId + ":" + portName + "=" + port.ValueText);
            return parsed;
        }

        private static bool ReadConditionOutcome(StudioWindowViewModel vm, string nodeId)
        {
            StudioNodeRunSnapshot snap;
            Assert.IsTrue(vm.LastNodeSnapshots.TryGetValue(nodeId, out snap), "缺少节点运行快照：" + nodeId);
            Assert.AreEqual(StudioNodeRunState.Ok, snap.State, "条件节点未运行成功：" + nodeId);
            Assert.IsTrue(snap.ConditionOutcome.HasValue, "条件节点运行快照必须包含 ConditionOutcome");
            return snap.ConditionOutcome.Value;
        }

        private static void AssertNoOverlap(FrameworkElement first, FrameworkElement second, FrameworkElement container, string message)
        {
            Rect rectA = B20VisualTestSurface.BoundsRelativeTo(first, container);
            Rect rectB = B20VisualTestSurface.BoundsRelativeTo(second, container);
            Rect intersection = Rect.Intersect(rectA, rectB);
            bool overlaps = !intersection.IsEmpty && intersection.Width > 0.5 && intersection.Height > 0.5;
            Assert.IsFalse(overlaps, message + "：A=" + rectA + "，B=" + rectB);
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

        private static void CreateCircleSamplePng(string path, int width, int height, int cx, int cy, int radius)
        {
            byte[] pixels = new byte[width * height];
            int r2 = radius * radius;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int dx = x - cx;
                    int dy = y - cy;
                    pixels[(y * width) + x] = (dx * dx) + (dy * dy) <= r2 ? (byte)220 : (byte)40;
                }
            }

            BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream fs = File.Create(path))
            {
                encoder.Save(fs);
            }
        }

        /// <summary>B-2b 总装端到端夹具：与 App.xaml.cs 等价的 15/15 算子组合根接线。</summary>
        private sealed class B2bE2EHarness : IDisposable
        {
            private bool _disposed;

            public B2bE2EHarness()
            {
                WorkDirectory = StudioTestEnv.CreateTempDirectory("b2b-e2e");
                Dialogs = new FakeDialogService();
                Gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(WorkDirectory));
                Descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                DropService = new ToolNodeCreationService(Descriptors);

                StudioWindowViewModel viewModel = null;
                var bindings = new StudioOperatorEditorHostBindings
                {
                    PickImageFile = initialDirectory => Dialogs.ShowOpenImageFileDialog(initialDirectory),
                    PickFolder = initialDirectory => Dialogs.ShowSelectFolderDialog(initialDirectory),
                    NinePointCalibrationService = new NinePointCalibrationService(),
                    FlowVariableNamesProvider = () => viewModel != null ? viewModel.GetCurrentFlowVariableNames() : null,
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
                    null,
                    session => new StudioDebugRunOptions(
                        session != null && !string.IsNullOrWhiteSpace(session.ResourceRoot) ? session.ResourceRoot : WorkDirectory,
                        NodeFailurePolicy.StopOnFailure),
                    registry);
                Vm = viewModel;
            }

            public string WorkDirectory { get; }

            public FakeDialogService Dialogs { get; }

            public StudioProjectSessionGateway Gateway { get; }

            public IReadOnlyList<VisionToolDescriptor> Descriptors { get; }

            public ToolNodeCreationService DropService { get; }

            public StudioWindowViewModel Vm { get; }

            public FlowNodeViewModel NodeByName(string name)
            {
                return Vm.Nodes.First(node => string.Equals(node.Name, name, StringComparison.Ordinal));
            }

            public FlowNodeViewModel DropTool(string toolTypeId, double x, double y)
            {
                var surface = new DropSurface(x, y, 1600, 1000, 0, 0, 1.0);
                ToolDropResult drop = DropService.CreateNode(Vm.Session, Vm.SelectedFlow.Flow, toolTypeId, surface);
                Assert.IsTrue(drop.IsCreated, "拖入工具失败：" + toolTypeId + " -> " + drop.ErrorMessage);
                Assert.IsTrue(Vm.ApplyDroppedNode(drop), "应用拖入节点失败：" + toolTypeId);
                return Vm.Nodes.First(n => string.Equals(n.NodeId, drop.Node.Id, StringComparison.Ordinal));
            }

            public void OpenCleanProject(string path)
            {
                Dialogs.OpenPaths.Enqueue(path);
                Vm.OpenProjectCommand.Execute(null);
                Assert.IsTrue(Vm.HasProject, "前置：工程必须成功打开");
                Assert.AreEqual(0, Dialogs.ErrorTitles.Count, "打开工程不应出现错误：" + string.Join("；", Dialogs.ErrorTitles));
                Assert.IsFalse(Vm.IsDirty, "前置：新打开工程应为干净状态");
            }

            public string CreateTenOperatorsProjectFile(string fileName)
            {
                string sampleImagePath = Path.Combine(WorkDirectory, "ten-ops-sample.png");
                if (!File.Exists(sampleImagePath))
                {
                    CreateCircleSamplePng(sampleImagePath, 320, 240, 160, 120, 45);
                }

                string targetPath = Path.Combine(WorkDirectory, fileName);
                string seedDir = Path.Combine(WorkDirectory, "seed-ten-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                Directory.CreateDirectory(seedDir);
                using (var seed = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(seedDir)))
                {
                    StudioProjectSessionData created = seed.CreateNew();
                    ProjectFlow<JObject> flow = created.Document.Flows[0];
                    flow.Name = "流程1";
                    flow.Variables.Integers["counter"] = 1;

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
                            ["mForRead"] = true
                        }
                    });
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_buildpp",
                        Name = "点点构建0",
                        ToolTypeId = ToolTypeIds.BuildPp,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mImages"] = "@n_cam:Image",
                            ["mPointX1"] = "10",
                            ["mPointY1"] = "20",
                            ["mPointX2"] = "50",
                            ["mPointY2"] = "60"
                        }
                    });
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_luma",
                        Name = "亮度检查0",
                        ToolTypeId = ToolTypeIds.LumaCheck,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mImages"] = "@n_cam:Image",
                            ["mMinThreshod"] = 0.0,
                            ["mMaxThreshod"] = 255.0
                        }
                    });
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_affine",
                        Name = "仿射变换0",
                        ToolTypeId = ToolTypeIds.AffineTransform,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mFormX"] = "0",
                            ["mFormY"] = "0",
                            ["mFormR"] = "0",
                            ["mToX"] = "10",
                            ["mToY"] = "20",
                            ["mToR"] = "0",
                            ["mAngleDisplayUnit"] = "rad"
                        }
                    });
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_mcalib",
                        Name = "测量标定0",
                        ToolTypeId = ToolTypeIds.MeasureCalib,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mImages"] = "@n_cam:Image",
                            ["BoardType"] = 0,
                            ["Threshold"] = 60.0,
                            ["Distance"] = 1.0
                        }
                    });
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_calibcoord",
                        Name = "九点标定0",
                        ToolTypeId = ToolTypeIds.CalibCoord,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mPointType"] = "九点",
                            ["mCalType"] = "平移",
                            ["mCamerType"] = "固定相机",
                            ["mAngleType"] = "度"
                        }
                    });
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_compute",
                        Name = "数据计算0",
                        ToolTypeId = ToolTypeIds.DataCompute,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["expression"] = "1 + 2",
                            ["output"] = string.Empty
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
                            ["mDelayTime"] = 50
                        }
                    });
                    flow.Nodes.Add(new ConditionBlockNode
                    {
                        Id = "n_cond",
                        Name = "条件分支0",
                        ToolTypeId = ToolTypeIds.Condition,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mFuncStr1"] = "10",
                            ["mFuncType1"] = "大于",
                            ["mFuncData1"] = "5"
                        }
                    });
                    flow.Nodes.Add(new LoopBlockNode
                    {
                        Id = "n_loop",
                        Name = "循环块0",
                        ToolTypeId = ToolTypeIds.Loop,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["mForMode"] = "递增",
                            ["mStarStr"] = "0",
                            ["mOverStr"] = "3",
                            ["maxIterations"] = 100
                        }
                    });
                    flow.Nodes.Add(new ProjectNode
                    {
                        Id = "n_assign",
                        Name = "变量赋值0",
                        ToolTypeId = ToolTypeIds.Assign,
                        IsEnabled = true,
                        Parameters = new JObject
                        {
                            ["target"] = "counter",
                            ["valueType"] = "Integer",
                            ["value"] = 2
                        }
                    });

                    seed.Save(created, targetPath);
                }

                return targetPath;
            }

            public string CreateReadOnlyProtectedProjectFile(string fileName)
            {
                string targetPath = Path.Combine(WorkDirectory, fileName);
                string seedDir = Path.Combine(WorkDirectory, "seed-ro-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                Directory.CreateDirectory(seedDir);
                using (var seed = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(seedDir)))
                {
                    StudioProjectSessionData created = seed.CreateNew();
                    created.Document.Flows[0].Nodes.Add(new ProjectNode
                    {
                        Id = "n_ro_custom",
                        Name = "只读未知节点0",
                        ToolTypeId = "custom.readonly.trigger",
                        IsEnabled = true,
                        Parameters = new JObject()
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
                Gateway.Dispose();
                StudioTestEnv.DeleteDirectoryQuietly(WorkDirectory);
            }
        }
    }
}
