using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Station6418.Domain.FlowAdapters;

namespace Veyora.Tests.Flow
{
    [TestClass]
    public sealed class NodeParameterBinderTests
    {
        [DataTestMethod]
        [DataRow("6418-demo")]
        [DataRow("6418-multi")]
        [DataRow("6418-products")]
        [DataRow("6418-双件模拟验收")]
        [DataRow("carrier-54")]
        public void MigratedProject_AllNodesBindWithoutError(string projectName)
        {
            string path = Path.Combine(FlowTestKit.BaselineDirectory, "migrated-rvproj", projectName + ".rvproj.json");
            Assert.IsTrue(File.Exists(path), "缺少迁移工程文件 " + path);
            ProjectDocument<object> document = ProjectJson.Read<object>(File.ReadAllText(path));
            ProjectFlow<object> flow = document.Flows.Single();

            List<ProjectNode> nodes = FlowTestKit.WalkNodes(flow.Nodes).ToList();
            Assert.AreEqual(19, nodes.Count, projectName);
            ToolParameterBinderRegistry binders = ToolParameterBinderRegistry.CreateBuiltIn();
            Station6418ToolPackage.RegisterParameterBinders(binders);
            foreach (ProjectNode node in nodes)
            {
                OperationResult result = binders.Bind(node);
                Assert.IsTrue(result.IsSuccess,
                    projectName + " 节点 " + node.Name + "(" + node.ToolTypeId + ") 绑定失败: " + result.ErrorCode + " " + result.Message);
            }

            ProjectNode screwNode = nodes.First(node => node.ToolTypeId == Station6418ToolIds.ScrewResult);
            Assert.IsFalse(NodeParameterBinder.Bind(screwNode).IsSuccess, "通用参数绑定器不得内建 6418 判定绑定。");
            Assert.AreEqual("PARAM_UNKNOWN_TOOL", NodeParameterBinder.Bind(screwNode).ErrorCode);
        }

