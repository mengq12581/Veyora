using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Platform.FlowAdapters;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.Camera;
using Veyora.Studio.Wpf.Editors.CreateRoi;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2a 02-camera-roi 定向测试：Camera 与 CreateROI 参数编辑器及 CreateROI 六形状内核扩展。
    /// 覆盖：两算子规范键读写往返与未知键原位保留、必填/区间校验与首错聚焦、取消/丢弃零脏写、
    /// 注入文件/目录选择委托、双态动态中心控件、画布双向同步、6 种 ROI 形状真实 HALCON 试算与非法配置拒绝。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B2aCameraAndCreateRoiEditorTests
    {
        private const string FlowName = "测试流程";

        [TestMethod]
        public void CreateRoiKernel_BinderReadsSixShapes_AndKeepsLegacyDefaults()
        {
            var node = new ProjectNode
            {
                ToolTypeId = ToolTypeIds.CreateROI,
                Name = "创建区域0",
                Parameters = new JObject
                {
                    ["mImages"] = "相机0:Image",
                    ["mROIType"] = 0,
                    ["mCropImage"] = true,
                    ["mIntRect2"] = new JObject
                    {
                        ["CenterX"] = 12.5,
                        ["CenterY"] = 23.5,
                        ["Phi"] = 0.25,
                        ["Length1"] = 30.0,
                        ["Length2"] = 10.0,
                        ["Status"] = true
                    }
                }
            };

            CreateRoiNodeParams rect2 = NodeParameterBinder.BindCreateRoi(node).Value;
            Assert.AreEqual(0, rect2.RoiType, "历史 0=Rectangle2 语义必须保持");
            Assert.IsNotNull(rect2.Rectangle2);
            Assert.AreEqual(12.5, rect2.Rectangle2.CenterX);
            Assert.AreEqual(23.5, rect2.Rectangle2.CenterY);
            Assert.AreEqual(0.25, rect2.Rectangle2.Phi);
            Assert.AreEqual(30.0, rect2.Rectangle2.Length1);
            Assert.AreEqual(10.0, rect2.Rectangle2.Length2);
            Assert.IsTrue(rect2.Rectangle2.Status);
            Assert.IsNull(rect2.Circle);
            Assert.IsNull(rect2.Rectangle1);
            Assert.IsNull(rect2.Annulus);
            Assert.IsNull(rect2.Line);
            Assert.IsNull(rect2.Point);

            node.Parameters["mROIType"] = 1;
            node.Parameters["mIntCircle"] = new JObject { ["CenterX"] = 100.0, ["CenterY"] = 90.0, ["Radius"] = 40.0 };
            CreateRoiNodeParams circle = NodeParameterBinder.BindCreateRoi(node).Value;
            Assert.AreEqual(1, circle.RoiType, "历史 1=Circle 语义必须保持");
            Assert.AreEqual(40.0, circle.Circle.Radius);
            Assert.IsNull(circle.Rectangle1);

            node.Parameters["mROIType"] = 2;
            node.Parameters["mIntRect1"] = new JObject { ["Row1"] = 10.0, ["Col1"] = 20.0, ["Row2"] = 40.0, ["Col2"] = 60.0 };
            CreateRoiNodeParams rect1 = NodeParameterBinder.BindCreateRoi(node).Value;
            Assert.AreEqual(2, rect1.RoiType);
            Assert.IsNotNull(rect1.Rectangle1);
            Assert.AreEqual(10.0, rect1.Rectangle1.Row1);
            Assert.AreEqual(20.0, rect1.Rectangle1.Column1);
            Assert.AreEqual(40.0, rect1.Rectangle1.Row2);
            Assert.AreEqual(60.0, rect1.Rectangle1.Column2);

            node.Parameters["mROIType"] = 3;
            node.Parameters["mIntAnnulus"] = new JObject
            {
                ["CenterX"] = 50.0,
                ["CenterY"] = 60.0,
                ["InnerRadius"] = 5.0,
                ["OuterRadius"] = 15.0
            };
            CreateRoiNodeParams annulus = NodeParameterBinder.BindCreateRoi(node).Value;
            Assert.AreEqual(3, annulus.RoiType);
            Assert.IsNotNull(annulus.Annulus);
            Assert.AreEqual(50.0, annulus.Annulus.CenterX);
            Assert.AreEqual(60.0, annulus.Annulus.CenterY);
            Assert.AreEqual(5.0, annulus.Annulus.InnerRadius);
            Assert.AreEqual(15.0, annulus.Annulus.OuterRadius);

            node.Parameters["mROIType"] = 4;
            node.Parameters["mIntLine"] = new JObject
            {
                ["StartRow"] = 1.0,
                ["StartCol"] = 2.0,
                ["EndRow"] = 3.0,
                ["EndCol"] = 4.0
            };
            CreateRoiNodeParams line = NodeParameterBinder.BindCreateRoi(node).Value;
            Assert.AreEqual(4, line.RoiType);
            Assert.IsNotNull(line.Line);
            Assert.AreEqual(1.0, line.Line.StartRow);
            Assert.AreEqual(2.0, line.Line.StartColumn);
            Assert.AreEqual(3.0, line.Line.EndRow);
            Assert.AreEqual(4.0, line.Line.EndColumn);

            node.Parameters["mROIType"] = 5;
            node.Parameters["mIntPoint"] = new JObject { ["Row"] = 7.0, ["Col"] = 8.0 };
            CreateRoiNodeParams point = NodeParameterBinder.BindCreateRoi(node).Value;
            Assert.AreEqual(5, point.RoiType);
            Assert.IsNotNull(point.Point);
            Assert.AreEqual(7.0, point.Point.Row);
            Assert.AreEqual(8.0, point.Point.Column);
        }

        [TestMethod]
        public void CameraEditor_RoundTrip_WritesCanonicalKeys_AndPreservesUnknownKeys()
        {
            StudioStaHelper.Run(() =>
            {
                var node = CameraNode("n_0001", "图像采集0", new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = "images/sample.bmp",
                    ["mFilePath"] = string.Empty,
                    ["mCameraNo"] = "Cam0",
                    ["mForRead"] = true,
                    ["index"] = 0,
                    ["mScreen"] = 0,
                    ["mShowHText"] = false,
                    ["mLikeDistCal"] = "数据链接",
                    ["mLikeMeasCal"] = "数据链接",
                    ["mExposureUs"] = 12000.5,
                    ["mGainDb"] = 1.5,
                    ["mLegacyFlag"] = "keep-value",
                    ["mLegacyCustom"] = new JObject { ["nested"] = 42, ["text"] = "保留" }
                });
                var legacyCustom = (JObject)node.Parameters["mLegacyCustom"].DeepClone();
                var factory = new CameraOperatorEditorFactory();

                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, false, out editor))
                {
                    var vm = (CameraOperatorEditorViewModel)editor;
                    Assert.AreEqual(2, vm.Tabs.Count, "Camera 编辑器必须提供 2 个页签");
                    Assert.AreEqual("basic", vm.Tabs[0].TabKey);
                    Assert.AreEqual("device", vm.Tabs[1].TabKey);
                    Assert.AreEqual("指定图像", vm.ImageSource);
                    Assert.AreEqual("images/sample.bmp", vm.ImagePath);
                    Assert.AreEqual("Cam0", vm.CameraNo);
                    Assert.IsTrue(vm.ForRead);
                    Assert.AreEqual("0", vm.IndexText);
                    Assert.AreEqual("0", vm.ScreenText);
                    Assert.IsFalse(vm.ShowHText);
                    Assert.AreEqual(ParameterValueMode.Literal, vm.DistCalMode);
                    Assert.AreEqual("12000.5", vm.ExposureUsText);
                    Assert.AreEqual("1.5", vm.GainDbText);
                    Assert.IsFalse(session.IsDirty, "仅打开不修改不应标脏");

                    vm.ImageSource = "文件目录";
                    vm.FilePath = "images/dir";
                    vm.CameraNo = "Cam2";
                    vm.ForRead = false;
                    vm.IndexText = "3";
                    vm.ScreenText = "2";
                    vm.ShowHText = true;
                    vm.DistCalMode = ParameterValueMode.Link;
                    vm.DistCalLinkExpression = "@n_0003:Calib";
                    vm.MeasCalMode = ParameterValueMode.Link;
                    vm.MeasCalLinkExpression = "$MeasCal";
                    vm.ExposureUsText = "8000";
                    vm.GainDbText = "2.25";
                    Assert.IsTrue(session.IsDirty, "修改参数后草稿必须标脏");

                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), "合法参数必须成功提交");
                    Assert.IsTrue(validation.IsValid);

                    Assert.AreEqual("文件目录", (string)node.Parameters["mImageSource"]);
                    Assert.AreEqual("images/sample.bmp", (string)node.Parameters["mImagePath"]);
                    Assert.AreEqual("images/dir", (string)node.Parameters["mFilePath"]);
                    Assert.AreEqual("Cam2", (string)node.Parameters["mCameraNo"]);
                    Assert.IsFalse((bool)node.Parameters["mForRead"]);
                    Assert.AreEqual(3, (int)node.Parameters["index"]);
                    Assert.AreEqual(2, (int)node.Parameters["mScreen"]);
                    Assert.IsTrue((bool)node.Parameters["mShowHText"]);
                    Assert.AreEqual("@n_0003:Calib", (string)node.Parameters["mLikeDistCal"]);
                    Assert.AreEqual("$MeasCal", (string)node.Parameters["mLikeMeasCal"]);
                    Assert.AreEqual(8000.0, (double)node.Parameters["mExposureUs"]);
                    Assert.AreEqual(2.25, (double)node.Parameters["mGainDb"]);
                    Assert.AreEqual("keep-value", (string)node.Parameters["mLegacyFlag"], "未知历史键必须原位保留");
                    Assert.IsTrue(JToken.DeepEquals(legacyCustom, node.Parameters["mLegacyCustom"]), "未知嵌套历史键必须原位保留");
                }

                // 新开编辑器重读已提交节点，全部字段往返一致。
                using (var reopened = OpenSession(node, factory, false, out editor))
                {
                    var vm = (CameraOperatorEditorViewModel)editor;
                    Assert.AreEqual("文件目录", vm.ImageSource);
                    Assert.AreEqual("images/dir", vm.FilePath);
                    Assert.AreEqual("Cam2", vm.CameraNo);
                    Assert.IsFalse(vm.ForRead);
                    Assert.AreEqual("3", vm.IndexText);
                    Assert.AreEqual("2", vm.ScreenText);
                    Assert.IsTrue(vm.ShowHText);
                    Assert.AreEqual(ParameterValueMode.Link, vm.DistCalMode);
                    Assert.AreEqual("@n_0003:Calib", vm.DistCalLinkExpression);
                    Assert.AreEqual(ParameterValueMode.Link, vm.MeasCalMode);
                    Assert.AreEqual("$MeasCal", vm.MeasCalLinkExpression);
                    Assert.AreEqual("8000", vm.ExposureUsText);
                    Assert.AreEqual("2.25", vm.GainDbText);
                    Assert.IsFalse(reopened.IsDirty);
                }
            });
        }

        [TestMethod]
        public void CameraEditor_OptionalHardwareKeys_OnlyWrittenWhenPresentOrTouched()
        {
            StudioStaHelper.Run(() =>
            {
                var node = CameraNode("n_0001", "图像采集0", new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = "images/sample.bmp"
                });
                var factory = new CameraOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, false, out editor))
                {
                    var vm = (CameraOperatorEditorViewModel)editor;
                    Assert.IsFalse(vm.IsReadOnly);
                    Assert.AreEqual("10000", vm.ExposureUsText, "缺失时界面显示默认曝光但不写入模板");
                    Assert.AreEqual("0", vm.GainDbText);

                    vm.CameraNo = "CamX";
                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.IsFalse(node.Parameters.ContainsKey("mExposureUs"), "未改动且原节点缺失时不得写入 mExposureUs");
                    Assert.IsFalse(node.Parameters.ContainsKey("mGainDb"), "未改动且原节点缺失时不得写入 mGainDb");
                    Assert.AreEqual("CamX", (string)node.Parameters["mCameraNo"]);
                    Assert.AreEqual("指定图像", (string)node.Parameters["mImageSource"]);
                    Assert.AreEqual(true, (bool)node.Parameters["mForRead"]);
                    Assert.AreEqual("数据链接", (string)node.Parameters["mLikeDistCal"]);
                }

                using (var second = OpenSession(node, factory, false, out editor))
                {
                    var vm = (CameraOperatorEditorViewModel)editor;
                    vm.ExposureUsText = "5000";
                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(second.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.AreEqual(5000.0, (double)node.Parameters["mExposureUs"]);
                    Assert.IsFalse(node.Parameters.ContainsKey("mGainDb"), "仍未触碰的增益键不得写入");
                }
            });
        }

        [TestMethod]
        public void CameraEditor_Validation_BlocksCommit_FocusesFirstError_AndSupportsInjectedPickers()
        {
            StudioStaHelper.Run(() =>
            {
                var imagePickRequests = new List<string>();
                var folderPickRequests = new List<string>();
                const string pickedImage = @"images\picked.png";
                const string pickedFolder = @"images\folder";
                var factory = new CameraOperatorEditorFactory(
                    current =>
                    {
                        imagePickRequests.Add(current ?? string.Empty);
                        return pickedImage;
                    },
                    current =>
                    {
                        folderPickRequests.Add(current ?? string.Empty);
                        return pickedFolder;
                    });

                var node = CameraNode("n_0001", "图像采集0", ValidCameraParameters());
                var baseline = (JObject)node.Parameters.DeepClone();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, false, out editor))
                {
                    var vm = (CameraOperatorEditorViewModel)editor;

                    Assert.IsTrue(vm.PickImageFileCommand.CanExecute(null), "指定图像模式下图像选择命令应可用");
                    Assert.IsFalse(vm.PickFolderCommand.CanExecute(null), "指定图像模式下目录选择命令应禁用");
                    vm.PickImageFileCommand.Execute(null);
                    Assert.AreEqual(pickedImage, vm.ImagePath);
                    Assert.AreEqual(1, imagePickRequests.Count);
                    Assert.AreEqual("images/sample.bmp", imagePickRequests[0]);

                    vm.ImageSource = "文件目录";
                    Assert.IsTrue(vm.IsFilePathEditable);
                    Assert.IsFalse(vm.IsImagePathEditable);
                    Assert.IsTrue(vm.PickFolderCommand.CanExecute(null));
                    Assert.IsFalse(vm.PickImageFileCommand.CanExecute(null));
                    vm.PickFolderCommand.Execute(null);
                    Assert.AreEqual(pickedFolder, vm.FilePath);
                    Assert.AreEqual(1, folderPickRequests.Count);
                    Assert.AreEqual(string.Empty, folderPickRequests[0]);

                    vm.ImageSource = "指定图像";
                    vm.ImagePath = "   ";
                    vm.IndexText = "-1";
                    vm.ScreenText = "abc";
                    OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsFalse(summary.IsValid);
                    Assert.AreEqual("mImagePath", summary.FirstError.FieldKey, "首错必须为基本页图像路径");
                    Assert.AreEqual("basic", summary.FirstError.TabKey);
                    Assert.AreEqual("CAMERA_IMAGE_PATH_REQUIRED", summary.FirstError.ErrorCode);
                    Assert.IsTrue(HasIssue(summary, "index", "device", "CAMERA_INDEX_INVALID"));
                    Assert.IsTrue(HasIssue(summary, "mScreen", "device", "CAMERA_SCREEN_INVALID"));

                    OperatorEditorValidationSummary commitValidation;
                    Assert.IsFalse(session.TryCommitToTarget(node, out commitValidation), "非法输入必须阻止提交");
                    Assert.AreEqual("mImagePath", commitValidation.FirstError.FieldKey);
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "非法输入原节点零改动");

                    Assert.IsTrue(vm.TryFocusField("basic", "mImagePath"), "基本页图像路径字段应可聚焦");
                    Assert.IsTrue(vm.TryFocusField("device", "index"), "设备页索引字段应可聚焦");

                    vm.ImagePath = "images/bad|name.png";
                    vm.IndexText = "0";
                    vm.ScreenText = "0";
                    OperatorEditorValidationSummary pathSummary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsFalse(pathSummary.IsValid);
                    Assert.AreEqual("mImagePath", pathSummary.FirstError.FieldKey);
                    Assert.AreEqual("CAMERA_IMAGE_PATH_INVALID", pathSummary.FirstError.ErrorCode);

                    vm.ImagePath = "images/sample.bmp";
                    vm.ExposureUsText = "0";
                    OperatorEditorValidationSummary exposureSummary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsFalse(exposureSummary.IsValid);
                    Assert.AreEqual("mExposureUs", exposureSummary.FirstError.FieldKey);
                    Assert.AreEqual("device", exposureSummary.FirstError.TabKey);
                    Assert.AreEqual("CAMERA_EXPOSURE_INVALID", exposureSummary.FirstError.ErrorCode);

                    vm.ExposureUsText = "9000";
                    vm.GainDbText = "-1";
                    OperatorEditorValidationSummary gainSummary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.AreEqual("mGainDb", gainSummary.FirstError.FieldKey);
                    Assert.AreEqual("CAMERA_GAIN_INVALID", gainSummary.FirstError.ErrorCode);

                    vm.GainDbText = "0";
                    vm.DistCalMode = ParameterValueMode.Link;
                    vm.DistCalLinkExpression = "bad-link";
                    OperatorEditorValidationSummary linkSummary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.AreEqual("mLikeDistCal", linkSummary.FirstError.FieldKey);
                    Assert.AreEqual("CAMERA_DIST_CAL_LINK_INVALID", linkSummary.FirstError.ErrorCode);

                    vm.DistCalLinkExpression = "@n_0003:Calib";
                    OperatorEditorValidationSummary ok = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(ok.IsValid, DescribeIssues(ok));
                    Assert.IsTrue(session.TryCommitToTarget(node, out commitValidation), DescribeIssues(commitValidation));
                    Assert.AreEqual("images/sample.bmp", (string)node.Parameters["mImagePath"]);
                    Assert.AreEqual(9000.0, (double)node.Parameters["mExposureUs"]);
                    Assert.AreEqual(0.0, (double)node.Parameters["mGainDb"]);
                }

                // 只读保护：命令禁用且会话拒绝提交
                var readOnlyNode = CameraNode("n_0002", "图像采集1", ValidCameraParameters());
                var readOnlyBaseline = (JObject)readOnlyNode.Parameters.DeepClone();
                using (var readOnlySession = OpenSession(readOnlyNode, factory, true, out editor))
                {
                    var vm = (CameraOperatorEditorViewModel)editor;
                    Assert.IsTrue(vm.IsReadOnly);
                    Assert.IsFalse(vm.IsEditable);
                    Assert.IsFalse(vm.IsImagePathEditable);
                    Assert.IsFalse(vm.PickImageFileCommand.CanExecute(null));
                    OperatorEditorValidationSummary rejected;
                    Assert.IsFalse(readOnlySession.TryCommitToTarget(readOnlyNode, out rejected));
                    Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", rejected.FirstError.ErrorCode);
                    Assert.IsTrue(JToken.DeepEquals(readOnlyBaseline, readOnlyNode.Parameters));
                }
            });
        }

        [TestMethod]
        public void CameraEditor_CancelOrDiscard_LeavesOriginalNodeUntouched()
        {
            StudioStaHelper.Run(() =>
            {
                var node = CameraNode("n_0001", "图像采集0", ValidCameraParameters());
                var baseline = (JObject)node.Parameters.DeepClone();
                var factory = new CameraOperatorEditorFactory();
                var registry = new OperatorEditorFactoryRegistry();
                registry.Register(factory);
                var promptCalls = new List<string>();
                bool allowDiscard = false;
                using (var coordinator = new OperatorEditorCoordinator(
                    registry,
                    null,
                    null,
                    name =>
                    {
                        promptCalls.Add(name ?? string.Empty);
                        return allowDiscard;
                    }))
                {
                    OperatorEditorSession session = AwaitBounded(coordinator.OpenAsync(FlowName, node), 10000, "打开 Camera 编辑器会话");
                    Assert.IsNotNull(session);
                    var vm = (CameraOperatorEditorViewModel)session.Editor;
                    Assert.IsFalse(session.IsDirty);
                    vm.CameraNo = "ChangedCam";
                    Assert.IsTrue(session.IsDirty, "编辑草稿后会话标脏");
                    Assert.AreEqual("Cam0", (string)node.Parameters["mCameraNo"], "未提交前原节点零改动");

                    bool refused = AwaitBounded(coordinator.CloseAsync(), 10000, "拒绝放弃草稿关闭");
                    Assert.IsFalse(refused);
                    Assert.AreEqual(1, promptCalls.Count);
                    Assert.AreEqual("图像采集0", promptCalls[0]);
                    Assert.IsTrue(coordinator.HasActiveSession);
                    Assert.AreSame(session, coordinator.ActiveSession);
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters));

                    allowDiscard = true;
                    bool closed = AwaitBounded(coordinator.CloseAsync(), 10000, "确认放弃草稿关闭");
                    Assert.IsTrue(closed);
                    Assert.AreEqual(2, promptCalls.Count);
                    Assert.IsFalse(coordinator.HasActiveSession);
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "取消/丢弃必须零脏写");
                }

                // 直接会话丢弃同样零脏写
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, false, out editor))
                {
                    var vm = (CameraOperatorEditorViewModel)editor;
                    vm.ImagePath = "images/other.bmp";
                    Assert.IsTrue(session.IsDirty);
                    session.Discard();
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters));
                }
            });
        }

        [TestMethod]
        public void CreateRoiEditor_SixShapes_RoundTrip_AndDualModeCentreOverride()
        {
            StudioStaHelper.Run(() =>
            {
                var factory = new CreateRoiOperatorEditorFactory();
                for (int roiType = 0; roiType <= 5; roiType++)
                {
                    var node = CreateRoiNode("n_0002", "创建区域0", BuildAllShapeRoiParameters());
                    var originalOthers = SnapshotOtherShapes(node.Parameters, roiType);
                    var legacyCustom = (JObject)node.Parameters["mLegacyCustom"].DeepClone();
                    var circleExtra = (JObject)((JObject)node.Parameters["mIntCircle"]).DeepClone();

                    IStudioOperatorEditor editor;
                    using (var session = OpenSession(node, factory, false, out editor))
                    {
                        var vm = (CreateRoiOperatorEditorViewModel)editor;
                        Assert.AreEqual(2, vm.Tabs.Count, "CreateROI 编辑器必须提供 2 个页签");
                        Assert.AreEqual("basic", vm.Tabs[0].TabKey);
                        Assert.AreEqual("geometry", vm.Tabs[1].TabKey);

                        vm.SelectedRoiType = roiType;
                        Assert.AreEqual(roiType, vm.SelectedRoiType);
                        Assert.IsNotNull(vm.SelectedRoiTypeOption);
                        Assert.AreEqual(roiType, vm.SelectedRoiTypeOption.RoiType);
                        EditShapeFields(vm, roiType);

                        OperatorEditorValidationSummary validation;
                        Assert.IsTrue(session.TryCommitToTarget(node, out validation),
                            "形状 " + roiType + " 提交失败：" + DescribeIssues(validation));
                        Assert.IsTrue(validation.IsValid);

                        Assert.AreEqual(roiType, (int)node.Parameters["mROIType"]);
                        AssertShapeGeometry(node.Parameters, roiType);
                        if (roiType != 1)
                        {
                            Assert.IsTrue(JToken.DeepEquals(circleExtra, node.Parameters["mIntCircle"]),
                                "非当前形状的几何对象必须原位保留");
                        }
                        else
                        {
                            Assert.AreEqual(true, (bool)((JObject)node.Parameters["mIntCircle"])["Status"], "几何对象内附加键必须原位保留");
                            Assert.AreEqual("green", (string)((JObject)node.Parameters["mIntCircle"])["Color"], "几何对象内附加键必须原位保留");
                        }

                        for (int other = 0; other <= 5; other++)
                        {
                            if (other == roiType)
                            {
                                continue;
                            }

                            Assert.IsTrue(JToken.DeepEquals(originalOthers[other], node.Parameters[ShapeObjectKey(other)]),
                                "未选中的形状对象 " + ShapeObjectKey(other) + " 必须保持原样");
                        }

                        Assert.IsTrue(JToken.DeepEquals(legacyCustom, node.Parameters["mLegacyCustom"]), "未知历史键必须原位保留");
                    }

                    using (var reopened = OpenSession(node, factory, false, out editor))
                    {
                        var vm = (CreateRoiOperatorEditorViewModel)editor;
                        Assert.AreEqual(roiType, vm.SelectedRoiType, "重开编辑器必须读回 mROIType");
                        AssertShapeFields(vm, roiType);
                    }
                }

                // mCentreX / mCentreY 双态：链接 ↔ 直接值往返
                var centreNode = CreateRoiNode("n_0002", "创建区域0", ValidCircleRoiParameters());
                centreNode.Parameters["mCentreX"] = "@n_0001:CenterX";
                centreNode.Parameters["mCentreY"] = "320.5";
                IStudioOperatorEditor centreEditor;
                using (var session = OpenSession(centreNode, factory, false, out centreEditor))
                {
                    var vm = (CreateRoiOperatorEditorViewModel)centreEditor;
                    Assert.AreEqual(ParameterValueMode.Link, vm.CentreXMode);
                    Assert.AreEqual("@n_0001:CenterX", vm.CentreXLinkExpression);
                    Assert.AreEqual(string.Empty, vm.CentreXLiteralText);
                    Assert.AreEqual(ParameterValueMode.Literal, vm.CentreYMode);
                    Assert.AreEqual("320.5", vm.CentreYLiteralText);
                    Assert.AreEqual(string.Empty, vm.CentreYLinkExpression);

                    vm.CircleRadiusText = "41";
                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(centreNode, out validation), DescribeIssues(validation));
                    Assert.AreEqual("@n_0001:CenterX", (string)centreNode.Parameters["mCentreX"]);
                    Assert.AreEqual("320.5", (string)centreNode.Parameters["mCentreY"]);
                    Assert.AreEqual(41.0, ((JObject)centreNode.Parameters["mIntCircle"])["Radius"]);
                }

                using (var session = OpenSession(centreNode, factory, false, out centreEditor))
                {
                    var vm = (CreateRoiOperatorEditorViewModel)centreEditor;
                    vm.CentreXMode = ParameterValueMode.Literal;
                    vm.CentreXLiteralText = "111.5";
                    vm.CentreYLiteralText = string.Empty;
                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(centreNode, out validation), DescribeIssues(validation));
                    Assert.AreEqual("111.5", (string)centreNode.Parameters["mCentreX"], "直接值模式应写回数值文本");
                    Assert.AreEqual("数据链接", (string)centreNode.Parameters["mCentreY"], "清空动态中心应回落占位值");

                    vm.CentreXMode = ParameterValueMode.Link;
                    vm.CentreXLinkExpression = "bad-link";
                    OperatorEditorValidationSummary invalid = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsFalse(invalid.IsValid);
                    Assert.AreEqual("mCentreX", invalid.FirstError.FieldKey);
                    Assert.AreEqual("basic", invalid.FirstError.TabKey);
                    Assert.AreEqual("CREATE_ROI_CENTRE_X_INVALID", invalid.FirstError.ErrorCode);

                    vm.CentreXLiteralText = "no-number";
                    vm.CentreXMode = ParameterValueMode.Literal;
                    OperatorEditorValidationSummary invalidLiteral = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsFalse(invalidLiteral.IsValid);
                    Assert.AreEqual("mCentreX", invalidLiteral.FirstError.FieldKey);
                }
            });
        }

        [TestMethod]
        public void CreateRoiEditor_Validation_BlocksCommit_AndFocusesFirstError()
        {
            StudioStaHelper.Run(() =>
            {
                var factory = new CreateRoiOperatorEditorFactory();
                var node = CreateRoiNode("n_0002", "创建区域0", ValidCircleRoiParameters());
                node.Parameters["mImages"] = string.Empty;
                ((JObject)node.Parameters["mIntCircle"])["Radius"] = 0.0;
                var baseline = (JObject)node.Parameters.DeepClone();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, false, out editor))
                {
                    var vm = (CreateRoiOperatorEditorViewModel)editor;
                    OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsFalse(summary.IsValid);
                    Assert.AreEqual("mImages", summary.FirstError.FieldKey, "首错必须为基本页输入图像链接");
                    Assert.AreEqual("basic", summary.FirstError.TabKey);
                    Assert.AreEqual("CREATE_ROI_IMAGE_REQUIRED", summary.FirstError.ErrorCode);
                    Assert.IsTrue(HasIssue(summary, "mIntCircle.Radius", "geometry", "CREATE_ROI_CIRCLE_RADIUS_INVALID"));

                    OperatorEditorValidationSummary commit;
                    Assert.IsFalse(session.TryCommitToTarget(node, out commit));
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "非法输入原节点零改动");
                    Assert.IsTrue(vm.TryFocusField("basic", "mImages"), "基本页输入图像字段应可聚焦");
                    Assert.IsTrue(vm.TryFocusField("geometry", "mIntCircle.Radius"), "几何页半径字段应可聚焦");

                    var geometryView = vm.Tabs[1].Content as FrameworkElement;
                    Assert.IsNotNull(geometryView);
                    ParameterFieldRow radiusRow = ParameterFieldRow.FindByFieldKey(geometryView, "mIntCircle.Radius");
                    Assert.IsNotNull(radiusRow);
                    Assert.IsTrue(radiusRow.HasError, "校验失败后半径行必须显示错误态");
                    StringAssert.Contains(radiusRow.ValidationMessage, "半径");

                    var basicView = vm.Tabs[0].Content as FrameworkElement;
                    ParameterFieldRow imageRow = ParameterFieldRow.FindByFieldKey(basicView, "mImages");
                    Assert.IsNotNull(imageRow);
                    Assert.IsTrue(imageRow.HasError);
                    StringAssert.Contains(imageRow.ValidationMessage, "输入图像");

                    // 非法图像链接与非法位置修正链接
                    vm.ImageMode = ParameterValueMode.Link;
                    vm.ImageLinkExpression = "$ImageVar";
                    vm.CoordMode = ParameterValueMode.Link;
                    vm.CoordLinkExpression = "not-a-link";
                    OperatorEditorValidationSummary linkSummary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(HasIssue(linkSummary, "mImages", "basic", "CREATE_ROI_IMAGE_LINK_INVALID"));
                    Assert.IsTrue(HasIssue(linkSummary, "mCoordName", "basic", "CREATE_ROI_COORD_LINK_INVALID"));

                    vm.ImageLinkExpression = "@n_0001:Image";
                    vm.CoordLinkExpression = "@n_0003:Coord";
                    vm.CircleCenterXText = "100";
                    vm.CircleCenterYText = "100";
                    vm.CircleRadiusText = "40";
                    OperatorEditorValidationSummary valid = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(valid.IsValid, DescribeIssues(valid));
                    Assert.IsFalse(radiusRow.HasError, "修正后错误态应清除");
                    Assert.IsFalse(imageRow.HasError, "修正后错误态应清除");
                }

                // 6 种形状几何非法校验（每形状一个代表用例）
                AssertGeometryValidation(factory, 0, vm => vm.Rect2Length1Text = "0", "mIntRect2.Length1", "CREATE_ROI_RECT2_LENGTH_INVALID");
                AssertGeometryValidation(factory, 0, vm => vm.Rect2PhiText = "abc", "mIntRect2.Phi", "CREATE_ROI_RECT2_PHI_INVALID");
                AssertGeometryValidation(factory, 1, vm => vm.CircleRadiusText = "-5", "mIntCircle.Radius", "CREATE_ROI_CIRCLE_RADIUS_INVALID");
                AssertGeometryValidation(factory, 2, vm => vm.Rect1Row2Text = "10", "mIntRect1.Row2", "CREATE_ROI_RECT1_RANGE_INVALID");
                AssertGeometryValidation(factory, 2, vm => vm.Rect1Col2Text = "20", "mIntRect1.Col2", "CREATE_ROI_RECT1_RANGE_INVALID");
                AssertGeometryValidation(factory, 3, vm => vm.AnnulusOuterRadiusText = "10", "mIntAnnulus.OuterRadius", "CREATE_ROI_ANNULUS_RADIUS_INVALID");
                AssertGeometryValidation(factory, 3, vm => vm.AnnulusInnerRadiusText = "-1", "mIntAnnulus.InnerRadius", "CREATE_ROI_ANNULUS_RADIUS_INVALID");
                AssertGeometryValidation(factory, 4, vm =>
                {
                    vm.LineEndRowText = "10";
                    vm.LineEndColText = "20";
                }, "mIntLine.EndRow", "CREATE_ROI_LINE_DEGENERATE");
                AssertGeometryValidation(factory, 5, vm => vm.PointRowText = "abc", "mIntPoint.Row", "CREATE_ROI_POINT_COORD_INVALID");

                // 不支持的 ROI 类型 loaded from legacy
                var unsupported = CreateRoiNode("n_0002", "创建区域0", ValidCircleRoiParameters());
                unsupported.Parameters["mROIType"] = 9;
                var unsupportedBaseline = (JObject)unsupported.Parameters.DeepClone();
                using (var session = OpenSession(unsupported, factory, false, out editor))
                {
                    var vm = (CreateRoiOperatorEditorViewModel)editor;
                    Assert.AreEqual(9, vm.SelectedRoiType);
                    Assert.IsNull(vm.SelectedRoiTypeOption);
                    OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsFalse(summary.IsValid);
                    OperatorEditorValidationSummary commit;
                    Assert.IsFalse(session.TryCommitToTarget(unsupported, out commit));
                    Assert.AreEqual("mROIType", commit.FirstError.FieldKey);
                    Assert.AreEqual("CREATE_ROI_TYPE_UNSUPPORTED", commit.FirstError.ErrorCode);
                    Assert.IsTrue(JToken.DeepEquals(unsupportedBaseline, unsupported.Parameters));
                }
            });
        }

        [TestMethod, Timeout(120000)]
        public void CreateRoiEditor_SixShapes_RealTrial_Succeeds_WithExpectedCrop()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("b2a-roi-trial");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 200, 80.0);
                StudioStaHelper.Run(() =>
                {
                    foreach (TrialCase trialCase in BuildTrialCases())
                    {
                        RunShapeTrial(workDirectory, trialCase);
                    }
                });
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(120000)]
        public void CreateRoiKernel_HandlerRejectsInvalidNewShapeGeometry()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("b2a-roi-invalid-trial");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 200, 80.0);
                RunInvalidTrial(workDirectory, parameters =>
                {
                    parameters["mROIType"] = 2;
                    parameters["mIntRect1"] = new JObject { ["Row1"] = 50.0, ["Col1"] = 10.0, ["Row2"] = 50.0, ["Col2"] = 60.0 };
                }, "轴对齐矩形 ROI 配置无效");
                RunInvalidTrial(workDirectory, parameters =>
                {
                    parameters["mROIType"] = 3;
                    parameters["mIntAnnulus"] = new JObject { ["CenterX"] = 100.0, ["CenterY"] = 100.0, ["InnerRadius"] = 20.0, ["OuterRadius"] = 20.0 };
                }, "圆环 ROI 配置无效");
                RunInvalidTrial(workDirectory, parameters =>
                {
                    parameters["mROIType"] = 4;
                    parameters["mIntLine"] = new JObject { ["StartRow"] = 10.0, ["StartCol"] = 10.0, ["EndRow"] = 10.0, ["EndCol"] = 10.0 };
                }, "线段 ROI 配置无效");
                RunInvalidTrial(workDirectory, parameters =>
                {
                    parameters["mROIType"] = 9;
                }, "不支持的 ROI 类型：9");
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void CreateRoiEditor_CanvasBidirectionalSync_AndCancelZeroWrite()
        {
            StudioStaHelper.Run(() =>
            {
                var pushed = new List<RoiShape>();
                var factory = new CreateRoiOperatorEditorFactory(shape => pushed.Add(shape));
                var node = CreateRoiNode("n_0002", "创建区域0", ValidCircleRoiParameters());
                var baseline = (JObject)node.Parameters.DeepClone();
                IStudioOperatorEditor editor;

                using (var session = OpenSession(node, factory, false, out editor))
                {
                    var vm = (CreateRoiOperatorEditorViewModel)editor;
                    vm.CircleRadiusText = "55";
                    Assert.AreEqual(1, pushed.Count, "编辑有效几何必须推送一次草稿形状");
                    var pushedCircle = pushed[0] as CircleRoiShape;
                    Assert.IsNotNull(pushedCircle);
                    Assert.AreEqual("创建区域0", pushedCircle.Id);
                    Assert.AreEqual(100.0, pushedCircle.CenterColumnPx);
                    Assert.AreEqual(100.0, pushedCircle.CenterRowPx);
                    Assert.AreEqual(55.0, pushedCircle.RadiusPx);
                    StringAssert.StartsWith(vm.CanvasSyncText, "已推送当前编辑");
                    Assert.IsTrue(session.IsDirty);
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "未提交前原节点零改动");

                    vm.CircleRadiusText = "abc";
                    Assert.AreEqual(1, pushed.Count, "非法几何不得推送画布");
                    int countBeforeCanvas = pushed.Count;

                    vm.ApplyRoiFromCanvas(new CircleRoiShape("canvas", 12, 34, 56));
                    Assert.AreEqual(1, vm.SelectedRoiType);
                    Assert.AreEqual("34", vm.CircleCenterXText);
                    Assert.AreEqual("12", vm.CircleCenterYText);
                    Assert.AreEqual("56", vm.CircleRadiusText);
                    Assert.AreEqual(countBeforeCanvas, pushed.Count, "画布回填不得再次向画布回推");
                    StringAssert.StartsWith(vm.CanvasSyncText, "已从画布同步");
                    JObject draftCircle = (JObject)session.DraftNode.Parameters["mIntCircle"];
                    Assert.AreEqual(34.0, (double)draftCircle["CenterX"]);
                    Assert.AreEqual(12.0, (double)draftCircle["CenterY"]);
                    Assert.AreEqual(56.0, (double)draftCircle["Radius"]);

                    vm.ApplyRoiFromCanvas(new Rectangle2RoiShape("canvas", 20, 30, 0.25, 10, 5));
                    Assert.AreEqual(0, vm.SelectedRoiType);
                    Assert.AreEqual("30", vm.Rect2CenterXText);
                    Assert.AreEqual("20", vm.Rect2CenterYText);
                    Assert.AreEqual("0.25", vm.Rect2PhiText);
                    Assert.AreEqual("10", vm.Rect2Length1Text);
                    Assert.AreEqual("5", vm.Rect2Length2Text);

                    vm.ApplyRoiFromCanvas(new Rectangle1RoiShape("canvas", 1, 2, 3, 4));
                    Assert.AreEqual(2, vm.SelectedRoiType);
                    Assert.AreEqual("1", vm.Rect1Row1Text);
                    Assert.AreEqual("2", vm.Rect1Col1Text);
                    Assert.AreEqual("3", vm.Rect1Row2Text);
                    Assert.AreEqual("4", vm.Rect1Col2Text);

                    vm.ApplyRoiFromCanvas(new AnnulusRoiShape("canvas", 50, 60, 5, 15));
                    Assert.AreEqual(3, vm.SelectedRoiType);
                    Assert.AreEqual("60", vm.AnnulusCenterXText);
                    Assert.AreEqual("50", vm.AnnulusCenterYText);
                    Assert.AreEqual("5", vm.AnnulusInnerRadiusText);
                    Assert.AreEqual("15", vm.AnnulusOuterRadiusText);

                    vm.ApplyRoiFromCanvas(new LineRoiShape("canvas", 1, 2, 3, 4));
                    Assert.AreEqual(4, vm.SelectedRoiType);
                    Assert.AreEqual("1", vm.LineStartRowText);
                    Assert.AreEqual("2", vm.LineStartColText);
                    Assert.AreEqual("3", vm.LineEndRowText);
                    Assert.AreEqual("4", vm.LineEndColText);

                    vm.ApplyRoiFromCanvas(new PointRoiShape("canvas", 7, 8));
                    Assert.AreEqual(5, vm.SelectedRoiType);
                    Assert.AreEqual("7", vm.PointRowText);
                    Assert.AreEqual("8", vm.PointColText);
                    Assert.AreEqual(countBeforeCanvas, pushed.Count, "所有画布回填均不得触发向外推送");
                    Assert.IsTrue(session.IsDirty);
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "画布回填只改草稿，原节点零改动");

                    session.Discard();
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "丢弃会话后原节点零脏写");
                }

                // 画布回填后确认提交：mROIType 与对应几何对象原子写回原节点
                using (var session = OpenSession(node, factory, false, out editor))
                {
                    var vm = (CreateRoiOperatorEditorViewModel)editor;
                    vm.ApplyRoiFromCanvas(new AnnulusRoiShape("canvas", 60, 70, 8, 24));
                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.AreEqual(3, (int)node.Parameters["mROIType"]);
                    JObject annulus = (JObject)node.Parameters["mIntAnnulus"];
                    Assert.AreEqual(70.0, (double)annulus["CenterX"]);
                    Assert.AreEqual(60.0, (double)annulus["CenterY"]);
                    Assert.AreEqual(8.0, (double)annulus["InnerRadius"]);
                    Assert.AreEqual(24.0, (double)annulus["OuterRadius"]);
                    Assert.AreEqual("keep", (string)node.Parameters["mLegacyFlag"]);
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void Editors_OffscreenViews_HaveTwoTabs_AndExposeBoundControls()
        {
            StudioStaHelper.Run(() =>
            {
                IStudioOperatorEditor editor;

                // ---------- Camera 视图 ----------
                var cameraParams = ValidCameraParameters();
                cameraParams["mExposureUs"] = 12000.0;
                var cameraNode = CameraNode("n_0001", "图像采集0", cameraParams);
                using (var session = OpenSession(cameraNode, new CameraOperatorEditorFactory(), false, out editor))
                {
                    var vm = (CameraOperatorEditorViewModel)editor;
                    Assert.AreEqual("设备与标定", vm.Tabs[1].Title);
                    FrameworkElement basicView = vm.Tabs[0].Content as FrameworkElement;
                    FrameworkElement deviceView = vm.Tabs[1].Content as FrameworkElement;
                    Assert.IsNotNull(basicView);
                    Assert.IsNotNull(deviceView);

                    Window window = B20VisualTestSurface.ShowOffscreen(basicView, 640, 480);
                    try
                    {
                        ParameterFieldRow sourceRow = ParameterFieldRow.FindByFieldKey(basicView, "mImageSource");
                        ParameterFieldRow imageRow = ParameterFieldRow.FindByFieldKey(basicView, "mImagePath");
                        ParameterFieldRow folderRow = ParameterFieldRow.FindByFieldKey(basicView, "mFilePath");
                        ParameterFieldRow forReadRow = ParameterFieldRow.FindByFieldKey(basicView, "mForRead");
                        Assert.IsNotNull(sourceRow);
                        Assert.IsNotNull(imageRow);
                        Assert.IsNotNull(folderRow);
                        Assert.IsNotNull(forReadRow);
                        B20VisualTestSurface.AssertWithinBounds(sourceRow, basicView, "Camera 图像来源行");
                        B20VisualTestSurface.AssertWithinBounds(imageRow, basicView, "Camera 图像路径行");
                        B20VisualTestSurface.AssertWithinBounds(folderRow, basicView, "Camera 文件目录行");
                        B20VisualTestSurface.AssertWithinBounds(forReadRow, basicView, "Camera 目录循环读取行");
                        var sourceCombo = sourceRow.Content as ComboBox;
                        Assert.IsNotNull(sourceCombo);
                        Assert.AreEqual("指定图像", sourceCombo.SelectedItem);
                        var imageBox = imageRow.Content as Grid;
                        Assert.IsNotNull(imageBox);
                        Assert.IsNotNull(B20VisualTestSurface.FindDescendant<TextBox>(imageBox));
                        Assert.AreEqual("images/sample.bmp", B20VisualTestSurface.FindDescendant<TextBox>(imageBox).Text);
                        B20VisualTestSurface.CaptureToPng(window, 640, 480, "B2a-Camera-Basic.png", 1000);
                    }
                    finally
                    {
                        window.Close();
                    }

                    window = B20VisualTestSurface.ShowOffscreen(deviceView, 640, 720);
                    try
                    {
                        ParameterFieldRow cameraNoRow = ParameterFieldRow.FindByFieldKey(deviceView, "mCameraNo");
                        ParameterFieldRow indexRow = ParameterFieldRow.FindByFieldKey(deviceView, "index");
                        ParameterFieldRow screenRow = ParameterFieldRow.FindByFieldKey(deviceView, "mScreen");
                        ParameterFieldRow exposureRow = ParameterFieldRow.FindByFieldKey(deviceView, "mExposureUs");
                        ParameterFieldRow distRow = ParameterFieldRow.FindByFieldKey(deviceView, "mLikeDistCal");
                        ParameterFieldRow measRow = ParameterFieldRow.FindByFieldKey(deviceView, "mLikeMeasCal");
                        Assert.IsNotNull(cameraNoRow);
                        Assert.IsNotNull(indexRow);
                        Assert.IsNotNull(screenRow);
                        Assert.IsNotNull(exposureRow);
                        Assert.IsNotNull(distRow);
                        Assert.IsNotNull(measRow);
                        B20VisualTestSurface.AssertWithinBounds(cameraNoRow, deviceView, "Camera 相机编号行");
                        B20VisualTestSurface.AssertWithinBounds(indexRow, deviceView, "Camera 相机索引行");
                        B20VisualTestSurface.AssertWithinBounds(screenRow, deviceView, "Camera 显示槽位行");
                        B20VisualTestSurface.AssertWithinBounds(exposureRow, deviceView, "Camera 曝光时间行");
                        B20VisualTestSurface.AssertWithinBounds(distRow, deviceView, "Camera 畸变标定链接行");
                        B20VisualTestSurface.AssertWithinBounds(measRow, deviceView, "Camera 测量标定链接行");
                        var exposureBox = exposureRow.Content as TextBox;
                        Assert.IsNotNull(exposureBox);
                        Assert.AreEqual("12000", exposureBox.Text);
                        var distEditor = distRow.Content as ParameterValueEditorControl;
                        Assert.IsNotNull(distEditor);
                        Assert.AreEqual(ParameterValueMode.Literal, distEditor.Mode);
                        B20VisualTestSurface.CaptureToPng(window, 640, 720, "B2a-Camera-Device.png", 1000);
                    }
                    finally
                    {
                        window.Close();
                    }
                }

                // ---------- CreateROI 视图 ----------
                var roiParams = ValidCircleRoiParameters();
                roiParams["mCentreX"] = "@n_0001:CenterX";
                roiParams["mCentreY"] = "320.5";
                var roiNode = CreateRoiNode("n_0002", "创建区域0", roiParams);
                using (var session = OpenSession(roiNode, new CreateRoiOperatorEditorFactory(), false, out editor))
                {
                    var vm = (CreateRoiOperatorEditorViewModel)editor;
                    FrameworkElement basicView = vm.Tabs[0].Content as FrameworkElement;
                    FrameworkElement geometryView = vm.Tabs[1].Content as FrameworkElement;
                    Assert.IsNotNull(basicView);
                    Assert.IsNotNull(geometryView);

                    Window window = B20VisualTestSurface.ShowOffscreen(basicView, 640, 600);
                    try
                    {
                        ParameterFieldRow imageRow = ParameterFieldRow.FindByFieldKey(basicView, "mImages");
                        ParameterFieldRow roiTypeRow = ParameterFieldRow.FindByFieldKey(basicView, "mROIType");
                        ParameterFieldRow centreXRow = ParameterFieldRow.FindByFieldKey(basicView, "mCentreX");
                        ParameterFieldRow centreYRow = ParameterFieldRow.FindByFieldKey(basicView, "mCentreY");
                        Assert.IsNotNull(imageRow);
                        Assert.IsNotNull(roiTypeRow);
                        Assert.IsNotNull(centreXRow);
                        Assert.IsNotNull(centreYRow);
                        B20VisualTestSurface.AssertWithinBounds(imageRow, basicView, "CreateROI 输入图像行");
                        B20VisualTestSurface.AssertWithinBounds(roiTypeRow, basicView, "CreateROI ROI 形状行");
                        B20VisualTestSurface.AssertWithinBounds(centreXRow, basicView, "CreateROI 动态中心 X 行");
                        B20VisualTestSurface.AssertWithinBounds(centreYRow, basicView, "CreateROI 动态中心 Y 行");

                        var centreXEditor = centreXRow.Content as ParameterValueEditorControl;
                        var centreYEditor = centreYRow.Content as ParameterValueEditorControl;
                        Assert.IsNotNull(centreXEditor);
                        Assert.IsNotNull(centreYEditor);
                        Assert.AreEqual(ParameterValueMode.Link, centreXEditor.Mode, "mCentreX 链接值必须加载为链接模式");
                        Assert.AreEqual("@n_0001:CenterX", centreXEditor.LinkExpression);
                        Assert.AreEqual(ParameterValueMode.Literal, centreYEditor.Mode, "mCentreY 数值必须加载为直接值模式");
                        Assert.AreEqual("320.5", centreYEditor.LiteralText);

                        var roiTypeCombo = roiTypeRow.Content as ComboBox;
                        Assert.IsNotNull(roiTypeCombo);
                        Assert.AreEqual("圆 (Circle)", (roiTypeCombo.SelectedItem as RoiTypeOption).DisplayName);
                        B20VisualTestSurface.CaptureToPng(window, 640, 600, "B2a-CreateRoi-Basic.png", 1000);
                    }
                    finally
                    {
                        window.Close();
                    }

                    window = B20VisualTestSurface.ShowOffscreen(geometryView, 640, 560);
                    try
                    {
                        ParameterFieldRow cxRow = ParameterFieldRow.FindByFieldKey(geometryView, "mIntCircle.CenterX");
                        ParameterFieldRow cyRow = ParameterFieldRow.FindByFieldKey(geometryView, "mIntCircle.CenterY");
                        ParameterFieldRow radiusRow = ParameterFieldRow.FindByFieldKey(geometryView, "mIntCircle.Radius");
                        Assert.IsNotNull(cxRow);
                        Assert.IsNotNull(cyRow);
                        Assert.IsNotNull(radiusRow);
                        Assert.IsTrue(radiusRow.IsVisible, "当前圆形状的半径行必须可见");
                        B20VisualTestSurface.AssertWithinBounds(radiusRow, geometryView, "CreateROI 圆的半径行");
                        var radiusBox = radiusRow.Content as TextBox;
                        Assert.IsNotNull(radiusBox);
                        Assert.AreEqual("40", radiusBox.Text);
                        B20VisualTestSurface.CaptureToPng(window, 640, 560, "B2a-CreateRoi-Geometry.png", 1000);
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            });
        }

        private static void AssertGeometryValidation(
            CreateRoiOperatorEditorFactory factory,
            int roiType,
            Action<CreateRoiOperatorEditorViewModel> makeInvalid,
            string expectedFieldKey,
            string expectedErrorCode)
        {
            var node = CreateRoiNode("n_0002", "创建区域0", ValidCircleRoiParameters());
            var baseline = (JObject)node.Parameters.DeepClone();
            IStudioOperatorEditor editor;
            using (var session = OpenSession(node, factory, false, out editor))
            {
                var vm = (CreateRoiOperatorEditorViewModel)editor;
                vm.SelectedRoiType = roiType;
                EnsureValidShapeFields(vm, roiType);
                makeInvalid(vm);
                OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                Assert.IsFalse(summary.IsValid, "形状 " + roiType + " 非法几何必须校验失败");
                Assert.IsTrue(HasIssue(summary, expectedFieldKey, "geometry", expectedErrorCode),
                    "形状 " + roiType + " 应报告 " + expectedErrorCode + "；实际：" + DescribeIssues(summary));
                OperatorEditorValidationSummary commit;
                Assert.IsFalse(session.TryCommitToTarget(node, out commit));
                Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "非法几何原节点零改动");
                Assert.IsTrue(vm.TryFocusField("geometry", expectedFieldKey), "形状 " + roiType + " 出错字段应可聚焦：" + expectedFieldKey);
            }
        }

        private static IEnumerable<TrialCase> BuildTrialCases()
        {
            yield return new TrialCase(
                1,
                "Circle",
                80,
                80,
                vm =>
                {
                    vm.SelectedRoiType = 1;
                    vm.CircleCenterXText = "100";
                    vm.CircleCenterYText = "100";
                    vm.CircleRadiusText = "40";
                });
            yield return new TrialCase(
                0,
                "Rectangle2",
                41,
                21,
                vm =>
                {
                    vm.SelectedRoiType = 0;
                    vm.Rect2CenterXText = "100";
                    vm.Rect2CenterYText = "100";
                    vm.Rect2PhiText = "0";
                    vm.Rect2Length1Text = "20";
                    vm.Rect2Length2Text = "10";
                });
            yield return new TrialCase(
                2,
                "Rectangle1",
                41,
                41,
                vm =>
                {
                    vm.SelectedRoiType = 2;
                    vm.Rect1Row1Text = "20";
                    vm.Rect1Col1Text = "30";
                    vm.Rect1Row2Text = "60";
                    vm.Rect1Col2Text = "70";
                });
            yield return new TrialCase(
                3,
                "Annulus",
                80,
                80,
                vm =>
                {
                    vm.SelectedRoiType = 3;
                    vm.AnnulusCenterXText = "100";
                    vm.AnnulusCenterYText = "100";
                    vm.AnnulusInnerRadiusText = "20";
                    vm.AnnulusOuterRadiusText = "40";
                });
            yield return new TrialCase(
                4,
                "Line",
                31,
                31,
                vm =>
                {
                    vm.SelectedRoiType = 4;
                    vm.LineStartRowText = "30";
                    vm.LineStartColText = "30";
                    vm.LineEndRowText = "60";
                    vm.LineEndColText = "60";
                });
            yield return new TrialCase(
                5,
                "Point",
                1,
                1,
                vm =>
                {
                    vm.SelectedRoiType = 5;
                    vm.PointRowText = "50";
                    vm.PointColText = "60";
                });
            yield return new TrialCase(
                1,
                "Circle-CentreOverride",
                80,
                80,
                vm =>
                {
                    vm.SelectedRoiType = 1;
                    vm.CircleCenterXText = "500";
                    vm.CircleCenterYText = "500";
                    vm.CircleRadiusText = "40";
                    vm.CentreXMode = ParameterValueMode.Literal;
                    vm.CentreXLiteralText = "100";
                    vm.CentreYMode = ParameterValueMode.Literal;
                    vm.CentreYLiteralText = "100";
                });
        }

        private static void RunShapeTrial(string workDirectory, TrialCase trialCase)
        {
            ProjectFlow<JObject> flow = BuildTrialFlow(out ProjectNode cameraNode, out ProjectNode roiNode);
            using (var trialSession = new StudioDebugSession())
            using (var trialService = new OperatorDraftTrialService(trialSession))
            using (var session = new OperatorEditorSession(flow.Name, roiNode))
            {
                var editor = (CreateRoiOperatorEditorViewModel)new CreateRoiOperatorEditorFactory()
                    .CreateStudioEditor(session.Context);
                session.AttachEditor(editor);
                trialCase.Apply(editor);
                OperatorEditorValidationSummary validation = editor.ValidateAndSyncToDraft(session.DraftNode);
                Assert.IsTrue(validation.IsValid, trialCase.Name + " 编辑器校验应通过：" + DescribeIssues(validation));

                var options = new StudioDebugRunOptions(workDirectory);
                OperatorEditorTrialSnapshot snapshot = AwaitBounded(
                    trialService.RunDraftTrialAsync(flow, session.NodeId, session.DraftNode, options, CancellationToken.None),
                    30000,
                    trialCase.Name + " 真实试算");
                try
                {
                    Assert.AreEqual(StudioNodeRunState.Ok, snapshot.NodeState,
                        trialCase.Name + " 试算应成功：" + snapshot.Message + " / " + snapshot.ErrorCode);
                    Assert.AreEqual(string.Empty, snapshot.ErrorCode);
                    Assert.IsNotNull(snapshot.RunResult, trialCase.Name + " 必须返回试算结果");
                    Assert.AreEqual(StudioNodeRunState.Ok, snapshot.RunResult.OverallState);
                    Assert.AreEqual(0, snapshot.RunResult.RemainingBusGuardCount, trialCase.Name + " 试算后总线图像守卫必须归零");

                    object widthValue;
                    object heightValue;
                    Assert.IsTrue(snapshot.NodePortValues.TryGetValue(PlatformFlowPorts.Width, out widthValue), trialCase.Name + " 必须输出 Width");
                    Assert.IsTrue(snapshot.NodePortValues.TryGetValue(PlatformFlowPorts.Height, out heightValue), trialCase.Name + " 必须输出 Height");
                    Assert.AreEqual(trialCase.ExpectedWidth, Convert.ToInt32(widthValue, CultureInfo.InvariantCulture), trialCase.Name + " 裁剪宽度不符");
                    Assert.AreEqual(trialCase.ExpectedHeight, Convert.ToInt32(heightValue, CultureInfo.InvariantCulture), trialCase.Name + " 裁剪高度不符");

                    StudioCapturedFrameEntry roiFrame = null;
                    foreach (StudioCapturedFrameEntry frame in snapshot.RunResult.RawOutputs.CapturedFrames)
                    {
                        if (string.Equals(frame.NodeKey, roiNode.Id, StringComparison.Ordinal)
                            && string.Equals(frame.PortName, PlatformFlowPorts.Roi, StringComparison.Ordinal))
                        {
                            roiFrame = frame;
                        }
                    }

                    Assert.IsNotNull(roiFrame, trialCase.Name + " 必须捕获 ROI 裁剪帧");
                    Assert.AreEqual(trialCase.ExpectedWidth, roiFrame.Snapshot.WidthPx, trialCase.Name + " ROI 帧宽度不符");
                    Assert.AreEqual(trialCase.ExpectedHeight, roiFrame.Snapshot.HeightPx, trialCase.Name + " ROI 帧高度不符");

                    editor.OnTrialResultApplied(snapshot);
                    Assert.AreEqual(snapshot.GenerationId, editor.LastTrialGenerationId);
                    Assert.AreEqual(StudioNodeRunState.Ok, editor.LastTrialNodeState);
                    StringAssert.Contains(editor.TrialStatusText, "试算成功");
                    StringAssert.Contains(editor.TrialStatusText, trialCase.ExpectedWidth + " × " + trialCase.ExpectedHeight);
                }
                finally
                {
                    snapshot.Dispose();
                }
            }
        }

        private static void RunInvalidTrial(string workDirectory, Action<JObject> mutateDraftParameters, string expectedMessagePart)
        {
            ProjectFlow<JObject> flow = BuildTrialFlow(out ProjectNode cameraNode, out ProjectNode roiNode);
            using (var trialSession = new StudioDebugSession())
            using (var trialService = new OperatorDraftTrialService(trialSession))
            using (var session = new OperatorEditorSession(flow.Name, roiNode))
            {
                mutateDraftParameters(session.DraftNode.Parameters);
                var options = new StudioDebugRunOptions(workDirectory);
                OperatorEditorTrialSnapshot snapshot = AwaitBounded(
                    trialService.RunDraftTrialAsync(flow, session.NodeId, session.DraftNode, options, CancellationToken.None),
                    30000,
                    "非法配置试算");
                try
                {
                    Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, snapshot.NodeState, "非法配置必须失败：" + snapshot.Message);
                    StringAssert.Contains(snapshot.Message, expectedMessagePart, "错误文案应明确指出非法配置");
                    if (snapshot.RunResult != null)
                    {
                        Assert.AreEqual(0, snapshot.RunResult.RemainingBusGuardCount);
                    }
                }
                finally
                {
                    snapshot.Dispose();
                }
            }
        }

        private static ProjectFlow<JObject> BuildTrialFlow(out ProjectNode cameraNode, out ProjectNode roiNode)
        {
            cameraNode = new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集0",
                Parameters = new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = "images/sample.bmp",
                    ["mForRead"] = true
                }
            };
            roiNode = new ProjectNode
            {
                Id = "n_0002",
                ToolTypeId = ToolTypeIds.CreateROI,
                Name = "创建区域0",
                Parameters = new JObject
                {
                    ["mImages"] = "@n_0001:Image",
                    ["mCoordName"] = "数据链接",
                    ["mROIType"] = 1,
                    ["mCropImage"] = true,
                    ["mCentreX"] = "数据链接",
                    ["mCentreY"] = "数据链接",
                    ["mIntCircle"] = new JObject { ["CenterX"] = 100.0, ["CenterY"] = 100.0, ["Radius"] = 40.0 }
                }
            };
            var flow = new ProjectFlow<JObject> { Name = "区域试算流程" };
            flow.Nodes.Add(cameraNode);
            flow.Nodes.Add(roiNode);
            return flow;
        }

        private static OperatorEditorSession OpenSession(
            ProjectNode node,
            IStudioOperatorEditorFactory factory,
            bool isReadOnly,
            out IStudioOperatorEditor editor)
        {
            var session = new OperatorEditorSession(FlowName, node, isReadOnly, isReadOnly ? "只读工程" : null);
            editor = factory.CreateStudioEditor(session.Context);
            session.AttachEditor(editor);
            return session;
        }

        private static ProjectNode CameraNode(string id, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.Camera,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
        }

        private static ProjectNode CreateRoiNode(string id, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.CreateROI,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
        }

        private static JObject ValidCameraParameters()
        {
            return new JObject
            {
                ["mImageSource"] = "指定图像",
                ["mImagePath"] = "images/sample.bmp",
                ["mFilePath"] = string.Empty,
                ["mCameraNo"] = "Cam0",
                ["mForRead"] = true,
                ["index"] = 0,
                ["mScreen"] = 0,
                ["mShowHText"] = false,
                ["mLikeDistCal"] = "数据链接",
                ["mLikeMeasCal"] = "数据链接"
            };
        }

        private static JObject ValidCircleRoiParameters()
        {
            return new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mCoordName"] = "数据链接",
                ["mROIType"] = 1,
                ["mCropImage"] = true,
                ["mCentreX"] = "数据链接",
                ["mCentreY"] = "数据链接",
                ["mIntCircle"] = new JObject
                {
                    ["CenterX"] = 100.0,
                    ["CenterY"] = 100.0,
                    ["Radius"] = 40.0,
                    ["Status"] = true,
                    ["Color"] = "green"
                },
                ["mLegacyFlag"] = "keep",
                ["mLegacyCustom"] = new JObject { ["nested"] = 7, ["text"] = "保留" }
            };
        }

        private static JObject BuildAllShapeRoiParameters()
        {
            JObject parameters = ValidCircleRoiParameters();
            parameters["mIntRect2"] = new JObject
            {
                ["CenterX"] = 100.0,
                ["CenterY"] = 100.0,
                ["Phi"] = 0.1,
                ["Length1"] = 20.0,
                ["Length2"] = 10.0,
                ["Status"] = true
            };
            parameters["mIntRect1"] = new JObject
            {
                ["Row1"] = 10.0,
                ["Col1"] = 20.0,
                ["Row2"] = 60.0,
                ["Col2"] = 70.0,
                ["Color"] = "blue"
            };
            parameters["mIntAnnulus"] = new JObject
            {
                ["CenterX"] = 90.0,
                ["CenterY"] = 90.0,
                ["InnerRadius"] = 10.0,
                ["OuterRadius"] = 30.0
            };
            parameters["mIntLine"] = new JObject
            {
                ["StartRow"] = 5.0,
                ["StartCol"] = 6.0,
                ["EndRow"] = 25.0,
                ["EndCol"] = 46.0
            };
            parameters["mIntPoint"] = new JObject { ["Row"] = 33.0, ["Col"] = 44.0 };
            return parameters;
        }

        private static Dictionary<int, JObject> SnapshotOtherShapes(JObject parameters, int activeRoiType)
        {
            var result = new Dictionary<int, JObject>();
            for (int i = 0; i <= 5; i++)
            {
                if (i == activeRoiType)
                {
                    continue;
                }

                string key = ShapeObjectKey(i);
                JObject obj = parameters[key] as JObject;
                result[i] = obj != null ? (JObject)obj.DeepClone() : new JObject();
            }

            return result;
        }

        private static string ShapeObjectKey(int roiType)
        {
            switch (roiType)
            {
                case 0:
                    return "mIntRect2";
                case 1:
                    return "mIntCircle";
                case 2:
                    return "mIntRect1";
                case 3:
                    return "mIntAnnulus";
                case 4:
                    return "mIntLine";
                default:
                    return "mIntPoint";
            }
        }

        private static void EditShapeFields(CreateRoiOperatorEditorViewModel vm, int roiType)
        {
            switch (roiType)
            {
                case 0:
                    vm.Rect2CenterXText = "110";
                    vm.Rect2CenterYText = "120";
                    vm.Rect2PhiText = "0.5";
                    vm.Rect2Length1Text = "35";
                    vm.Rect2Length2Text = "15";
                    break;
                case 1:
                    vm.CircleCenterXText = "130";
                    vm.CircleCenterYText = "140";
                    vm.CircleRadiusText = "45";
                    break;
                case 2:
                    vm.Rect1Row1Text = "11";
                    vm.Rect1Col1Text = "21";
                    vm.Rect1Row2Text = "51";
                    vm.Rect1Col2Text = "81";
                    break;
                case 3:
                    vm.AnnulusCenterXText = "91";
                    vm.AnnulusCenterYText = "101";
                    vm.AnnulusInnerRadiusText = "12";
                    vm.AnnulusOuterRadiusText = "36";
                    break;
                case 4:
                    vm.LineStartRowText = "5";
                    vm.LineStartColText = "6";
                    vm.LineEndRowText = "25";
                    vm.LineEndColText = "46";
                    break;
                default:
                    vm.PointRowText = "77";
                    vm.PointColText = "88";
                    break;
            }
        }

        private static void EnsureValidShapeFields(CreateRoiOperatorEditorViewModel vm, int roiType)
        {
            switch (roiType)
            {
                case 0:
                    vm.Rect2CenterXText = "100";
                    vm.Rect2CenterYText = "100";
                    vm.Rect2PhiText = "0";
                    vm.Rect2Length1Text = "20";
                    vm.Rect2Length2Text = "10";
                    break;
                case 1:
                    vm.CircleCenterXText = "100";
                    vm.CircleCenterYText = "100";
                    vm.CircleRadiusText = "40";
                    break;
                case 2:
                    vm.Rect1Row1Text = "10";
                    vm.Rect1Col1Text = "20";
                    vm.Rect1Row2Text = "50";
                    vm.Rect1Col2Text = "60";
                    break;
                case 3:
                    vm.AnnulusCenterXText = "100";
                    vm.AnnulusCenterYText = "100";
                    vm.AnnulusInnerRadiusText = "10";
                    vm.AnnulusOuterRadiusText = "30";
                    break;
                case 4:
                    vm.LineStartRowText = "10";
                    vm.LineStartColText = "20";
                    vm.LineEndRowText = "30";
                    vm.LineEndColText = "40";
                    break;
                default:
                    vm.PointRowText = "50";
                    vm.PointColText = "60";
                    break;
            }
        }

        private static void AssertShapeFields(CreateRoiOperatorEditorViewModel vm, int roiType)
        {
            switch (roiType)
            {
                case 0:
                    Assert.AreEqual("110", vm.Rect2CenterXText);
                    Assert.AreEqual("120", vm.Rect2CenterYText);
                    Assert.AreEqual("0.5", vm.Rect2PhiText);
                    Assert.AreEqual("35", vm.Rect2Length1Text);
                    Assert.AreEqual("15", vm.Rect2Length2Text);
                    break;
                case 1:
                    Assert.AreEqual("130", vm.CircleCenterXText);
                    Assert.AreEqual("140", vm.CircleCenterYText);
                    Assert.AreEqual("45", vm.CircleRadiusText);
                    break;
                case 2:
                    Assert.AreEqual("11", vm.Rect1Row1Text);
                    Assert.AreEqual("21", vm.Rect1Col1Text);
                    Assert.AreEqual("51", vm.Rect1Row2Text);
                    Assert.AreEqual("81", vm.Rect1Col2Text);
                    break;
                case 3:
                    Assert.AreEqual("91", vm.AnnulusCenterXText);
                    Assert.AreEqual("101", vm.AnnulusCenterYText);
                    Assert.AreEqual("12", vm.AnnulusInnerRadiusText);
                    Assert.AreEqual("36", vm.AnnulusOuterRadiusText);
                    break;
                case 4:
                    Assert.AreEqual("5", vm.LineStartRowText);
                    Assert.AreEqual("6", vm.LineStartColText);
                    Assert.AreEqual("25", vm.LineEndRowText);
                    Assert.AreEqual("46", vm.LineEndColText);
                    break;
                default:
                    Assert.AreEqual("77", vm.PointRowText);
                    Assert.AreEqual("88", vm.PointColText);
                    break;
            }
        }

        private static void AssertShapeGeometry(JObject parameters, int roiType)
        {
            JObject obj = parameters[ShapeObjectKey(roiType)] as JObject;
            Assert.IsNotNull(obj, "形状 " + roiType + " 必须写入对应几何对象");
            switch (roiType)
            {
                case 0:
                    Assert.AreEqual(110.0, (double)obj["CenterX"]);
                    Assert.AreEqual(120.0, (double)obj["CenterY"]);
                    Assert.AreEqual(0.5, (double)obj["Phi"]);
                    Assert.AreEqual(35.0, (double)obj["Length1"]);
                    Assert.AreEqual(15.0, (double)obj["Length2"]);
                    Assert.AreEqual(true, (bool)obj["Status"], "矩形对象内附加键必须原位保留");
                    break;
                case 1:
                    Assert.AreEqual(130.0, (double)obj["CenterX"]);
                    Assert.AreEqual(140.0, (double)obj["CenterY"]);
                    Assert.AreEqual(45.0, (double)obj["Radius"]);
                    break;
                case 2:
                    Assert.AreEqual(11.0, (double)obj["Row1"]);
                    Assert.AreEqual(21.0, (double)obj["Col1"]);
                    Assert.AreEqual(51.0, (double)obj["Row2"]);
                    Assert.AreEqual(81.0, (double)obj["Col2"]);
                    break;
                case 3:
                    Assert.AreEqual(91.0, (double)obj["CenterX"]);
                    Assert.AreEqual(101.0, (double)obj["CenterY"]);
                    Assert.AreEqual(12.0, (double)obj["InnerRadius"]);
                    Assert.AreEqual(36.0, (double)obj["OuterRadius"]);
                    break;
                case 4:
                    Assert.AreEqual(5.0, (double)obj["StartRow"]);
                    Assert.AreEqual(6.0, (double)obj["StartCol"]);
                    Assert.AreEqual(25.0, (double)obj["EndRow"]);
                    Assert.AreEqual(46.0, (double)obj["EndCol"]);
                    break;
                default:
                    Assert.AreEqual(77.0, (double)obj["Row"]);
                    Assert.AreEqual(88.0, (double)obj["Col"]);
                    break;
            }
        }

        private static bool HasIssue(
            OperatorEditorValidationSummary summary,
            string fieldKey,
            string tabKey,
            string errorCode)
        {
            if (summary == null || summary.Issues == null)
            {
                return false;
            }

            foreach (OperatorEditorValidationIssue issue in summary.Issues)
            {
                if (string.Equals(issue.FieldKey, fieldKey, StringComparison.Ordinal)
                    && string.Equals(issue.TabKey, tabKey, StringComparison.Ordinal)
                    && string.Equals(issue.ErrorCode, errorCode, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static string DescribeIssues(OperatorEditorValidationSummary summary)
        {
            if (summary == null)
            {
                return "(null)";
            }

            var parts = new List<string>();
            foreach (OperatorEditorValidationIssue issue in summary.Issues)
            {
                parts.Add(issue.TabKey + "/" + issue.FieldKey + ":" + issue.ErrorCode + ":" + issue.Message);
            }

            return parts.Count == 0 ? "(无问题)" : string.Join("；", parts);
        }

        private static T AwaitBounded<T>(Task<T> task, int timeoutMs, string label)
        {
            Assert.IsNotNull(task, label + " 任务不能为空。");
            Task completed = Task.WhenAny(task, Task.Delay(timeoutMs)).GetAwaiter().GetResult();
            Assert.AreSame(task, completed, label + " 超时（" + timeoutMs + " ms）");
            return task.GetAwaiter().GetResult();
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

        private sealed class TrialCase
        {
            public TrialCase(int roiType, string name, int expectedWidth, int expectedHeight, Action<CreateRoiOperatorEditorViewModel> apply)
            {
                RoiType = roiType;
                Name = name;
                ExpectedWidth = expectedWidth;
                ExpectedHeight = expectedHeight;
                Apply = apply;
            }

            public int RoiType { get; }

            public string Name { get; }

            public int ExpectedWidth { get; }

            public int ExpectedHeight { get; }

            public Action<CreateRoiOperatorEditorViewModel> Apply { get; }
        }
    }
}
