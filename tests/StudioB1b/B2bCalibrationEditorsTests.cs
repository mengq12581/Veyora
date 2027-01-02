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
using Veyora.Halcon;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.CalibCoord;
using Veyora.Studio.Wpf.Editors.MeasureCalib;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2b 02-calib 定向测试：
    /// 1. MeasureCalib：读写往返、未知键原位保留、必填链接 / BoardType==0 / 严格开区间阈值 / 严格正间距校验、
    ///    试算摘要（ScaleX/ScaleY/Rms/ValidDotCount）、只读拦截与取消零脏写；
    /// 2. CalibCoord：3 页签基本 / 点表 / 高级全部规范键与 CalibrationRef 读写往返、未知历史键原位保留、
    ///    标定资源路径（calibrations/&lt;file&gt; 正斜杠、无 ../盘符/反斜杠/保留设备名）与逻辑 ID 校验；
    /// 3. 独立标定草稿硬不变量：编辑点表仅改内存草稿；计算时点不足 3 对 / 非有限数 / 服务失败（共线/奇异/旋转点不足）
    ///    显式报错且既有 mValidCalibSummary、mRotateCenterX/Y 与 CalibrationRef 100% 保持原值；
    ///    仅计算成功才产生待提交结果，须点击二级编辑器「确定」才原子提交，取消/X/Esc 零脏写；
    /// 4. 只读保护零脏写、试算输出摘要、STA 离屏视图控件存在性与首错聚焦。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B2bCalibrationEditorsTests
    {
        private static readonly string[] ExpectedMeasureCalibTabs = { "basic" };
        private static readonly string[] ExpectedCalibCoordTabs = { "basic", "points", "advanced" };

        // =====================================================================================
        // MeasureCalib
        // =====================================================================================

        [TestMethod]
        public void MeasureCalib_ReadWriteRoundTrip_PreservesUnknownKeys_AndDefaults()
        {
            ProjectNode node = CreateMeasureCalibNode("n_0200", "测量标定0", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["BoardType"] = 0,
                ["Threshold"] = 45.5,
                ["Distance"] = 2.5,
                ["mHistoryKey"] = "keep-measure-calib-key",
                ["mHistoryObject"] = new JObject { ["nested"] = 7 },
                ["image"] = "legacy-alias-keep"
            });

            var session = new OperatorEditorSession("测试流程", node);
            var factory = new MeasureCalibOperatorEditorFactory();
            var editor = (MeasureCalibOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            Assert.AreEqual(ToolTypeIds.MeasureCalib, factory.ToolTypeId);
            Assert.AreEqual(ToolTypeIds.MeasureCalib, editor.ToolTypeId);
            Assert.IsFalse(editor.IsReadOnlyFallback);
            Assert.IsFalse(editor.IsReadOnly);
            Assert.IsFalse(session.IsDirty, "仅打开测量标定编辑器不得改动草稿或标脏");
            Assert.AreEqual("@n_0001:Image", editor.ImageLink);
            Assert.AreEqual("0", editor.BoardTypeText);
            Assert.AreEqual("45.5", editor.ThresholdText);
            Assert.AreEqual("2.5", editor.DistanceText);

            editor.ImageLink = "@n_0002:Image";
            editor.ThresholdText = "70.25";
            editor.DistanceText = "1.75";
            Assert.IsTrue(session.IsDirty);

            JObject draft = session.DraftNode.Parameters;
            Assert.AreEqual("@n_0002:Image", (string)draft["mImages"]);
            Assert.AreEqual(0, (int)draft["BoardType"]);
            Assert.AreEqual(70.25, (double)draft["Threshold"]);
            Assert.AreEqual(1.75, (double)draft["Distance"]);
            Assert.AreEqual("keep-measure-calib-key", (string)draft["mHistoryKey"]);
            Assert.AreEqual(7, (int)((JObject)draft["mHistoryObject"])["nested"]);
            Assert.AreEqual("legacy-alias-keep", (string)draft["image"], "历史别名键必须原位保留不删除");

            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.AreEqual("@n_0002:Image", (string)node.Parameters["mImages"]);
            Assert.AreEqual(70.25, (double)node.Parameters["Threshold"]);
            Assert.AreEqual(1.75, (double)node.Parameters["Distance"]);
            Assert.AreEqual("keep-measure-calib-key", (string)node.Parameters["mHistoryKey"]);
            Assert.IsFalse(session.IsDirty);

            // 取消/释放零脏写：继续编辑后直接 Dispose，原节点保持提交后状态。
            string committedJson = node.Parameters.ToString(Formatting.None);
            editor.ThresholdText = "12.5";
            editor.DistanceText = "9.9";
            Assert.IsTrue(session.IsDirty);
            session.Dispose();
            Assert.AreEqual(committedJson, node.Parameters.ToString(Formatting.None), "取消/释放必须零脏写目标节点");

            // 空参数节点打开：采用规范默认值，不标脏。
            ProjectNode blankNode = CreateMeasureCalibNode("n_0201", "测量标定1", new JObject());
            var blankSession = new OperatorEditorSession("测试流程", blankNode);
            var blankEditor = (MeasureCalibOperatorEditorViewModel)factory.CreateStudioEditor(blankSession.Context);
            blankSession.AttachEditor(blankEditor);
            Assert.AreEqual(string.Empty, blankEditor.ImageLink);
            Assert.AreEqual("0", blankEditor.BoardTypeText);
            Assert.AreEqual("60", blankEditor.ThresholdText);
            Assert.AreEqual("1", blankEditor.DistanceText);
            Assert.IsFalse(blankSession.IsDirty);
            blankSession.Dispose();

            // 旧式 CreateEditor 入口可用。
            object legacyEditor = factory.CreateEditor(CreateMeasureCalibNode("n_0202", "测量标定2", new JObject()));
            Assert.IsInstanceOfType(legacyEditor, typeof(MeasureCalibOperatorEditorViewModel));
            ((MeasureCalibOperatorEditorViewModel)legacyEditor).Dispose();
        }

        [TestMethod]
        public void MeasureCalib_ValidationBlocking_RequiredLink_BoardType_ThresholdRange_Distance_AndFocus()
        {
            ProjectNode node = CreateMeasureCalibNode("n_0203", "测量标定3", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["BoardType"] = 0,
                ["Threshold"] = 60.0,
                ["Distance"] = 1.0
            });
            string originalJson = node.Parameters.ToString(Formatting.None);
            var session = new OperatorEditorSession("测试流程", node);
            var editor = (MeasureCalibOperatorEditorViewModel)new MeasureCalibOperatorEditorFactory().CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 1) mImages 必填。
            editor.ImageLink = string.Empty;
            OperatorEditorValidationSummary summary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(summary.IsValid);
            Assert.AreEqual("MEASURECALIB_IMAGE_REQUIRED", summary.FirstError.ErrorCode);
            Assert.AreEqual("mImages", summary.FirstError.FieldKey);
            Assert.AreEqual("basic", summary.FirstError.TabKey);
            Assert.IsTrue(editor.ImageHasError);
            Assert.AreEqual(summary.FirstError.Message, editor.ImageErrorMessage);

            // 2) BoardType 仅支持 0。
            editor.ImageLink = "@n_0001:Image";
            editor.BoardTypeText = "1";
            summary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(summary.IsValid);
            Assert.AreEqual("MEASURECALIB_BOARDTYPE_UNSUPPORTED", summary.FirstError.ErrorCode);
            Assert.AreEqual("BoardType", summary.FirstError.FieldKey);
            Assert.IsTrue(editor.BoardTypeHasError);
            editor.BoardTypeText = "abc";
            summary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(summary.IsValid);
            Assert.AreEqual("MEASURECALIB_BOARDTYPE_UNSUPPORTED", summary.FirstError.ErrorCode);
            editor.BoardTypeText = "0";

            // 3) Threshold 严格开区间 0 < Threshold < 255。
            foreach (string badThreshold in new[] { "0", "255", "-1", "300", "NaN", "Infinity", "abc", string.Empty })
            {
                editor.ThresholdText = badThreshold;
                summary = editor.ValidateAndSyncToDraft(session.DraftNode);
                Assert.IsFalse(summary.IsValid, "阈值 " + badThreshold + " 应被拦截");
                Assert.AreEqual("MEASURECALIB_THRESHOLD_INVALID", summary.FirstError.ErrorCode);
                Assert.AreEqual("Threshold", summary.FirstError.FieldKey);
                Assert.IsTrue(editor.ThresholdHasError);
            }

            editor.ThresholdText = "0.1";
            Assert.IsTrue(editor.ValidateAndSyncToDraft(session.DraftNode).IsValid, "0.1 位于开区间内应合法");
            editor.ThresholdText = "254.9";
            Assert.IsTrue(editor.ValidateAndSyncToDraft(session.DraftNode).IsValid, "254.9 位于开区间内应合法");

            // 4) Distance 严格 > 0。
            foreach (string badDistance in new[] { "0", "-0.5", "NaN", "Infinity", "abc", string.Empty })
            {
                editor.DistanceText = badDistance;
                summary = editor.ValidateAndSyncToDraft(session.DraftNode);
                Assert.IsFalse(summary.IsValid, "间距 " + badDistance + " 应被拦截");
                Assert.AreEqual("MEASURECALIB_DISTANCE_INVALID", summary.FirstError.ErrorCode);
                Assert.AreEqual("Distance", summary.FirstError.FieldKey);
                Assert.IsTrue(editor.DistanceHasError);
            }

            // 非法状态下确定被拦截，原节点零改动。
            AssertCommitFailure(session, node, originalJson, "MEASURECALIB_DISTANCE_INVALID");

            // 修正后提交成功。
            editor.DistanceText = "2.0";
            OperatorEditorValidationSummary commitValidation;
            Assert.IsTrue(session.TryCommitToTarget(node, out commitValidation), commitValidation.FirstError != null ? commitValidation.FirstError.Message : string.Empty);
            Assert.AreEqual(2.0, (double)node.Parameters["Distance"]);

            // STA：页签与真实首错聚焦。
            StudioStaHelper.Run(() =>
            {
                IReadOnlyList<OperatorEditorTabDescriptor> tabs = editor.Tabs;
                Assert.AreEqual(ExpectedMeasureCalibTabs.Length, tabs.Count);
                Assert.AreEqual("basic", tabs[0].TabKey);
                var basicView = (FrameworkElement)tabs[0].Content;
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(basicView, 900, 760);
                    Assert.IsTrue(editor.TryFocusField("basic", "mImages"), "mImages 字段必须可聚焦");
                    Assert.IsNotNull(basicView.FindName("ImageLinkBox"));
                    Assert.IsTrue(editor.TryFocusField("basic", "Threshold"));
                    var thresholdBox = (TextBox)basicView.FindName("ThresholdBox");
                    Assert.IsNotNull(thresholdBox);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(window), thresholdBox)
                            || thresholdBox.IsKeyboardFocusWithin
                            || thresholdBox.IsFocused,
                        "定位首错必须把键盘焦点移到阈值输入框");
                    Assert.IsTrue(editor.TryFocusField("basic", "Distance"));
                    Assert.IsFalse(editor.TryFocusField("basic", "mNotExistField"));
                }
                finally
                {
                    if (window != null)
                    {
                        window.Close();
                    }
                }
            });

            session.Dispose();
        }

        [TestMethod]
        public void MeasureCalib_TrialSummary_ReadOnlyProtection_AndOffscreenRender()
        {
            ProjectNode node = CreateMeasureCalibNode("n_0204", "测量标定4", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["BoardType"] = 0,
                ["Threshold"] = 60.0,
                ["Distance"] = 1.0
            });

            // 试算摘要：OnTrialResultApplied 映射 ScaleX/ScaleY/Rms/ValidDotCount，不修改草稿。
            var session = new OperatorEditorSession("测试流程", node);
            var editor = (MeasureCalibOperatorEditorViewModel)new MeasureCalibOperatorEditorFactory().CreateStudioEditor(session.Context);
            session.AttachEditor(editor);
            Assert.AreEqual("尚未试算", editor.TrialStatusText);
            Assert.AreEqual(MeasureCalibOperatorEditorViewModel.EmptyDisplayText, editor.ScaleXText);
            var portValues = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["ScaleX"] = 0.0125,
                ["ScaleY"] = 0.01275,
                ["Rms"] = 0.42,
                ["ValidDotCount"] = 36
            };
            using (var snapshot = new OperatorEditorTrialSnapshot(7, "n_0204", StudioNodeRunState.Ok, 128.5, string.Empty, string.Empty, portValues, null))
            {
                editor.OnTrialResultApplied(snapshot);
            }

            Assert.AreEqual(7, editor.LastTrialGenerationId);
            Assert.AreEqual(StudioNodeRunState.Ok, editor.LastTrialNodeState);
            Assert.AreEqual("0.0125", editor.ScaleXText);
            Assert.AreEqual("0.01275", editor.ScaleYText);
            Assert.AreEqual("0.42", editor.RmsText);
            Assert.AreEqual("36", editor.ValidDotCountText);
            Assert.AreEqual("试算完成", editor.TrialStatusText);
            Assert.IsTrue(editor.TrialElapsedText.Contains("ms"));
            Assert.IsFalse(session.IsDirty, "应用试算结果不得改动草稿或写历史");

            StudioStaHelper.Run(() =>
            {
                IReadOnlyList<OperatorEditorTabDescriptor> tabs = editor.Tabs;
                Assert.AreEqual("基本参数", tabs[0].Title);
                var basicView = (FrameworkElement)tabs[0].Content;
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(basicView, 900, 760);
                    Assert.IsNotNull(basicView.FindName("TrialSummaryCard"));
                    var scaleXBlock = (TextBlock)basicView.FindName("ScaleXTextBlock");
                    var validDotBlock = (TextBlock)basicView.FindName("ValidDotCountTextBlock");
                    Assert.IsNotNull(scaleXBlock);
                    Assert.IsNotNull(validDotBlock);
                    Assert.AreEqual("0.0125", scaleXBlock.Text);
                    Assert.AreEqual("36", validDotBlock.Text);
                    B20VisualTestSurface.AssertNoLayoutClipping(
                        basicView,
                        new List<KeyValuePair<string, FrameworkElement>>
                        {
                            new KeyValuePair<string, FrameworkElement>("ImageLinkBox", (FrameworkElement)basicView.FindName("ImageLinkBox")),
                            new KeyValuePair<string, FrameworkElement>("ThresholdBox", (FrameworkElement)basicView.FindName("ThresholdBox")),
                            new KeyValuePair<string, FrameworkElement>("DistanceBox", (FrameworkElement)basicView.FindName("DistanceBox")),
                            new KeyValuePair<string, FrameworkElement>("TrialSummaryCard", (FrameworkElement)basicView.FindName("TrialSummaryCard"))
                        });
                }
                finally
                {
                    if (window != null)
                    {
                        window.Close();
                    }
                }
            });
            session.Dispose();

            // 只读保护：TryCommitToTarget 被拒且原节点零改动；释放后同样零改动。
            EditorReadOnlyProtection(
                CreateMeasureCalibNode("n_0205", "测量标定5", new JObject { ["mImages"] = "@n_0001:Image" }),
                (context, editorSession) => (MeasureCalibOperatorEditorViewModel)new MeasureCalibOperatorEditorFactory().CreateStudioEditor(context));
        }

        // =====================================================================================
        // CalibCoord：基本 / 点表 / 高级读写往返
        // =====================================================================================

        [TestMethod]
        public void CalibCoord_ReadWriteRoundTrip_AllSpecKeys_CalibrationRef_AndUnknownKeysPreserved()
        {
            ProjectNode node = CreateCalibCoordNode("n_0210", "九点标定0", new JObject
            {
                ["mImages"] = "",
                ["mInputX"] = "@n_0001:X",
                ["mInputY"] = "12.5",
                ["mPointType"] = "九点",
                ["mCalType"] = "平移+旋转",
                ["mCamerType"] = "固定相机",
                ["mAngleType"] = "度",
                ["mDeviceID"] = "DEV-01",
                ["mLikeQueue"] = "Q1",
                ["mSpaceX"] = 10.0,
                ["mSpaceY"] = 20.0,
                ["mBaseX"] = 0.5,
                ["mBaseY"] = -0.5,
                ["mBaseAngle"] = 90.0,
                ["mMarkX"] = 320.0,
                ["mMarkY"] = 240.0,
                ["mRotateAngle"] = 1.25,
                ["mPhiSingle"] = 0.25,
                ["mRotateCenterX"] = 100.5,
                ["mRotateCenterY"] = 200.25,
                ["mAngleNot"] = true,
                ["mRotateCentre"] = false,
                ["mAutoClear"] = true,
                ["mCheckCalResult"] = true,
                ["mCalibPoints"] = new JArray
                {
                    new JObject { ["pixelX"] = 10.0, ["pixelY"] = 20.0, ["robotX"] = 1.0, ["robotY"] = 2.0 },
                    new JObject { ["pixelX"] = 30.0, ["pixelY"] = 40.0, ["robotX"] = 3.0, ["robotY"] = 4.0 },
                    new JObject { ["pixelX"] = 50.0, ["pixelY"] = 70.0, ["robotX"] = 5.0, ["robotY"] = 6.0 }
                },
                ["mRotationPoints"] = new JArray
                {
                    new JObject { ["pixelX"] = 1.0, ["pixelY"] = 2.0 },
                    new JObject { ["pixelX"] = 3.0, ["pixelY"] = 4.0 },
                    new JObject { ["pixelX"] = 5.0, ["pixelY"] = 6.0 }
                },
                ["mValidCalibSummary"] = new JObject
                {
                    ["matrix"] = new JArray(0.1, 0.0, 5.0, 0.0, 0.1, 6.0),
                    ["rms"] = 0.12,
                    ["scaleX"] = 0.1,
                    ["scaleY"] = 0.1,
                    ["rotationDeg"] = 1.5,
                    ["tiltDeg"] = 0.1,
                    ["rotationCenterX"] = 100.5,
                    ["rotationCenterY"] = 200.25,
                    ["pointCount"] = 9,
                    ["updatedUtc"] = "2027-01-01T00:00:00.0000000Z",
                    ["legacySummaryNote"] = "keep-summary-note"
                },
                ["mLegacyTop"] = "keep-top",
                ["mHistoryObject"] = new JObject { ["nested"] = 42 }
            });
            node.CalibrationRef = "calibrations/board9.json";

            var session = new OperatorEditorSession("测试流程", node);
            var fake = new FakeNinePointCalibrationService();
            var factory = new CalibCoordOperatorEditorFactory(fake);
            var editor = (CalibCoordOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            Assert.AreEqual(ToolTypeIds.CalibCoord, factory.ToolTypeId);
            Assert.AreEqual(ToolTypeIds.CalibCoord, editor.ToolTypeId);
            Assert.IsFalse(editor.IsReadOnlyFallback);
            Assert.IsFalse(editor.IsReadOnly);
            Assert.IsFalse(session.IsDirty, "仅打开九点标定编辑器不得改动草稿或标脏");

            // 初始加载映射。
            Assert.AreEqual("calibrations/board9.json", editor.CalibrationRef);
            Assert.AreEqual(ParameterValueMode.Link, editor.InputXMode);
            Assert.AreEqual("@n_0001:X", editor.InputXLinkExpression);
            Assert.AreEqual(ParameterValueMode.Literal, editor.InputYMode);
            Assert.AreEqual("12.5", editor.InputYLiteralText);
            Assert.AreEqual("九点", editor.PointType);
            Assert.AreEqual("平移+旋转", editor.CalType);
            Assert.AreEqual("固定相机", editor.CameraType);
            Assert.AreEqual("固定相机", editor.CamerType);
            Assert.AreEqual("度", editor.AngleType);
            Assert.AreEqual("DEV-01", editor.DeviceIdText);
            Assert.AreEqual("Q1", editor.LikeQueue);
            Assert.AreEqual("10", editor.SpaceXText);
            Assert.AreEqual("20", editor.SpaceYText);
            Assert.AreEqual("0.5", editor.BaseXText);
            Assert.AreEqual("-0.5", editor.BaseYText);
            Assert.AreEqual("90", editor.BaseAngleText);
            Assert.AreEqual("320", editor.MarkXText);
            Assert.AreEqual("240", editor.MarkYText);
            Assert.AreEqual("1.25", editor.RotateAngleText);
            Assert.AreEqual("0.25", editor.PhiSingleText);
            Assert.AreEqual("100.5", editor.RotateCenterXText);
            Assert.AreEqual("200.25", editor.RotateCenterYText);
            Assert.IsTrue(editor.AngleNot);
            Assert.IsFalse(editor.RotateCentre);
            Assert.IsTrue(editor.AutoClear);
            Assert.IsTrue(editor.CheckCalResult);
            Assert.AreEqual(3, editor.Points.Count);
            Assert.AreEqual("10", editor.Points[0].PixelX);
            Assert.AreEqual("20", editor.Points[0].PixelY);
            Assert.AreEqual("1", editor.Points[0].RobotX);
            Assert.AreEqual("2", editor.Points[0].RobotY);
            Assert.AreEqual(3, editor.RotationPoints.Count);
            Assert.AreEqual("6", editor.RotationPoints[2].PixelY);
            Assert.IsTrue(editor.HasEffectiveSummary);
            Assert.IsTrue(editor.EffectiveCalibrationSummaryText.Contains("0.12"));
            Assert.IsTrue(editor.EffectiveCalibrationSummaryText.Contains("2027-01-01T00:00:00.0000000Z"));
            Assert.IsFalse(editor.HasPendingSummary);
            Assert.AreEqual(CalibCoordOperatorEditorViewModel.PendingSummaryPlaceholder, editor.PendingCalibrationSummaryText);

            // 修改各字段。
            editor.CalibrationRef = "calib_main_01";
            editor.InputXMode = ParameterValueMode.Literal;
            editor.InputXLiteralText = "33.25";
            editor.InputYMode = ParameterValueMode.Link;
            editor.InputYLinkExpression = "@n_0002:Y";
            editor.PointType = "多点";
            editor.CalType = "平移";
            editor.CameraType = "手眼相机";
            editor.AngleType = "弧度";
            editor.DeviceIdText = "DEV-02";
            editor.LikeQueue = "Q2";
            editor.SpaceXText = "11.5";
            editor.SpaceYText = "12.5";
            editor.BaseXText = "1.5";
            editor.BaseYText = "2.5";
            editor.BaseAngleText = "45";
            editor.MarkXText = "100";
            editor.MarkYText = "200";
            editor.RotateAngleText = "2.5";
            editor.PhiSingleText = "0.75";
            editor.RotateCenterXText = "111.5";
            editor.RotateCenterYText = "222.5";
            editor.AngleNot = false;
            editor.RotateCentre = true;
            editor.AutoClear = false;
            editor.CheckCalResult = false;

            Assert.IsTrue(session.IsDirty);
            JObject draft = session.DraftNode.Parameters;
            Assert.AreEqual("calib_main_01", session.DraftNode.CalibrationRef);
            Assert.AreEqual("33.25", (string)draft["mInputX"]);
            Assert.AreEqual("@n_0002:Y", (string)draft["mInputY"]);
            Assert.AreEqual("多点", (string)draft["mPointType"]);
            Assert.AreEqual("平移", (string)draft["mCalType"]);
            Assert.AreEqual("手眼相机", (string)draft["mCamerType"]);
            Assert.AreEqual("弧度", (string)draft["mAngleType"]);
            Assert.AreEqual("DEV-02", (string)draft["mDeviceID"]);
            Assert.AreEqual("Q2", (string)draft["mLikeQueue"]);
            Assert.AreEqual(11.5, (double)draft["mSpaceX"]);
            Assert.AreEqual(12.5, (double)draft["mSpaceY"]);
            Assert.AreEqual(1.5, (double)draft["mBaseX"]);
            Assert.AreEqual(2.5, (double)draft["mBaseY"]);
            Assert.AreEqual(45.0, (double)draft["mBaseAngle"]);
            Assert.AreEqual(100.0, (double)draft["mMarkX"]);
            Assert.AreEqual(200.0, (double)draft["mMarkY"]);
            Assert.AreEqual(2.5, (double)draft["mRotateAngle"]);
            Assert.AreEqual(0.75, (double)draft["mPhiSingle"]);
            Assert.AreEqual(111.5, (double)draft["mRotateCenterX"]);
            Assert.AreEqual(222.5, (double)draft["mRotateCenterY"]);
            Assert.AreEqual(false, (bool)draft["mAngleNot"]);
            Assert.AreEqual(true, (bool)draft["mRotateCentre"]);
            Assert.AreEqual(false, (bool)draft["mAutoClear"]);
            Assert.AreEqual(false, (bool)draft["mCheckCalResult"]);
            Assert.AreEqual("keep-top", (string)draft["mLegacyTop"]);
            Assert.AreEqual(42, (int)((JObject)draft["mHistoryObject"])["nested"]);
            Assert.AreEqual("", (string)draft["mImages"], "未展示的历史键 mImages 必须原位保留");
            Assert.AreEqual("keep-summary-note", (string)((JObject)draft["mValidCalibSummary"])["legacySummaryNote"], "既有有效标定内的历史键在未重新计算时原位保留");

            // 校验并原子提交：全部规范键与 CalibrationRef 写回，未知键仍保留。
            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            Assert.AreEqual("calib_main_01", node.CalibrationRef);
            Assert.AreEqual("33.25", (string)node.Parameters["mInputX"]);
            Assert.AreEqual("@n_0002:Y", (string)node.Parameters["mInputY"]);
            Assert.AreEqual("多点", (string)node.Parameters["mPointType"]);
            Assert.AreEqual("手眼相机", (string)node.Parameters["mCamerType"]);
            Assert.AreEqual(11.5, (double)node.Parameters["mSpaceX"]);
            Assert.AreEqual(45.0, (double)node.Parameters["mBaseAngle"]);
            Assert.AreEqual(222.5, (double)node.Parameters["mRotateCenterY"]);
            Assert.AreEqual(true, (bool)node.Parameters["mRotateCentre"]);
            Assert.AreEqual("keep-top", (string)node.Parameters["mLegacyTop"]);
            Assert.AreEqual(42, (int)((JObject)node.Parameters["mHistoryObject"])["nested"]);
            Assert.AreEqual("keep-summary-note", (string)((JObject)node.Parameters["mValidCalibSummary"])["legacySummaryNote"], "未重新计算时既有有效标定对象必须 100% 保持原样（含历史键）");
            Assert.IsFalse(session.IsDirty);
            Assert.AreEqual(0, fake.CallCount, "仅读写往返不应调用标定服务");

            // 取消/释放零脏写。
            string committedJson = node.Parameters.ToString(Formatting.None);
            string committedRef = node.CalibrationRef;
            editor.SpaceXText = "99";
            editor.CalibrationRef = "calibrations/other.json";
            Assert.IsTrue(session.IsDirty);
            session.Dispose();
            Assert.AreEqual(committedJson, node.Parameters.ToString(Formatting.None), "取消/释放必须零脏写目标节点");
            Assert.AreEqual(committedRef, node.CalibrationRef, "取消/释放不得改动目标节点 CalibrationRef");

            // 旧式 CreateEditor 与无参工厂冒烟（默认真实服务占位，不触发计算）。
            object legacyEditor = new CalibCoordOperatorEditorFactory().CreateEditor(CreateCalibCoordNode("n_0211", "九点标定1", new JObject()));
            Assert.IsInstanceOfType(legacyEditor, typeof(CalibCoordOperatorEditorViewModel));
            Assert.IsFalse(((CalibCoordOperatorEditorViewModel)legacyEditor).IsReadOnlyFallback);
            ((CalibCoordOperatorEditorViewModel)legacyEditor).Dispose();
        }

        [TestMethod]
        public void CalibCoord_CalibrationRef_Validator_AcceptsValidPathsAndIds_RejectsInvalidPathsAndIdentifiers()
        {
            // 合法路径与逻辑 ID。
            string error;
            foreach (string valid in new[]
            {
                "calibrations/board9.json",
                "calibrations/nested/sub/c1.calib",
                "calib_main",
                "Calib-01.v2",
                "_internalCalib",
                "calib.json"
            })
            {
                Assert.IsTrue(CalibCoordCalibrationRefValidator.TryValidate(valid, out error), "应合法：" + valid + "，错误=" + error);
                Assert.IsNull(error);
            }

            // 路径越界 / 盘符 / 反斜杠 / 保留设备名 / 非法字符均拒绝。
            foreach (string invalid in new[]
            {
                "calibrations\\board9.json",
                "C:/calibrations/board9.json",
                "C:\\calibrations\\board9.json",
                "calibrations/../secret.json",
                "../calibrations/board9.json",
                "models/board9.json",
                "calibrations/",
                "calibrations/sub/",
                "calibrations//board9.json",
                "calibrations/./board9.json",
                "calibrations/CON.json",
                "calibrations/nul",
                "calibrations/COM1.txt",
                "calibrations/board?.json",
                "calibrations/board:1.json",
                " calibrations/board9.json",
                "bad id with space",
                "1bad-id",
                "bad/id",
                "..",
                "bad-id.",
                "id..double"
            })
            {
                Assert.IsFalse(CalibCoordCalibrationRefValidator.TryValidate(invalid, out error), "应拒绝：" + invalid);
                Assert.IsFalse(string.IsNullOrWhiteSpace(error), "拒绝时必须给出中文错误：" + invalid);
            }

            // 编辑器级别：非法 CalibrationRef 阻止提交且原节点零改动，修正后提交成功。
            ProjectNode node = CreateCalibCoordNode("n_0212", "九点标定2", new JObject());
            node.CalibrationRef = "calibrations/original.json";
            string originalJson = node.Parameters.ToString(Formatting.None);
            var session = new OperatorEditorSession("测试流程", node);
            var editor = (CalibCoordOperatorEditorViewModel)new CalibCoordOperatorEditorFactory(new FakeNinePointCalibrationService()).CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            foreach (string invalid in new[] { "calibrations\\board.json", "C:/calibrations/board.json", "calibrations/../x.json", "models/x.json", "calibrations/CON.json", "bad id" })
            {
                editor.CalibrationRef = invalid;
                OperatorEditorValidationSummary failed = editor.ValidateAndSyncToDraft(session.DraftNode);
                Assert.IsFalse(failed.IsValid, "非法 CalibrationRef 必须拦截：" + invalid);
                Assert.AreEqual("CALIBCOORD_REF_INVALID", failed.FirstError.ErrorCode);
                Assert.AreEqual("CalibrationRef", failed.FirstError.FieldKey);
                Assert.AreEqual("basic", failed.FirstError.TabKey);
                Assert.IsTrue(editor.CalibrationRefHasError);
                Assert.IsTrue(editor.CalibrationRefErrorMessage.Length > 0);
                Assert.AreEqual("calibrations/original.json", session.DraftNode.CalibrationRef, "非法引用不得写入草稿节点");
                OperatorEditorValidationSummary commitValidation;
                Assert.IsFalse(session.TryCommitToTarget(node, out commitValidation));
                Assert.AreEqual("calibrations/original.json", node.CalibrationRef);
                Assert.AreEqual(originalJson, node.Parameters.ToString(Formatting.None));
            }

            editor.CalibrationRef = "calibrations/board.json";
            OperatorEditorValidationSummary okValidation;
            Assert.IsTrue(session.TryCommitToTarget(node, out okValidation), okValidation.FirstError != null ? okValidation.FirstError.Message : string.Empty);
            Assert.AreEqual("calibrations/board.json", node.CalibrationRef);

            // 清空引用（null）合法。
            editor.CalibrationRef = string.Empty;
            Assert.IsTrue(session.TryCommitToTarget(node, out okValidation));
            Assert.IsNull(node.CalibrationRef);
            session.Dispose();
        }

        // =====================================================================================
        // CalibCoord：独立标定草稿硬不变量
        // =====================================================================================

        [TestMethod]
        public void CalibCoord_EditPoints_OnlyMutatesMemoryDraft_NeverOverwritesEffectiveCalibrationOrRef()
        {
            ProjectNode node = CreateCalibCoordNode("n_0220", "九点标定3", BuildNodeWithExistingValidCalibration());
            node.CalibrationRef = "calibrations/existing.json";
            string originalParametersJson = node.Parameters.ToString(Formatting.None);
            JObject originalSummary = (JObject)node.Parameters["mValidCalibSummary"];

            var session = new OperatorEditorSession("测试流程", node);
            var fake = new FakeNinePointCalibrationService();
            var editor = (CalibCoordOperatorEditorViewModel)new CalibCoordOperatorEditorFactory(fake).CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 编辑点表 / 旋转点表：仅改内存草稿（与草稿中点表键），绝不覆写 mValidCalibSummary、mRotateCenterX/Y 与 CalibrationRef。
            CalibCoordCalibrationPointRow row = editor.AddPoint();
            Assert.IsNotNull(row);
            row.PixelX = "10";
            row.PixelY = "20";
            row.RobotX = "1";
            row.RobotY = "2";
            CalibCoordCalibrationRotationPointRow rotationRow = editor.AddRotationPoint();
            Assert.IsNotNull(rotationRow);
            rotationRow.PixelX = "30";
            rotationRow.PixelY = "40";

            Assert.AreEqual(1, editor.Points.Count);
            Assert.AreEqual(1, editor.RotationPoints.Count);
            Assert.AreEqual("1", editor.PointCountText);
            Assert.AreEqual("1", editor.RotationPointCountText);
            Assert.IsTrue(JToken.DeepEquals(originalSummary, session.DraftNode.Parameters["mValidCalibSummary"]), "编辑点表不得覆写草稿中的 mValidCalibSummary");
            Assert.AreEqual("calibrations/existing.json", session.DraftNode.CalibrationRef, "编辑点表不得覆写 CalibrationRef");
            Assert.AreEqual(111.5, (double)session.DraftNode.Parameters["mRotateCenterX"]);
            Assert.AreEqual(222.5, (double)session.DraftNode.Parameters["mRotateCenterY"]);
            Assert.IsTrue(JToken.DeepEquals(new JArray
            {
                new JObject { ["pixelX"] = 10.0, ["pixelY"] = 20.0, ["robotX"] = 1.0, ["robotY"] = 2.0 }
            }, (JArray)session.DraftNode.Parameters["mCalibPoints"]), "草稿点表应同步到草稿参数 mCalibPoints");
            Assert.IsTrue(JToken.DeepEquals(new JArray
            {
                new JObject { ["pixelX"] = 30.0, ["pixelY"] = 40.0 }
            }, (JArray)session.DraftNode.Parameters["mRotationPoints"]));
            Assert.AreEqual(0, fake.CallCount, "编辑点表不得触发标定计算");
            Assert.IsTrue(session.IsDirty, "点表草稿编辑应使会话进入脏状态以便取消确认");
            Assert.AreEqual(originalParametersJson, node.Parameters.ToString(Formatting.None), "目标节点必须零改动");

            // 取消/释放：目标节点与 CalibrationRef 零脏写；既有有效标定保持原值。
            session.Dispose();
            Assert.AreEqual(originalParametersJson, node.Parameters.ToString(Formatting.None));
            Assert.AreEqual("calibrations/existing.json", node.CalibrationRef);
            Assert.IsTrue(JToken.DeepEquals(originalSummary, node.Parameters["mValidCalibSummary"]));

            // 点表编辑后直接提交（未重新计算）：只写点表，不触碰既有有效标定、旋转中心与 CalibrationRef。
            var commitSession = new OperatorEditorSession("测试流程", node);
            var commitEditor = (CalibCoordOperatorEditorViewModel)new CalibCoordOperatorEditorFactory(fake).CreateStudioEditor(commitSession.Context);
            commitSession.AttachEditor(commitEditor);
            CalibCoordCalibrationPointRow row2 = commitEditor.AddPoint();
            row2.PixelX = "11";
            row2.PixelY = "21";
            row2.RobotX = "1.5";
            row2.RobotY = "2.5";
            OperatorEditorValidationSummary commitValidation;
            Assert.IsTrue(commitSession.TryCommitToTarget(node, out commitValidation), commitValidation.FirstError != null ? commitValidation.FirstError.Message : string.Empty);
            Assert.AreEqual(1, ((JArray)node.Parameters["mCalibPoints"]).Count);
            Assert.AreEqual(11.0, (double)((JObject)((JArray)node.Parameters["mCalibPoints"])[0])["pixelX"]);
            Assert.AreEqual(21.0, (double)((JObject)((JArray)node.Parameters["mCalibPoints"])[0])["pixelY"]);
            Assert.IsTrue(JToken.DeepEquals(originalSummary, node.Parameters["mValidCalibSummary"]), "未计算前提交不得覆写既有有效标定");
            Assert.AreEqual(111.5, (double)node.Parameters["mRotateCenterX"]);
            Assert.AreEqual(222.5, (double)node.Parameters["mRotateCenterY"]);
            Assert.AreEqual("calibrations/existing.json", node.CalibrationRef);
            commitSession.Dispose();
        }

        [TestMethod]
        public void CalibCoord_CalculateFailure_InsufficientPoints_NonFinite_ServiceFailure_PreservesExistingValidCalibration()
        {
            ProjectNode node = CreateCalibCoordNode("n_0221", "九点标定4", BuildNodeWithExistingValidCalibration());
            node.CalibrationRef = "calibrations/existing.json";
            node.Parameters["mCalibPoints"] = new JArray
            {
                new JObject { ["pixelX"] = 10.0, ["pixelY"] = 20.0, ["robotX"] = 1.0, ["robotY"] = 2.0 },
                new JObject { ["pixelX"] = 30.0, ["pixelY"] = 40.0, ["robotX"] = 3.0, ["robotY"] = 4.0 }
            };
            node.Parameters["mRotationPoints"] = new JArray
            {
                new JObject { ["pixelX"] = 1.0, ["pixelY"] = 2.0 }
            };
            JObject originalSummary = (JObject)node.Parameters["mValidCalibSummary"].DeepClone();
            string originalParametersJson = node.Parameters.ToString(Formatting.None);

            var fake = new FakeNinePointCalibrationService
            {
                Handler = calibRequest => OperationResult<NinePointCalibResult>.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    "HALCON_SINGULAR",
                    "拟合矩阵奇异（模拟共线点）。")
            };
            var session = new OperatorEditorSession("测试流程", node);
            var editor = (CalibCoordOperatorEditorViewModel)new CalibCoordOperatorEditorFactory(fake).CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 1) 点对不足 3 对：显式报错，不调用服务，既有有效标定 / 旋转中心 / CalibrationRef 保持原值。
            Assert.IsFalse(editor.CalculateCalibration());
            Assert.IsTrue(editor.HasCalculationError);
            Assert.IsFalse(editor.LastCalculationSucceeded);
            Assert.IsTrue(editor.CalculationStatusText.Contains("至少需要 3 对"));
            Assert.AreEqual(0, fake.CallCount);
            AssertExistingPreserved(session, editor, originalSummary, originalParametersJson, node);

            // 2) 含非有限数：显式报错，不调用服务，既有值保持。
            CalibCoordCalibrationPointRow third = editor.AddPoint();
            third.PixelX = "50";
            third.PixelY = "60";
            third.RobotX = "NaN";
            third.RobotY = "7";
            Assert.IsFalse(editor.CalculateCalibration());
            Assert.IsTrue(editor.HasCalculationError);
            Assert.IsTrue(editor.CalculationStatusText.Contains("非有限"));
            Assert.AreEqual(0, fake.CallCount);
            AssertExistingPreserved(session, editor, originalSummary, originalParametersJson, node);

            // 3) 旋转点不足（1 个）：显式报错，不调用服务，既有值保持。
            third.RobotX = "5";
            Assert.IsFalse(editor.CalculateCalibration());
            Assert.IsTrue(editor.HasCalculationError);
            Assert.IsTrue(editor.CalculationStatusText.Contains("旋转点不足"));
            Assert.AreEqual(0, fake.CallCount);
            AssertExistingPreserved(session, editor, originalSummary, originalParametersJson, node);

            // 4) 标定服务返回失败（共线/奇异）：显式报错并保留服务失败原因，既有值保持。
            editor.RemoveRotationPoint(editor.RotationPoints[0]);
            Assert.IsFalse(editor.CalculateCalibration());
            Assert.AreEqual(1, fake.CallCount);
            Assert.IsTrue(editor.HasCalculationError);
            Assert.IsTrue(editor.CalculationStatusText.Contains("拟合矩阵奇异"));
            Assert.IsFalse(editor.HasPendingSummary);
            AssertExistingPreserved(session, editor, originalSummary, originalParametersJson, node);

            // 5) 失败后提交仍允许保存点表，但既有有效标定 / 旋转中心 / CalibrationRef 保持原值不被覆盖。
            OperatorEditorValidationSummary commitValidation;
            Assert.IsTrue(session.TryCommitToTarget(node, out commitValidation), commitValidation.FirstError != null ? commitValidation.FirstError.Message : string.Empty);
            Assert.IsTrue(JToken.DeepEquals(originalSummary, node.Parameters["mValidCalibSummary"]), "失败计算后提交绝不得覆盖既有有效标定");
            Assert.AreEqual(111.5, (double)node.Parameters["mRotateCenterX"]);
            Assert.AreEqual(222.5, (double)node.Parameters["mRotateCenterY"]);
            Assert.AreEqual("calibrations/existing.json", node.CalibrationRef);
            Assert.AreEqual(3, ((JArray)node.Parameters["mCalibPoints"]).Count);

            // 6) 含非有限数草稿行：提交校验拦截，目标节点零改动。
            CalibCoordCalibrationPointRow badRow = editor.AddPoint();
            badRow.PixelX = "not-a-number";
            string beforeInvalidCommit = node.Parameters.ToString(Formatting.None);
            OperatorEditorValidationSummary invalidSummary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(invalidSummary.IsValid);
            Assert.AreEqual("mCalibPoints", invalidSummary.FirstError.FieldKey);
            Assert.AreEqual("points", invalidSummary.FirstError.TabKey);
            Assert.AreEqual("CALIBCOORD_POINTS_INVALID", invalidSummary.FirstError.ErrorCode);
            Assert.IsTrue(editor.PointsHasError);
            Assert.IsFalse(session.TryCommitToTarget(node, out commitValidation));
            Assert.AreEqual(beforeInvalidCommit, node.Parameters.ToString(Formatting.None));
            Assert.IsTrue(JToken.DeepEquals(originalSummary, node.Parameters["mValidCalibSummary"]));
            session.Dispose();
        }

        [TestMethod]
        public void CalibCoord_CalculateSuccess_WritesPendingOnly_CommitsAtomicallyOnConfirm_CancelZeroWrite()
        {
            ProjectNode node = CreateCalibCoordNode("n_0222", "九点标定5", BuildNodeWithExistingValidCalibration());
            node.CalibrationRef = "calibrations/existing.json";
            node.Parameters["mCalibPoints"] = BuildNinePoints();
            node.Parameters["mRotationPoints"] = new JArray
            {
                new JObject { ["pixelX"] = 100.0, ["pixelY"] = 100.0 },
                new JObject { ["pixelX"] = 220.0, ["pixelY"] = 100.0 },
                new JObject { ["pixelX"] = 160.0, ["pixelY"] = 190.0 }
            };
            node.Parameters["mBaseAngle"] = 15.0;
            node.Parameters["mMarkX"] = 320.0;
            node.Parameters["mMarkY"] = 240.0;
            node.Parameters["mLegacyTop"] = "keep-top";
            JObject originalSummary = (JObject)node.Parameters["mValidCalibSummary"].DeepClone();
            string originalNodeParametersJson = node.Parameters.ToString(Formatting.None);
            string originalNodeRef = node.CalibrationRef;

            var fake = new FakeNinePointCalibrationService
            {
                Handler = calibRequest => OperationResult<NinePointCalibResult>.Ok(new NinePointCalibResult(
                    new AffineMatrix2D(0.1, 0.002, 5.25, -0.002, 0.1, 6.5),
                    0.125,
                    0.1,
                    0.1001,
                    1.25,
                    0.35,
                    null,
                    160.5,
                    145.25))
            };
            var session = new OperatorEditorSession("测试流程", node);
            var editor = (CalibCoordOperatorEditorViewModel)new CalibCoordOperatorEditorFactory(fake).CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 打开时加载 9 对对应点 + 3 个旋转点，不标脏、不调用服务。
            Assert.AreEqual(9, editor.Points.Count);
            Assert.AreEqual(3, editor.RotationPoints.Count);
            Assert.IsFalse(session.IsDirty);
            Assert.AreEqual(0, fake.CallCount);

            // 计算成功：验证请求映射（像素列=x、行=y；机械 X/Y；BaseAngle deg→rad；BasePoint=(markY, markX)）。
            Assert.IsTrue(editor.CalculateCalibration());
            Assert.AreEqual(1, fake.CallCount);
            Assert.IsTrue(editor.LastCalculationSucceeded);
            Assert.IsFalse(editor.HasCalculationError);
            Assert.IsTrue(editor.CalculationStatusText.Contains("计算成功"));
            NinePointCalibRequest request = fake.LastRequest;
            Assert.IsNotNull(request);
            Assert.AreEqual(9, request.Pixels.Count);
            Assert.AreEqual(9, request.Robot.Count);
            Assert.AreEqual(10.0, request.Pixels[0].ColumnPx, 1e-9);
            Assert.AreEqual(20.0, request.Pixels[0].RowPx, 1e-9);
            Assert.AreEqual(1.0, request.Robot[0].XMm, 1e-9);
            Assert.AreEqual(2.0, request.Robot[0].YMm, 1e-9);
            Assert.AreEqual(3, request.RotationPoints.Count);
            Assert.AreEqual(100.0, request.RotationPoints[0].ColumnPx, 1e-9);
            Assert.AreEqual(100.0, request.RotationPoints[0].RowPx, 1e-9);
            Assert.AreEqual(15.0 * Math.PI / 180.0, request.BaseAngleRad, 1e-12);
            Assert.AreEqual(240.0, request.BasePoint.RowPx, 1e-9);
            Assert.AreEqual(320.0, request.BasePoint.ColumnPx, 1e-9);

            // 仅产生待提交结果：草稿参数与目标节点均尚未写入新的有效标定；既有值 100% 保持。
            Assert.IsTrue(editor.HasPendingSummary);
            Assert.IsTrue(editor.PendingCalibrationSummaryText.Contains("0.125"));
            Assert.IsTrue(editor.PendingCalibrationSummaryText.Contains("0.1"));
            Assert.IsTrue(editor.PendingCalibrationSummaryText.Contains("更新时间(UTC)"));
            Assert.IsTrue(editor.EffectiveCalibrationSummaryText.Contains("2026-12-31T00:00:00.0000000Z"));
            Assert.IsTrue(JToken.DeepEquals(originalSummary, session.DraftNode.Parameters["mValidCalibSummary"]), "计算成功但未点击确定前，草稿节点既有有效标定保持不变");
            Assert.AreEqual(originalNodeParametersJson, node.Parameters.ToString(Formatting.None), "计算成功本身不得写目标节点");
            Assert.AreEqual(originalNodeRef, node.CalibrationRef);
            Assert.AreEqual("160.5", editor.RotateCenterXText, "存在旋转点且计算成功时应回填旋转中心 X");
            Assert.AreEqual("145.25", editor.RotateCenterYText, "存在旋转点且计算成功时应回填旋转中心 Y");
            Assert.AreEqual(111.5, (double)session.DraftNode.Parameters["mRotateCenterX"], "回填仅在待提交草稿，未确定前不写草稿参数");

            // 点击二级编辑器「确定」：原子提交新有效标定、旋转中心与点表。
            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(node, out validation), validation.FirstError != null ? validation.FirstError.Message : string.Empty);
            JObject committed = (JObject)node.Parameters["mValidCalibSummary"];
            Assert.IsNotNull(committed);
            Assert.AreEqual(0.125, (double)committed["rms"], 1e-12);
            Assert.AreEqual(0.1, (double)committed["scaleX"], 1e-12);
            Assert.AreEqual(0.1001, (double)committed["scaleY"], 1e-12);
            Assert.AreEqual(1.25, (double)committed["rotationDeg"], 1e-12);
            Assert.AreEqual(0.35, (double)committed["tiltDeg"], 1e-12);
            Assert.AreEqual(160.5, (double)committed["rotationCenterX"], 1e-12);
            Assert.AreEqual(145.25, (double)committed["rotationCenterY"], 1e-12);
            Assert.AreEqual(9, (int)committed["pointCount"]);
            var matrix = (JArray)committed["matrix"];
            Assert.AreEqual(6, matrix.Count);
            Assert.AreEqual(0.1, (double)matrix[0], 1e-12);
            Assert.AreEqual(0.002, (double)matrix[1], 1e-12);
            Assert.AreEqual(5.25, (double)matrix[2], 1e-12);
            Assert.AreEqual(-0.002, (double)matrix[3], 1e-12);
            Assert.AreEqual(0.1, (double)matrix[4], 1e-12);
            Assert.AreEqual(6.5, (double)matrix[5], 1e-12);
            Assert.IsFalse(string.IsNullOrWhiteSpace((string)committed["updatedUtc"]));
            Assert.AreEqual(160.5, (double)node.Parameters["mRotateCenterX"], 1e-12);
            Assert.AreEqual(145.25, (double)node.Parameters["mRotateCenterY"], 1e-12);
            Assert.AreEqual("calibrations/existing.json", node.CalibrationRef);
            Assert.AreEqual("keep-top", (string)node.Parameters["mLegacyTop"]);
            Assert.AreEqual(9, ((JArray)node.Parameters["mCalibPoints"]).Count);
            Assert.AreEqual(3, ((JArray)node.Parameters["mRotationPoints"]).Count);
            Assert.IsFalse(session.IsDirty);
            session.Dispose();

            // 取消 / X / Esc 零脏写：计算成功但未确定即释放，目标节点与 CalibrationRef 保持原值。
            ProjectNode cancelNode = CreateCalibCoordNode("n_0223", "九点标定6", BuildNodeWithExistingValidCalibration());
            cancelNode.CalibrationRef = "calibrations/existing.json";
            cancelNode.Parameters["mCalibPoints"] = BuildNinePoints();
            string cancelJsonBefore = cancelNode.Parameters.ToString(Formatting.None);
            var cancelFake = new FakeNinePointCalibrationService();
            var cancelSession = new OperatorEditorSession("测试流程", cancelNode);
            var cancelEditor = (CalibCoordOperatorEditorViewModel)new CalibCoordOperatorEditorFactory(cancelFake).CreateStudioEditor(cancelSession.Context);
            cancelSession.AttachEditor(cancelEditor);
            Assert.IsTrue(cancelEditor.CalculateCalibration());
            Assert.IsTrue(cancelEditor.HasPendingSummary);
            Assert.AreEqual(cancelJsonBefore, cancelNode.Parameters.ToString(Formatting.None), "计算成功不得直接写目标节点");
            Assert.AreEqual("calibrations/existing.json", cancelNode.CalibrationRef);
            cancelSession.Dispose();
            Assert.AreEqual(cancelJsonBefore, cancelNode.Parameters.ToString(Formatting.None), "取消/关闭必须零脏写");
            Assert.AreEqual("calibrations/existing.json", cancelNode.CalibrationRef);

            // 计算成功后修改点表：待提交结果失效，既有有效标定仍不被覆盖。
            ProjectNode editNode = CreateCalibCoordNode("n_0224", "九点标定7", BuildNodeWithExistingValidCalibration());
            editNode.Parameters["mCalibPoints"] = BuildNinePoints();
            JObject editOriginalSummary = (JObject)editNode.Parameters["mValidCalibSummary"].DeepClone();
            var editSession = new OperatorEditorSession("测试流程", editNode);
            var editEditor = (CalibCoordOperatorEditorViewModel)new CalibCoordOperatorEditorFactory(new FakeNinePointCalibrationService()).CreateStudioEditor(editSession.Context);
            editSession.AttachEditor(editEditor);
            Assert.IsTrue(editEditor.CalculateCalibration());
            Assert.IsTrue(editEditor.HasPendingSummary);
            editEditor.Points[0].PixelX = "11";
            Assert.IsFalse(editEditor.HasPendingSummary, "点表修改后待提交结果必须失效");
            Assert.IsTrue(editEditor.CalculationStatusText.Contains("失效"));
            Assert.IsTrue(JToken.DeepEquals(editOriginalSummary, editSession.DraftNode.Parameters["mValidCalibSummary"]));
            OperatorEditorValidationSummary editValidation;
            Assert.IsTrue(editSession.TryCommitToTarget(editNode, out editValidation));
            Assert.IsTrue(JToken.DeepEquals(editOriginalSummary, editNode.Parameters["mValidCalibSummary"]), "失效的待提交结果不得覆盖既有有效标定");
            editSession.Dispose();
        }

        [TestMethod]
        public void CalibCoord_TrialSummary_ScalarsValidation_ReadOnlyProtection_AndFocus()
        {
            ProjectNode node = CreateCalibCoordNode("n_0225", "九点标定8", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mInputX"] = "@n_0001:X",
                ["mInputY"] = "@n_0001:Y",
                ["mSpaceX"] = 10.0,
                ["mSpaceY"] = 20.0
            });
            node.CalibrationRef = "calib_main";
            var session = new OperatorEditorSession("测试流程", node);
            var fake = new FakeNinePointCalibrationService();
            var editor = (CalibCoordOperatorEditorViewModel)new CalibCoordOperatorEditorFactory(fake).CreateStudioEditor(session.Context);
            session.AttachEditor(editor);

            // 试算输出摘要映射。
            var portValues = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["Rms"] = 0.15,
                ["ScaleX"] = 0.1,
                ["ScaleY"] = 0.099,
                ["RotationDeg"] = 1.5,
                ["TiltDeg"] = 0.2,
                ["RotationCenterX"] = 160.5,
                ["RotationCenterY"] = 145.25
            };
            using (var snapshot = new OperatorEditorTrialSnapshot(11, "n_0225", StudioNodeRunState.Ok, 88.0, string.Empty, string.Empty, portValues, null))
            {
                editor.OnTrialResultApplied(snapshot);
            }

            Assert.AreEqual(11, editor.LastTrialGenerationId);
            Assert.AreEqual("0.15", editor.TrialRmsText);
            Assert.AreEqual("0.1", editor.TrialScaleXText);
            Assert.AreEqual("0.099", editor.TrialScaleYText);
            Assert.AreEqual("1.5", editor.TrialRotationDegText);
            Assert.AreEqual("0.2", editor.TrialTiltDegText);
            Assert.AreEqual("160.5", editor.TrialRotationCenterXText);
            Assert.AreEqual("145.25", editor.TrialRotationCenterYText);
            Assert.AreEqual("试算完成", editor.TrialStatusText);
            Assert.IsFalse(session.IsDirty, "应用试算结果不得改动草稿");

            // 高级数值与输入槽校验。
            editor.SpaceXText = "-1";
            editor.SpaceYText = "abc";
            editor.BaseAngleText = "NaN";
            editor.MarkXText = "Infinity";
            editor.RotateCenterYText = "xyz";
            editor.InputXMode = ParameterValueMode.Link;
            editor.InputXLinkExpression = string.Empty;
            editor.InputYMode = ParameterValueMode.Literal;
            editor.InputYLiteralText = "not-number";
            OperatorEditorValidationSummary summary = editor.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(summary.IsValid);
            Assert.IsTrue(ContainsIssue(summary, "mInputX", "basic", "CALIBCOORD_INPUT_LINK_MISSING"));
            Assert.IsTrue(ContainsIssue(summary, "mInputY", "basic", "CALIBCOORD_INPUT_INVALID"));
            Assert.IsTrue(ContainsIssue(summary, "mSpaceX", "advanced", "CALIBCOORD_SPACE_INVALID"));
            Assert.IsTrue(ContainsIssue(summary, "mSpaceY", "advanced", "CALIBCOORD_SPACE_INVALID"));
            Assert.IsTrue(ContainsIssue(summary, "mBaseAngle", "advanced", "CALIBCOORD_NUMERIC_INVALID"));
            Assert.IsTrue(ContainsIssue(summary, "mMarkX", "advanced", "CALIBCOORD_NUMERIC_INVALID"));
            Assert.IsTrue(ContainsIssue(summary, "mRotateCenterY", "advanced", "CALIBCOORD_NUMERIC_INVALID"));
            Assert.IsTrue(editor.SpaceXHasError);
            Assert.IsTrue(editor.InputXHasError);
            Assert.IsTrue(editor.InputYHasError);
            Assert.IsTrue(editor.BaseAngleHasError);
            Assert.IsTrue(editor.MarkXHasError);
            Assert.IsTrue(editor.RotateCenterYHasError);

            // 非法状态下不得改动已有有效标定，确定被拦截。
            string originalJson = node.Parameters.ToString(Formatting.None);
            OperatorEditorValidationSummary commitValidation;
            Assert.IsFalse(session.TryCommitToTarget(node, out commitValidation));
            Assert.AreEqual(originalJson, node.Parameters.ToString(Formatting.None));

            // 修正后提交成功。
            editor.SpaceXText = "0";
            editor.SpaceYText = "5.5";
            editor.BaseAngleText = "0";
            editor.MarkXText = "0";
            editor.RotateCenterYText = "0";
            editor.InputXLinkExpression = "@n_0001:X";
            editor.InputYLiteralText = string.Empty;
            Assert.IsTrue(session.TryCommitToTarget(node, out commitValidation), commitValidation.FirstError != null ? commitValidation.FirstError.Message : string.Empty);
            Assert.AreEqual(0.0, (double)node.Parameters["mSpaceX"]);
            Assert.AreEqual(5.5, (double)node.Parameters["mSpaceY"]);
            Assert.AreEqual("@n_0001:X", (string)node.Parameters["mInputX"]);
            Assert.AreEqual(string.Empty, (string)node.Parameters["mInputY"]);

            // STA：3 页签 + 控件存在 + 首错聚焦 + 点表按钮命令链路。
            StudioStaHelper.Run(() =>
            {
                IReadOnlyList<OperatorEditorTabDescriptor> tabs = editor.Tabs;
                Assert.AreEqual(ExpectedCalibCoordTabs.Length, tabs.Count);
                Assert.AreEqual("basic", tabs[0].TabKey);
                Assert.AreEqual("points", tabs[1].TabKey);
                Assert.AreEqual("advanced", tabs[2].TabKey);
                Assert.AreEqual("基本参数", tabs[0].Title);
                Assert.AreEqual("标定草稿与计算", tabs[1].Title);
                Assert.AreEqual("高级参数", tabs[2].Title);

                var basicView = (FrameworkElement)tabs[0].Content;
                var pointsView = (FrameworkElement)tabs[1].Content;
                var advancedView = (FrameworkElement)tabs[2].Content;

                Window basicWindow = null;
                Window pointsWindow = null;
                Window advancedWindow = null;
                try
                {
                    basicWindow = B20VisualTestSurface.ShowOffscreen(basicView, 1000, 900);
                    Assert.IsNotNull(basicView.FindName("CalibrationRefBox"));
                    Assert.IsNotNull(basicView.FindName("InputXEditor"));
                    Assert.IsNotNull(basicView.FindName("InputYEditor"));
                    Assert.IsNotNull(basicView.FindName("PointTypeCombo"));
                    Assert.IsNotNull(basicView.FindName("CalTypeCombo"));
                    Assert.IsNotNull(basicView.FindName("CameraTypeCombo"));
                    Assert.IsNotNull(basicView.FindName("AngleTypeCombo"));
                    Assert.IsNotNull(basicView.FindName("DeviceIdBox"));
                    Assert.IsNotNull(basicView.FindName("LikeQueueBox"));
                    Assert.IsTrue(editor.TryFocusField("basic", "CalibrationRef"), "CalibrationRef 字段必须可聚焦");
                    var refBox = (TextBox)basicView.FindName("CalibrationRefBox");
                    Assert.IsNotNull(refBox);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(basicWindow), refBox)
                            || refBox.IsKeyboardFocusWithin
                            || refBox.IsFocused,
                        "定位字段必须把键盘焦点移到 CalibrationRef 输入框");
                    Assert.IsTrue(editor.TryFocusField("basic", "mInputY"));
                    Assert.IsFalse(editor.TryFocusField("basic", "mNotExistField"));

                    pointsWindow = B20VisualTestSurface.ShowOffscreen(pointsView, 1000, 900);
                    var addPointButton = (Button)pointsView.FindName("AddPointButton");
                    var addRotationPointButton = (Button)pointsView.FindName("AddRotationPointButton");
                    var calculateButton = (Button)pointsView.FindName("CalculateCalibrationButton");
                    Assert.IsNotNull(addPointButton);
                    Assert.IsNotNull(addRotationPointButton);
                    Assert.IsNotNull(calculateButton);
                    Assert.IsNotNull(pointsView.FindName("EffectiveSummaryCard"));
                    Assert.IsNotNull(pointsView.FindName("PendingSummaryCard"));
                    B20VisualTestSurface.AssertNoLayoutClipping(
                        pointsView,
                        new List<KeyValuePair<string, FrameworkElement>>
                        {
                            new KeyValuePair<string, FrameworkElement>("AddPointButton", addPointButton),
                            new KeyValuePair<string, FrameworkElement>("AddRotationPointButton", addRotationPointButton),
                            new KeyValuePair<string, FrameworkElement>("CalculateCalibrationButton", calculateButton),
                            new KeyValuePair<string, FrameworkElement>("EffectiveSummaryCard", (FrameworkElement)pointsView.FindName("EffectiveSummaryCard")),
                            new KeyValuePair<string, FrameworkElement>("PendingSummaryCard", (FrameworkElement)pointsView.FindName("PendingSummaryCard"))
                        });
                    int beforeCount = editor.Points.Count;
                    B20VisualTestSurface.InvokeButton(addPointButton);
                    Assert.AreEqual(beforeCount + 1, editor.Points.Count, "点击「添加对应点」按钮必须新增一行对应点");
                    Assert.IsTrue(editor.TryFocusField("points", "mCalibPoints"));
                    Assert.IsTrue(editor.TryFocusField("points", "mRotationPoints"));
                    Assert.IsTrue(editor.TryFocusField("points", "mValidCalibSummary"));

                    advancedWindow = B20VisualTestSurface.ShowOffscreen(advancedView, 1000, 900);
                    Assert.IsNotNull(advancedView.FindName("SpaceXBox"));
                    Assert.IsNotNull(advancedView.FindName("SpaceYBox"));
                    Assert.IsNotNull(advancedView.FindName("BaseXBox"));
                    Assert.IsNotNull(advancedView.FindName("BaseYBox"));
                    Assert.IsNotNull(advancedView.FindName("BaseAngleBox"));
                    Assert.IsNotNull(advancedView.FindName("MarkXBox"));
                    Assert.IsNotNull(advancedView.FindName("MarkYBox"));
                    Assert.IsNotNull(advancedView.FindName("RotateAngleBox"));
                    Assert.IsNotNull(advancedView.FindName("PhiSingleBox"));
                    Assert.IsNotNull(advancedView.FindName("RotateCenterXBox"));
                    Assert.IsNotNull(advancedView.FindName("RotateCenterYBox"));
                    Assert.IsNotNull(advancedView.FindName("AngleNotCheckBox"));
                    Assert.IsNotNull(advancedView.FindName("RotateCentreCheckBox"));
                    Assert.IsNotNull(advancedView.FindName("AutoClearCheckBox"));
                    Assert.IsNotNull(advancedView.FindName("CheckCalResultCheckBox"));
                    Assert.IsTrue(editor.TryFocusField("advanced", "mRotateCenterX"));
                    var rotateCenterXBox = (TextBox)advancedView.FindName("RotateCenterXBox");
                    Assert.IsNotNull(rotateCenterXBox);
                    Assert.IsTrue(
                        ReferenceEquals(FocusManager.GetFocusedElement(advancedWindow), rotateCenterXBox)
                            || rotateCenterXBox.IsKeyboardFocusWithin
                            || rotateCenterXBox.IsFocused);
                }
                finally
                {
                    if (basicWindow != null)
                    {
                        basicWindow.Close();
                    }

                    if (pointsWindow != null)
                    {
                        pointsWindow.Close();
                    }

                    if (advancedWindow != null)
                    {
                        advancedWindow.Close();
                    }
                }
            });

            session.Dispose();

            // 只读保护：命令不可用、添加点返回 null、计算直接拒绝、确定被拦截且原节点零改动。
            StudioStaHelper.Run(() =>
            {
                ProjectNode readOnlyNode = CreateCalibCoordNode("n_0226", "九点标定9", BuildNodeWithExistingValidCalibration());
                string readOnlyJson = readOnlyNode.Parameters.ToString(Formatting.None);
                var readOnlySession = new OperatorEditorSession("测试流程", readOnlyNode, true, "工程只读保护");
                var readOnlyEditor = (CalibCoordOperatorEditorViewModel)new CalibCoordOperatorEditorFactory(new FakeNinePointCalibrationService()).CreateStudioEditor(readOnlySession.Context);
                readOnlySession.AttachEditor(readOnlyEditor);

                Assert.IsTrue(readOnlyEditor.IsReadOnly);
                Assert.IsFalse(readOnlyEditor.CanEdit);
                Assert.IsFalse(readOnlyEditor.AddPointCommand.CanExecute(null));
                Assert.IsFalse(readOnlyEditor.CalculateCalibrationCommand.CanExecute(null));
                Assert.IsNull(readOnlyEditor.AddPoint());
                Assert.IsNull(readOnlyEditor.AddRotationPoint());
                Assert.AreEqual(0, readOnlyEditor.Points.Count);
                Assert.IsFalse(readOnlyEditor.CalculateCalibration());
                Assert.IsTrue(readOnlyEditor.HasCalculationError);
                Assert.IsTrue(readOnlyEditor.CalculationStatusText.Contains("只读"));
                OperatorEditorValidationSummary readOnlyValidation;
                Assert.IsFalse(readOnlySession.TryCommitToTarget(readOnlyNode, out readOnlyValidation));
                Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", readOnlyValidation.FirstError.ErrorCode);
                Assert.AreEqual(readOnlyJson, readOnlyNode.Parameters.ToString(Formatting.None), "只读模式下目标节点零改动");
                readOnlySession.Dispose();
            });
        }

        // =====================================================================================
        // 辅助方法
        // =====================================================================================

        private static void AssertCommitFailure(
            OperatorEditorSession session,
            ProjectNode node,
            string originalJson,
            string expectedErrorCode)
        {
            OperatorEditorValidationSummary validation;
            Assert.IsFalse(session.TryCommitToTarget(node, out validation));
            Assert.IsFalse(validation.IsValid);
            Assert.IsNotNull(validation.FirstError);
            Assert.AreEqual(expectedErrorCode, validation.FirstError.ErrorCode);
            Assert.AreEqual(originalJson, node.Parameters.ToString(Formatting.None), "校验失败必须保证原节点零改动");
        }

        private static void EditorReadOnlyProtection(
            ProjectNode node,
            Func<OperatorEditorContext, OperatorEditorSession, MeasureCalibOperatorEditorViewModel> create)
        {
            string originalJson = node.Parameters.ToString(Formatting.None);
            var session = new OperatorEditorSession("测试流程", node, true, "工程只读保护");
            MeasureCalibOperatorEditorViewModel editor = create(session.Context, session);
            session.AttachEditor(editor);
            Assert.IsTrue(editor.IsReadOnly);
            Assert.IsFalse(editor.CanEdit);
            Assert.IsFalse(session.IsDirty);
            OperatorEditorValidationSummary validation;
            Assert.IsFalse(session.TryCommitToTarget(node, out validation));
            Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", validation.FirstError.ErrorCode);
            Assert.AreEqual(originalJson, node.Parameters.ToString(Formatting.None), "只读模式下目标节点零改动");
            session.Dispose();

            // 可写会话直接丢弃同样零脏写。
            var writableSession = new OperatorEditorSession("测试流程", node);
            MeasureCalibOperatorEditorViewModel writableEditor = create(writableSession.Context, writableSession);
            writableSession.AttachEditor(writableEditor);
            writableEditor.ThresholdText = "10";
            Assert.IsTrue(writableSession.IsDirty);
            writableSession.Dispose();
            Assert.AreEqual(originalJson, node.Parameters.ToString(Formatting.None), "取消/丢弃草稿必须零脏写");
        }

        private static void AssertExistingPreserved(
            OperatorEditorSession session,
            CalibCoordOperatorEditorViewModel editor,
            JObject originalSummary,
            string originalParametersJson,
            ProjectNode node)
        {
            Assert.IsTrue(JToken.DeepEquals(originalSummary, session.DraftNode.Parameters["mValidCalibSummary"]), "草稿中既有 mValidCalibSummary 必须保持原值");
            Assert.AreEqual("calibrations/existing.json", session.DraftNode.CalibrationRef, "草稿中 CalibrationRef 必须保持原值");
            Assert.AreEqual(111.5, (double)session.DraftNode.Parameters["mRotateCenterX"], "草稿中 mRotateCenterX 必须保持原值");
            Assert.AreEqual(222.5, (double)session.DraftNode.Parameters["mRotateCenterY"], "草稿中 mRotateCenterY 必须保持原值");
            Assert.AreEqual("111.5", editor.RotateCenterXText, "界面旋转中心 X 应保持原值");
            Assert.AreEqual("222.5", editor.RotateCenterYText, "界面旋转中心 Y 应保持原值");
            Assert.AreEqual("calibrations/existing.json", editor.CalibrationRef, "界面 CalibrationRef 应保持原值");
            Assert.IsFalse(editor.HasPendingSummary, "失败计算不得产生待提交结果");
            Assert.AreEqual(originalParametersJson, node.Parameters.ToString(Formatting.None), "失败计算绝不得修改目标节点");
            Assert.AreEqual("calibrations/existing.json", node.CalibrationRef, "失败计算绝不得修改目标节点 CalibrationRef");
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

        private static JObject BuildNodeWithExistingValidCalibration()
        {
            return new JObject
            {
                ["mInputX"] = "@n_0001:X",
                ["mInputY"] = "@n_0001:Y",
                ["mBaseAngle"] = 0.0,
                ["mMarkX"] = 0.0,
                ["mMarkY"] = 0.0,
                ["mRotateCenterX"] = 111.5,
                ["mRotateCenterY"] = 222.5,
                ["mValidCalibSummary"] = new JObject
                {
                    ["matrix"] = new JArray(0.1, 0.0, 5.0, 0.0, 0.1, 6.0),
                    ["rms"] = 0.2,
                    ["scaleX"] = 0.1,
                    ["scaleY"] = 0.1,
                    ["rotationDeg"] = 1.0,
                    ["tiltDeg"] = 0.1,
                    ["rotationCenterX"] = 111.5,
                    ["rotationCenterY"] = 222.5,
                    ["pointCount"] = 9,
                    ["updatedUtc"] = "2026-12-31T00:00:00.0000000Z",
                    ["legacySummaryNote"] = "keep-summary-note"
                },
                ["mLegacyTop"] = "keep-top"
            };
        }

        private static JArray BuildNinePoints()
        {
            var array = new JArray();
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 3; col++)
                {
                    array.Add(new JObject
                    {
                        ["pixelX"] = 10.0 + col * 20.0,
                        ["pixelY"] = 20.0 + row * 20.0,
                        ["robotX"] = 1.0 + col * 2.0,
                        ["robotY"] = 2.0 + row * 2.0
                    });
                }
            }

            return array;
        }

        private static ProjectNode CreateMeasureCalibNode(string id, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.MeasureCalib,
                Name = name,
                IsEnabled = true,
                Parameters = parameters ?? new JObject()
            };
        }

        private static ProjectNode CreateCalibCoordNode(string id, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.CalibCoord,
                Name = name,
                IsEnabled = true,
                Parameters = parameters ?? new JObject()
            };
        }

        /// <summary>可编程伪九点标定服务：记录调用次数与最近请求，按 Handler 返回成功或失败。</summary>
        private sealed class FakeNinePointCalibrationService : INinePointCalibrationService
        {
            public int CallCount { get; private set; }

            public NinePointCalibRequest LastRequest { get; private set; }

            public Func<NinePointCalibRequest, OperationResult<NinePointCalibResult>> Handler { get; set; }

            public OperationResult<NinePointCalibResult> Calibrate(NinePointCalibRequest request)
            {
                CallCount++;
                LastRequest = request;
                if (Handler != null)
                {
                    return Handler(request);
                }

                return OperationResult<NinePointCalibResult>.Ok(new NinePointCalibResult(
                    new AffineMatrix2D(0.1, 0.0, 5.0, 0.0, 0.1, 6.0),
                    0.2,
                    0.1,
                    0.1,
                    1.0,
                    0.1,
                    null,
                    0.0,
                    0.0));
            }
        }
    }
}