        [TestMethod]
        public void MigratedDemo_BindsLegacyValuesIntoStrongTypedDtos()
        {
            string path = Path.Combine(FlowTestKit.BaselineDirectory, "migrated-rvproj", "6418-demo.rvproj.json");
            ProjectFlow<object> flow = ProjectJson.Read<object>(File.ReadAllText(path)).Flows.Single();

            CameraNodeParams camera = NodeParameterBinder.BindCamera(flow.Nodes[0]).Value;
            Assert.AreEqual(0, camera.Index);
            Assert.AreEqual("None", camera.CameraNo);
            Assert.AreEqual("img", camera.Directory);
            Assert.IsTrue(camera.ForRead);
            Assert.AreEqual("artifacts/screw-samples/before/01.png", camera.ImagePath);
            Assert.AreEqual("指定图像", camera.Source);
            Assert.AreEqual(0, camera.Screen);
            Assert.IsFalse(camera.ShowText);

            MatchingNodeParams matching = NodeParameterBinder.BindMatching(flow.Nodes[1]).Value;
            Assert.AreEqual("图像采集0:Image", matching.ImageLink);
            Assert.AreEqual("形状模板", matching.ModelType);
            Assert.AreEqual(0.6, matching.MinScore, 1e-12);
            Assert.AreEqual(0.5, matching.MaxOverlap, 1e-12);
            Assert.AreEqual(0.8, matching.MinScale, 1e-12);
            Assert.AreEqual(1.1, matching.MaxScale, 1e-12);
            Assert.AreEqual(0.9, matching.GreedDeg, 1e-12);
            Assert.AreEqual(20.0, matching.MinLength, 1e-12);
            Assert.AreEqual(1, matching.MatchCount);
            Assert.AreEqual(30, matching.Threshold);
            Assert.AreEqual("least_squares", matching.SubPixel);
            Assert.AreEqual(-12.0, matching.StartPhiDeg, 1e-12);
            Assert.AreEqual(12.0, matching.EndPhiDeg, 1e-12);
            Assert.IsNotNull(matching.OriginCoord);
            Assert.AreEqual(163.9984, matching.OriginCoord.X, 1e-12);
            Assert.AreEqual(156.0012, matching.OriginCoord.Y, 1e-12);
            Assert.AreEqual(-0.0003, matching.OriginCoord.Phi, 1e-12);
            Assert.IsFalse(matching.OriginCoord.Status);
            Assert.AreEqual(2, matching.Rois.Count);
            MatchingRoiParams searchRoi = matching.Rois[0];
            Assert.AreEqual("模板匹配0Search", searchRoi.Name);
            Assert.AreEqual(72.0, searchRoi.Column1, 1e-12);
            Assert.AreEqual(248.0, searchRoi.Column2, 1e-12);
            Assert.AreEqual(65.0, searchRoi.Row1, 1e-12);
            Assert.AreEqual(247.0, searchRoi.Row2, 1e-12);

            PositionCorrectionNodeParams correction = NodeParameterBinder.BindPositionCorrection(flow.Nodes[2]).Value;
            Assert.AreEqual("图像采集0:Image", correction.ImageLink);
            Assert.AreEqual("模板匹配0:Coord", correction.CoordLink);
            Assert.IsTrue(correction.AngleInDegrees);
            Assert.IsTrue(correction.CorrectImage);
            Assert.IsTrue(correction.UseCoord);
            Assert.IsNotNull(correction.ReferenceCoord);
            Assert.AreEqual(163.9984, correction.ReferenceCoord.X, 1e-12);
            Assert.AreEqual(156.0012, correction.ReferenceCoord.Y, 1e-12);
            Assert.IsTrue(correction.ReferenceCoord.Status);

            MeasureCircleNodeParams circle = NodeParameterBinder.BindMeasureCircle(flow.Nodes[3]).Value;
            Assert.AreEqual("位置修正0:Image", circle.ImageLink);
            Assert.AreEqual("数据链接", circle.CoordLink);
            Assert.IsNotNull(circle.Circle);
            Assert.AreEqual(320.0, circle.Circle.CenterX, 1e-12);
            Assert.AreEqual(240.0, circle.Circle.CenterY, 1e-12);
            Assert.AreEqual(84.0, circle.Circle.Radius, 1e-12);
            Assert.AreEqual(240.0, circle.Circle.StartPhi, 1e-12);
            Assert.AreEqual(404.0, circle.Circle.EndPhi, 1e-12);
            Assert.AreEqual("positive", circle.Circle.PointOrder);
            Assert.IsTrue(circle.Circle.Status);
            Assert.IsNotNull(circle.MeasureInfo);
            Assert.AreEqual(6.0, circle.MeasureInfo.Length1, 1e-12);
            Assert.AreEqual(3.0, circle.MeasureInfo.Length2, 1e-12);
            Assert.AreEqual(5.0, circle.MeasureInfo.MeasDis, 1e-12);
            Assert.AreEqual(0, circle.MeasureInfo.PointsOrder);
            Assert.AreEqual(18.0, circle.MeasureInfo.Threshold, 1e-12);
            Assert.IsFalse(circle.IsCorrect);

            BuildPpNodeParams buildPp = NodeParameterBinder.BindBuildPp(flow.Nodes[6]).Value;
            Assert.AreEqual("位置修正1:Image", buildPp.ImageLink);
            Assert.AreEqual("320", buildPp.PointX1);
            Assert.AreEqual("240", buildPp.PointY1);
            Assert.AreEqual("圆心测量1:CenterX", buildPp.PointX2);
            Assert.AreEqual("圆心测量1:CenterY", buildPp.PointY2);

            CreateRoiNodeParams createRoi = NodeParameterBinder.BindCreateRoi(flow.Nodes[14]).Value;
            Assert.AreEqual("位置修正3:Image", createRoi.ImageLink);
            Assert.AreEqual(1, createRoi.RoiType);
            Assert.IsTrue(createRoi.CropImage);
            Assert.IsNull(createRoi.Rectangle2);
            Assert.AreEqual("圆心测量3:CenterX", createRoi.CenterXLink);
            Assert.AreEqual("圆心测量3:CenterY", createRoi.CenterYLink);
            Assert.IsNotNull(createRoi.Circle);
            Assert.AreEqual(49.0, createRoi.Circle.Radius, 1e-12);

            LumaCheckNodeParams luma = NodeParameterBinder.BindLumaCheck(flow.Nodes[15]).Value;
            Assert.AreEqual("创建区域0:ROI", luma.RoiLink);
            Assert.AreEqual(0.0, luma.MinThreshold, 1e-12);
            Assert.AreEqual(255.0, luma.MaxThreshold, 1e-12);

            ConditionNodeParams condition = NodeParameterBinder.BindCondition(flow.Nodes[16]).Value;
            Assert.IsTrue(condition.HasSecondClause);
            Assert.AreEqual("点点构建0:Dis", condition.First.LeftExpression);
            Assert.AreEqual(ConditionComparison.LessThanOrEqual, condition.First.Comparison);
            Assert.AreEqual("3", condition.First.RightExpression);
            Assert.AreEqual("点点构建1:Dis", condition.Second.LeftExpression);
            Assert.AreEqual(ConditionComparison.LessThanOrEqual, condition.Second.Comparison);
            Assert.AreEqual("3", condition.Second.RightExpression);
        }

