using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.MeasureCircle;
using Veyora.Studio.Wpf.Editors.PositionCorrection;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2a 04-poscorr-circle 定向测试：
    /// 1. PositionCorrection 编辑器读写往返、未知历史键原位保留、角度单位动态明示、一键创建基准成功/失败路径、校验拦截与首错聚焦；
    /// 2. MeasureCircle 编辑器读写往返、未知键保留、圆卡尺 DTO 双向同步（零演示几何值硬编码）、参数校验；
    /// 3. DisplayOverlay 阶段自绑定自身 CenterX/CenterY、显示配置变更仅触发重绘回调不跑算子不写历史；
    /// 4. 取消/关闭脏确认零脏写、只读保护零脏写；
    /// 5. STA 离屏渲染、控件存在性与首错字段真实聚焦。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B2aPositionCorrectionAndCircleEditorTests
    {
        private static readonly string[] ExpectedPositionTabs = { "basic", "limits" };
        private static readonly string[] ExpectedCircleTabs = { "basic", "caliper", "display" };

        // =====================================================================================
        // PositionCorrection
        // =====================================================================================

        [TestMethod]
        public void PositionCorrection_ReadWriteRoundTrip_PreservesUnknownKeys_AndMarksUnits()
        {
            ProjectNode node = CreatePositionCorrectionNode("n_0005", "位置修正0", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mUseCoord"] = false,
                ["mCoordName"] = "数据链接",
                ["mPositionX"] = "12.5",
                ["mPositionY"] = "$offsetY",
                ["mPositionPhi"] = "90",
                ["mAngleInDegrees"] = true,
                ["mCorrectImage"] = false,
                ["mReference"] = new JObject
                {
                    ["X"] = 10.5,
                    ["Y"] = 20.25,
                    ["Phi"] = 0.5,
                    ["Status"] = true,
                    ["LegacyRefNote"] = "keep-reference-note"
                },
                ["mMaxOffsetX"] = 5.0,
                ["mMaxOffsetY"] = 6.0,
                ["mMaxOffsetPhi"] = 1.25,
                ["mHistoryKey"] = "legacy-value",
                ["mHistoryObject"] = new JObject { ["nested"] = 42 }
            });

            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var session = new OperatorEditorSession("测试流程", node, false, null, descriptors[ToolTypeIds.PositionCorrection], null);
            var factory = new PositionCorrectionOperatorEditorFactory();
            var editor = (PositionCorrectionOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 初始加载：只读解析，不改草稿、不标脏。
            Assert.AreEqual(ToolTypeIds.PositionCorrection, editor.ToolTypeId);
            Assert.IsFalse(editor.IsReadOnlyFallback);
            Assert.IsFalse(editor.IsReadOnly);
            Assert.IsFalse(session.IsDirty, "仅打开编辑器不得改动草稿或标脏");
            Assert.AreEqual("@n_0001:Image", editor.ImageLink);
            Assert.IsFalse(editor.UseCoord);
            Assert.AreEqual(string.Empty, editor.CoordLink);
            Assert.AreEqual(ParameterValueMode.Literal, editor.PositionXMode);
            Assert.AreEqual("12.5", editor.PositionXLiteralText);
            Assert.AreEqual(ParameterValueMode.Link, editor.PositionYMode);
            Assert.AreEqual("$offsetY", editor.PositionYLinkExpression);
            Assert.AreEqual(ParameterValueMode.Literal, editor.PositionPhiMode);
            Assert.AreEqual("90", editor.PositionPhiLiteralText);
            Assert.IsTrue(editor.AngleInDegrees);
            Assert.AreEqual("deg", editor.PositionPhiUnit);
            Assert.AreEqual("10.5", editor.ReferenceXText);
            Assert.AreEqual("20.25", editor.ReferenceYText);
            Assert.AreEqual("0.5", editor.ReferencePhiRadText);
            Assert.IsTrue(editor.ReferenceStatusText.Contains("基准已就绪"));
            Assert.AreEqual("5", editor.MaxOffsetXText);
            Assert.AreEqual("6", editor.MaxOffsetYText);
            Assert.AreEqual("1.25", editor.MaxOffsetPhiText);

            // 角度单位随 mAngleInDegrees 动态明示；基准 Phi 恒为 rad、限幅 Phi 恒为 deg。
            editor.AngleInDegrees = false;
            Assert.AreEqual("rad", editor.PositionPhiUnit);
            Assert.IsTrue(editor.PositionPhiUnitHint.Contains("rad"));
            editor.AngleInDegrees = true;
            Assert.AreEqual("deg", editor.PositionPhiUnit);
            Assert.IsTrue(editor.PositionPhiUnitHint.Contains("deg"));
            Assert.IsTrue(editor.PositionPhiUnitHint.Contains("恒为 rad"));
            Assert.IsTrue(editor.PositionPhiUnitHint.Contains("恒为 deg"));

            // 修改各字段：草稿原位写入、未知键保留。
            editor.UseCoord = true;
            editor.CoordLink = "@n_0002:Coord";
            editor.CorrectImage = true;
            editor.PositionXLiteralText = "33.75";
            editor.PositionYMode = ParameterValueMode.Link;
            editor.PositionYLinkExpression = "$offsetY";
            editor.PositionPhiLiteralText = "45.5";
            editor.ReferenceXText = "111.5";
            editor.ReferenceYText = "222.25";
            editor.ReferencePhiRadText = "0.7853981633974483";
            editor.MaxOffsetXText = "3.5";
            editor.MaxOffsetYText = "4.5";
            editor.MaxOffsetPhiText = "2.25";

            Assert.IsTrue(session.IsDirty);
            JObject draft = session.DraftNode.Parameters;
            Assert.AreEqual("@n_0001:Image", (string)draft["mImages"]);
            Assert.AreEqual(true, (bool)draft["mUseCoord"]);
            Assert.AreEqual("@n_0002:Coord", (string)draft["mCoordName"]);
            Assert.AreEqual("33.75", (string)draft["mPositionX"]);
            Assert.AreEqual("$offsetY", (string)draft["mPositionY"]);
            Assert.AreEqual("45.5", (string)draft["mPositionPhi"]);
            Assert.AreEqual(true, (bool)draft["mCorrectImage"]);
            Assert.AreEqual(3.5, (double)draft["mMaxOffsetX"]);
            Assert.AreEqual(4.5, (double)draft["mMaxOffsetY"]);
            Assert.AreEqual(2.25, (double)draft["mMaxOffsetPhi"]);
            JObject draftReference = (JObject)draft["mReference"];
            Assert.AreEqual(111.5, (double)draftReference["X"]);
            Assert.AreEqual(222.25, (double)draftReference["Y"]);
            Assert.AreEqual(0.7853981633974483, (double)draftReference["Phi"]);
            Assert.AreEqual(true, (bool)draftReference["Status"]);
            Assert.AreEqual("keep-reference-note", (string)draftReference["LegacyRefNote"], "mReference 内未知历史键必须原位保留");
            Assert.AreEqual("legacy-value", (string)draft["mHistoryKey"], "节点级未知历史键必须原位保留");
            Assert.AreEqual(42, (int)((JObject)draft["mHistoryObject"])["nested"]);

            // 校验并原子提交：原节点字段写回正确，未知键仍保留。
            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.IsTrue(validation.IsValid);
            Assert.IsTrue(JToken.DeepEquals(draftReference, node.Parameters["mReference"]));
            Assert.AreEqual(111.5, (double)((JObject)node.Parameters["mReference"])["X"]);
            Assert.AreEqual("keep-reference-note", (string)((JObject)node.Parameters["mReference"])["LegacyRefNote"]);
            Assert.AreEqual("legacy-value", (string)node.Parameters["mHistoryKey"]);
            Assert.AreEqual(42, (int)((JObject)node.Parameters["mHistoryObject"])["nested"]);
            Assert.AreEqual("33.75", (string)node.Parameters["mPositionX"]);
            Assert.AreEqual(2.25, (double)node.Parameters["mMaxOffsetPhi"]);
            Assert.IsFalse(session.IsDirty);

            // 切回 mAngleInDegrees=false：mPositionPhi 原文不静默换单位，mReference.Phi / mMaxOffsetPhi 保持原值。
            editor.AngleInDegrees = false;
            Assert.IsTrue(session.TryCommitToTarget(node, out validation));
            Assert.AreEqual("45.5", (string)node.Parameters["mPositionPhi"]);
            Assert.AreEqual(0.7853981633974483, (double)((JObject)node.Parameters["mReference"])["Phi"]);
            Assert.AreEqual(2.25, (double)node.Parameters["mMaxOffsetPhi"]);

            session.Dispose();
        }

        [TestMethod]
        public void PositionCorrection_ValidationBlocking_MissingOrNonFiniteReference_AndFocusFirstError()
        {
            ProjectNode node = CreatePositionCorrectionNode("n_0006", "位置修正1", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mUseCoord"] = true,
                ["mCoordName"] = "@n_0002:Coord",
                ["mCorrectImage"] = true,
                ["mMaxOffsetX"] = 0.0,
                ["mMaxOffsetY"] = 0.0,
                ["mMaxOffsetPhi"] = 0.0
            });
            string before = node.Parameters.ToString(Formatting.None);
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var session = new OperatorEditorSession("测试流程", node, false, null, descriptors[ToolTypeIds.PositionCorrection], null);
            var factory = new PositionCorrectionOperatorEditorFactory();
            var editor = (PositionCorrectionOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // mReference 缺失：确定被拦截，首错定位 mReference / basic，原节点零改动。
            OperatorEditorValidationSummary validation;
            Assert.IsFalse(session.TryCommitToTarget(node, out validation));
            Assert.IsFalse(validation.IsValid);
            Assert.IsNotNull(validation.FirstError);
            Assert.AreEqual("mReference", validation.FirstError.FieldKey);
            Assert.AreEqual("basic", validation.FirstError.TabKey);
            Assert.AreEqual("POSCORR_REFERENCE_MISSING", validation.FirstError.ErrorCode);
            Assert.AreEqual(before, node.Parameters.ToString(Formatting.None), "校验失败必须保证原节点零改动");
            Assert.IsTrue(editor.ReferenceHasError);
            Assert.AreEqual(validation.FirstError.Message, editor.ReferenceErrorMessage);

            // 在 STA 线程验证真实聚焦首错字段（ReferenceXBox）。
            StudioStaHelper.Run(() =>
            {
                IReadOnlyList<OperatorEditorTabDescriptor> tabs = editor.Tabs;
                Assert.AreEqual(ExpectedPositionTabs.Length, tabs.Count);
                Assert.AreEqual("basic", tabs[0].TabKey);
                Assert.AreEqual("limits", tabs[1].TabKey);
                var basicView = (FrameworkElement)tabs[0].Content;
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(basicView, 900, 760);
                    Assert.IsTrue(editor.TryFocusField("basic", "mReference"), "mReference 字段必须可聚焦");
                    var referenceXBox = (TextBox)basicView.FindName("ReferenceXBox");
                    Assert.IsNotNull(referenceXBox);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(window), referenceXBox)
                            || referenceXBox.IsKeyboardFocusWithin
                            || referenceXBox.IsFocused,
                        "定位首错必须把键盘焦点移到基准参考位姿 X 输入框");
                    Assert.IsTrue(editor.TryFocusField("limits", "mMaxOffsetPhi"));
                    Assert.IsNotNull(basicView.FindName("MaxOffsetPhiBox"));
                }
                finally
                {
                    if (window != null)
                    {
                        window.Close();
                    }
                }
            });

            // mReference 含非有限数：同样拦截。
            editor.ReferenceXText = "1.5";
            editor.ReferenceYText = "2.5";
            editor.ReferencePhiRadText = "NaN";
            OperatorEditorValidationSummary invalidSummary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(invalidSummary.IsValid);
            Assert.AreEqual("POSCORR_REFERENCE_INVALID", invalidSummary.FirstError.ErrorCode);
            Assert.AreEqual("mReference", invalidSummary.FirstError.FieldKey);
            Assert.AreEqual("basic", invalidSummary.FirstError.TabKey);
            Assert.IsFalse(session.TryCommitToTarget(node, out validation));
            Assert.AreEqual(before, node.Parameters.ToString(Formatting.None));

            // 其他字段校验：缺少 mCoordName / mImages、负限幅、非法位置直接值。
            editor.ReferencePhiRadText = "0.25";
            editor.CoordLink = "数据链接";
            editor.ImageLink = string.Empty;
            editor.MaxOffsetXText = "-1";
            editor.MaxOffsetPhiText = "abc";
            OperatorEditorValidationSummary extraSummary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(extraSummary.IsValid);
            Assert.IsTrue(ContainsIssue(extraSummary, "mCoordName", "basic", "POSCORR_COORD_REQUIRED"));
            Assert.IsTrue(ContainsIssue(extraSummary, "mImages", "basic", "POSCORR_IMAGE_REQUIRED"));
            Assert.IsTrue(ContainsIssue(extraSummary, "mMaxOffsetX", "limits", "POSCORR_MAX_OFFSET_INVALID"));
            Assert.IsTrue(ContainsIssue(extraSummary, "mMaxOffsetPhi", "limits", "POSCORR_MAX_OFFSET_INVALID"));
            session.Dispose();
        }

        [TestMethod]
        public async Task PositionCorrection_CreateReferenceFromUpstream_SuccessAndFailurePaths_PreserveOrFillReference()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            const string nodeJson = "{\"mImages\":\"@n_0001:Image\",\"mUseCoord\":true,\"mCoordName\":\"@n_0002:Coord\",\"mCorrectImage\":true,\"mMaxOffsetX\":0,\"mMaxOffsetY\":0,\"mMaxOffsetPhi\":0}";

            // 成功路径：应用 X=ColumnPx, Y=RowPx, Phi=AngleRad(rad), Status=true，并标脏草稿。
            var pose = new ImagePosePx(120.5, 340.25, 0.125);
            var successFactory = new PositionCorrectionOperatorEditorFactory(ct => Task.FromResult<ImagePosePx?>(pose));
            ProjectNode successNode = CreatePositionCorrectionNode("n_0007", "位置修正2", JObject.Parse(nodeJson));
            var successSession = new OperatorEditorSession("测试流程", successNode, false, null, descriptors[ToolTypeIds.PositionCorrection], null);
            var successEditor = (PositionCorrectionOperatorEditorViewModel)successFactory.CreateStudioEditor(successSession.Context);
            successSession.AttachEditor(successEditor);

            Assert.AreEqual("尚未创建基准", successEditor.ReferenceStatusText);
            Assert.IsTrue(await successEditor.CreateReferenceFromUpstreamAsync());
            Assert.AreEqual("340.25", successEditor.ReferenceXText, "X 应为上游位姿 ColumnPx");
            Assert.AreEqual("120.5", successEditor.ReferenceYText, "Y 应为上游位姿 RowPx");
            Assert.AreEqual("0.125", successEditor.ReferencePhiRadText, "Phi 应为上游位姿 AngleRad（rad）");
            Assert.AreEqual("基准已就绪（Status=true）", successEditor.ReferenceStatusText);
            Assert.IsTrue(successEditor.CaptureStatusText.Contains("已从当前上游位姿创建基准"));
            Assert.IsTrue(successSession.IsDirty, "一键创建基准成功后必须标脏草稿");
            var draftReference = (JObject)successSession.DraftNode.Parameters["mReference"];
            Assert.AreEqual(340.25, (double)draftReference["X"]);
            Assert.AreEqual(120.5, (double)draftReference["Y"]);
            Assert.AreEqual(0.125, (double)draftReference["Phi"]);
            Assert.AreEqual(true, (bool)draftReference["Status"]);
            OperatorEditorValidationSummary successValidation;
            Assert.IsTrue(successSession.TryCommitToTarget(successNode, out successValidation), successValidation.FirstError != null ? successValidation.FirstError.Message : string.Empty);
            Assert.AreEqual(340.25, (double)((JObject)successNode.Parameters["mReference"])["X"]);
            successSession.Dispose();

            // 下游失败路径：均不得污染已有基准。
            JObject existingReference = new JObject { ["X"] = 1.5, ["Y"] = 2.5, ["Phi"] = 0.25, ["Status"] = true };
            ProjectNode failureNode = CreatePositionCorrectionNode("n_0008", "位置修正3", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mUseCoord"] = true,
                ["mCoordName"] = "@n_0002:Coord",
                ["mCorrectImage"] = true,
                ["mReference"] = existingReference
            });

            // 1) 无可用上游位姿（返回 null）。
            var nullFactory = new PositionCorrectionOperatorEditorFactory(ct => Task.FromResult<ImagePosePx?>(null));
            var nullSession = new OperatorEditorSession("测试流程", failureNode, false, null, descriptors[ToolTypeIds.PositionCorrection], null);
            var nullEditor = (PositionCorrectionOperatorEditorViewModel)nullFactory.CreateStudioEditor(nullSession.Context);
            nullSession.AttachEditor(nullEditor);
            Assert.IsFalse(await nullEditor.CreateReferenceFromUpstreamAsync());
            Assert.IsTrue(nullEditor.CaptureStatusText.Contains("没有可用的上游位姿"));
            AssertReferencePreserved(failureNode, nullEditor, nullSession);

            // 2) 上游位姿含非有限数值。
            var nanFactory = new PositionCorrectionOperatorEditorFactory(ct => Task.FromResult<ImagePosePx?>(new ImagePosePx(double.NaN, 10.0, 0.0)));
            var nanSession = new OperatorEditorSession("测试流程", failureNode, false, null, descriptors[ToolTypeIds.PositionCorrection], null);
            var nanEditor = (PositionCorrectionOperatorEditorViewModel)nanFactory.CreateStudioEditor(nanSession.Context);
            nanSession.AttachEditor(nanEditor);
            Assert.IsFalse(await nanEditor.CreateReferenceFromUpstreamAsync());
            Assert.IsTrue(nanEditor.CaptureStatusText.Contains("非有限数值"));
            AssertReferencePreserved(failureNode, nanEditor, nanSession);

            // 3) 读取回调抛出异常。
            var throwingFactory = new PositionCorrectionOperatorEditorFactory(ct => Task.FromException<ImagePosePx?>(new InvalidOperationException("模拟上游未运行")));
            var throwingSession = new OperatorEditorSession("测试流程", failureNode, false, null, descriptors[ToolTypeIds.PositionCorrection], null);
            var throwingEditor = (PositionCorrectionOperatorEditorViewModel)throwingFactory.CreateStudioEditor(throwingSession.Context);
            throwingSession.AttachEditor(throwingEditor);
            Assert.IsFalse(await throwingEditor.CreateReferenceFromUpstreamAsync());
            Assert.IsTrue(throwingEditor.CaptureStatusText.Contains("读取上游位姿失败"));
            Assert.IsTrue(throwingEditor.CaptureStatusText.Contains("模拟上游未运行"));
            AssertReferencePreserved(failureNode, throwingEditor, throwingSession);

            // 4) 未注入捕获回调。
            var noCallbackFactory = new PositionCorrectionOperatorEditorFactory();
            var noCallbackSession = new OperatorEditorSession("测试流程", failureNode, false, null, descriptors[ToolTypeIds.PositionCorrection], null);
            var noCallbackEditor = (PositionCorrectionOperatorEditorViewModel)noCallbackFactory.CreateStudioEditor(noCallbackSession.Context);
            noCallbackSession.AttachEditor(noCallbackEditor);
            Assert.IsFalse(await noCallbackEditor.CreateReferenceFromUpstreamAsync());
            Assert.IsTrue(noCallbackEditor.CaptureStatusText.Contains("未接入上游位姿捕获回调"));
            AssertReferencePreserved(failureNode, noCallbackEditor, noCallbackSession);

            // 5) 命令链：已完成的捕获任务同步更新字段。
            ProjectNode commandNode = CreatePositionCorrectionNode("n_0009", "位置修正4", JObject.Parse(nodeJson));
            var commandSession = new OperatorEditorSession("测试流程", commandNode, false, null, descriptors[ToolTypeIds.PositionCorrection], null);
            var commandEditor = (PositionCorrectionOperatorEditorViewModel)successFactory.CreateStudioEditor(commandSession.Context);
            commandSession.AttachEditor(commandEditor);
            Assert.IsTrue(commandEditor.CreateReferenceFromUpstreamCommand.CanExecute(null));
            commandEditor.CreateReferenceFromUpstreamCommand.Execute(null);
            Assert.AreEqual("340.25", commandEditor.ReferenceXText);
            Assert.IsTrue(commandSession.IsDirty);
            commandSession.Dispose();
        }

        // =====================================================================================
        // MeasureCircle
        // =====================================================================================

        [TestMethod]
        public void MeasureCircle_ReadWriteRoundTrip_PreservesUnknownKeys_AndCaliperDtoSync()
        {
            ProjectNode node = CreateMeasureCircleNode("n_0010", "测圆0", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mCoordName"] = "@n_0002:Coord",
                ["m_IsCorrect"] = true,
                ["mIntCircle"] = new JObject
                {
                    ["CenterX"] = 123.5,
                    ["CenterY"] = 234.25,
                    ["Radius"] = 40.5,
                    ["StartPhi"] = 0.0,
                    ["EndPhi"] = 6.283185307179586,
                    ["PointOrder"] = "positive",
                    ["Status"] = true,
                    ["Type"] = "Circle",
                    ["Color"] = "#FF00FF",
                    ["LegacyCircleNote"] = "keep-circle-note"
                },
                ["mMeasInfo"] = new JObject
                {
                    ["Length1"] = 8.25,
                    ["Length2"] = 4.5,
                    ["MeasDis"] = 3.0,
                    ["PointsOrder"] = 1,
                    ["Threshold"] = 25.0,
                    ["LegacyMeasNote"] = "keep-meas-note"
                },
                ["mDisplayOverlay"] = new JObject
                {
                    ["Annotation"] = true,
                    ["LegacyOverlayNote"] = "keep-overlay-note"
                },
                ["mLegacyTop"] = "keep-top"
            });

            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var caliperHistory = new List<CircleCaliperGeometryDto>();
            var displayHistory = new List<MeasureCircleDisplayConfig>();
            var factory = new MeasureCircleOperatorEditorFactory(displayHistory.Add, caliperHistory.Add);
            var session = new OperatorEditorSession("测试流程", node, false, null, descriptors[ToolTypeIds.MeasureCircle], null);
            var editor = (MeasureCircleOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 初始加载：不标脏草稿；初始几何已通过回调推送画布。
            Assert.AreEqual(ToolTypeIds.MeasureCircle, editor.ToolTypeId);
            Assert.IsFalse(editor.IsReadOnlyFallback);
            Assert.IsFalse(session.IsDirty, "仅打开测圆编辑器不得改动草稿或标脏");
            Assert.AreEqual("@n_0001:Image", editor.ImageLink);
            Assert.AreEqual("@n_0002:Coord", editor.CoordLink);
            Assert.IsTrue(editor.IsCorrect);
            Assert.AreEqual(1, caliperHistory.Count, "打开编辑器时应向画布推送一次当前圆卡尺几何");
            CircleCaliperGeometryDto initial = caliperHistory[0];
            Assert.AreEqual(123.5, initial.CenterXPx);
            Assert.AreEqual(234.25, initial.CenterYPx);
            Assert.AreEqual(40.5, initial.RadiusPx);
            Assert.AreEqual(8.25, initial.HalfLength1Px);
            Assert.AreEqual(4.5, initial.HalfLength2Px);
            Assert.AreEqual(0.0, initial.StartPhiRad);
            Assert.AreEqual(6.283185307179586, initial.EndPhiRad);
            Assert.AreEqual(3.0, initial.CaliperSpacingPx);
            Assert.AreEqual(32.25, initial.InnerRadiusPx);
            Assert.AreEqual(48.75, initial.OuterRadiusPx);
            Assert.AreEqual("32.25", editor.InnerRadiusText);
            Assert.AreEqual("48.75", editor.OuterRadiusText);

            // 编辑几何与卡尺参数：回调推送、草稿写入、未知键原位保留。
            editor.CenterXText = "150.75";
            editor.CenterYText = "260.5";
            editor.RadiusText = "50.25";
            editor.StartPhiRadText = "0.1";
            editor.EndPhiRadText = "3.141592653589793";
            editor.PointOrder = "negative";
            editor.CircleStatus = false;
            editor.CircleColor = "#00FF00";
            editor.Length1Text = "10.5";
            editor.Length2Text = "5.25";
            editor.MeasDisText = "2.5";
            editor.PointsOrderText = "2";
            editor.ThresholdText = "30";

            Assert.IsTrue(caliperHistory.Count > 1, "编辑圆卡尺几何必须触发 onDraftCaliperChanged 回调");
            CircleCaliperGeometryDto edited = caliperHistory[caliperHistory.Count - 1];
            Assert.AreEqual(150.75, edited.CenterXPx);
            Assert.AreEqual(260.5, edited.CenterYPx);
            Assert.AreEqual(50.25, edited.RadiusPx);
            Assert.AreEqual(10.5, edited.HalfLength1Px);
            Assert.AreEqual(5.25, edited.HalfLength2Px);
            Assert.AreEqual(0.1, edited.StartPhiRad);
            Assert.AreEqual(3.141592653589793, edited.EndPhiRad);
            Assert.AreEqual(2.5, edited.CaliperSpacingPx);
            Assert.AreEqual(39.75, edited.InnerRadiusPx);
            Assert.AreEqual(60.75, edited.OuterRadiusPx);
            Assert.AreEqual("39.75", editor.InnerRadiusText);
            Assert.AreEqual("60.75", editor.OuterRadiusText);
            Assert.AreEqual(0, displayHistory.Count, "编辑圆卡尺几何不得误触发显示配置回调");

            Assert.IsTrue(session.IsDirty);
            JObject draft = session.DraftNode.Parameters;
            Assert.AreEqual("@n_0001:Image", (string)draft["mImages"]);
            Assert.AreEqual("@n_0002:Coord", (string)draft["mCoordName"]);
            Assert.AreEqual(true, (bool)draft["m_IsCorrect"]);
            JObject circle = (JObject)draft["mIntCircle"];
            Assert.AreEqual(150.75, (double)circle["CenterX"]);
            Assert.AreEqual(260.5, (double)circle["CenterY"]);
            Assert.AreEqual(50.25, (double)circle["Radius"]);
            Assert.AreEqual(0.1, (double)circle["StartPhi"]);
            Assert.AreEqual(3.141592653589793, (double)circle["EndPhi"]);
            Assert.AreEqual("negative", (string)circle["PointOrder"]);
            Assert.AreEqual(false, (bool)circle["Status"]);
            Assert.AreEqual("#00FF00", (string)circle["Color"]);
            Assert.AreEqual("keep-circle-note", (string)circle["LegacyCircleNote"], "mIntCircle 内未知历史键必须原位保留");
            JObject measure = (JObject)draft["mMeasInfo"];
            Assert.AreEqual(10.5, (double)measure["Length1"]);
            Assert.AreEqual(5.25, (double)measure["Length2"]);
            Assert.AreEqual(2.5, (double)measure["MeasDis"]);
            Assert.AreEqual(2, (int)measure["PointsOrder"]);
            Assert.AreEqual(30.0, (double)measure["Threshold"]);
            Assert.AreEqual("keep-meas-note", (string)measure["LegacyMeasNote"], "mMeasInfo 内未知历史键必须原位保留");
            Assert.AreEqual("keep-top", (string)draft["mLegacyTop"], "节点级未知历史键必须原位保留");
            Assert.AreEqual("keep-overlay-note", (string)((JObject)draft["mDisplayOverlay"])["LegacyOverlayNote"]);

            // 提交写回并保持未知键。
            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.AreEqual(150.75, (double)((JObject)node.Parameters["mIntCircle"])["CenterX"]);
            Assert.AreEqual("keep-circle-note", (string)((JObject)node.Parameters["mIntCircle"])["LegacyCircleNote"]);
            Assert.AreEqual("keep-meas-note", (string)((JObject)node.Parameters["mMeasInfo"])["LegacyMeasNote"]);
            Assert.AreEqual("keep-top", (string)node.Parameters["mLegacyTop"]);
            Assert.AreEqual("keep-overlay-note", (string)((JObject)node.Parameters["mDisplayOverlay"])["LegacyOverlayNote"]);
            Assert.IsFalse(session.IsDirty);

            // 零演示几何值硬编码：空白测圆节点的默认几何均来自参数缺省与用户输入。
            ProjectNode blankNode = CreateMeasureCircleNode("n_0011", "测圆空", new JObject());
            var blankSession = new OperatorEditorSession("测试流程", blankNode, false, null, descriptors[ToolTypeIds.MeasureCircle], null);
            var blankEditor = (MeasureCircleOperatorEditorViewModel)factory.CreateStudioEditor(blankSession.Context);
            blankSession.AttachEditor(blankEditor);
            Assert.AreEqual("0", blankEditor.CenterXText);
            Assert.AreEqual("0", blankEditor.CenterYText);
            Assert.AreEqual("0", blankEditor.RadiusText);
            Assert.AreEqual("0", blankEditor.Length1Text);
            Assert.AreEqual("0", blankEditor.Length2Text);
            Assert.AreEqual("0", blankEditor.MeasDisText);
            CircleCaliperGeometryDto blankDto = blankEditor.BuildCaliperGeometry();
            Assert.AreEqual(0.0, blankDto.RadiusPx);
            Assert.AreEqual(0.0, blankDto.HalfLength1Px);
            Assert.AreEqual(0.0, blankDto.HalfLength2Px);
            Assert.AreEqual(Math.PI * 2.0, blankDto.EndPhiRad);
            Assert.AreEqual(0.0, blankDto.InnerRadiusPx);
            Assert.AreEqual(0.0, blankDto.OuterRadiusPx);
            Assert.AreEqual(0.0, blankEditor.BuildCaliperGeometry().CaliperSpacingPx);

            blankSession.Dispose();
            session.Dispose();
        }

        [TestMethod]
        public void MeasureCircle_ApplyCaliperFromCanvas_BidirectionalSync_AndCaliperValidation()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var caliperHistory = new List<CircleCaliperGeometryDto>();
            var factory = new MeasureCircleOperatorEditorFactory(null, caliperHistory.Add);
            ProjectNode node = CreateMeasureCircleNode("n_0012", "测圆1", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mIntCircle"] = new JObject
                {
                    ["CenterX"] = 100.0,
                    ["CenterY"] = 120.0,
                    ["Radius"] = 30.0,
                    ["StartPhi"] = 0.0,
                    ["EndPhi"] = 6.283185307179586,
                    ["PointOrder"] = "positive",
                    ["Status"] = true,
                    ["Type"] = "Circle",
                    ["Color"] = "#00FFFF"
                },
                ["mMeasInfo"] = new JObject
                {
                    ["Length1"] = 5.0,
                    ["Length2"] = 2.5,
                    ["MeasDis"] = 1.5,
                    ["PointsOrder"] = 0,
                    ["Threshold"] = 20.0
                }
            });
            var session = new OperatorEditorSession("测试流程", node, false, null, descriptors[ToolTypeIds.MeasureCircle], null);
            var editor = (MeasureCircleOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            int initialCalls = caliperHistory.Count;
            Assert.AreEqual(1, initialCalls);

            // 1) 界面编辑 → 草稿 + 回调。
            editor.RadiusText = "35";
            Assert.AreEqual(initialCalls + 1, caliperHistory.Count);
            Assert.AreEqual(35.0, caliperHistory[caliperHistory.Count - 1].RadiusPx);
            Assert.AreEqual(30.0, caliperHistory[caliperHistory.Count - 1].InnerRadiusPx);
            Assert.AreEqual(40.0, caliperHistory[caliperHistory.Count - 1].OuterRadiusPx);
            Assert.AreEqual(35.0, (double)((JObject)session.DraftNode.Parameters["mIntCircle"])["Radius"]);
            Assert.AreEqual("30", editor.InnerRadiusText);
            Assert.AreEqual("40", editor.OuterRadiusText);

            // 2) 画布手柄回写 → 字段/草稿更新，且不回发 onDraftCaliperChanged。
            int callsBeforeApply = caliperHistory.Count;
            var canvasGeometry = new CircleCaliperGeometryDto(
                centerXPx: 210.5,
                centerYPx: 310.25,
                radiusPx: 44.0,
                halfLength1Px: 6.5,
                halfLength2Px: 3.25,
                startPhiRad: 0.25,
                endPhiRad: 2.5,
                caliperSpacingPx: 4.75);
            Assert.IsTrue(editor.ApplyCaliperFromCanvas(canvasGeometry));
            Assert.AreEqual(callsBeforeApply, caliperHistory.Count, "画布回写不得再回发 onDraftCaliperChanged 造成回路");
            Assert.AreEqual("210.5", editor.CenterXText);
            Assert.AreEqual("310.25", editor.CenterYText);
            Assert.AreEqual("44", editor.RadiusText);
            Assert.AreEqual("0.25", editor.StartPhiRadText);
            Assert.AreEqual("2.5", editor.EndPhiRadText);
            Assert.AreEqual("6.5", editor.Length1Text);
            Assert.AreEqual("3.25", editor.Length2Text);
            Assert.AreEqual("4.75", editor.MeasDisText);
            Assert.AreEqual("37.5", editor.InnerRadiusText);
            Assert.AreEqual("50.5", editor.OuterRadiusText);
            JObject draftCircle = (JObject)session.DraftNode.Parameters["mIntCircle"];
            Assert.AreEqual(210.5, (double)draftCircle["CenterX"]);
            Assert.AreEqual(310.25, (double)draftCircle["CenterY"]);
            Assert.AreEqual(44.0, (double)draftCircle["Radius"]);
            Assert.AreEqual(0.25, (double)draftCircle["StartPhi"]);
            Assert.AreEqual(2.5, (double)draftCircle["EndPhi"]);
            JObject draftMeasure = (JObject)session.DraftNode.Parameters["mMeasInfo"];
            Assert.AreEqual(6.5, (double)draftMeasure["Length1"]);
            Assert.AreEqual(3.25, (double)draftMeasure["Length2"]);
            Assert.AreEqual(4.75, (double)draftMeasure["MeasDis"]);
            Assert.IsTrue(session.IsDirty);

            // 3) 空或含非有限数值的回写必须拒绝且零改动。
            string draftBeforeReject = session.DraftNode.Parameters.ToString(Formatting.None);
            Assert.IsFalse(editor.ApplyCaliperFromCanvas(null));
            Assert.IsFalse(editor.ApplyCaliperFromCanvas(new CircleCaliperGeometryDto(double.NaN, 310.25, 44.0, 6.5, 3.25, 0.25, 2.5, 4.75)));
            Assert.AreEqual(draftBeforeReject, session.DraftNode.Parameters.ToString(Formatting.None));

            // 4) 只读会话拒绝画布回写且不改草稿。
            ProjectNode readOnlyNode = CreateMeasureCircleNode("n_0013", "测圆只读", JObject.Parse("{\"mImages\":\"@n_0001:Image\"}"));
            string readOnlyBefore = readOnlyNode.Parameters.ToString(Formatting.None);
            var readOnlySession = new OperatorEditorSession("测试流程", readOnlyNode, true, "工程只读保护", descriptors[ToolTypeIds.MeasureCircle], null);
            var readOnlyEditor = (MeasureCircleOperatorEditorViewModel)factory.CreateStudioEditor(readOnlySession.Context);
            readOnlySession.AttachEditor(readOnlyEditor);
            Assert.IsFalse(readOnlyEditor.ApplyCaliperFromCanvas(canvasGeometry));
            Assert.IsFalse(readOnlyEditor.CanEdit);
            Assert.AreEqual(readOnlyBefore, readOnlySession.DraftNode.Parameters.ToString(Formatting.None));
            readOnlyEditor.RadiusText = "99";
            Assert.AreEqual(readOnlyBefore, readOnlySession.DraftNode.Parameters.ToString(Formatting.None));
            readOnlySession.Dispose();

            // 5) 参数校验：非法半径与卡尺参数确定拦截并定位到对应页签/字段，原节点零改动。
            ProjectNode invalidNode = CreateMeasureCircleNode("n_0014", "测圆非法", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mIntCircle"] = new JObject
                {
                    ["CenterX"] = 10.0,
                    ["CenterY"] = 20.0,
                    ["Radius"] = 0.0,
                    ["StartPhi"] = 0.0,
                    ["EndPhi"] = 6.283185307179586,
                    ["PointOrder"] = "positive"
                },
                ["mMeasInfo"] = new JObject
                {
                    ["Length1"] = 0.0,
                    ["Length2"] = -1.0,
                    ["MeasDis"] = -2.0,
                    ["PointsOrder"] = -1,
                    ["Threshold"] = -5.0
                }
            });
            string invalidBefore = invalidNode.Parameters.ToString(Formatting.None);
            var invalidSession = new OperatorEditorSession("测试流程", invalidNode, false, null, descriptors[ToolTypeIds.MeasureCircle], null);
            var invalidEditor = (MeasureCircleOperatorEditorViewModel)factory.CreateStudioEditor(invalidSession.Context);
            invalidSession.AttachEditor(invalidEditor);
            OperatorEditorValidationSummary invalidSummary;
            Assert.IsFalse(invalidSession.TryCommitToTarget(invalidNode, out invalidSummary));
            Assert.IsFalse(invalidSummary.IsValid);
            Assert.AreEqual("mIntCircle", invalidSummary.FirstError.FieldKey);
            Assert.AreEqual("basic", invalidSummary.FirstError.TabKey);
            Assert.AreEqual("MC_RADIUS_INVALID", invalidSummary.FirstError.ErrorCode);
            Assert.IsTrue(ContainsIssue(invalidSummary, "mMeasInfo", "caliper", "MC_LENGTH1_INVALID"));
            Assert.IsTrue(ContainsIssue(invalidSummary, "mMeasInfo", "caliper", "MC_LENGTH2_INVALID"));
            Assert.IsTrue(ContainsIssue(invalidSummary, "mMeasInfo", "caliper", "MC_MEASDIS_INVALID"));
            Assert.IsTrue(ContainsIssue(invalidSummary, "mMeasInfo", "caliper", "MC_POINTSORDER_INVALID"));
            Assert.IsTrue(ContainsIssue(invalidSummary, "mMeasInfo", "caliper", "MC_THRESHOLD_INVALID"));
            Assert.AreEqual(invalidBefore, invalidNode.Parameters.ToString(Formatting.None), "校验失败必须保证原节点零改动");
            Assert.IsTrue(invalidEditor.CircleHasError);
            Assert.IsTrue(invalidEditor.CaliperHasError);

            invalidSession.Dispose();
            session.Dispose();
        }

        [TestMethod]
        public void MeasureCircle_DisplayOverlay_SelfBinding_AndRedrawCallbackOnly()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var flow = new ProjectFlow<JObject> { Name = "测圆显示流程" };
            var camera = new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集0",
                IsEnabled = true,
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            };
            ProjectNode circle = CreateMeasureCircleNode("n_0002", "测圆0", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mIntCircle"] = new JObject
                {
                    ["CenterX"] = 100.0,
                    ["CenterY"] = 120.0,
                    ["Radius"] = 30.0,
                    ["StartPhi"] = 0.0,
                    ["EndPhi"] = 6.283185307179586,
                    ["PointOrder"] = "positive"
                },
                ["mMeasInfo"] = new JObject
                {
                    ["Length1"] = 5.0,
                    ["Length2"] = 2.5,
                    ["MeasDis"] = 1.5,
                    ["PointsOrder"] = 0,
                    ["Threshold"] = 20.0
                },
                ["mDisplayOverlay"] = new JObject
                {
                    ["LegacyOverlayNote"] = "keep-overlay-note"
                }
            });
            flow.Nodes.Add(camera);
            flow.Nodes.Add(circle);

            var recordedCalls = new List<string>();
            Func<string, int, IReadOnlyList<object>> resolver = (portKey, phase) =>
            {
                recordedCalls.Add(portKey + ":" + phase);
                return StudioFlowReferenceAdapter.ResolveLinkCandidates(flow, "n_0002", phase, descriptors);
            };

            var displayHistory = new List<MeasureCircleDisplayConfig>();
            var caliperHistory = new List<CircleCaliperGeometryDto>();
            var factory = new MeasureCircleOperatorEditorFactory(displayHistory.Add, caliperHistory.Add);
            var session = new OperatorEditorSession("测圆显示流程", circle, false, null, descriptors[ToolTypeIds.MeasureCircle], resolver);
            var editor = (MeasureCircleOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 1) 选源阶段：TextAnchorX / TextAnchorY 必须按 BindingPhase.DisplayOverlay(1) 解析，其余按 ComputeInput(0)。
            CollectionAssert.Contains(recordedCalls, "TextAnchorX:1");
            CollectionAssert.Contains(recordedCalls, "TextAnchorY:1");
            CollectionAssert.Contains(recordedCalls, "mImages:0");
            CollectionAssert.Contains(recordedCalls, "mCoordName:0");

            DataLinkCandidate selfCenterX = FindCandidate(editor.TextAnchorXCandidates, "@n_0002:CenterX");
            Assert.IsNotNull(selfCenterX, "DisplayOverlay 阶段必须允许自绑定当前节点自身 CenterX");
            Assert.AreEqual(DataLinkReachability.SelfOutput, selfCenterX.Reachability);
            DataLinkCandidate selfCenterY = FindCandidate(editor.TextAnchorYCandidates, "@n_0002:CenterY");
            Assert.IsNotNull(selfCenterY, "DisplayOverlay 阶段必须允许自绑定当前节点自身 CenterY");
            Assert.AreEqual(DataLinkReachability.SelfOutput, selfCenterY.Reachability);
            Assert.IsNotNull(FindCandidate(editor.TextAnchorXCandidates, "@n_0002:Radius"));
            DataLinkCandidate cameraImage = FindCandidate(editor.ImageCandidates, "@n_0001:Image");
            Assert.IsNotNull(cameraImage);
            Assert.AreEqual(DataLinkReachability.Guaranteed, cameraImage.Reachability);
            foreach (DataLinkCandidate candidate in editor.ImageCandidates)
            {
                if (string.Equals("n_0002", candidate.SourceNodeId, StringComparison.Ordinal))
                {
                    Assert.AreEqual(DataLinkReachability.Unreachable, candidate.Reachability,
                        "ComputeInput 阶段当前节点自身输出必须标记为不可达（仅 DisplayOverlay 阶段允许自绑定）");
                }
            }

            // 2) 修改显示配置：仅触发 onDisplayConfigChanged 重绘回调并写草稿，不动几何/测量参数、不跑算子不写历史。
            string circleBefore = session.DraftNode.Parameters["mIntCircle"].ToString(Formatting.None);
            string measureBefore = session.DraftNode.Parameters["mMeasInfo"].ToString(Formatting.None);
            int caliperCallsBefore = caliperHistory.Count;
            int displayCallsBefore = displayHistory.Count;

            editor.ShowSearchRoi = false;
            editor.ShowCaliper = false;
            editor.ShowAnnotation = false;
            editor.OkColorHex = "#FF00AA55";
            editor.NgColorHex = "#FFFF2233";
            editor.LineWidthPxText = "2.5";
            editor.FontSizePtText = "13.5";
            editor.TextAnchorX = "@n_0002:CenterX";
            editor.TextAnchorY = "@n_0002:CenterY";
            editor.TextTemplate = "圆心 {CenterX:F2}, {CenterY:F2}";

            Assert.AreEqual(displayCallsBefore + 10, displayHistory.Count, "每次显示配置变更都必须触发 onDisplayConfigChanged 重绘回调");
            Assert.AreEqual(caliperCallsBefore, caliperHistory.Count, "修改显示配置不得触发圆卡尺/算子相关回调");
            MeasureCircleDisplayConfig lastConfig = displayHistory[displayHistory.Count - 1];
            Assert.IsFalse(lastConfig.ShowSearchRoi);
            Assert.IsFalse(lastConfig.ShowCaliper);
            Assert.IsTrue(lastConfig.ShowFeaturePoint);
            Assert.IsTrue(lastConfig.ShowResultContour);
            Assert.IsTrue(lastConfig.ShowReferenceDatum);
            Assert.IsFalse(lastConfig.ShowAnnotation);
            Assert.AreEqual("#FF00AA55", lastConfig.OkColorHex);
            Assert.AreEqual("#FFFF2233", lastConfig.NgColorHex);
            Assert.AreEqual(2.5, lastConfig.LineWidthPx);
            Assert.AreEqual(13.5, lastConfig.FontSizePt);
            Assert.AreEqual("@n_0002:CenterX", lastConfig.TextAnchorX);
            Assert.AreEqual("@n_0002:CenterY", lastConfig.TextAnchorY);
            Assert.AreEqual("圆心 {CenterX:F2}, {CenterY:F2}", lastConfig.TextTemplate);
            Assert.IsTrue(lastConfig.Equals(editor.CurrentDisplayConfig));

            Assert.AreEqual(circleBefore, session.DraftNode.Parameters["mIntCircle"].ToString(Formatting.None), "显示配置不得改写圆几何参数");
            Assert.AreEqual(measureBefore, session.DraftNode.Parameters["mMeasInfo"].ToString(Formatting.None), "显示配置不得改写卡尺测量参数");
            Assert.AreEqual(0, editor.LastTrialGenerationId, "显示配置变更绝不触发试算/算子执行");
            Assert.AreEqual("尚未试算", editor.TrialStatusText);
            JObject draftOverlay = (JObject)session.DraftNode.Parameters["mDisplayOverlay"];
            Assert.AreEqual(false, (bool)draftOverlay["SearchRoi"]);
            Assert.AreEqual(false, (bool)draftOverlay["Caliper"]);
            Assert.AreEqual(false, (bool)draftOverlay["Annotation"]);
            Assert.AreEqual("#FF00AA55", (string)draftOverlay["OkColor"]);
            Assert.AreEqual("#FFFF2233", (string)draftOverlay["NgColor"]);
            Assert.AreEqual(2.5, (double)draftOverlay["LineWidthPx"]);
            Assert.AreEqual(13.5, (double)draftOverlay["FontSizePt"]);
            Assert.AreEqual("@n_0002:CenterX", (string)draftOverlay["TextAnchorX"]);
            Assert.AreEqual("@n_0002:CenterY", (string)draftOverlay["TextAnchorY"]);
            Assert.AreEqual("圆心 {CenterX:F2}, {CenterY:F2}", (string)draftOverlay["TextTemplate"]);
            Assert.AreEqual("keep-overlay-note", (string)draftOverlay["LegacyOverlayNote"], "mDisplayOverlay 内未知历史键必须原位保留");

            // 3) 显示配置校验：非法颜色/线宽/锚点拦截且不破坏页面状态。
            editor.OkColorHex = "ZZZ";
            editor.LineWidthPxText = "0";
            editor.TextAnchorX = "@bad ref";
            OperatorEditorValidationSummary invalidSummary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(invalidSummary.IsValid);
            Assert.AreEqual("display", invalidSummary.FirstError.TabKey);
            Assert.AreEqual("mDisplayOverlay", invalidSummary.FirstError.FieldKey);
            Assert.AreEqual("MC_OK_COLOR_INVALID", invalidSummary.FirstError.ErrorCode);
            Assert.IsTrue(ContainsIssue(invalidSummary, "mDisplayOverlay", "display", "MC_LINE_WIDTH_INVALID"));
            Assert.IsTrue(ContainsIssue(invalidSummary, "mDisplayOverlay", "display", "MC_TEXT_ANCHOR_X_INVALID"));

            // 恢复合法显示配置后提交：mDisplayOverlay 落盘，新编辑器重开往返无损。
            editor.OkColorHex = "#FF00AA55";
            editor.LineWidthPxText = "2.5";
            editor.TextAnchorX = "@n_0002:CenterX";
            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(circle, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            JObject committedOverlay = (JObject)circle.Parameters["mDisplayOverlay"];
            Assert.AreEqual(false, (bool)committedOverlay["SearchRoi"]);
            Assert.AreEqual("#FF00AA55", (string)committedOverlay["OkColor"]);
            Assert.AreEqual("@n_0002:CenterY", (string)committedOverlay["TextAnchorY"]);
            Assert.AreEqual("keep-overlay-note", (string)committedOverlay["LegacyOverlayNote"]);
            session.Dispose();

            var reopenedFactory = new MeasureCircleOperatorEditorFactory();
            var reopenedSession = new OperatorEditorSession("测圆显示流程", circle, false, null, descriptors[ToolTypeIds.MeasureCircle], null);
            var reopenedEditor = (MeasureCircleOperatorEditorViewModel)reopenedFactory.CreateStudioEditor(reopenedSession.Context);
            Assert.IsFalse(reopenedEditor.ShowSearchRoi);
            Assert.IsFalse(reopenedEditor.ShowCaliper);
            Assert.IsTrue(reopenedEditor.ShowFeaturePoint);
            Assert.IsTrue(reopenedEditor.ShowReferenceDatum);
            Assert.IsFalse(reopenedEditor.ShowAnnotation);
            Assert.AreEqual("#FF00AA55", reopenedEditor.OkColorHex);
            Assert.AreEqual("#FFFF2233", reopenedEditor.NgColorHex);
            Assert.AreEqual("2.5", reopenedEditor.LineWidthPxText);
            Assert.AreEqual("13.5", reopenedEditor.FontSizePtText);
            Assert.AreEqual("@n_0002:CenterX", reopenedEditor.TextAnchorX);
            Assert.AreEqual("@n_0002:CenterY", reopenedEditor.TextAnchorY);
            Assert.AreEqual("圆心 {CenterX:F2}, {CenterY:F2}", reopenedEditor.TextTemplate);
            Assert.IsTrue(reopenedEditor.CurrentDisplayConfig.Equals(MeasureCircleDisplayConfig.FromJObject(committedOverlay)));
            reopenedSession.Dispose();
        }

        // =====================================================================================
        // 生命周期：取消零脏写 / 只读保护
        // =====================================================================================

        [TestMethod]
        public async Task Editors_CancelAndReadOnly_LeaveOriginalNodeUntouched_WithZeroDirtyWrite()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            await AssertPositionCorrectionCancelAndReadOnly(descriptors);
            await AssertMeasureCircleCancelAndReadOnly(descriptors);
        }

        private static async Task AssertPositionCorrectionCancelAndReadOnly(Dictionary<string, VisionToolDescriptor> descriptors)
        {
            ProjectNode node = CreatePositionCorrectionNode("n_0020", "位置修正取消", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mUseCoord"] = true,
                ["mCoordName"] = "@n_0002:Coord",
                ["mReference"] = new JObject { ["X"] = 1.5, ["Y"] = 2.5, ["Phi"] = 0.25, ["Status"] = true },
                ["mMaxOffsetX"] = 3.0,
                ["mMaxOffsetY"] = 4.0,
                ["mMaxOffsetPhi"] = 0.5,
                ["mKeep"] = "keep-me"
            });
            string before = node.Parameters.ToString(Formatting.None);
            var registry = new OperatorEditorFactoryRegistry();
            registry.Register(new PositionCorrectionOperatorEditorFactory(ct => Task.FromResult<ImagePosePx?>(null)));
            int confirmCalls = 0;
            Func<string, bool> prompt = name =>
            {
                confirmCalls++;
                return true;
            };
            using (var coordinator = new OperatorEditorCoordinator(
                registry,
                new[] { descriptors[ToolTypeIds.PositionCorrection] },
                null,
                prompt))
            {
                // 未改动直接关闭：不询问、零脏写。
                OperatorEditorSession cleanSession = await coordinator.OpenAsync("测试流程", node);
                Assert.IsNotNull(cleanSession);
                Assert.IsFalse(cleanSession.IsDirty, "仅打开未修改不得标脏");
                Assert.IsTrue(await coordinator.CloseAsync());
                Assert.AreEqual(0, confirmCalls, "未改动关闭不得弹出脏草稿确认");

                // 修改草稿后取消并确认放弃：原节点与草稿隔离，关闭后原节点零改动；编辑器释放后拒绝再校验。
                OperatorEditorSession dirtySession = await coordinator.OpenAsync("测试流程", node);
                var editor = (PositionCorrectionOperatorEditorViewModel)dirtySession.Editor;
                editor.ReferenceXText = "9.5";
                editor.ReferenceYText = "8.5";
                editor.ReferencePhiRadText = "0.75";
                editor.MaxOffsetXText = "12";
                Assert.IsTrue(dirtySession.IsDirty);
                Assert.AreEqual(before, node.Parameters.ToString(Formatting.None), "未提交前原节点必须零改动");
                Assert.IsTrue(await coordinator.CloseAsync());
                Assert.AreEqual(1, confirmCalls);
                Assert.AreEqual(before, node.Parameters.ToString(Formatting.None), "取消放弃后原节点必须零改动");
                Assert.ThrowsException<ObjectDisposedException>(() => editor.ValidateAndSyncToDraft(dirtySession.DraftNode));

                // 只读保护：拒绝提交、拒绝一键创建基准、拒绝字段写入草稿。
                OperatorEditorSession readOnlySession = await coordinator.OpenAsync("测试流程", node, true, "工程只读保护");
                Assert.IsNotNull(readOnlySession);
                var readOnlyEditor = (PositionCorrectionOperatorEditorViewModel)readOnlySession.Editor;
                Assert.IsTrue(readOnlyEditor.IsReadOnly);
                Assert.IsFalse(readOnlyEditor.CanEdit);
                Assert.IsFalse(readOnlyEditor.CreateReferenceFromUpstreamCommand.CanExecute(null));
                Assert.IsFalse(await readOnlyEditor.CreateReferenceFromUpstreamAsync());
                readOnlyEditor.ReferenceXText = "999";
                readOnlyEditor.CoordLink = "@n_0002:Coord";
                Assert.AreEqual(before, readOnlySession.DraftNode.Parameters.ToString(Formatting.None), "只读编辑器字段写入不得污染草稿");
                OperatorEditorValidationSummary readOnlyValidation;
                Assert.IsFalse(readOnlySession.TryCommitToTarget(node, out readOnlyValidation));
                Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", readOnlyValidation.FirstError.ErrorCode);
                Assert.AreEqual(before, node.Parameters.ToString(Formatting.None));
                Assert.IsTrue(await coordinator.CloseAsync());
            }
        }

        private static async Task AssertMeasureCircleCancelAndReadOnly(Dictionary<string, VisionToolDescriptor> descriptors)
        {
            ProjectNode node = CreateMeasureCircleNode("n_0021", "测圆取消", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mIntCircle"] = new JObject
                {
                    ["CenterX"] = 100.0,
                    ["CenterY"] = 120.0,
                    ["Radius"] = 30.0,
                    ["StartPhi"] = 0.0,
                    ["EndPhi"] = 6.283185307179586,
                    ["PointOrder"] = "positive"
                },
                ["mMeasInfo"] = new JObject
                {
                    ["Length1"] = 5.0,
                    ["Length2"] = 2.5,
                    ["MeasDis"] = 1.5,
                    ["PointsOrder"] = 0,
                    ["Threshold"] = 20.0
                },
                ["mDisplayOverlay"] = new JObject { ["SearchRoi"] = true, ["Legacy"] = "keep" },
                ["mKeep"] = "keep-me"
            });
            string before = node.Parameters.ToString(Formatting.None);
            var displayHistory = new List<MeasureCircleDisplayConfig>();
            var caliperHistory = new List<CircleCaliperGeometryDto>();
            var registry = new OperatorEditorFactoryRegistry();
            registry.Register(new MeasureCircleOperatorEditorFactory(displayHistory.Add, caliperHistory.Add));
            int confirmCalls = 0;
            Func<string, bool> prompt = name =>
            {
                confirmCalls++;
                return true;
            };
            using (var coordinator = new OperatorEditorCoordinator(
                registry,
                new[] { descriptors[ToolTypeIds.MeasureCircle] },
                null,
                prompt))
            {
                OperatorEditorSession cleanSession = await coordinator.OpenAsync("测试流程", node);
                Assert.IsNotNull(cleanSession);
                Assert.IsFalse(cleanSession.IsDirty, "仅打开测圆编辑器不得标脏");
                Assert.IsTrue(await coordinator.CloseAsync());
                Assert.AreEqual(0, confirmCalls);

                OperatorEditorSession dirtySession = await coordinator.OpenAsync("测试流程", node);
                var editor = (MeasureCircleOperatorEditorViewModel)dirtySession.Editor;
                editor.RadiusText = "55.5";
                editor.Length1Text = "7.5";
                editor.ShowCaliper = false;
                Assert.IsTrue(caliperHistory.Count > 0);
                Assert.IsTrue(displayHistory.Count > 0);
                Assert.IsTrue(dirtySession.IsDirty);
                Assert.AreEqual(before, node.Parameters.ToString(Formatting.None), "未提交前原节点必须零改动");
                Assert.IsTrue(await coordinator.CloseAsync());
                Assert.AreEqual(1, confirmCalls);
                Assert.AreEqual(before, node.Parameters.ToString(Formatting.None), "取消放弃后原节点必须零改动");
                Assert.ThrowsException<ObjectDisposedException>(() => editor.ValidateAndSyncToDraft(dirtySession.DraftNode));

                // 重新打开后草稿从原节点基线加载，确认取消没有留下任何脏写。
                OperatorEditorSession reopenedSession = await coordinator.OpenAsync("测试流程", node);
                var reopenedEditor = (MeasureCircleOperatorEditorViewModel)reopenedSession.Editor;
                Assert.AreEqual("30", reopenedEditor.RadiusText);
                Assert.AreEqual("5", reopenedEditor.Length1Text);
                Assert.IsTrue(reopenedEditor.ShowCaliper);
                Assert.IsFalse(reopenedSession.IsDirty);
                Assert.IsTrue(await coordinator.CloseAsync());

                // 只读保护：拒绝提交、拒绝画布回写、拒绝显示配置变更回调和草稿写入。
                OperatorEditorSession readOnlySession = await coordinator.OpenAsync("测试流程", node, true, "工程只读保护");
                var readOnlyEditor = (MeasureCircleOperatorEditorViewModel)readOnlySession.Editor;
                Assert.IsTrue(readOnlyEditor.IsReadOnly);
                Assert.IsFalse(readOnlyEditor.CanEdit);
                int displayCallsBefore = displayHistory.Count;
                int caliperCallsBefore = caliperHistory.Count;
                Assert.IsFalse(readOnlyEditor.ApplyCaliperFromCanvas(new CircleCaliperGeometryDto(1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0)));
                readOnlyEditor.CenterXText = "999";
                readOnlyEditor.ShowCaliper = false;
                readOnlyEditor.TextAnchorX = "@n_0021:CenterX";
                Assert.AreEqual(displayCallsBefore, displayHistory.Count, "只读模式不得触发显示配置重绘回调");
                Assert.AreEqual(caliperCallsBefore, caliperHistory.Count, "只读模式不得触发卡尺变更回调");
                Assert.AreEqual(before, readOnlySession.DraftNode.Parameters.ToString(Formatting.None), "只读编辑器写入不得污染草稿");
                OperatorEditorValidationSummary readOnlyValidation;
                Assert.IsFalse(readOnlySession.TryCommitToTarget(node, out readOnlyValidation));
                Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", readOnlyValidation.FirstError.ErrorCode);
                Assert.AreEqual(before, node.Parameters.ToString(Formatting.None));
                Assert.IsTrue(await coordinator.CloseAsync());
            }
        }

        // =====================================================================================
        // STA 离屏渲染与真实控件交互
        // =====================================================================================

        [TestMethod]
        public void Editors_StaOffscreen_RenderTabsAndControls_WithFocusTargets()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();

            StudioStaHelper.Run(() =>
            {
                // ---------- PositionCorrection ----------
                ProjectNode pcNode = CreatePositionCorrectionNode("n_0030", "位置修正STA", new JObject
                {
                    ["mImages"] = "@n_0001:Image",
                    ["mUseCoord"] = false,
                    ["mCoordName"] = "数据链接",
                    ["mPositionX"] = "12.5",
                    ["mPositionY"] = "20",
                    ["mPositionPhi"] = "30",
                    ["mAngleInDegrees"] = true,
                    ["mCorrectImage"] = true,
                    ["mReference"] = new JObject { ["X"] = 10.0, ["Y"] = 20.0, ["Phi"] = 0.5, ["Status"] = true },
                    ["mMaxOffsetX"] = 0.0,
                    ["mMaxOffsetY"] = 0.0,
                    ["mMaxOffsetPhi"] = 0.0
                });
                var pcFactory = new PositionCorrectionOperatorEditorFactory(ct => Task.FromResult<ImagePosePx?>(new ImagePosePx(111.0, 222.0, 0.5)));
                var pcSession = new OperatorEditorSession("测试流程", pcNode, false, null, descriptors[ToolTypeIds.PositionCorrection], null);
                var pcEditor = (PositionCorrectionOperatorEditorViewModel)pcFactory.CreateStudioEditor(pcSession.Context);
                pcSession.AttachEditor(pcEditor);

                IReadOnlyList<OperatorEditorTabDescriptor> pcTabs = pcEditor.Tabs;
                Assert.AreEqual(ExpectedPositionTabs.Length, pcTabs.Count);
                Assert.AreEqual("basic", pcTabs[0].TabKey);
                Assert.AreEqual("limits", pcTabs[1].TabKey);

                var pcBasicView = (FrameworkElement)pcTabs[0].Content;
                Window pcBasicWindow = null;
                try
                {
                    pcBasicWindow = B20VisualTestSurface.ShowOffscreen(pcBasicView, 900, 760);
                    Assert.IsNotNull(B20VisualTestSurface.FindDescendant<ParameterValueEditorControl>(pcBasicView), "basic 页必须渲染 ParameterValueEditorControl 双态控件");
                    Assert.IsNotNull(pcBasicView.FindName("PositionPhiEditor"));
                    var phiEditor = (ParameterValueEditorControl)pcBasicView.FindName("PositionPhiEditor");
                    Assert.AreEqual("deg", phiEditor.UnitText);
                    Assert.AreEqual(ParameterValueMode.Literal, phiEditor.Mode);
                    pcEditor.AngleInDegrees = false;
                    StudioStaHelper.Pump(pcBasicWindow);
                    Assert.AreEqual("rad", phiEditor.UnitText, "切换 mAngleInDegrees 后独立角度输入单位必须动态变为 rad");

                    var createButton = (Button)pcBasicView.FindName("CreateReferenceButton");
                    Assert.IsNotNull(createButton);
                    B20VisualTestSurface.InvokeButton(createButton);
                    StudioStaHelper.Pump(pcBasicWindow);
                    Assert.AreEqual("222", pcEditor.ReferenceXText);
                    Assert.AreEqual("111", pcEditor.ReferenceYText);
                    Assert.AreEqual("0.5", pcEditor.ReferencePhiRadText);
                    var captureStatus = (TextBlock)pcBasicView.FindName("CaptureStatusTextBlock");
                    Assert.AreEqual(Visibility.Visible, captureStatus.Visibility);
                    Assert.IsTrue(captureStatus.Text.Contains("已从当前上游位姿创建基准"));

                    Assert.IsTrue(pcEditor.TryFocusField("basic", "mReference"));
                    var referenceXBox = (TextBox)pcBasicView.FindName("ReferenceXBox");
                    Assert.IsNotNull(referenceXBox);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(pcBasicWindow), referenceXBox)
                            || referenceXBox.IsKeyboardFocusWithin
                            || referenceXBox.IsFocused,
                        "mReference 首错字段必须可聚焦");
                    B20VisualTestSurface.AssertWithinBounds(createButton, pcBasicView, "创建基准按钮");
                    B20VisualTestSurface.CaptureToPng(pcBasicWindow, 900, 760, "b2a-poscorr-basic.png", 5000);
                }
                finally
                {
                    if (pcBasicWindow != null)
                    {
                        pcBasicWindow.Close();
                    }
                }

                var pcLimitsView = (FrameworkElement)pcTabs[1].Content;
                Window pcLimitsWindow = null;
                try
                {
                    pcLimitsWindow = B20VisualTestSurface.ShowOffscreen(pcLimitsView, 900, 760);
                    var offsetXText = (TextBlock)pcLimitsView.FindName("OffsetXTextBlock");
                    var offsetYText = (TextBlock)pcLimitsView.FindName("OffsetYTextBlock");
                    var offsetPhiText = (TextBlock)pcLimitsView.FindName("OffsetPhiTextBlock");
                    Assert.IsNotNull(offsetXText);
                    Assert.IsNotNull(offsetYText);
                    Assert.IsNotNull(offsetPhiText);
                    Assert.AreEqual("—", offsetXText.Text);
                    Assert.IsNotNull(pcLimitsView.FindName("MaxOffsetPhiBox"));

                    var portValues = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["OffsetX"] = 1.25,
                        ["OffsetY"] = -0.5,
                        ["OffsetPhi"] = 0.75
                    };
                    pcEditor.OnTrialResultApplied(new OperatorEditorTrialSnapshot(
                        3,
                        "n_0030",
                        StudioNodeRunState.Ok,
                        12.5,
                        string.Empty,
                        string.Empty,
                        portValues,
                        null));
                    StudioStaHelper.Pump(pcLimitsWindow);
                    Assert.AreEqual("1.25", offsetXText.Text);
                    Assert.AreEqual("-0.5", offsetYText.Text);
                    Assert.AreEqual("0.75", offsetPhiText.Text);
                    Assert.AreEqual(3, pcEditor.LastTrialGenerationId);
                    Assert.IsTrue(pcEditor.TryFocusField("limits", "mMaxOffsetPhi"));
                    var maxOffsetPhiBox = (TextBox)pcLimitsView.FindName("MaxOffsetPhiBox");
                    Assert.IsNotNull(maxOffsetPhiBox);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(pcLimitsWindow), maxOffsetPhiBox)
                            || maxOffsetPhiBox.IsKeyboardFocusWithin
                            || maxOffsetPhiBox.IsFocused,
                        "mMaxOffsetPhi 字段必须可聚焦");
                    B20VisualTestSurface.CaptureToPng(pcLimitsWindow, 900, 760, "b2a-poscorr-limits.png", 5000);
                }
                finally
                {
                    if (pcLimitsWindow != null)
                    {
                        pcLimitsWindow.Close();
                    }
                }

                pcEditor.Dispose();
                pcSession.Dispose();

                // ---------- MeasureCircle ----------
                ProjectNode mcNode = CreateMeasureCircleNode("n_0031", "测圆STA", new JObject
                {
                    ["mImages"] = "@n_0001:Image",
                    ["mCoordName"] = "数据链接",
                    ["m_IsCorrect"] = false,
                    ["mIntCircle"] = new JObject
                    {
                        ["CenterX"] = 100.0,
                        ["CenterY"] = 120.0,
                        ["Radius"] = 30.0,
                        ["StartPhi"] = 0.0,
                        ["EndPhi"] = 6.283185307179586,
                        ["PointOrder"] = "positive",
                        ["Status"] = true,
                        ["Type"] = "Circle",
                        ["Color"] = "#00FFFF"
                    },
                    ["mMeasInfo"] = new JObject
                    {
                        ["Length1"] = 5.0,
                        ["Length2"] = 2.5,
                        ["MeasDis"] = 1.5,
                        ["PointsOrder"] = 0,
                        ["Threshold"] = 20.0
                    },
                    ["mDisplayOverlay"] = new JObject
                    {
                        ["SearchRoi"] = true,
                        ["Caliper"] = true,
                        ["FeaturePoint"] = true,
                        ["ResultContour"] = true,
                        ["ReferenceDatum"] = true,
                        ["Annotation"] = true,
                        ["OkColor"] = "#FF4DB07A",
                        ["NgColor"] = "#FFE0665C",
                        ["LineWidthPx"] = 1.5,
                        ["FontSizePt"] = 11.0,
                        ["TextAnchorX"] = string.Empty,
                        ["TextAnchorY"] = string.Empty,
                        ["TextTemplate"] = "{CenterX:F2}, {CenterY:F2}"
                    }
                });
                var mcFactory = new MeasureCircleOperatorEditorFactory();
                var mcSession = new OperatorEditorSession("测试流程", mcNode, false, null, descriptors[ToolTypeIds.MeasureCircle], null);
                var mcEditor = (MeasureCircleOperatorEditorViewModel)mcFactory.CreateStudioEditor(mcSession.Context);
                mcSession.AttachEditor(mcEditor);

                IReadOnlyList<OperatorEditorTabDescriptor> mcTabs = mcEditor.Tabs;
                Assert.AreEqual(ExpectedCircleTabs.Length, mcTabs.Count);
                Assert.AreEqual("basic", mcTabs[0].TabKey);
                Assert.AreEqual("caliper", mcTabs[1].TabKey);
                Assert.AreEqual("display", mcTabs[2].TabKey);

                var mcBasicView = (FrameworkElement)mcTabs[0].Content;
                Window mcBasicWindow = null;
                try
                {
                    mcBasicWindow = B20VisualTestSurface.ShowOffscreen(mcBasicView, 900, 760);
                    var centerXBox = (TextBox)mcBasicView.FindName("CenterXBox");
                    var radiusBox = (TextBox)mcBasicView.FindName("RadiusBox");
                    var pointOrderCombo = (ComboBox)mcBasicView.FindName("PointOrderCombo");
                    Assert.IsNotNull(centerXBox);
                    Assert.IsNotNull(radiusBox);
                    Assert.IsNotNull(pointOrderCombo);
                    Assert.AreEqual("100", centerXBox.Text);
                    Assert.AreEqual("30", radiusBox.Text);
                    Assert.AreEqual("positive", (string)pointOrderCombo.SelectedItem);
                    B20VisualTestSurface.AssertWithinBounds(centerXBox, mcBasicView, "圆心 X 输入框");
                    Assert.IsTrue(mcEditor.TryFocusField("basic", "mIntCircle"));
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(mcBasicWindow), centerXBox)
                            || centerXBox.IsKeyboardFocusWithin
                            || centerXBox.IsFocused,
                        "mIntCircle 首错字段必须可聚焦");
                    B20VisualTestSurface.CaptureToPng(mcBasicWindow, 900, 760, "b2a-measurecircle-basic.png", 5000);
                }
                finally
                {
                    if (mcBasicWindow != null)
                    {
                        mcBasicWindow.Close();
                    }
                }

                var mcCaliperView = (FrameworkElement)mcTabs[1].Content;
                Window mcCaliperWindow = null;
                try
                {
                    mcCaliperWindow = B20VisualTestSurface.ShowOffscreen(mcCaliperView, 900, 760);
                    var length1Box = (TextBox)mcCaliperView.FindName("Length1Box");
                    Assert.IsNotNull(length1Box);
                    Assert.AreEqual("5", length1Box.Text);
                    Assert.IsNotNull(mcCaliperView.FindName("TrialCenterXTextBlock"));
                    Assert.IsTrue(mcEditor.TryFocusField("caliper", "mMeasInfo"));
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(mcCaliperWindow), length1Box)
                            || length1Box.IsKeyboardFocusWithin
                            || length1Box.IsFocused,
                        "mMeasInfo 首错字段必须可聚焦");

                    var circlePortValues = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["CenterX"] = 101.25,
                        ["CenterY"] = 119.5,
                        ["Radius"] = 30.5,
                        ["IsNoFit"] = false,
                        ["EdgePointCount"] = 48
                    };
                    mcEditor.OnTrialResultApplied(new OperatorEditorTrialSnapshot(
                        4,
                        "n_0031",
                        StudioNodeRunState.Ok,
                        18.0,
                        string.Empty,
                        string.Empty,
                        circlePortValues,
                        null));
                    StudioStaHelper.Pump(mcCaliperWindow);
                    Assert.AreEqual("101.25", ((TextBlock)mcCaliperView.FindName("TrialCenterXTextBlock")).Text);
                    Assert.AreEqual("119.5", ((TextBlock)mcCaliperView.FindName("TrialCenterYTextBlock")).Text);
                    Assert.AreEqual("30.5", ((TextBlock)mcCaliperView.FindName("TrialRadiusTextBlock")).Text);
                    Assert.AreEqual("否", ((TextBlock)mcCaliperView.FindName("TrialIsNoFitTextBlock")).Text);
                    Assert.AreEqual("48", ((TextBlock)mcCaliperView.FindName("TrialEdgePointCountTextBlock")).Text);
                    B20VisualTestSurface.CaptureToPng(mcCaliperWindow, 900, 760, "b2a-measurecircle-caliper.png", 5000);
                }
                finally
                {
                    if (mcCaliperWindow != null)
                    {
                        mcCaliperWindow.Close();
                    }
                }

                var mcDisplayView = (FrameworkElement)mcTabs[2].Content;
                Window mcDisplayWindow = null;
                try
                {
                    mcDisplayWindow = B20VisualTestSurface.ShowOffscreen(mcDisplayView, 900, 760);
                    var showCaliperBox = (CheckBox)mcDisplayView.FindName("ShowCaliperCheckBox");
                    var okColorBox = (TextBox)mcDisplayView.FindName("OkColorBox");
                    Assert.IsNotNull(showCaliperBox);
                    Assert.IsNotNull(okColorBox);
                    Assert.IsTrue((bool)showCaliperBox.IsChecked);
                    Assert.AreEqual("#FF4DB07A", okColorBox.Text);
                    Assert.IsNotNull(mcDisplayView.FindName("TextAnchorXBox"));
                    Assert.IsNotNull(mcDisplayView.FindName("TextTemplateBox"));

                    mcEditor.ShowCaliper = false;
                    mcEditor.TextAnchorX = "@n_0031:CenterX";
                    StudioStaHelper.Pump(mcDisplayWindow);
                    Assert.IsFalse((bool)showCaliperBox.IsChecked, "显示配置属性变更必须反映到界面复选框");
                    Assert.AreEqual("@n_0031:CenterX", ((DataLinkPickerBox)mcDisplayView.FindName("TextAnchorXBox")).SelectedExpression);
                    Assert.IsTrue(mcEditor.TryFocusField("display", "mDisplayOverlay"));
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(mcDisplayWindow), okColorBox)
                            || okColorBox.IsKeyboardFocusWithin
                            || okColorBox.IsFocused,
                        "mDisplayOverlay 首错字段必须可聚焦");
                    B20VisualTestSurface.CaptureToPng(mcDisplayWindow, 900, 760, "b2a-measurecircle-display.png", 5000);
                }
                finally
                {
                    if (mcDisplayWindow != null)
                    {
                        mcDisplayWindow.Close();
                    }
                }

                mcEditor.Dispose();
                mcSession.Dispose();
            });
        }

        // =====================================================================================
        // 辅助方法
        // =====================================================================================

        private static void AssertReferencePreserved(
            ProjectNode node,
            PositionCorrectionOperatorEditorViewModel editor,
            OperatorEditorSession session)
        {
            Assert.AreEqual("1.5", editor.ReferenceXText);
            Assert.AreEqual("2.5", editor.ReferenceYText);
            Assert.AreEqual("0.25", editor.ReferencePhiRadText);
            Assert.AreEqual("基准已就绪（Status=true）", editor.ReferenceStatusText);
            Assert.IsFalse(session.IsDirty, "创建基准失败不得标脏草稿");
            JObject reference = (JObject)session.DraftNode.Parameters["mReference"];
            Assert.AreEqual(1.5, (double)reference["X"]);
            Assert.AreEqual(2.5, (double)reference["Y"]);
            Assert.AreEqual(0.25, (double)reference["Phi"]);
            Assert.AreEqual(true, (bool)reference["Status"]);
            JObject nodeReference = (JObject)node.Parameters["mReference"];
            Assert.AreEqual(1.5, (double)nodeReference["X"]);
            Assert.AreEqual(2.5, (double)nodeReference["Y"]);
            Assert.AreEqual(0.25, (double)nodeReference["Phi"]);
            session.Dispose();
        }

        private static bool ContainsIssue(
            OperatorEditorValidationSummary summary,
            string fieldKey,
            string tabKey,
            string errorCode)
        {
            if (summary == null)
            {
                return false;
            }

            IReadOnlyList<OperatorEditorValidationIssue> issues = summary.Issues;
            for (int i = 0; i < issues.Count; i++)
            {
                OperatorEditorValidationIssue issue = issues[i];
                if (issue != null
                    && string.Equals(issue.FieldKey, fieldKey, StringComparison.Ordinal)
                    && string.Equals(issue.TabKey, tabKey, StringComparison.Ordinal)
                    && string.Equals(issue.ErrorCode, errorCode, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static DataLinkCandidate FindCandidate(IReadOnlyList<DataLinkCandidate> candidates, string expression)
        {
            if (candidates == null)
            {
                return null;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                DataLinkCandidate candidate = candidates[i];
                if (candidate != null && string.Equals(candidate.Expression, expression, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static ProjectNode CreatePositionCorrectionNode(string id, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.PositionCorrection,
                Name = name,
                IsEnabled = true,
                Parameters = parameters ?? new JObject()
            };
        }

        private static ProjectNode CreateMeasureCircleNode(string id, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.MeasureCircle,
                Name = name,
                IsEnabled = true,
                Parameters = parameters ?? new JObject()
            };
        }

        private static Dictionary<string, VisionToolDescriptor> CreateDescriptorMap()
        {
            var descriptors = new Dictionary<string, VisionToolDescriptor>(StringComparer.Ordinal);

            descriptors[ToolTypeIds.Camera] = new VisionToolDescriptor(
                ToolTypeIds.Camera,
                "采集",
                "图像采集",
                null,
                null,
                new[]
                {
                    new PortDescriptor("Image", "图像", ToolPortValueKind.Image, null, false, "图像"),
                    new PortDescriptor("Width", "宽", ToolPortValueKind.Integer, "px", false, "图像"),
                    new PortDescriptor("Height", "高", ToolPortValueKind.Integer, "px", false, "图像")
                },
                null);

            descriptors[ToolTypeIds.Matching] = new VisionToolDescriptor(
                ToolTypeIds.Matching,
                "定位",
                "模板匹配",
                null,
                new[] { new PortDescriptor("Image", "图像", ToolPortValueKind.Image, null, false, "输入") },
                new[]
                {
                    new PortDescriptor("Coord", "位姿", ToolPortValueKind.Pose, null, false, "位姿"),
                    new PortDescriptor("X", "X", ToolPortValueKind.Number, "px", false, "位姿"),
                    new PortDescriptor("Y", "Y", ToolPortValueKind.Number, "px", false, "位姿"),
                    new PortDescriptor("Phi", "角度", ToolPortValueKind.Number, "rad", false, "位姿"),
                    new PortDescriptor("Score", "分数", ToolPortValueKind.Number, null, false, "匹配"),
                    new PortDescriptor("Scale", "缩放", ToolPortValueKind.Number, null, false, "匹配"),
                    new PortDescriptor("Overlays", "叠加层", ToolPortValueKind.Any, null, false, "叠加")
                },
                null);

            descriptors[ToolTypeIds.PositionCorrection] = new VisionToolDescriptor(
                ToolTypeIds.PositionCorrection,
                "定位",
                "位置修正",
                null,
                new[]
                {
                    new PortDescriptor("Image", "图像", ToolPortValueKind.Image, null, false, "输入"),
                    new PortDescriptor("Coord", "位姿", ToolPortValueKind.Pose, null, false, "输入")
                },
                new[]
                {
                    new PortDescriptor("Image", "修正图像", ToolPortValueKind.Image, null, true, "图像"),
                    new PortDescriptor("Coord", "当前位姿", ToolPortValueKind.Pose, null, false, "位姿"),
                    new PortDescriptor("X", "当前 X", ToolPortValueKind.Number, "px", false, "位姿"),
                    new PortDescriptor("Y", "当前 Y", ToolPortValueKind.Number, "px", false, "位姿"),
                    new PortDescriptor("Phi", "当前角度", ToolPortValueKind.Number, "rad", false, "位姿"),
                    new PortDescriptor("OffsetX", "X 偏移", ToolPortValueKind.Number, "px", false, "偏移"),
                    new PortDescriptor("OffsetY", "Y 偏移", ToolPortValueKind.Number, "px", false, "偏移"),
                    new PortDescriptor("OffsetPhi", "角度偏移", ToolPortValueKind.Number, "deg", false, "偏移"),
                    new PortDescriptor("HomMat2D", "变换矩阵", ToolPortValueKind.AffineMatrix, null, false, "矩阵"),
                    new PortDescriptor("CorrectionMat2D", "修正矩阵", ToolPortValueKind.AffineMatrix, null, false, "矩阵"),
                    new PortDescriptor("Result", "执行结果", ToolPortValueKind.Boolean, null, false, "结果")
                },
                null);

            descriptors[ToolTypeIds.MeasureCircle] = new VisionToolDescriptor(
                ToolTypeIds.MeasureCircle,
                "测量",
                "测圆",
                null,
                new[] { new PortDescriptor("Image", "图像", ToolPortValueKind.Image, null, false, "输入") },
                new[]
                {
                    new PortDescriptor("CenterX", "圆心 X", ToolPortValueKind.Number, "px", false, "圆心"),
                    new PortDescriptor("CenterY", "圆心 Y", ToolPortValueKind.Number, "px", false, "圆心"),
                    new PortDescriptor("Radius", "半径", ToolPortValueKind.Number, "px", false, "圆心"),
                    new PortDescriptor("Circle", "圆", ToolPortValueKind.Circle, null, false, "结果"),
                    new PortDescriptor("IsNoFit", "未拟合", ToolPortValueKind.Boolean, null, false, "结果"),
                    new PortDescriptor("EdgePointCount", "边缘点数", ToolPortValueKind.Integer, null, false, "结果"),
                    new PortDescriptor("Overlays", "叠加层", ToolPortValueKind.Any, null, false, "叠加")
                },
                null);

            return descriptors;
        }
    }
}
