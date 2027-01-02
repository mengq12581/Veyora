using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.AffineTransform;
using Veyora.Studio.Wpf.Editors.BuildPp;
using Veyora.Studio.Wpf.Editors.LumaCheck;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2b 01-vision-geo 定向测试：
    /// 1. BuildPp：读写往返、未知历史键原位保留、四点坐标 Literal ↔ Link 双态、必填有限数校验、试算摘要、首错聚焦；
    /// 2. LumaCheck：严格历史拼写键 mMinThreshod / mMaxThreshod、图像/区域至少一项有效、0..255 与 max &gt;= min 校验、试算摘要；
    /// 3. AffineTransform：刚体起止位姿 / 显式 2×3 矩阵双模式、显式模式 6 有限数校验、切回刚体移除 matrix/mMatrix、
    ///    deg/rad 单位明示与精确换算（落盘恒 rad，Link 显式 rad）、mMapPointX/Y 成对校验、试算摘要；
    /// 4. 取消与只读保护零脏写；STA 窄浮窗离屏渲染无裁切与真实首错聚焦。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B2bVisionGeoEditorsTests
    {
        private static readonly string[] ExpectedBuildPpTabs = { "basic" };
        private static readonly string[] ExpectedLumaCheckTabs = { "basic" };
        private static readonly string[] ExpectedAffineTabs = { "transform", "point" };

        // =====================================================================================
        // BuildPp
        // =====================================================================================

        [TestMethod]
        public void BuildPp_ReadWriteRoundTrip_PreservesUnknownKeys_AndTrialSummary()
        {
            var flow = new ProjectFlow<JObject> { Name = "点点构建流程" };
            flow.Nodes.Add(new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集0",
                IsEnabled = true,
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            });
            flow.Nodes.Add(CreateBuildPpNode("n_0002", "上游点点", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mPointX1"] = "0",
                ["mPointY1"] = "0",
                ["mPointX2"] = "10",
                ["mPointY2"] = "0"
            }));
            ProjectNode node = CreateBuildPpNode("n_0201", "点点构建0", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mPointX1"] = "10.5",
                ["mPointY1"] = "20",
                ["mPointX2"] = "$x2",
                ["mPointY2"] = "40",
                ["mHistoryKey"] = "keep-buildpp",
                ["mHistoryObject"] = new JObject { ["nested"] = 7 }
            });
            flow.Nodes.Add(node);

            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var recordedCalls = new List<string>();
            Func<string, int, IReadOnlyList<object>> resolver = (portKey, phase) =>
            {
                recordedCalls.Add(portKey + ":" + phase);
                return StudioFlowReferenceAdapter.ResolveLinkCandidates(flow, "n_0201", phase, descriptors);
            };

            var session = new OperatorEditorSession("点点构建流程", node, false, null, descriptors[ToolTypeIds.BuildPp], resolver);
            var editor = (BuildPpOperatorEditorViewModel)new BuildPpOperatorEditorFactory().CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 初始加载：只读解析，不标脏。
            Assert.AreEqual(ToolTypeIds.BuildPp, editor.ToolTypeId);
            Assert.IsFalse(editor.IsReadOnlyFallback);
            Assert.IsFalse(editor.IsReadOnly);
            Assert.IsTrue(editor.CanEdit);
            Assert.IsFalse(session.IsDirty, "仅打开点点构建编辑器不得改动草稿或标脏");
            Assert.AreEqual("@n_0001:Image", editor.ImageLink);
            Assert.AreEqual(ParameterValueMode.Literal, editor.PointX1Mode);
            Assert.AreEqual("10.5", editor.PointX1LiteralText);
            Assert.AreEqual(ParameterValueMode.Literal, editor.PointY1Mode);
            Assert.AreEqual("20", editor.PointY1LiteralText);
            Assert.AreEqual(ParameterValueMode.Link, editor.PointX2Mode);
            Assert.AreEqual("$x2", editor.PointX2LinkExpression);
            Assert.AreEqual(ParameterValueMode.Literal, editor.PointY2Mode);
            Assert.AreEqual("40", editor.PointY2LiteralText);

            // 选源候选项：全部按 ComputeInput(0) 阶段解析，且来自上游节点。
            CollectionAssert.Contains(recordedCalls, "mImages:0");
            CollectionAssert.Contains(recordedCalls, "mPointX1:0");
            CollectionAssert.Contains(recordedCalls, "mPointY1:0");
            CollectionAssert.Contains(recordedCalls, "mPointX2:0");
            CollectionAssert.Contains(recordedCalls, "mPointY2:0");
            Assert.IsNotNull(FindCandidate(editor.ImageCandidates, "@n_0001:Image"));
            Assert.IsNotNull(FindCandidate(editor.PointX1Candidates, "@n_0002:Distance"));

            // 试算摘要初始占位。
            Assert.AreEqual("—", editor.MidXText);
            Assert.AreEqual("—", editor.AngleDegText);
            Assert.AreEqual("尚未试算", editor.TrialStatusText);

            // 修改各字段：双态切换与直接值/链接写回草稿，未知键原位保留。
            editor.ImageLink = string.Empty;
            editor.PointX1LiteralText = "12.25";
            editor.PointY1Mode = ParameterValueMode.Link;
            editor.PointY1LinkExpression = "@n_0003:Y";
            editor.PointX2Mode = ParameterValueMode.Literal;
            editor.PointX2LiteralText = "30";
            editor.PointY2LiteralText = "45.5";

            Assert.IsTrue(session.IsDirty);
            JObject draft = session.DraftNode.Parameters;
            Assert.AreEqual(string.Empty, (string)draft["mImages"]);
            Assert.AreEqual("12.25", (string)draft["mPointX1"]);
            Assert.AreEqual("@n_0003:Y", (string)draft["mPointY1"]);
            Assert.AreEqual("30", (string)draft["mPointX2"]);
            Assert.AreEqual("45.5", (string)draft["mPointY2"]);
            Assert.AreEqual("keep-buildpp", (string)draft["mHistoryKey"], "节点级未知历史键必须原位保留");
            Assert.AreEqual(7, (int)((JObject)draft["mHistoryObject"])["nested"]);

            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.IsTrue(validation.IsValid);
            Assert.AreEqual("12.25", (string)node.Parameters["mPointX1"]);
            Assert.AreEqual("@n_0003:Y", (string)node.Parameters["mPointY1"]);
            Assert.AreEqual("30", (string)node.Parameters["mPointX2"]);
            Assert.AreEqual("45.5", (string)node.Parameters["mPointY2"]);
            Assert.AreEqual("keep-buildpp", (string)node.Parameters["mHistoryKey"]);
            Assert.AreEqual(7, (int)((JObject)node.Parameters["mHistoryObject"])["nested"]);
            Assert.IsFalse(session.IsDirty);

            OperationResult<BuildPpNodeParams> bound = NodeParameterBinder.BindBuildPp(node);
            Assert.IsTrue(bound.IsSuccess, bound.Message);
            Assert.AreEqual(string.Empty, bound.Value.ImageLink);
            Assert.AreEqual("12.25", bound.Value.PointX1);
            Assert.AreEqual("@n_0003:Y", bound.Value.PointY1);
            Assert.AreEqual("30", bound.Value.PointX2);
            Assert.AreEqual("45.5", bound.Value.PointY2);

            // 试算只读摘要：MidX/MidY/DeltaX/DeltaY/Distance/AngleRad/AngleDeg。
            editor.OnTrialResultApplied(CreateSnapshot(
                7,
                "n_0201",
                StudioNodeRunState.Ok,
                3.2,
                string.Empty,
                string.Empty,
                new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["MidX"] = 21.5,
                    ["MidY"] = 32.5,
                    ["DeltaX"] = 17.75,
                    ["DeltaY"] = 25.5,
                    ["Distance"] = 31.07,
                    ["AngleRad"] = 0.96,
                    ["AngleDeg"] = 55.0
                }));
            Assert.AreEqual("21.5", editor.MidXText);
            Assert.AreEqual("32.5", editor.MidYText);
            Assert.AreEqual("17.75", editor.DeltaXText);
            Assert.AreEqual("25.5", editor.DeltaYText);
            Assert.AreEqual("31.07", editor.DistanceText);
            Assert.AreEqual("0.96", editor.AngleRadText);
            Assert.AreEqual("55", editor.AngleDegText);
            Assert.AreEqual(7, editor.LastTrialGenerationId);
            Assert.AreEqual(StudioNodeRunState.Ok, editor.LastTrialNodeState);
            Assert.AreEqual("试算完成", editor.TrialStatusText);
            Assert.IsTrue(editor.TrialElapsedText.Contains("ms"));
            session.Dispose();

            // 重新打开：加载刚刚提交的参数，且试算摘要重置为占位。
            var reopenedSession = new OperatorEditorSession("点点构建流程", node, false, null, descriptors[ToolTypeIds.BuildPp], null);
            var reopenedEditor = (BuildPpOperatorEditorViewModel)new BuildPpOperatorEditorFactory().CreateStudioEditor(reopenedSession.Context);
            Assert.AreEqual("12.25", reopenedEditor.PointX1LiteralText);
            Assert.AreEqual(ParameterValueMode.Link, reopenedEditor.PointY1Mode);
            Assert.AreEqual("@n_0003:Y", reopenedEditor.PointY1LinkExpression);
            Assert.AreEqual("30", reopenedEditor.PointX2LiteralText);
            Assert.AreEqual("45.5", reopenedEditor.PointY2LiteralText);
            Assert.AreEqual("—", reopenedEditor.MidXText);
            Assert.IsFalse(reopenedSession.IsDirty);
            reopenedSession.Dispose();
        }

        [TestMethod]
        public void BuildPp_ValidationBlocksMissingOrInvalidPoints_AndFocusesFirstError()
        {
            ProjectNode node = CreateBuildPpNode("n_0202", "点点构建非法", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mLegacy"] = "keep-me"
            });
            string before = node.Parameters.ToString(Formatting.None);
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var session = new OperatorEditorSession("点点构建流程", node, false, null, descriptors[ToolTypeIds.BuildPp], null);
            var editor = (BuildPpOperatorEditorViewModel)new BuildPpOperatorEditorFactory().CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 空白必填坐标：确定被拦截，首错定位 mPointX1 / basic，原节点零改动。
            OperatorEditorValidationSummary validation;
            Assert.IsFalse(session.TryCommitToTarget(node, out validation));
            Assert.IsFalse(validation.IsValid);
            Assert.IsNotNull(validation.FirstError);
            Assert.AreEqual("mPointX1", validation.FirstError.FieldKey);
            Assert.AreEqual("basic", validation.FirstError.TabKey);
            Assert.AreEqual("BUILDPP_POINT_INVALID", validation.FirstError.ErrorCode);
            Assert.AreEqual(before, node.Parameters.ToString(Formatting.None), "校验失败必须保证原节点零改动");
            Assert.IsTrue(editor.PointX1HasError);
            Assert.AreEqual(validation.FirstError.Message, editor.PointX1ErrorMessage);

            // 非有限数、非法文本与空链接分别拦截。
            editor.PointX1LiteralText = "NaN";
            editor.PointY1Mode = ParameterValueMode.Link;
            editor.PointX2LiteralText = "abc";
            editor.PointY2LiteralText = string.Empty;
            OperatorEditorValidationSummary invalidSummary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(invalidSummary.IsValid);
            Assert.IsTrue(ContainsIssue(invalidSummary, "mPointX1", "basic", "BUILDPP_POINT_INVALID"));
            Assert.IsTrue(ContainsIssue(invalidSummary, "mPointY1", "basic", "BUILDPP_POINT_LINK_MISSING"));
            Assert.IsTrue(ContainsIssue(invalidSummary, "mPointX2", "basic", "BUILDPP_POINT_INVALID"));
            Assert.IsTrue(ContainsIssue(invalidSummary, "mPointY2", "basic", "BUILDPP_POINT_INVALID"));
            Assert.IsFalse(session.TryCommitToTarget(node, out validation));
            Assert.AreEqual(before, node.Parameters.ToString(Formatting.None));

            // STA：真实控件渲染与首错字段聚焦。
            StudioStaHelper.Run(() =>
            {
                IReadOnlyList<OperatorEditorTabDescriptor> tabs = editor.Tabs;
                Assert.AreEqual(ExpectedBuildPpTabs.Length, tabs.Count);
                Assert.AreEqual("basic", tabs[0].TabKey);
                var basicView = (FrameworkElement)tabs[0].Content;
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(basicView, 460, 820);
                    Assert.IsNotNull(basicView.FindName("ImageLinkBox"));
                    var pointX1Editor = (ParameterValueEditorControl)basicView.FindName("PointX1Editor");
                    Assert.IsNotNull(pointX1Editor);
                    Assert.AreEqual("px", pointX1Editor.UnitText);
                    Assert.IsTrue(editor.TryFocusField("basic", "mPointX1"), "mPointX1 字段必须可聚焦");
                    TextBox literalBox = GetLiteralBox(pointX1Editor);
                    Assert.IsNotNull(literalBox);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(window), literalBox)
                            || literalBox.IsKeyboardFocusWithin
                            || literalBox.IsFocused,
                        "首错聚焦必须把焦点移到点 1 X 直接值输入框");
                    Assert.IsTrue(editor.TryFocusField("basic", "mImages"), "可选 mImages 链接框应可聚焦");
                    Assert.IsFalse(editor.TryFocusField("basic", "mUnknownField"));
                }
                finally
                {
                    if (window != null)
                    {
                        window.Close();
                    }
                }
            });

            // 修正为合法值后可提交，错误标记清除。
            editor.PointX1LiteralText = "1";
            editor.PointY1Mode = ParameterValueMode.Literal;
            editor.PointY1LiteralText = "2";
            editor.PointX2LiteralText = "3";
            editor.PointY2LiteralText = "4";
            OperatorEditorValidationSummary fixedSummary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsTrue(fixedSummary.IsValid, fixedSummary.FirstError != null ? fixedSummary.FirstError.Message : string.Empty);
            Assert.IsFalse(editor.PointX1HasError);
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.AreEqual("1", (string)node.Parameters["mPointX1"]);
            Assert.AreEqual("keep-me", (string)node.Parameters["mLegacy"]);
            session.Dispose();
        }

        // =====================================================================================
        // LumaCheck
        // =====================================================================================

        [TestMethod]
        public void LumaCheck_HistoricalSpellingKeys_ReadWriteRoundTrip_AndTrialSummary()
        {
            ProjectNode node = CreateLumaCheckNode("n_0211", "亮度检查0", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mRoi"] = "@n_0002:RoiImage",
                ["mMinThreshod"] = 12.5,
                ["mMaxThreshod"] = 210.0,
                ["mHistoryKey"] = "keep-luma"
            });
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var session = new OperatorEditorSession("亮度流程", node, false, null, descriptors[ToolTypeIds.LumaCheck], null);
            var editor = (LumaCheckOperatorEditorViewModel)new LumaCheckOperatorEditorFactory().CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            Assert.AreEqual(ToolTypeIds.LumaCheck, editor.ToolTypeId);
            Assert.IsFalse(editor.IsReadOnlyFallback);
            Assert.IsFalse(session.IsDirty, "仅打开亮度检查编辑器不得改动草稿或标脏");
            Assert.AreEqual("@n_0001:Image", editor.ImageLink);
            Assert.AreEqual("@n_0002:RoiImage", editor.RoiLink);
            Assert.AreEqual("12.5", editor.MinThresholdText);
            Assert.AreEqual("210", editor.MaxThresholdText);
            Assert.AreEqual("—", editor.MeanText);
            Assert.AreEqual("—", editor.ValidAreaText);

            editor.MinThresholdText = "30.25";
            editor.MaxThresholdText = "180.5";
            editor.RoiLink = string.Empty;

            Assert.IsTrue(session.IsDirty);
            JObject draft = session.DraftNode.Parameters;
            Assert.AreEqual(30.25, (double)draft["mMinThreshod"]);
            Assert.AreEqual(180.5, (double)draft["mMaxThreshod"]);
            Assert.AreEqual(string.Empty, (string)draft["mRoi"]);
            Assert.AreEqual("@n_0001:Image", (string)draft["mImages"]);
            Assert.IsFalse(draft.ContainsKey("mMinThreshold"), "必须严格使用历史拼写 mMinThreshod，禁止写入误拼键");
            Assert.IsFalse(draft.ContainsKey("mMaxThreshold"), "必须严格使用历史拼写 mMaxThreshod，禁止写入误拼键");
            Assert.IsFalse(draft.ContainsKey("minThreshold"));
            Assert.IsFalse(draft.ContainsKey("maxThreshold"));
            Assert.AreEqual("keep-luma", (string)draft["mHistoryKey"]);

            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.IsTrue(validation.IsValid);
            Assert.AreEqual(30.25, (double)node.Parameters["mMinThreshod"]);
            Assert.AreEqual(180.5, (double)node.Parameters["mMaxThreshod"]);
            Assert.AreEqual(string.Empty, (string)node.Parameters["mRoi"]);
            Assert.AreEqual("keep-luma", (string)node.Parameters["mHistoryKey"]);
            Assert.IsFalse(session.IsDirty);

            OperationResult<LumaCheckNodeParams> bound = NodeParameterBinder.BindLumaCheck(node);
            Assert.IsTrue(bound.IsSuccess, bound.Message);
            Assert.AreEqual("@n_0001:Image", bound.Value.ImageLink);
            Assert.AreEqual(string.Empty, bound.Value.RoiLink);
            Assert.AreEqual(30.25, bound.Value.MinThreshold);
            Assert.AreEqual(180.5, bound.Value.MaxThreshold);

            editor.OnTrialResultApplied(CreateSnapshot(
                4,
                "n_0211",
                StudioNodeRunState.Ok,
                2.5,
                string.Empty,
                string.Empty,
                new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["Mean"] = 128.5,
                    ["Min"] = 12.0,
                    ["Max"] = 244.0,
                    ["GrayRange"] = 232.0,
                    ["ValidArea"] = 4096.0
                }));
            Assert.AreEqual("128.5", editor.MeanText);
            Assert.AreEqual("12", editor.MinText);
            Assert.AreEqual("244", editor.MaxText);
            Assert.AreEqual("232", editor.GrayRangeText);
            Assert.AreEqual("4096", editor.ValidAreaText);
            Assert.AreEqual(4, editor.LastTrialGenerationId);
            Assert.AreEqual("试算完成", editor.TrialStatusText);
            session.Dispose();

            // 仅配置 mRoi、mImages 为空：至少一项有效，仍可提交且 mImages 落盘空串。
            ProjectNode roiOnlyNode = CreateLumaCheckNode("n_0212", "亮度检查仅区域", new JObject
            {
                ["mImages"] = string.Empty,
                ["mRoi"] = "@n_0002:RoiImage",
                ["mMinThreshod"] = 0.0,
                ["mMaxThreshod"] = 255.0
            });
            var roiSession = new OperatorEditorSession("亮度流程", roiOnlyNode, false, null, descriptors[ToolTypeIds.LumaCheck], null);
            var roiEditor = (LumaCheckOperatorEditorViewModel)new LumaCheckOperatorEditorFactory().CreateStudioEditor(roiSession.Context);
            roiSession.AttachEditor(roiEditor);
            Assert.IsTrue(roiSession.TryCommitToTarget(roiOnlyNode, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.AreEqual(string.Empty, (string)roiOnlyNode.Parameters["mImages"]);
            Assert.AreEqual("@n_0002:RoiImage", (string)roiOnlyNode.Parameters["mRoi"]);
            roiSession.Dispose();
        }

        [TestMethod]
        public void LumaCheck_Validation_SourceAndThresholdRange_AndFocusesFirstError()
        {
            ProjectNode node = CreateLumaCheckNode("n_0213", "亮度检查非法", new JObject
            {
                ["mMinThreshod"] = 10.0,
                ["mMaxThreshod"] = 200.0,
                ["mKeep"] = "keep-luma-validation"
            });
            string before = node.Parameters.ToString(Formatting.None);
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var session = new OperatorEditorSession("亮度流程", node, false, null, descriptors[ToolTypeIds.LumaCheck], null);
            var editor = (LumaCheckOperatorEditorViewModel)new LumaCheckOperatorEditorFactory().CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 来源全空：拦截并定位 mImages / basic。
            OperatorEditorValidationSummary validation;
            Assert.IsFalse(session.TryCommitToTarget(node, out validation));
            Assert.IsNotNull(validation.FirstError);
            Assert.AreEqual("mImages", validation.FirstError.FieldKey);
            Assert.AreEqual("basic", validation.FirstError.TabKey);
            Assert.AreEqual("LUMACHECK_SOURCE_MISSING", validation.FirstError.ErrorCode);
            Assert.IsTrue(editor.ImageHasError);
            Assert.AreEqual(before, node.Parameters.ToString(Formatting.None));

            // 配置来源后可继续校验阈值。
            editor.RoiLink = "@n_0002:RoiImage";

            editor.MinThresholdText = "-1";
            Assert.IsTrue(ContainsIssue(editor.ValidateAndSyncToDraft(session.DraftNode), "mMinThreshod", "basic", "LUMACHECK_MIN_INVALID"));
            editor.MinThresholdText = "abc";
            Assert.IsTrue(ContainsIssue(editor.ValidateAndSyncToDraft(session.DraftNode), "mMinThreshod", "basic", "LUMACHECK_MIN_INVALID"));
            editor.MinThresholdText = "256";
            Assert.IsTrue(ContainsIssue(editor.ValidateAndSyncToDraft(session.DraftNode), "mMinThreshod", "basic", "LUMACHECK_MIN_INVALID"));

            editor.MinThresholdText = "100";
            editor.MaxThresholdText = "50";
            OperatorEditorValidationSummary rangeSummary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(rangeSummary.IsValid);
            Assert.AreEqual("mMaxThreshod", rangeSummary.FirstError.FieldKey);
            Assert.AreEqual("basic", rangeSummary.FirstError.TabKey);
            Assert.AreEqual("LUMACHECK_RANGE_INVALID", rangeSummary.FirstError.ErrorCode);
            editor.MaxThresholdText = "300";
            Assert.IsTrue(ContainsIssue(editor.ValidateAndSyncToDraft(session.DraftNode), "mMaxThreshod", "basic", "LUMACHECK_MAX_INVALID"));
            editor.MaxThresholdText = "NaN";
            Assert.IsTrue(ContainsIssue(editor.ValidateAndSyncToDraft(session.DraftNode), "mMaxThreshod", "basic", "LUMACHECK_MAX_INVALID"));
            Assert.IsFalse(session.TryCommitToTarget(node, out validation));
            Assert.AreEqual(before, node.Parameters.ToString(Formatting.None), "校验失败必须保证原节点零改动");

            // STA：真实控件与首错聚焦。
            StudioStaHelper.Run(() =>
            {
                IReadOnlyList<OperatorEditorTabDescriptor> tabs = editor.Tabs;
                Assert.AreEqual(ExpectedLumaCheckTabs.Length, tabs.Count);
                Assert.AreEqual("basic", tabs[0].TabKey);
                var basicView = (FrameworkElement)tabs[0].Content;
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(basicView, 460, 820);
                    var minBox = (TextBox)basicView.FindName("MinThresholdBox");
                    var maxBox = (TextBox)basicView.FindName("MaxThresholdBox");
                    Assert.IsNotNull(minBox);
                    Assert.IsNotNull(maxBox);
                    Assert.IsNotNull(basicView.FindName("ImageLinkBox"));
                    Assert.IsNotNull(basicView.FindName("RoiLinkBox"));
                    Assert.IsTrue(editor.TryFocusField("basic", "mMinThreshod"), "mMinThreshod 字段必须可聚焦");
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(window), minBox)
                            || minBox.IsKeyboardFocusWithin
                            || minBox.IsFocused,
                        "首错聚焦必须移到最小灰度阈值输入框");
                    Assert.IsTrue(editor.TryFocusField("basic", "mMaxThreshod"));
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(window), maxBox)
                            || maxBox.IsKeyboardFocusWithin
                            || maxBox.IsFocused,
                        "mMaxThreshod 字段必须可聚焦");
                    Assert.IsTrue(editor.TryFocusField("basic", "mImages"));
                    Assert.IsTrue(editor.TryFocusField("basic", "mRoi"));
                    Assert.IsFalse(editor.TryFocusField("basic", "mMinThreshold"), "误拼键不得被接受为可聚焦字段");
                }
                finally
                {
                    if (window != null)
                    {
                        window.Close();
                    }
                }
            });

            // 边界合法值（0 与 255）可提交。
            editor.MinThresholdText = "0";
            editor.MaxThresholdText = "255";
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.AreEqual(0.0, (double)node.Parameters["mMinThreshod"]);
            Assert.AreEqual(255.0, (double)node.Parameters["mMaxThreshod"]);
            Assert.AreEqual("keep-luma-validation", (string)node.Parameters["mKeep"]);
            session.Dispose();
        }

        // =====================================================================================
        // AffineTransform
        // =====================================================================================

        [TestMethod]
        public void AffineTransform_RigidMode_AngleUnits_LinkRad_AndMapPointPairValidation()
        {
            ProjectNode node = CreateAffineNode("n_0221", "仿射变换刚体", new JObject
            {
                ["mFormX"] = "10",
                ["mFormY"] = "20",
                ["mFormR"] = "0.5",
                ["mToX"] = "110",
                ["mToY"] = "220",
                ["mToR"] = "1.0707963267948966",
                ["mMapPointX"] = "数据链接",
                ["mMapPointY"] = "数据链接",
                ["mHistoryNote"] = "keep-affine"
            });
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var session = new OperatorEditorSession("仿射流程", node, false, null, descriptors[ToolTypeIds.AffineTransform], null);
            var editor = (AffineTransformOperatorEditorViewModel)new AffineTransformOperatorEditorFactory().CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            Assert.AreEqual(ToolTypeIds.AffineTransform, editor.ToolTypeId);
            Assert.IsFalse(editor.IsReadOnlyFallback);
            Assert.IsFalse(session.IsDirty, "仅打开仿射变换编辑器不得改动草稿或标脏");
            Assert.IsFalse(editor.IsMatrixMode);
            Assert.IsTrue(editor.IsRigidMode);
            Assert.AreEqual("rigid", editor.TransformMode);
            Assert.AreEqual("rad", editor.AngleDisplayUnit);
            Assert.AreEqual("0.5", editor.FormRLiteralText);
            Assert.AreEqual("1.0707963267948966", editor.ToRLiteralText);
            Assert.AreEqual("rad", editor.FormRUnit);
            Assert.AreEqual("rad", editor.ToRUnit);
            Assert.IsTrue(editor.AngleUnitHint.Contains("rad"));
            Assert.AreEqual(ParameterValueMode.Literal, editor.MapPointXMode);
            Assert.AreEqual(string.Empty, editor.MapPointXLiteralText);
            Assert.AreEqual(ParameterValueMode.Literal, editor.MapPointYMode);
            Assert.IsFalse(string.IsNullOrEmpty(editor.MatrixPreviewText));
            Assert.AreNotEqual("—", editor.MatrixPreviewText, "刚体六参数齐全时应能给出实时矩阵预览");

            // 切换为 deg：显示文本精确换算，草稿物理角度仍 rad 不变。
            editor.AngleDisplayUnit = "deg";
            Assert.AreEqual("deg", editor.AngleDisplayUnit);
            Assert.AreEqual("deg", editor.FormRUnit);
            Assert.IsTrue(editor.AngleUnitHint.Contains("deg"));
            Assert.IsTrue(editor.AngleUnitHint.Contains("rad"));
            Assert.AreEqual(0.5 * (180.0 / Math.PI), ParseDouble(editor.FormRLiteralText), 1e-12);
            Assert.AreEqual(1.0707963267948966 * (180.0 / Math.PI), ParseDouble(editor.ToRLiteralText), 1e-12);
            Assert.AreEqual("deg", (string)session.DraftNode.Parameters["mAngleDisplayUnit"]);
            Assert.AreEqual("0.5", (string)session.DraftNode.Parameters["mFormR"], "切换显示单位不得改写草稿中按 rad 落盘的物理角度文本");
            Assert.AreEqual("1.0707963267948966", (string)session.DraftNode.Parameters["mToR"]);

            // 再切回 rad：无损还原初始文本。
            editor.AngleDisplayUnit = "rad";
            Assert.AreEqual("0.5", editor.FormRLiteralText);
            Assert.AreEqual("1.0707963267948966", editor.ToRLiteralText);

            // 切回 deg 并按度输入 90 / 45：落盘恒按 rad 换算。
            editor.AngleDisplayUnit = "deg";
            editor.FormRLiteralText = "90";
            editor.ToRLiteralText = "45";
            Assert.AreEqual(Math.PI / 2.0, ParseDouble((string)session.DraftNode.Parameters["mFormR"]), 1e-15);
            Assert.AreEqual(Math.PI / 4.0, ParseDouble((string)session.DraftNode.Parameters["mToR"]), 1e-15);
            Assert.AreEqual("deg", (string)session.DraftNode.Parameters["mAngleDisplayUnit"]);

            // 待变换点仅配置 X：成对校验拦截并定位 mMapPointY / point。
            editor.MapPointXLiteralText = "12.5";
            OperatorEditorValidationSummary pairSummary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(pairSummary.IsValid);
            Assert.AreEqual("mMapPointY", pairSummary.FirstError.FieldKey);
            Assert.AreEqual("point", pairSummary.FirstError.TabKey);
            Assert.AreEqual("AFFINE_MAPPOINT_PAIR_REQUIRED", pairSummary.FirstError.ErrorCode);
            Assert.AreEqual("12.5", (string)session.DraftNode.Parameters["mMapPointX"]);
            Assert.AreEqual("数据链接", (string)session.DraftNode.Parameters["mMapPointY"]);

            OperatorEditorValidationSummary validation;
            Assert.IsFalse(session.TryCommitToTarget(node, out validation));
            Assert.AreEqual("AFFINE_MAPPOINT_PAIR_REQUIRED", validation.FirstError.ErrorCode);
            Assert.AreEqual("10", (string)node.Parameters["mFormX"]);

            // 同时配置 Y 链接：校验通过并提交。
            editor.MapPointYMode = ParameterValueMode.Link;
            editor.MapPointYLinkExpression = "@n_0008:Y";
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.AreEqual("10", (string)node.Parameters["mFormX"]);
            Assert.AreEqual("110", (string)node.Parameters["mToX"]);
            Assert.AreEqual("12.5", (string)node.Parameters["mMapPointX"]);
            Assert.AreEqual("@n_0008:Y", (string)node.Parameters["mMapPointY"]);
            Assert.AreEqual("deg", (string)node.Parameters["mAngleDisplayUnit"]);
            Assert.AreEqual("keep-affine", (string)node.Parameters["mHistoryNote"]);
            Assert.IsFalse(node.Parameters.ContainsKey("matrix"));
            Assert.IsFalse(node.Parameters.ContainsKey("mMatrix"));

            OperationResult<AffineTransformNodeParams> bound = NodeParameterBinder.BindAffineTransform(node);
            Assert.IsTrue(bound.IsSuccess, bound.Message);
            Assert.IsFalse(bound.Value.HasMatrix);
            Assert.AreEqual("10", bound.Value.FromX);
            Assert.AreEqual("12.5", bound.Value.MapPointX);
            Assert.AreEqual("@n_0008:Y", bound.Value.MapPointY);
            Assert.AreEqual(Math.PI / 2.0, ParseDouble(bound.Value.FromR), 1e-15, "mFormR 必须按 rad 落盘");
            Assert.AreEqual(Math.PI / 4.0, ParseDouble(bound.Value.ToR), 1e-15, "mToR 必须按 rad 落盘");

            // Link 模式：显式标注 rad，表达式原文写入并提交。
            editor.FormRMode = ParameterValueMode.Link;
            Assert.AreEqual("rad", editor.FormRUnit, "Link 模式角度必须显式标注 rad");
            editor.FormRLinkExpression = "@n_0009:AngleRad";
            Assert.AreEqual("rad", editor.FormRUnit);
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.AreEqual("@n_0009:AngleRad", (string)node.Parameters["mFormR"]);
            OperationResult<AffineTransformNodeParams> linkBound = NodeParameterBinder.BindAffineTransform(node);
            Assert.IsTrue(linkBound.IsSuccess, linkBound.Message);
            Assert.AreEqual("@n_0009:AngleRad", linkBound.Value.FromR);
            session.Dispose();

            // 重新打开：偏好单位 deg 被记住，链接模式仍显式标注 rad，rad 落盘角度按 deg 换算显示。
            var reopenSession = new OperatorEditorSession("仿射流程", node, false, null, descriptors[ToolTypeIds.AffineTransform], null);
            var reopenEditor = (AffineTransformOperatorEditorViewModel)new AffineTransformOperatorEditorFactory().CreateStudioEditor(reopenSession.Context);
            Assert.AreEqual("deg", reopenEditor.AngleDisplayUnit);
            Assert.AreEqual(ParameterValueMode.Link, reopenEditor.FormRMode);
            Assert.AreEqual("@n_0009:AngleRad", reopenEditor.FormRLinkExpression);
            Assert.AreEqual("rad", reopenEditor.FormRUnit, "重开节点后 Link 模式角度仍必须显式标注 rad");
            Assert.AreEqual("deg", reopenEditor.ToRUnit);
            Assert.AreEqual(45.0, ParseDouble(reopenEditor.ToRLiteralText), 1e-9, "节点内 rad 落盘值 (π/4) 必须按 deg 偏好显示为 45");
            Assert.IsFalse(reopenSession.IsDirty);
            reopenSession.Dispose();

            // 刚体模式非法输入：非有限直接值与空链接拦截，原节点零改动。
            ProjectNode invalidNode = CreateAffineNode("n_0222", "仿射变换非法", new JObject
            {
                ["mFormX"] = "abc",
                ["mFormY"] = "0",
                ["mFormR"] = "NaN",
                ["mToX"] = "0",
                ["mToY"] = "0",
                ["mToR"] = "0"
            });
            string invalidBefore = invalidNode.Parameters.ToString(Formatting.None);
            var invalidSession = new OperatorEditorSession("仿射流程", invalidNode, false, null, descriptors[ToolTypeIds.AffineTransform], null);
            var invalidEditor = (AffineTransformOperatorEditorViewModel)new AffineTransformOperatorEditorFactory().CreateStudioEditor(invalidSession.Context);
            invalidSession.AttachEditor(invalidEditor);
            OperatorEditorValidationSummary invalidSummary = invalidEditor.ValidateAndSyncToDraft(invalidSession.DraftNode);
            Assert.IsFalse(invalidSummary.IsValid);
            Assert.IsTrue(ContainsIssue(invalidSummary, "mFormX", "transform", "AFFINE_RIGID_VALUE_INVALID"));
            Assert.IsTrue(ContainsIssue(invalidSummary, "mFormR", "transform", "AFFINE_ANGLE_INVALID"));
            Assert.IsFalse(invalidSession.TryCommitToTarget(invalidNode, out validation));
            Assert.AreEqual(invalidBefore, invalidNode.Parameters.ToString(Formatting.None));
            invalidEditor.FormXMode = ParameterValueMode.Link;
            Assert.IsTrue(ContainsIssue(invalidEditor.ValidateAndSyncToDraft(invalidSession.DraftNode), "mFormX", "transform", "AFFINE_RIGID_LINK_MISSING"));
            invalidSession.Dispose();
        }

        [TestMethod]
        public void AffineTransform_ExplicitMatrixMode_RoundTrip_Validation_AndSwitchBackRemovesMatrixAliases()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();

            // 1) 显式矩阵模式读写往返与预览。
            ProjectNode matrixNode = CreateAffineNode("n_0231", "仿射变换矩阵", new JObject
            {
                ["matrix"] = new JArray(1, 0, 5, 0, 1, 6),
                ["mFormX"] = "0",
                ["mFormY"] = "0",
                ["mFormR"] = "0",
                ["mToX"] = "0",
                ["mToY"] = "0",
                ["mToR"] = "0",
                ["mMapPointX"] = "数据链接",
                ["mMapPointY"] = "数据链接",
                ["mHistory"] = "keep-matrix"
            });
            var session = new OperatorEditorSession("仿射流程", matrixNode, false, null, descriptors[ToolTypeIds.AffineTransform], null);
            var editor = (AffineTransformOperatorEditorViewModel)new AffineTransformOperatorEditorFactory().CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            Assert.IsTrue(editor.IsMatrixMode);
            Assert.IsFalse(editor.IsRigidMode);
            Assert.AreEqual("matrix", editor.TransformMode);
            Assert.IsFalse(session.IsDirty, "仅打开显式矩阵模式编辑器不得标脏");
            Assert.AreEqual("1", editor.MatrixM00Text);
            Assert.AreEqual("0", editor.MatrixM01Text);
            Assert.AreEqual("5", editor.MatrixM02Text);
            Assert.AreEqual("0", editor.MatrixM10Text);
            Assert.AreEqual("1", editor.MatrixM11Text);
            Assert.AreEqual("6", editor.MatrixM12Text);
            Assert.AreEqual("[1, 0, 5, 0, 1, 6]", editor.MatrixPreviewText);

            editor.MatrixM02Text = "15.5";
            editor.MatrixM12Text = "-4";
            Assert.IsTrue(session.IsDirty);
            var draftMatrix = session.DraftNode.Parameters["matrix"] as JArray;
            Assert.IsNotNull(draftMatrix);
            Assert.AreEqual(6, draftMatrix.Count);
            Assert.AreEqual(1.0, (double)draftMatrix[0]);
            Assert.AreEqual(15.5, (double)draftMatrix[2]);
            Assert.AreEqual(-4.0, (double)draftMatrix[5]);
            Assert.AreEqual("keep-matrix", (string)session.DraftNode.Parameters["mHistory"]);
            Assert.AreEqual("[1, 0, 15.5, 0, 1, -4]", editor.MatrixPreviewText);

            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(matrixNode, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            OperationResult<AffineTransformNodeParams> bound = NodeParameterBinder.BindAffineTransform(matrixNode);
            Assert.IsTrue(bound.IsSuccess, bound.Message);
            Assert.IsTrue(bound.Value.HasMatrix);
            Assert.AreEqual(15.5, bound.Value.Matrix[2]);
            Assert.AreEqual(-4.0, bound.Value.Matrix[5]);
            Assert.AreEqual("keep-matrix", (string)matrixNode.Parameters["mHistory"]);

            // 切回刚体模式：必须移除 matrix（含历史别名 mMatrix），BindAffineTransform 走刚体分支。
            editor.IsMatrixMode = false;
            Assert.IsTrue(editor.IsRigidMode);
            Assert.IsFalse(session.DraftNode.Parameters.ContainsKey("matrix"));
            Assert.IsFalse(session.DraftNode.Parameters.ContainsKey("mMatrix"));
            Assert.AreEqual("1", editor.MatrixM00Text, "切回刚体模式不得丢失界面矩阵缓存，便于再次切回");
            Assert.AreEqual("15.5", editor.MatrixM02Text);
            Assert.IsTrue(session.TryCommitToTarget(matrixNode, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.IsFalse(matrixNode.Parameters.ContainsKey("matrix"));
            Assert.IsFalse(matrixNode.Parameters.ContainsKey("mMatrix"));
            Assert.AreEqual("keep-matrix", (string)matrixNode.Parameters["mHistory"]);
            OperationResult<AffineTransformNodeParams> rigidBound = NodeParameterBinder.BindAffineTransform(matrixNode);
            Assert.IsTrue(rigidBound.IsSuccess, rigidBound.Message);
            Assert.IsFalse(rigidBound.Value.HasMatrix);

            // 再切回显式矩阵：按原矩阵 6 值写回规范矩阵键。
            editor.IsMatrixMode = true;
            Assert.IsTrue(session.TryCommitToTarget(matrixNode, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            var restoredMatrix = matrixNode.Parameters["matrix"] as JArray;
            Assert.IsNotNull(restoredMatrix);
            Assert.AreEqual(15.5, (double)restoredMatrix[2]);
            Assert.AreEqual(-4.0, (double)restoredMatrix[5]);

            // 非法元素拦截：显式矩阵模式必填 6 个有限数。
            editor.MatrixM01Text = "abc";
            OperatorEditorValidationSummary invalidMatrix = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(invalidMatrix.IsValid);
            Assert.AreEqual("matrix", invalidMatrix.FirstError.FieldKey);
            Assert.AreEqual("transform", invalidMatrix.FirstError.TabKey);
            Assert.AreEqual("AFFINE_MATRIX_INVALID", invalidMatrix.FirstError.ErrorCode);
            string matrixBefore = matrixNode.Parameters.ToString(Formatting.None);
            Assert.IsFalse(session.TryCommitToTarget(matrixNode, out validation));
            Assert.AreEqual(matrixBefore, matrixNode.Parameters.ToString(Formatting.None));
            editor.MatrixM01Text = "0";
            session.Dispose();

            // 2) 仅含历史别名 mMatrix 的旧工程节点：识别为显式模式，切回刚体时同时移除 mMatrix。
            ProjectNode legacyNode = CreateAffineNode("n_0232", "仿射旧别名", new JObject
            {
                ["mMatrix"] = new JArray(2, 0, 7, 0, 2, 8),
                ["mFormX"] = "1",
                ["mFormY"] = "2",
                ["mFormR"] = "0.25",
                ["mToX"] = "3",
                ["mToY"] = "4",
                ["mToR"] = "0.5",
                ["mHistory2"] = "keep-legacy"
            });
            var legacySession = new OperatorEditorSession("仿射流程", legacyNode, false, null, descriptors[ToolTypeIds.AffineTransform], null);
            var legacyEditor = (AffineTransformOperatorEditorViewModel)new AffineTransformOperatorEditorFactory().CreateStudioEditor(legacySession.Context);
            legacySession.AttachEditor(legacyEditor);
            Assert.IsTrue(legacyEditor.IsMatrixMode, "存在历史别名 mMatrix 时必须识别为显式矩阵模式");
            Assert.AreEqual("2", legacyEditor.MatrixM00Text);
            Assert.AreEqual("7", legacyEditor.MatrixM02Text);
            Assert.AreEqual("2", legacyEditor.MatrixM11Text);
            Assert.AreEqual("8", legacyEditor.MatrixM12Text);
            Assert.IsFalse(legacySession.IsDirty);

            legacyEditor.IsMatrixMode = false;
            Assert.IsFalse(legacySession.DraftNode.Parameters.ContainsKey("matrix"));
            Assert.IsFalse(legacySession.DraftNode.Parameters.ContainsKey("mMatrix"));
            Assert.IsTrue(legacySession.TryCommitToTarget(legacyNode, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.IsFalse(legacyNode.Parameters.ContainsKey("matrix"));
            Assert.IsFalse(legacyNode.Parameters.ContainsKey("mMatrix"));
            Assert.AreEqual("keep-legacy", (string)legacyNode.Parameters["mHistory2"]);
            OperationResult<AffineTransformNodeParams> legacyBound = NodeParameterBinder.BindAffineTransform(legacyNode);
            Assert.IsTrue(legacyBound.IsSuccess, legacyBound.Message);
            Assert.IsFalse(legacyBound.Value.HasMatrix);
            Assert.AreEqual("1", legacyBound.Value.FromX);
            Assert.AreEqual("0.25", legacyBound.Value.FromR);
            legacySession.Dispose();

            // 3) 结构非法的 matrix（3 元素）：加载即拦截，绝不静默改写为刚体。
            ProjectNode badMatrixNode = CreateAffineNode("n_0233", "仿射非法矩阵", new JObject
            {
                ["matrix"] = new JArray(1, 2, 3),
                ["mHistory3"] = "keep-bad-matrix"
            });
            string badBefore = badMatrixNode.Parameters.ToString(Formatting.None);
            var badSession = new OperatorEditorSession("仿射流程", badMatrixNode, false, null, descriptors[ToolTypeIds.AffineTransform], null);
            var badEditor = (AffineTransformOperatorEditorViewModel)new AffineTransformOperatorEditorFactory().CreateStudioEditor(badSession.Context);
            badSession.AttachEditor(badEditor);
            Assert.IsTrue(badEditor.IsMatrixMode);
            OperatorEditorValidationSummary badSummary = badEditor.ValidateAndSyncToDraft(badSession.DraftNode);
            Assert.IsFalse(badSummary.IsValid);
            Assert.AreEqual("AFFINE_MATRIX_INVALID", badSummary.FirstError.ErrorCode);
            Assert.IsFalse(badSession.TryCommitToTarget(badMatrixNode, out validation));
            Assert.AreEqual(badBefore, badMatrixNode.Parameters.ToString(Formatting.None));

            // 补齐 6 个有限数后可提交，未知历史键原位保留。
            badEditor.MatrixM00Text = "1";
            badEditor.MatrixM01Text = "0";
            badEditor.MatrixM02Text = "0";
            badEditor.MatrixM10Text = "0";
            badEditor.MatrixM11Text = "1";
            badEditor.MatrixM12Text = "0";
            Assert.IsTrue(badSession.TryCommitToTarget(badMatrixNode, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            var fixedMatrix = badMatrixNode.Parameters["matrix"] as JArray;
            Assert.IsNotNull(fixedMatrix);
            Assert.AreEqual(6, fixedMatrix.Count);
            Assert.AreEqual("keep-bad-matrix", (string)badMatrixNode.Parameters["mHistory3"]);
            badSession.Dispose();

            // 4) 空白刚体节点切换为显式矩阵：默认单位阵写回规范 matrix 键。
            ProjectNode rigidNode = CreateAffineNode("n_0234", "仿射空白刚体", new JObject
            {
                ["mFormX"] = "0",
                ["mFormY"] = "0",
                ["mFormR"] = "0",
                ["mToX"] = "0",
                ["mToY"] = "0",
                ["mToR"] = "0"
            });
            var rigidSession = new OperatorEditorSession("仿射流程", rigidNode, false, null, descriptors[ToolTypeIds.AffineTransform], null);
            var rigidEditor = (AffineTransformOperatorEditorViewModel)new AffineTransformOperatorEditorFactory().CreateStudioEditor(rigidSession.Context);
            rigidSession.AttachEditor(rigidEditor);
            Assert.IsFalse(rigidEditor.IsMatrixMode);
            rigidEditor.IsMatrixMode = true;
            Assert.IsTrue(rigidNode.Parameters.ContainsKey("mFormX"));
            var identityMatrix = rigidSession.DraftNode.Parameters["matrix"] as JArray;
            Assert.IsNotNull(identityMatrix, "刚体节点切换到显式矩阵模式应立即写入 6 元素 matrix");
            Assert.AreEqual(6, identityMatrix.Count);
            Assert.AreEqual(1.0, (double)identityMatrix[0]);
            Assert.AreEqual(1.0, (double)identityMatrix[4]);
            Assert.IsTrue(rigidSession.TryCommitToTarget(rigidNode, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            OperationResult<AffineTransformNodeParams> identityBound = NodeParameterBinder.BindAffineTransform(rigidNode);
            Assert.IsTrue(identityBound.IsSuccess, identityBound.Message);
            Assert.IsTrue(identityBound.Value.HasMatrix);
            Assert.AreEqual(1.0, identityBound.Value.Matrix[0]);
            Assert.AreEqual(1.0, identityBound.Value.Matrix[4]);
            rigidSession.Dispose();
        }

        // =====================================================================================
        // 生命周期：取消零脏写 / 只读保护
        // =====================================================================================

        [TestMethod]
        public async System.Threading.Tasks.Task VisionGeoEditors_CancelAndReadOnly_LeaveOriginalNodeUntouched()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();
            var registry = new OperatorEditorFactoryRegistry();
            registry.Register(new BuildPpOperatorEditorFactory());
            registry.Register(new LumaCheckOperatorEditorFactory());
            registry.Register(new AffineTransformOperatorEditorFactory());

            ProjectNode buildPpNode = CreateBuildPpNode("n_0241", "点点构建取消", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mPointX1"] = "10",
                ["mPointY1"] = "20",
                ["mPointX2"] = "30",
                ["mPointY2"] = "40",
                ["mKeep"] = "keep-buildpp-cancel"
            });
            ProjectNode lumaNode = CreateLumaCheckNode("n_0242", "亮度取消", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mRoi"] = "@n_0002:RoiImage",
                ["mMinThreshod"] = 5.0,
                ["mMaxThreshod"] = 240.0,
                ["mKeep"] = "keep-luma-cancel"
            });
            ProjectNode affineNode = CreateAffineNode("n_0243", "仿射取消", new JObject
            {
                ["mFormX"] = "1",
                ["mFormY"] = "2",
                ["mFormR"] = "0.5",
                ["mToX"] = "3",
                ["mToY"] = "4",
                ["mToR"] = "1.0",
                ["mMapPointX"] = "数据链接",
                ["mMapPointY"] = "数据链接",
                ["mKeep"] = "keep-affine-cancel"
            });

            int confirmCalls = 0;
            Func<string, bool> prompt = name =>
            {
                confirmCalls++;
                return true;
            };

            using (var coordinator = new OperatorEditorCoordinator(
                registry,
                new[]
                {
                    descriptors[ToolTypeIds.BuildPp],
                    descriptors[ToolTypeIds.LumaCheck],
                    descriptors[ToolTypeIds.AffineTransform]
                },
                null,
                prompt))
            {
                await AssertCancelAndReadOnlyAsync(
                    coordinator,
                    buildPpNode,
                    "点点构建取消",
                    "mKeep",
                    "keep-buildpp-cancel",
                    (IStudioOperatorEditor e) => ((BuildPpOperatorEditorViewModel)e).PointX1LiteralText = "999",
                    (IStudioOperatorEditor e) => ((BuildPpOperatorEditorViewModel)e).PointX1LiteralText,
                    "10",
                    () => confirmCalls);
                await AssertCancelAndReadOnlyAsync(
                    coordinator,
                    lumaNode,
                    "亮度取消",
                    "mKeep",
                    "keep-luma-cancel",
                    (IStudioOperatorEditor e) => ((LumaCheckOperatorEditorViewModel)e).MinThresholdText = "77",
                    (IStudioOperatorEditor e) => ((LumaCheckOperatorEditorViewModel)e).MinThresholdText,
                    "5",
                    () => confirmCalls);
                await AssertCancelAndReadOnlyAsync(
                    coordinator,
                    affineNode,
                    "仿射取消",
                    "mKeep",
                    "keep-affine-cancel",
                    (IStudioOperatorEditor e) => ((AffineTransformOperatorEditorViewModel)e).FormXLiteralText = "55",
                    (IStudioOperatorEditor e) => ((AffineTransformOperatorEditorViewModel)e).FormXLiteralText,
                    "1",
                    () => confirmCalls);
            }
        }

        private static async System.Threading.Tasks.Task AssertCancelAndReadOnlyAsync(
            OperatorEditorCoordinator coordinator,
            ProjectNode node,
            string nodeName,
            string preservedKey,
            string preservedValue,
            Action<IStudioOperatorEditor> mutateDirty,
            Func<IStudioOperatorEditor, string> readEditedField,
            string originalFieldValue,
            Func<int> confirmCount)
        {
            string before = node.Parameters.ToString(Formatting.None);

            // 1) 未改动直接关闭：不询问、零脏写。
            OperatorEditorSession cleanSession = await coordinator.OpenAsync("测试流程", node);
            Assert.IsNotNull(cleanSession);
            Assert.IsFalse(cleanSession.IsDirty, nodeName + " 仅打开不得标脏");
            Assert.IsTrue(await coordinator.CloseAsync());

            // 2) 修改草稿后取消并确认放弃：原节点零改动，释放后拒绝校验。
            OperatorEditorSession dirtySession = await coordinator.OpenAsync("测试流程", node);
            IStudioOperatorEditor dirtyEditor = dirtySession.Editor;
            Assert.IsNotNull(dirtyEditor);
            mutateDirty(dirtyEditor);
            Assert.IsTrue(dirtySession.IsDirty, nodeName + " 修改后必须标脏");
            Assert.AreEqual(before, node.Parameters.ToString(Formatting.None), "未提交前原节点必须零改动");
            int callsBeforeClose = confirmCount();
            Assert.IsTrue(await coordinator.CloseAsync());
            Assert.AreEqual(callsBeforeClose + 1, confirmCount(), "脏草稿关闭必须触发确认回调");
            Assert.AreEqual(before, node.Parameters.ToString(Formatting.None), "取消放弃后原节点必须零改动");
            Assert.ThrowsException<ObjectDisposedException>(() => dirtyEditor.ValidateAndSyncToDraft(dirtySession.DraftNode));

            // 3) 重新打开：草稿从原节点基线加载，确认取消没有留下任何脏写。
            OperatorEditorSession reopened = await coordinator.OpenAsync("测试流程", node);
            Assert.IsFalse(reopened.IsDirty);
            Assert.AreEqual(originalFieldValue, readEditedField(reopened.Editor));
            Assert.IsTrue(await coordinator.CloseAsync());

            // 4) 只读保护：拒绝字段写入草稿、拒绝提交，原节点零改动。
            OperatorEditorSession readOnlySession = await coordinator.OpenAsync("测试流程", node, true, "工程只读保护");
            IStudioOperatorEditor readOnlyEditor = readOnlySession.Editor;
            mutateDirty(readOnlyEditor);
            Assert.AreEqual(before, readOnlySession.DraftNode.Parameters.ToString(Formatting.None), "只读编辑器字段写入不得污染草稿");
            OperatorEditorValidationSummary readOnlyValidation;
            Assert.IsFalse(readOnlySession.TryCommitToTarget(node, out readOnlyValidation));
            Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", readOnlyValidation.FirstError.ErrorCode);
            Assert.AreEqual(before, node.Parameters.ToString(Formatting.None));
            Assert.AreEqual(preservedValue, (string)node.Parameters[preservedKey]);
            Assert.IsTrue(await coordinator.CloseAsync());
        }

        // =====================================================================================
        // STA 离屏窄浮窗渲染、无裁切与聚焦
        // =====================================================================================

        [TestMethod]
        public void VisionGeoEditors_StaOffscreen_NarrowFloatingLayout_AndFocusTargets()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateDescriptorMap();

            StudioStaHelper.Run(() =>
            {
                // ---------- BuildPp ----------
                ProjectNode buildPpNode = CreateBuildPpNode("n_0251", "点点构建STA", new JObject
                {
                    ["mImages"] = "@n_0001:Image",
                    ["mPointX1"] = "10.5",
                    ["mPointY1"] = "20",
                    ["mPointX2"] = "30",
                    ["mPointY2"] = "40"
                });
                var buildPpSession = new OperatorEditorSession("测试流程", buildPpNode, false, null, descriptors[ToolTypeIds.BuildPp], null);
                var buildPpEditor = (BuildPpOperatorEditorViewModel)new BuildPpOperatorEditorFactory().CreateStudioEditor(buildPpSession.Context);
                buildPpSession.AttachEditor(buildPpEditor);

                IReadOnlyList<OperatorEditorTabDescriptor> buildPpTabs = buildPpEditor.Tabs;
                Assert.AreEqual(ExpectedBuildPpTabs.Length, buildPpTabs.Count);
                Assert.AreEqual("basic", buildPpTabs[0].TabKey);
                var buildPpView = (FrameworkElement)buildPpTabs[0].Content;
                Window buildPpWindow = null;
                try
                {
                    buildPpWindow = B20VisualTestSurface.ShowOffscreen(buildPpView, 460, 820);
                    Assert.IsNotNull(buildPpView.FindName("ImageLinkBox"));
                    var pointX1Editor = (ParameterValueEditorControl)buildPpView.FindName("PointX1Editor");
                    var pointY2Editor = (ParameterValueEditorControl)buildPpView.FindName("PointY2Editor");
                    Assert.IsNotNull(pointX1Editor);
                    Assert.IsNotNull(pointY2Editor);
                    Assert.AreEqual("px", pointX1Editor.UnitText);
                    Assert.AreEqual(ParameterValueMode.Literal, pointX1Editor.Mode);
                    Assert.AreEqual("10.5", pointX1Editor.LiteralText);
                    Assert.IsNotNull(buildPpView.FindName("MidXTextBlock"));
                    Assert.IsNotNull(buildPpView.FindName("AngleDegTextBlock"));

                    B20VisualTestSurface.AssertNoLayoutClipping(buildPpView, new List<KeyValuePair<string, FrameworkElement>>
                    {
                        new KeyValuePair<string, FrameworkElement>("参考图像链接", (FrameworkElement)buildPpView.FindName("ImageLinkBox")),
                        new KeyValuePair<string, FrameworkElement>("点 1 X", pointX1Editor),
                        new KeyValuePair<string, FrameworkElement>("点 1 Y", (FrameworkElement)buildPpView.FindName("PointY1Editor")),
                        new KeyValuePair<string, FrameworkElement>("点 2 X", (FrameworkElement)buildPpView.FindName("PointX2Editor")),
                        new KeyValuePair<string, FrameworkElement>("点 2 Y", pointY2Editor),
                        new KeyValuePair<string, FrameworkElement>("试算摘要卡", (FrameworkElement)buildPpView.FindName("TrialSummaryCard"))
                    });

                    buildPpEditor.OnTrialResultApplied(CreateSnapshot(
                        9,
                        "n_0251",
                        StudioNodeRunState.Ok,
                        1.5,
                        string.Empty,
                        string.Empty,
                        new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            ["MidX"] = 20.25,
                            ["MidY"] = 30.5,
                            ["Distance"] = 25.5,
                            ["AngleDeg"] = 45.0
                        }));
                    StudioStaHelper.Pump(buildPpWindow);
                    Assert.AreEqual("20.25", ((TextBlock)buildPpView.FindName("MidXTextBlock")).Text);
                    Assert.AreEqual("30.5", ((TextBlock)buildPpView.FindName("MidYTextBlock")).Text);
                    Assert.AreEqual("45", ((TextBlock)buildPpView.FindName("AngleDegTextBlock")).Text);

                    Assert.IsTrue(buildPpEditor.TryFocusField("basic", "mPointX2"));
                    TextBox pointX2Literal = GetLiteralBox((ParameterValueEditorControl)buildPpView.FindName("PointX2Editor"));
                    Assert.IsNotNull(pointX2Literal);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(buildPpWindow), pointX2Literal)
                            || pointX2Literal.IsKeyboardFocusWithin
                            || pointX2Literal.IsFocused,
                        "mPointX2 首错字段必须可聚焦");
                    B20VisualTestSurface.CaptureToPng(buildPpWindow, 460, 820, "b2b-buildpp-basic.png", 3000);
                }
                finally
                {
                    if (buildPpWindow != null)
                    {
                        buildPpWindow.Close();
                    }
                }

                buildPpEditor.Dispose();
                buildPpSession.Dispose();

                // ---------- LumaCheck ----------
                ProjectNode lumaNode = CreateLumaCheckNode("n_0252", "亮度STA", new JObject
                {
                    ["mImages"] = "@n_0001:Image",
                    ["mRoi"] = "@n_0002:RoiImage",
                    ["mMinThreshod"] = 15.0,
                    ["mMaxThreshod"] = 220.0
                });
                var lumaSession = new OperatorEditorSession("测试流程", lumaNode, false, null, descriptors[ToolTypeIds.LumaCheck], null);
                var lumaEditor = (LumaCheckOperatorEditorViewModel)new LumaCheckOperatorEditorFactory().CreateStudioEditor(lumaSession.Context);
                lumaSession.AttachEditor(lumaEditor);

                IReadOnlyList<OperatorEditorTabDescriptor> lumaTabs = lumaEditor.Tabs;
                Assert.AreEqual(ExpectedLumaCheckTabs.Length, lumaTabs.Count);
                var lumaView = (FrameworkElement)lumaTabs[0].Content;
                Window lumaWindow = null;
                try
                {
                    lumaWindow = B20VisualTestSurface.ShowOffscreen(lumaView, 460, 820);
                    Assert.IsNotNull(lumaView.FindName("ImageLinkBox"));
                    Assert.IsNotNull(lumaView.FindName("RoiLinkBox"));
                    var minBox = (TextBox)lumaView.FindName("MinThresholdBox");
                    var maxBox = (TextBox)lumaView.FindName("MaxThresholdBox");
                    Assert.IsNotNull(minBox);
                    Assert.IsNotNull(maxBox);
                    Assert.AreEqual("15", minBox.Text);
                    Assert.AreEqual("220", maxBox.Text);

                    B20VisualTestSurface.AssertNoLayoutClipping(lumaView, new List<KeyValuePair<string, FrameworkElement>>
                    {
                        new KeyValuePair<string, FrameworkElement>("输入图像链接", (FrameworkElement)lumaView.FindName("ImageLinkBox")),
                        new KeyValuePair<string, FrameworkElement>("裁剪区域链接", (FrameworkElement)lumaView.FindName("RoiLinkBox")),
                        new KeyValuePair<string, FrameworkElement>("最小阈值", minBox),
                        new KeyValuePair<string, FrameworkElement>("最大阈值", maxBox),
                        new KeyValuePair<string, FrameworkElement>("试算摘要卡", (FrameworkElement)lumaView.FindName("TrialSummaryCard"))
                    });

                    lumaEditor.OnTrialResultApplied(CreateSnapshot(
                        10,
                        "n_0252",
                        StudioNodeRunState.Ok,
                        2.0,
                        string.Empty,
                        string.Empty,
                        new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            ["Mean"] = 130.5,
                            ["Min"] = 10.0,
                            ["Max"] = 250.0,
                            ["GrayRange"] = 240.0,
                            ["ValidArea"] = 2048.0
                        }));
                    StudioStaHelper.Pump(lumaWindow);
                    Assert.AreEqual("130.5", ((TextBlock)lumaView.FindName("MeanTextBlock")).Text);
                    Assert.AreEqual("2048", ((TextBlock)lumaView.FindName("ValidAreaTextBlock")).Text);

                    Assert.IsTrue(lumaEditor.TryFocusField("basic", "mMinThreshod"));
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(lumaWindow), minBox)
                            || minBox.IsKeyboardFocusWithin
                            || minBox.IsFocused,
                        "mMinThreshod 首错字段必须可聚焦");
                    B20VisualTestSurface.CaptureToPng(lumaWindow, 460, 820, "b2b-lumacheck-basic.png", 3000);
                }
                finally
                {
                    if (lumaWindow != null)
                    {
                        lumaWindow.Close();
                    }
                }

                lumaEditor.Dispose();
                lumaSession.Dispose();

                // ---------- AffineTransform（transform 页签：刚体模式 → 显式矩阵模式） ----------
                ProjectNode affineNode = CreateAffineNode("n_0253", "仿射STA", new JObject
                {
                    ["mFormX"] = "0",
                    ["mFormY"] = "0",
                    ["mFormR"] = "0",
                    ["mToX"] = "10",
                    ["mToY"] = "20",
                    ["mToR"] = "0",
                    ["mMapPointX"] = "数据链接",
                    ["mMapPointY"] = "数据链接"
                });
                var affineSession = new OperatorEditorSession("测试流程", affineNode, false, null, descriptors[ToolTypeIds.AffineTransform], null);
                var affineEditor = (AffineTransformOperatorEditorViewModel)new AffineTransformOperatorEditorFactory().CreateStudioEditor(affineSession.Context);
                affineSession.AttachEditor(affineEditor);

                IReadOnlyList<OperatorEditorTabDescriptor> affineTabs = affineEditor.Tabs;
                Assert.AreEqual(ExpectedAffineTabs.Length, affineTabs.Count);
                Assert.AreEqual("transform", affineTabs[0].TabKey);
                Assert.AreEqual("point", affineTabs[1].TabKey);

                var transformView = (FrameworkElement)affineTabs[0].Content;
                Window transformWindow = null;
                try
                {
                    transformWindow = B20VisualTestSurface.ShowOffscreen(transformView, 460, 820);
                    var modeCombo = (ComboBox)transformView.FindName("TransformModeCombo");
                    var unitCombo = (ComboBox)transformView.FindName("AngleUnitCombo");
                    var formREditor = (ParameterValueEditorControl)transformView.FindName("FormREditor");
                    var matrixSection = (FrameworkElement)transformView.FindName("MatrixSection");
                    var rigidSection = (FrameworkElement)transformView.FindName("RigidSection");
                    Assert.IsNotNull(modeCombo);
                    Assert.IsNotNull(unitCombo);
                    Assert.IsNotNull(formREditor);
                    Assert.IsNotNull(matrixSection);
                    Assert.IsNotNull(rigidSection);
                    Assert.AreEqual("刚体起止位姿", (string)modeCombo.SelectedItem);
                    Assert.AreEqual("rad", (string)unitCombo.SelectedItem);
                    Assert.AreEqual("rad", formREditor.UnitText);
                    Assert.AreEqual(Visibility.Collapsed, matrixSection.Visibility);
                    Assert.AreEqual(Visibility.Visible, rigidSection.Visibility);

                    B20VisualTestSurface.AssertNoLayoutClipping(transformView, new List<KeyValuePair<string, FrameworkElement>>
                    {
                        new KeyValuePair<string, FrameworkElement>("变换模式", modeCombo),
                        new KeyValuePair<string, FrameworkElement>("角度单位", unitCombo),
                        new KeyValuePair<string, FrameworkElement>("源 X", (FrameworkElement)transformView.FindName("FormXEditor")),
                        new KeyValuePair<string, FrameworkElement>("源角度", formREditor),
                        new KeyValuePair<string, FrameworkElement>("目标角度", (FrameworkElement)transformView.FindName("ToREditor")),
                        new KeyValuePair<string, FrameworkElement>("参考图像链接", (FrameworkElement)transformView.FindName("ImageLinkBox"))
                    });

                    affineEditor.AngleDisplayUnit = "deg";
                    StudioStaHelper.Pump(transformWindow);
                    Assert.AreEqual("deg", (string)unitCombo.SelectedItem);
                    Assert.AreEqual("deg", formREditor.UnitText, "切换单位为 deg 后角度编辑控件单位必须明示 deg");

                    affineEditor.FormRMode = ParameterValueMode.Link;
                    StudioStaHelper.Pump(transformWindow);
                    Assert.AreEqual("rad", formREditor.UnitText, "Link 模式必须显式标注 rad");
                    affineEditor.FormRMode = ParameterValueMode.Literal;
                    affineEditor.AngleDisplayUnit = "rad";
                    StudioStaHelper.Pump(transformWindow);

                    Assert.IsTrue(affineEditor.TryFocusField("transform", "mFormX"));
                    TextBox formXLiteral = GetLiteralBox((ParameterValueEditorControl)transformView.FindName("FormXEditor"));
                    Assert.IsNotNull(formXLiteral);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(transformWindow), formXLiteral)
                            || formXLiteral.IsKeyboardFocusWithin
                            || formXLiteral.IsFocused,
                        "mFormX 首错字段必须可聚焦");
                    Assert.IsFalse(affineEditor.TryFocusField("transform", "matrix"), "刚体模式下隐藏的矩阵输入不应可聚焦");
                    Assert.IsFalse(affineEditor.TryFocusField("transform", "mUnknownField"));
                    B20VisualTestSurface.CaptureToPng(transformWindow, 460, 820, "b2b-affine-transform.png", 3000);

                    // 切换为显式矩阵模式：矩阵区显示、刚体区隐藏，字段可聚焦。
                    affineEditor.IsMatrixMode = true;
                    StudioStaHelper.Pump(transformWindow);
                    Assert.AreEqual("显式 2×3 矩阵", (string)modeCombo.SelectedItem);
                    Assert.AreEqual(Visibility.Visible, matrixSection.Visibility);
                    Assert.AreEqual(Visibility.Collapsed, rigidSection.Visibility);
                    var matrixM00Box = (TextBox)transformView.FindName("MatrixM00Box");
                    Assert.IsNotNull(matrixM00Box);
                    Assert.AreEqual("1", matrixM00Box.Text);
                    Assert.IsTrue(affineEditor.TryFocusField("transform", "matrix"));
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(transformWindow), matrixM00Box)
                            || matrixM00Box.IsKeyboardFocusWithin
                            || matrixM00Box.IsFocused,
                        "matrix 首错字段必须聚焦到矩阵元素输入框");
                    B20VisualTestSurface.AssertNoLayoutClipping(transformView, new List<KeyValuePair<string, FrameworkElement>>
                    {
                        new KeyValuePair<string, FrameworkElement>("m00", matrixM00Box),
                        new KeyValuePair<string, FrameworkElement>("m02", (FrameworkElement)transformView.FindName("MatrixM02Box")),
                        new KeyValuePair<string, FrameworkElement>("m12", (FrameworkElement)transformView.FindName("MatrixM12Box"))
                    });
                    B20VisualTestSurface.CaptureToPng(transformWindow, 460, 820, "b2b-affine-transform-matrix.png", 3000);
                }
                finally
                {
                    if (transformWindow != null)
                    {
                        transformWindow.Close();
                    }
                }

                // ---------- AffineTransform（point 页签：待变换点与试算摘要） ----------
                affineEditor.IsMatrixMode = false;
                var pointView = (FrameworkElement)affineTabs[1].Content;
                Window pointWindow = null;
                try
                {
                    pointWindow = B20VisualTestSurface.ShowOffscreen(pointView, 460, 820);
                    Assert.AreEqual("[1, 0, 10, 0, 1, 20]", affineEditor.MatrixPreviewText, "刚体位姿 (0,0,0)→(10,20,0) 应构造平移矩阵");
                    var mapPointXEditor = (ParameterValueEditorControl)pointView.FindName("MapPointXEditor");
                    var mapPointYEditor = (ParameterValueEditorControl)pointView.FindName("MapPointYEditor");
                    Assert.IsNotNull(mapPointXEditor);
                    Assert.IsNotNull(mapPointYEditor);
                    Assert.AreEqual("px", mapPointXEditor.UnitText);
                    var previewBlock = (TextBlock)pointView.FindName("MatrixPreviewTextBlock");
                    var trialMatrixBlock = (TextBlock)pointView.FindName("TrialMatrixTextBlock");
                    var outXBlock = (TextBlock)pointView.FindName("OutXTextBlock");
                    var outYBlock = (TextBlock)pointView.FindName("OutYTextBlock");
                    Assert.IsNotNull(previewBlock);
                    Assert.IsNotNull(trialMatrixBlock);
                    Assert.IsNotNull(outXBlock);
                    Assert.IsNotNull(outYBlock);
                    Assert.AreEqual("[1, 0, 10, 0, 1, 20]", previewBlock.Text);
                    Assert.AreEqual("—", outXBlock.Text);
                    Assert.AreEqual("—", outYBlock.Text);

                    B20VisualTestSurface.AssertNoLayoutClipping(pointView, new List<KeyValuePair<string, FrameworkElement>>
                    {
                        new KeyValuePair<string, FrameworkElement>("待变换点 X", mapPointXEditor),
                        new KeyValuePair<string, FrameworkElement>("待变换点 Y", mapPointYEditor),
                        new KeyValuePair<string, FrameworkElement>("试算摘要卡", (FrameworkElement)pointView.FindName("TrialSummaryCard"))
                    });

                    affineEditor.OnTrialResultApplied(CreateSnapshot(
                        11,
                        "n_0253",
                        StudioNodeRunState.Ok,
                        4.0,
                        string.Empty,
                        string.Empty,
                        new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            ["OutX"] = 5.5,
                            ["OutY"] = 6.25,
                            ["Matrix"] = new AffineMatrix2D(1, 0, 10, 0, 1, 20)
                        }));
                    StudioStaHelper.Pump(pointWindow);
                    Assert.AreEqual("[1, 0, 10, 0, 1, 20]", trialMatrixBlock.Text);
                    Assert.AreEqual("5.5", outXBlock.Text);
                    Assert.AreEqual("6.25", outYBlock.Text);

                    Assert.IsTrue(affineEditor.TryFocusField("point", "mMapPointX"));
                    TextBox mapPointXLiteral = GetLiteralBox(mapPointXEditor);
                    Assert.IsNotNull(mapPointXLiteral);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(pointWindow), mapPointXLiteral)
                            || mapPointXLiteral.IsKeyboardFocusWithin
                            || mapPointXLiteral.IsFocused,
                        "mMapPointX 首错字段必须可聚焦");
                    Assert.IsFalse(affineEditor.TryFocusField("point", "mUnknownField"));
                    B20VisualTestSurface.CaptureToPng(pointWindow, 460, 820, "b2b-affine-point.png", 3000);
                }
                finally
                {
                    if (pointWindow != null)
                    {
                        pointWindow.Close();
                    }
                }

                affineEditor.Dispose();
                affineSession.Dispose();
            });
        }

        // =====================================================================================
        // 辅助方法
        // =====================================================================================

        private static OperatorEditorTrialSnapshot CreateSnapshot(
            long generationId,
            string nodeId,
            StudioNodeRunState state,
            double elapsedMs,
            string errorCode,
            string message,
            Dictionary<string, object> portValues)
        {
            return new OperatorEditorTrialSnapshot(
                generationId,
                nodeId,
                state,
                elapsedMs,
                errorCode,
                message,
                portValues,
                null);
        }

        private static double ParseDouble(string text)
        {
            return double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static TextBox GetLiteralBox(ParameterValueEditorControl editor)
        {
            if (editor == null)
            {
                return null;
            }

            editor.ApplyTemplate();
            return editor.Template == null
                ? null
                : editor.Template.FindName("PART_LiteralBox", editor) as TextBox;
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

        private static ProjectNode CreateBuildPpNode(string id, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.BuildPp,
                Name = name,
                IsEnabled = true,
                Parameters = parameters ?? new JObject()
            };
        }

        private static ProjectNode CreateLumaCheckNode(string id, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.LumaCheck,
                Name = name,
                IsEnabled = true,
                Parameters = parameters ?? new JObject()
            };
        }

        private static ProjectNode CreateAffineNode(string id, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.AffineTransform,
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

            descriptors[ToolTypeIds.BuildPp] = new VisionToolDescriptor(
                ToolTypeIds.BuildPp,
                "数据",
                "点点构建",
                null,
                new[]
                {
                    new PortDescriptor("X1", "点 1 X", ToolPortValueKind.Number, "px", false, "坐标"),
                    new PortDescriptor("Y1", "点 1 Y", ToolPortValueKind.Number, "px", false, "坐标"),
                    new PortDescriptor("X2", "点 2 X", ToolPortValueKind.Number, "px", false, "坐标"),
                    new PortDescriptor("Y2", "点 2 Y", ToolPortValueKind.Number, "px", false, "坐标")
                },
                new[]
                {
                    new PortDescriptor("MidX", "中点 X", ToolPortValueKind.Number, "px", false, "坐标"),
                    new PortDescriptor("MidY", "中点 Y", ToolPortValueKind.Number, "px", false, "坐标"),
                    new PortDescriptor("DeltaX", "X 差", ToolPortValueKind.Number, "px", false, "坐标"),
                    new PortDescriptor("DeltaY", "Y 差", ToolPortValueKind.Number, "px", false, "坐标"),
                    new PortDescriptor("Distance", "距离", ToolPortValueKind.Number, "px", false, "距离"),
                    new PortDescriptor("AngleRad", "角度（弧度）", ToolPortValueKind.Number, "rad", false, "角度"),
                    new PortDescriptor("AngleDeg", "角度（度）", ToolPortValueKind.Number, "deg", false, "角度")
                },
                null);

            descriptors[ToolTypeIds.LumaCheck] = new VisionToolDescriptor(
                ToolTypeIds.LumaCheck,
                "测量",
                "亮度检查",
                null,
                new[]
                {
                    new PortDescriptor("Image", "图像", ToolPortValueKind.Image, null, false, "输入"),
                    new PortDescriptor("Roi", "区域图像", ToolPortValueKind.Image, null, false, "输入")
                },
                new[]
                {
                    new PortDescriptor("Mean", "均值", ToolPortValueKind.Number, null, false, "灰度"),
                    new PortDescriptor("Max", "最大", ToolPortValueKind.Number, null, false, "灰度"),
                    new PortDescriptor("Min", "最小", ToolPortValueKind.Number, null, false, "灰度"),
                    new PortDescriptor("ValidArea", "有效面积", ToolPortValueKind.Number, "px", false, "面积"),
                    new PortDescriptor("Area", "面积", ToolPortValueKind.Number, "px", false, "面积"),
                    new PortDescriptor("GrayRange", "灰度范围", ToolPortValueKind.Number, null, false, "灰度")
                },
                null);

            descriptors[ToolTypeIds.AffineTransform] = new VisionToolDescriptor(
                ToolTypeIds.AffineTransform,
                "标定",
                "仿射变换",
                null,
                new[]
                {
                    new PortDescriptor("Image", "图像", ToolPortValueKind.Image, null, false, "输入"),
                    new PortDescriptor("FromX", "源 X", ToolPortValueKind.Number, "px", false, "源位姿"),
                    new PortDescriptor("FromY", "源 Y", ToolPortValueKind.Number, "px", false, "源位姿"),
                    new PortDescriptor("FromR", "源角度", ToolPortValueKind.Number, "rad", false, "源位姿"),
                    new PortDescriptor("ToX", "目标 X", ToolPortValueKind.Number, "px", false, "目标位姿"),
                    new PortDescriptor("ToY", "目标 Y", ToolPortValueKind.Number, "px", false, "目标位姿"),
                    new PortDescriptor("ToR", "目标角度", ToolPortValueKind.Number, "rad", false, "目标位姿"),
                    new PortDescriptor("MapPointX", "待变换点 X", ToolPortValueKind.Number, "px", false, "点"),
                    new PortDescriptor("MapPointY", "待变换点 Y", ToolPortValueKind.Number, "px", false, "点")
                },
                new[]
                {
                    new PortDescriptor("Matrix", "矩阵", ToolPortValueKind.AffineMatrix, null, false, "矩阵"),
                    new PortDescriptor("HomMat2D", "齐次矩阵", ToolPortValueKind.AffineMatrix, null, false, "矩阵"),
                    new PortDescriptor("OutX", "输出 X", ToolPortValueKind.Number, "px", true, "变换结果"),
                    new PortDescriptor("OutY", "输出 Y", ToolPortValueKind.Number, "px", true, "变换结果")
                },
                null);

            return descriptors;
        }
    }
}