        [TestMethod]
        public void Binder_DoesNotMutateNodeParameters()
        {
            var node = FlowTestKit.Step(ToolTypeIds.Condition, "条件0", FlowTestKit.LegacyConditionParams("源:V", "大于", "1"));
            JObject snapshot = (JObject)node.Parameters.DeepClone();
            var overrideTable = new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                ["条件0"] = new Dictionary<string, object> { ["mFuncData1"] = 99.0 }
            };
            var overrides = new FlowRunOverrides(overrideTable, null);

            ConditionNodeParams bound = NodeParameterBinder.BindCondition(node, overrides).Value;

            Assert.AreEqual("99", bound.First.RightExpression);
            Assert.IsTrue(JToken.DeepEquals(snapshot, node.Parameters));
        }

        [TestMethod]
        public void BindCameraAndMatching_AcceptNewStandardCamelCaseKeys()
        {
            var camera = FlowTestKit.Step(ToolTypeIds.Camera, "相机0", new JObject
            {
                ["source"] = "相机",
                ["imagePath"] = "a/b.png",
                ["filePath"] = "dir",
                ["cameraNo"] = "Cam0",
                ["forRead"] = true,
                ["index"] = 2,
                ["screen"] = 1,
                ["showText"] = true
            });
            CameraNodeParams cameraParams = NodeParameterBinder.BindCamera(camera).Value;
            Assert.AreEqual("相机", cameraParams.Source);
            Assert.AreEqual("a/b.png", cameraParams.ImagePath);
            Assert.AreEqual("dir", cameraParams.Directory);
            Assert.AreEqual("Cam0", cameraParams.CameraNo);
            Assert.AreEqual(2, cameraParams.Index);
            Assert.AreEqual(1, cameraParams.Screen);
            Assert.IsTrue(cameraParams.ShowText);

            var matching = FlowTestKit.Step(ToolTypeIds.Matching, "匹配0", new JObject
            {
                ["image"] = "相机0:Image",
                ["minScore"] = 0.75,
                ["maxOverlaps"] = 0.4,
                ["minScale"] = 0.9,
                ["maxScale"] = 1.2,
                ["minLength"] = 15.5,
                ["matchCount"] = 2,
                ["threshold"] = 40,
                ["originCoord"] = new JObject { ["x"] = 1.5, ["y"] = 2.5, ["phi"] = 0.25, ["status"] = true },
                ["rois"] = new JArray
                {
                    new JObject
                    {
                        ["name"] = "R1",
                        ["type"] = 0,
                        ["row1"] = 1, ["col1"] = 2, ["row2"] = 3, ["col2"] = 4,
                        ["midR"] = 2, ["midC"] = 3, ["color"] = "yellow"
                    }
                }
            });
            MatchingNodeParams matchingParams = NodeParameterBinder.BindMatching(matching).Value;
            Assert.AreEqual("相机0:Image", matchingParams.ImageLink);
            Assert.AreEqual(0.75, matchingParams.MinScore, 1e-12);
            Assert.AreEqual(0.4, matchingParams.MaxOverlap, 1e-12);
            Assert.AreEqual(0.9, matchingParams.MinScale, 1e-12);
            Assert.AreEqual(1.2, matchingParams.MaxScale, 1e-12);
            Assert.AreEqual(15.5, matchingParams.MinLength, 1e-12);
            Assert.AreEqual(2, matchingParams.MatchCount);
            Assert.AreEqual(40, matchingParams.Threshold);
            Assert.AreEqual(1.5, matchingParams.OriginCoord.X, 1e-12);
            Assert.AreEqual(2.5, matchingParams.OriginCoord.Y, 1e-12);
            Assert.AreEqual(0.25, matchingParams.OriginCoord.Phi, 1e-12);
            Assert.IsTrue(matchingParams.OriginCoord.Status);
            Assert.AreEqual(1, matchingParams.Rois.Count);
            Assert.AreEqual("R1", matchingParams.Rois[0].Name);
            Assert.AreEqual(4.0, matchingParams.Rois[0].Column2, 1e-12);
        }

        [TestMethod]
        public void BindCondition_SupportsSingleClauseAndChineseOrEnglishOperators()
        {
            var single = FlowTestKit.Step(ToolTypeIds.Condition, "条件0", new JObject
            {
                ["left"] = "源:Text",
                ["operator"] = "contains",
                ["right"] = "abc"
            });
            ConditionNodeParams singleParams = NodeParameterBinder.BindCondition(single).Value;
            Assert.IsFalse(singleParams.HasSecondClause);
            Assert.AreEqual(ConditionComparison.Contains, singleParams.First.Comparison);
            Assert.AreEqual("源:Text", singleParams.First.LeftExpression);
            Assert.AreEqual("abc", singleParams.First.RightExpression);

            foreach (KeyValuePair<string, ConditionComparison> pair in new Dictionary<string, ConditionComparison>
            {
                ["等于"] = ConditionComparison.Equals,
                ["不等于"] = ConditionComparison.NotEquals,
                ["大于"] = ConditionComparison.GreaterThan,
                ["大于等于"] = ConditionComparison.GreaterThanOrEqual,
                ["小于"] = ConditionComparison.LessThan,
                ["小于等于"] = ConditionComparison.LessThanOrEqual,
                ["包含"] = ConditionComparison.Contains,
                ["不包含"] = ConditionComparison.NotContains,
                ["GreaterThanOrEqual"] = ConditionComparison.GreaterThanOrEqual,
                ["lte"] = ConditionComparison.LessThanOrEqual,
                ["7"] = ConditionComparison.NotContains
            })
            {
                var node = FlowTestKit.Step(ToolTypeIds.Condition, "条件0", new JObject
                {
                    ["mFuncStr1"] = "源:Value",
                    ["mFuncType1"] = pair.Key,
                    ["mFuncData1"] = "1"
                });
                ConditionNodeParams bound = NodeParameterBinder.BindCondition(node).Value;
                Assert.AreEqual(pair.Value, bound.First.Comparison, "操作符 " + pair.Key);
            }
        }

        [TestMethod]
        public void BindLoop_SupportsLegacyChineseModesAndNewKeys()
        {
            LoopNodeParams increment = NodeParameterBinder.BindLoop(
                FlowTestKit.Step(ToolTypeIds.Loop, "循环0", new JObject { ["mForMode"] = "递增", ["mStarStr"] = "1", ["mOverStr"] = "3" })).Value;
            Assert.AreEqual(LoopMode.Increment, increment.Mode);
            Assert.AreEqual("1", increment.StartExpression);
            Assert.AreEqual("3", increment.EndExpression);
            Assert.AreEqual(0, increment.MaxIterations);

            LoopNodeParams decrement = NodeParameterBinder.BindLoop(
                FlowTestKit.Step(ToolTypeIds.Loop, "循环0", new JObject { ["mForMode"] = "递减", ["mStarStr"] = "1", ["mOverStr"] = "5" })).Value;
            Assert.AreEqual(LoopMode.Decrement, decrement.Mode);

            LoopNodeParams infinite = NodeParameterBinder.BindLoop(
                FlowTestKit.Step(ToolTypeIds.Loop, "循环0", new JObject { ["mode"] = "infinite", ["maxIterations"] = 8 })).Value;
            Assert.AreEqual(LoopMode.Infinite, infinite.Mode);
            Assert.AreEqual(8, infinite.MaxIterations);

            LoopNodeParams numericMode = NodeParameterBinder.BindLoop(
                FlowTestKit.Step(ToolTypeIds.Loop, "循环0", new JObject { ["mForMode"] = 0 })).Value;
            Assert.AreEqual(LoopMode.Increment, numericMode.Mode);
        }

        [TestMethod]
        public void BindAssignDelayDataCompute_SupportNewAndLegacyKeys()
        {
            AssignNodeParams assign = NodeParameterBinder.BindAssign(FlowTestKit.Step(ToolTypeIds.Assign, "赋值0", new JObject
            {
                ["target"] = "offset",
                ["value"] = 2.5
            })).Value;
            Assert.AreEqual("offset", assign.Target);
            Assert.AreEqual("2.5", assign.ValueExpression);
            Assert.AreEqual(AssignValueKind.Number, assign.LiteralKind);
            Assert.AreEqual(2.5, (double)assign.LiteralValue);

            AssignNodeParams typedAssign = NodeParameterBinder.BindAssign(FlowTestKit.Step(ToolTypeIds.Assign, "赋值0", new JObject
            {
                ["variable"] = "label",
                ["value"] = "123",
                ["valueType"] = "text"
            })).Value;
            Assert.AreEqual("label", typedAssign.Target);
            Assert.AreEqual(AssignValueKind.Text, typedAssign.DeclaredKind);

            DelayNodeParams legacyDelay = NodeParameterBinder.BindDelay(
                FlowTestKit.Step(ToolTypeIds.Delay, "延时0", new JObject { ["mDelayTime"] = 250 })).Value;
            Assert.AreEqual(250, legacyDelay.DurationMs);

            DelayNodeParams standardDelay = NodeParameterBinder.BindDelay(
                FlowTestKit.Step(ToolTypeIds.Delay, "延时0", new JObject { ["durationMs"] = 50 })).Value;
            Assert.AreEqual(50, standardDelay.DurationMs);

            DataComputeNodeParams formula = NodeParameterBinder.BindDataCompute(FlowTestKit.Step(ToolTypeIds.DataCompute, "计算0", new JObject
            {
                ["expression"] = "Abs(A) + Sqrt(B)",
                ["output"] = "结果"
            })).Value;
            Assert.AreEqual("Abs(A) + Sqrt(B)", formula.Expression);
            Assert.AreEqual("结果", formula.OutputVariable);
            Assert.IsTrue(formula.HasExpression);
            Assert.AreEqual(0, formula.LegacyOperations.Count);

            DataComputeNodeParams legacyOps = NodeParameterBinder.BindDataCompute(FlowTestKit.Step(ToolTypeIds.DataCompute, "计算0", new JObject
            {
                ["mChar_Info"] = new JArray
                {
                    new JObject { ["Link1"] = "源:A", ["Link2"] = "源:B", ["CharType"] = "加" },
                    new JObject { ["Link1"] = "源:A", ["Link2"] = "源:B", ["CharType"] = "乘" }
                }
            })).Value;
            Assert.AreEqual(2, legacyOps.LegacyOperations.Count);
            Assert.AreEqual(DataComputeOperationKind.Add, legacyOps.LegacyOperations[0].Operation);
            Assert.AreEqual(DataComputeOperationKind.Multiply, legacyOps.LegacyOperations[1].Operation);
        }

        [TestMethod]
        public void BindCalibrationAndAffineAndRemainingNodes_BindTypedValues()
        {
            MeasureCalibNodeParams measureCalib = NodeParameterBinder.BindMeasureCalib(FlowTestKit.Step(ToolTypeIds.MeasureCalib, "标定0", new JObject
            {
                ["mImages"] = "相机0:Image",
                ["BoardType"] = 2,
                ["Threshold"] = 45.5,
                ["Distance"] = 1.5
            })).Value;
            Assert.AreEqual("相机0:Image", measureCalib.ImageLink);
            Assert.AreEqual(2, measureCalib.BoardType);
            Assert.AreEqual(45.5, measureCalib.Threshold, 1e-12);
            Assert.AreEqual(1.5, measureCalib.Distance, 1e-12);

            CalibCoordNodeParams calibCoord = NodeParameterBinder.BindCalibCoord(FlowTestKit.Step(ToolTypeIds.CalibCoord, "九点0", new JObject
            {
                ["mPointType"] = "Nine",
                ["mInputX"] = "源:X",
                ["mInputY"] = "源:Y",
                ["mSpaceX"] = 10.0,
                ["mRotateCentre"] = false,
                ["mBaseAngle"] = 1.25
            })).Value;
            Assert.AreEqual("Nine", calibCoord.PointType);
            Assert.AreEqual("源:X", calibCoord.InputXLink);
            Assert.AreEqual("源:Y", calibCoord.InputYLink);
            Assert.AreEqual(10.0, calibCoord.SpaceX, 1e-12);
            Assert.IsFalse(calibCoord.RotateCentre);
            Assert.AreEqual(1.25, calibCoord.BaseAngle, 1e-12);

            AffineTransformNodeParams affine = NodeParameterBinder.BindAffineTransform(FlowTestKit.Step(ToolTypeIds.AffineTransform, "仿射0", new JObject
            {
                ["source"] = "位置修正0:CorrectedImage",
                ["matrix"] = new JArray(1.0, 0.0, 2.0, 0.0, 1.0, 3.0),
                ["fromX"] = "源:X",
                ["toX"] = "源:Y"
            })).Value;
            Assert.AreEqual("位置修正0:CorrectedImage", affine.ImageLink);
            Assert.IsTrue(affine.HasMatrix);
            Assert.AreEqual(6, affine.Matrix.Length);
            Assert.AreEqual(2.0, affine.Matrix[2], 1e-12);
            Assert.AreEqual(3.0, affine.Matrix[5], 1e-12);
            Assert.AreEqual("源:X", affine.FromX);
            Assert.AreEqual("源:Y", affine.ToX);

            var affineWithoutMatrix = NodeParameterBinder.BindAffineTransform(FlowTestKit.Step(ToolTypeIds.AffineTransform, "仿射0", new JObject())).Value;
            Assert.IsFalse(affineWithoutMatrix.HasMatrix);
            Assert.IsNull(affineWithoutMatrix.Matrix);
        }

        [TestMethod]
        public void Binder_OverridesTakePrecedenceAndInvalidValuesReturnValidationError()
        {
            var node = FlowTestKit.Step(ToolTypeIds.Condition, "条件0", FlowTestKit.LegacyConditionParams("源:V", "大于", "1"));
            var overrides = new FlowRunOverrides(new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                ["条件0"] = new Dictionary<string, object>
                {
                    ["mFuncType1"] = "小于等于",
                    ["right"] = 5.5
                }
            }, null);

            ConditionNodeParams bound = NodeParameterBinder.BindCondition(node, overrides).Value;
            Assert.AreEqual(ConditionComparison.LessThanOrEqual, bound.First.Comparison);
            Assert.AreEqual("5.5", bound.First.RightExpression);

            OperationResult badCamera = NodeParameterBinder.BindCamera(
                FlowTestKit.Step(ToolTypeIds.Camera, "相机0", new JObject { ["index"] = "abc" }));
            Assert.IsFalse(badCamera.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, badCamera.FailureKind);
            Assert.AreEqual("PARAM_BINDING_FAILED", badCamera.ErrorCode);

            OperationResult badOperator = NodeParameterBinder.BindCondition(
                FlowTestKit.Step(ToolTypeIds.Condition, "条件0", new JObject { ["mFuncStr1"] = "a:b", ["mFuncType1"] = "???" }));
            Assert.IsFalse(badOperator.IsSuccess);
            Assert.AreEqual("PARAM_BINDING_FAILED", badOperator.ErrorCode);

            OperationResult badLoop = NodeParameterBinder.BindLoop(
                FlowTestKit.Step(ToolTypeIds.Loop, "循环0", new JObject { ["mForMode"] = "螺旋" }));
            Assert.IsFalse(badLoop.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, badLoop.FailureKind);

            OperationResult badMatrix = NodeParameterBinder.BindAffineTransform(
                FlowTestKit.Step(ToolTypeIds.AffineTransform, "仿射0", new JObject { ["matrix"] = new JArray(1.0, 2.0) }));
            Assert.IsFalse(badMatrix.IsSuccess);
            Assert.AreEqual("PARAM_BINDING_FAILED", badMatrix.ErrorCode);

            OperationResult badKind = NodeParameterBinder.BindCamera(
                FlowTestKit.Step(ToolTypeIds.Matching, "匹配0"));
            Assert.IsFalse(badKind.IsSuccess);
            Assert.AreEqual("PARAM_KIND_MISMATCH", badKind.ErrorCode);

            OperationResult nullNode = NodeParameterBinder.Bind(null);
            Assert.IsFalse(nullNode.IsSuccess);
            Assert.AreEqual("PARAM_NODE_NULL", nullNode.ErrorCode);
        }

        [TestMethod]
        public void BindGeneric_DispatchesToMatchingStrongTypedBinder()
        {
            var node = FlowTestKit.Step(ToolTypeIds.BuildPp, "点点构建0", new JObject
            {
                ["source"] = "位置修正0:Image",
                ["pointX1"] = "1",
                ["pointY1"] = "2",
                ["pointX2"] = "3",
                ["pointY2"] = "4"
            });

            OperationResult<BuildPpNodeParams> typed = NodeParameterBinder.Bind<BuildPpNodeParams>(node);
            Assert.IsTrue(typed.IsSuccess);
            Assert.AreEqual("1", typed.Value.PointX1);
            Assert.AreEqual("4", typed.Value.PointY2);

            OperationResult<CameraNodeParams> mismatch = NodeParameterBinder.Bind<CameraNodeParams>(node);
            Assert.IsFalse(mismatch.IsSuccess);
            Assert.AreEqual("PARAM_KIND_MISMATCH", mismatch.ErrorCode);

            OperationResult<object> unsupported = NodeParameterBinder.Bind<object>(node);
            Assert.IsFalse(unsupported.IsSuccess);
            Assert.AreEqual("PARAM_UNSUPPORTED_TYPE", unsupported.ErrorCode);
        }
    }
}
