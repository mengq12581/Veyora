using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;

namespace Veyora.Tests
{
    /// <summary>
    /// B-2.0 01-analyzer：AST 静态可达性、双阶段候选、15 工具入参提取、端口元数据与参数行校验契约。
    /// </summary>
    [TestClass]
    public sealed class FlowReferenceAnalyzerTests
    {
        private const string CameraId = "n_0001";
        private const string MatchingId = "n_0002";
        private const string PositionId = "n_0003";
        private const string CircleId = "n_0004";

        [TestMethod]
        public void PortDescriptor_ThreeArgConstructor_KeepsBackwardCompatibilityDefaults()
        {
            var port = new PortDescriptor("CenterX", "圆心 X", ToolPortValueKind.Number);

            Assert.AreEqual("CenterX", port.Name);
            Assert.AreEqual("圆心 X", port.DisplayName);
            Assert.AreEqual(ToolPortValueKind.Number, port.ValueKind);
            Assert.AreEqual(string.Empty, port.Unit);
            Assert.IsFalse(port.IsConditional);
            Assert.AreEqual(string.Empty, port.GroupName);
        }

        [TestMethod]
        public void PortDescriptor_FullConstructor_NormalizesMetadataAndValidatesName()
        {
            var port = new PortDescriptor("Image", " 修正图像 ", ToolPortValueKind.Image, " px ", true, " 位姿 ");

            Assert.AreEqual("Image", port.Name);
            Assert.AreEqual("修正图像", port.DisplayName);
            Assert.AreEqual("px", port.Unit);
            Assert.IsTrue(port.IsConditional);
            Assert.AreEqual("位姿", port.GroupName);

            var nullMetadata = new PortDescriptor("Result", null, ToolPortValueKind.Any, null, false, null);
            Assert.AreEqual("Result", nullMetadata.DisplayName);
            Assert.AreEqual(string.Empty, nullMetadata.Unit);
            Assert.AreEqual(string.Empty, nullMetadata.GroupName);

            Assert.ThrowsException<ArgumentException>(() => new PortDescriptor(" ", "空", ToolPortValueKind.Any));
            Assert.ThrowsException<ArgumentException>(() => new PortDescriptor("Bad:Name", "坏", ToolPortValueKind.Any));
        }

        [TestMethod]
        public void BuiltInCatalog_ProvidesUnitsConditionalFlagsGroupsAndInputs_WithoutChangingDefaults()
        {
            using (var cache = new HalconModelCache())
            {
                PlatformToolRegistry registry = PlatformToolRegistry.Create(null, cache, null);
                var descriptors = new Dictionary<string, VisionToolDescriptor>(StringComparer.Ordinal);
                foreach (VisionToolDescriptor descriptor in registry.Descriptors)
                {
                    descriptors[descriptor.ToolTypeId] = descriptor;
                }

                Assert.AreEqual(15, descriptors.Count);
                CollectionAssert.AreEquivalent(ToolTypeIds.BuiltInToolIds.ToList(), descriptors.Keys.ToList());

                var units = new HashSet<string>(StringComparer.Ordinal);
                var conditionalOutputs = new List<string>();
                foreach (KeyValuePair<string, VisionToolDescriptor> pair in descriptors)
                {
                    VisionToolDescriptor descriptor = pair.Value;
                    foreach (PortDescriptor input in descriptor.Inputs)
                    {
                        Assert.IsNotNull(input, pair.Key + " 输入端口不得为 null");
                        Assert.IsNotNull(input.Unit);
                        Assert.IsNotNull(input.GroupName);
                        if (input.Unit.Length > 0)
                        {
                            units.Add(input.Unit);
                        }
                    }

                    foreach (PortDescriptor output in descriptor.Outputs)
                    {
                        Assert.IsNotNull(output, pair.Key + " 输出端口不得为 null");
                        Assert.IsNotNull(output.Unit);
                        Assert.IsNotNull(output.GroupName);
                        if (output.Unit.Length > 0)
                        {
                            units.Add(output.Unit);
                        }

                        if (output.IsConditional)
                        {
                            conditionalOutputs.Add(pair.Key + "." + output.Name);
                        }
                    }
                }

                foreach (string requiredUnit in new[] { "px", "deg", "rad", "mm", "ms" })
                {
                    Assert.IsTrue(units.Contains(requiredUnit), "内置目录缺少单位元数据：" + requiredUnit);
                }

                conditionalOutputs.Sort(StringComparer.Ordinal);
                CollectionAssert.AreEqual(
                    new[]
                    {
                        ToolTypeIds.AffineTransform + ".OutX",
                        ToolTypeIds.AffineTransform + ".OutY",
                        ToolTypeIds.PositionCorrection + ".Image"
                    },
                    conditionalOutputs);

                AssertPort(descriptors[ToolTypeIds.Matching], false, "X", "px", "位姿", false);
                AssertPort(descriptors[ToolTypeIds.Matching], false, "Phi", "rad", "位姿", false);
                AssertPort(descriptors[ToolTypeIds.Matching], false, "Coord", string.Empty, "位姿", false);
                AssertPort(descriptors[ToolTypeIds.BuildPp], false, "AngleDeg", "deg", "角度", false);
                AssertPort(descriptors[ToolTypeIds.PositionCorrection], false, "Image", string.Empty, "图像", true);
                AssertPort(descriptors[ToolTypeIds.PositionCorrection], false, "OffsetX", "px", "偏移", false);
                AssertPort(descriptors[ToolTypeIds.PositionCorrection], false, "OffsetPhi", "deg", "偏移", false);
                AssertPort(descriptors[ToolTypeIds.CalibCoord], false, "RotationCenterX", "mm", "旋转中心", false);
                AssertPort(descriptors[ToolTypeIds.Delay], true, "Duration", "ms", "参数", false);

                foreach (string toolId in new[]
                {
                    ToolTypeIds.BuildPp, ToolTypeIds.CalibCoord, ToolTypeIds.AffineTransform,
                    ToolTypeIds.Condition, ToolTypeIds.Loop, ToolTypeIds.Assign,
                    ToolTypeIds.DataCompute, ToolTypeIds.Delay
                })
                {
                    Assert.IsTrue(descriptors[toolId].Inputs.Count > 0, toolId + " 应补齐缺失的输入端口描述");
                }

                AssertDefaultsUnchanged(descriptors);
            }
        }

        [TestMethod]
        public void EvaluateNodeReachability_SequentialAfterDisabledAndSelfRules()
        {
            var flow = new ProjectFlow<object> { Name = "顺序可达性" };
            flow.Nodes.Add(Node(CameraId, ToolTypeIds.Camera, "图像采集0"));
            flow.Nodes.Add(Node(MatchingId, ToolTypeIds.Matching, "模板匹配0"));
            flow.Nodes.Add(Node(CircleId, ToolTypeIds.MeasureCircle, "测圆0"));

            string reason;
            Assert.AreEqual(ReferenceReachability.Guaranteed,
                FlowReferenceAnalyzer.EvaluateNodeReachability(flow, CameraId, MatchingId, BindingPhase.ComputeInput, out reason));
            Assert.AreEqual(string.Empty, reason);

            Assert.AreEqual(ReferenceReachability.Unreachable,
                FlowReferenceAnalyzer.EvaluateNodeReachability(flow, CircleId, MatchingId, BindingPhase.ComputeInput, out reason));
            Assert.IsFalse(string.IsNullOrEmpty(reason));

            Assert.AreEqual(ReferenceReachability.Unreachable,
                FlowReferenceAnalyzer.EvaluateNodeReachability(flow, "missing", MatchingId, BindingPhase.ComputeInput, out reason));
            Assert.IsTrue(reason.Contains("不存在"));

            Assert.AreEqual(ReferenceReachability.Unreachable,
                FlowReferenceAnalyzer.EvaluateNodeReachability(flow, CameraId, "missing", BindingPhase.ComputeInput, out reason));
            Assert.IsTrue(reason.Contains("目标节点不存在"));

            Assert.AreEqual(ReferenceReachability.Unreachable,
                FlowReferenceAnalyzer.EvaluateNodeReachability(flow, MatchingId, MatchingId, BindingPhase.ComputeInput, out reason));
            Assert.IsTrue(reason.Contains("自身"));

            Assert.AreEqual(ReferenceReachability.SelfOutput,
                FlowReferenceAnalyzer.EvaluateNodeReachability(flow, MatchingId, MatchingId, BindingPhase.DisplayOverlay, out reason));

            flow.Nodes[1].IsEnabled = false;
            Assert.AreEqual(ReferenceReachability.Conditional,
                FlowReferenceAnalyzer.EvaluateNodeReachability(flow, MatchingId, CircleId, BindingPhase.ComputeInput, out reason));
            Assert.IsTrue(reason.Contains("禁用"));
        }

        [TestMethod]
        public void EvaluateNodeReachability_ConditionBranchesAndLoopBody()
        {
            var thenNode = Node("n_0003", ToolTypeIds.Matching, "Then匹配");
            var thenTail = Node("n_0004", ToolTypeIds.Delay, "Then延时");
            var elseNode = Node("n_0005", ToolTypeIds.Matching, "Else匹配");
            var condition = new ConditionBlockNode
            {
                Id = "n_0002",
                Name = "条件0",
                Then = { thenNode, thenTail },
                Else = { elseNode }
            };
            var bodyHead = Node("n_0008", ToolTypeIds.Matching, "循环匹配");
            var bodyTail = Node("n_0009", ToolTypeIds.Delay, "循环延时");
            var loop = new LoopBlockNode
            {
                Id = "n_0007",
                Name = "循环0",
                Body = { bodyHead, bodyTail }
            };
            var flow = new ProjectFlow<object> { Name = "分支与循环" };
            flow.Nodes.Add(Node("n_0001", ToolTypeIds.Camera, "图像采集0"));
            flow.Nodes.Add(condition);
            flow.Nodes.Add(Node("n_0006", ToolTypeIds.MeasureCircle, "条件后测圆"));
            flow.Nodes.Add(loop);
            flow.Nodes.Add(Node("n_0010", ToolTypeIds.MeasureCircle, "循环后测圆"));

            string reason;
            AssertReach(flow, "n_0003", "n_0006", ReferenceReachability.Conditional, "条件分支", out reason);
            AssertReach(flow, "n_0005", "n_0006", ReferenceReachability.Conditional, "条件分支", out reason);
            AssertReach(flow, "n_0003", "n_0005", ReferenceReachability.Unreachable, "互斥", out reason);
            AssertReach(flow, "n_0005", "n_0003", ReferenceReachability.Unreachable, "互斥", out reason);
            AssertReach(flow, "n_0003", "n_0004", ReferenceReachability.Conditional, "条件分支", out reason);
            AssertReach(flow, "n_0004", "n_0003", ReferenceReachability.Unreachable, "之后", out reason);
            AssertReach(flow, "n_0002", "n_0003", ReferenceReachability.Guaranteed, null, out reason);
            AssertReach(flow, "n_0003", "n_0002", ReferenceReachability.Unreachable, "之后", out reason);
            AssertReach(flow, "n_0001", "n_0003", ReferenceReachability.Guaranteed, null, out reason);
            AssertReach(flow, "n_0006", "n_0003", ReferenceReachability.Unreachable, "之后", out reason);

            AssertReach(flow, "n_0008", "n_0010", ReferenceReachability.Conditional, "循环体", out reason);
            AssertReach(flow, "n_0008", "n_0009", ReferenceReachability.Conditional, "循环体", out reason);
            AssertReach(flow, "n_0009", "n_0008", ReferenceReachability.Unreachable, "之后", out reason);
            AssertReach(flow, "n_0007", "n_0008", ReferenceReachability.Guaranteed, null, out reason);
            AssertReach(flow, "n_0008", "n_0007", ReferenceReachability.Unreachable, "之后", out reason);
            AssertReach(flow, "n_0001", "n_0008", ReferenceReachability.Guaranteed, null, out reason);
        }

        [TestMethod]
        public void AnalyzeNode_V3Flow_BuildsCandidatesByPhaseAndConditionalPortDowngrade()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateTestDescriptors();
            ProjectFlow<object> flow = BuildV3Flow();

            NodeReachabilityReport compute = FlowReferenceAnalyzer.AnalyzeNode(
                flow, CircleId, BindingPhase.ComputeInput, descriptors);

            Assert.AreEqual(CircleId, compute.TargetNodeId);
            Assert.AreEqual(BindingPhase.ComputeInput, compute.Phase);
            Assert.AreEqual(0, compute.ExistingReferences.Count);
            int expectedComputeCount = descriptors[ToolTypeIds.Camera].Outputs.Count
                + descriptors[ToolTypeIds.Matching].Outputs.Count
                + descriptors[ToolTypeIds.PositionCorrection].Outputs.Count;
            Assert.AreEqual(expectedComputeCount, compute.Candidates.Count);
            Assert.IsFalse(compute.Candidates.Any(c => c.SourceNodeId == CircleId), "ComputeInput 默认不应包含自身输出");

            LinkCandidateDescriptor cameraImage = Find(compute.Candidates, CameraId, "Image");
            Assert.AreEqual("@n_0001:Image", cameraImage.Expression);
            Assert.AreEqual("图像采集0", cameraImage.SourceNodeName);
            Assert.AreEqual("Image", cameraImage.PortDisplayName);
            Assert.AreEqual("图像", cameraImage.GroupName);
            Assert.AreEqual(ReferenceReachability.Guaranteed, cameraImage.Reachability);
            Assert.AreEqual(string.Empty, cameraImage.ReachabilityNote);

            LinkCandidateDescriptor cameraWidth = Find(compute.Candidates, CameraId, "Width");
            Assert.AreEqual("px", cameraWidth.Unit);

            LinkCandidateDescriptor matchingPhi = Find(compute.Candidates, MatchingId, "Phi");
            Assert.AreEqual("rad", matchingPhi.Unit);
            Assert.AreEqual("位姿", matchingPhi.GroupName);

            LinkCandidateDescriptor conditionalOutput = Find(compute.Candidates, PositionId, "Image");
            Assert.IsTrue(conditionalOutput.IsConditionalOutput);
            Assert.AreEqual(ReferenceReachability.Conditional, conditionalOutput.Reachability);
            Assert.IsFalse(string.IsNullOrEmpty(conditionalOutput.ReachabilityNote));

            LinkCandidateDescriptor regularOutput = Find(compute.Candidates, PositionId, "OffsetX");
            Assert.AreEqual(ReferenceReachability.Guaranteed, regularOutput.Reachability);
            Assert.AreEqual("px", regularOutput.Unit);
            Assert.AreEqual("偏移", regularOutput.GroupName);

            NodeReachabilityReport withUnreachable = FlowReferenceAnalyzer.AnalyzeNode(
                flow, MatchingId, BindingPhase.ComputeInput, descriptors, true);
            int totalOutputs = 0;
            foreach (ProjectNode flowNode in flow.Nodes)
            {
                totalOutputs += descriptors[flowNode.ToolTypeId].Outputs.Count;
            }

            Assert.AreEqual(totalOutputs, withUnreachable.Candidates.Count);
            Assert.AreEqual(ReferenceReachability.Unreachable, Find(withUnreachable.Candidates, MatchingId, "Coord").Reachability);
            Assert.AreEqual(ReferenceReachability.Unreachable, Find(withUnreachable.Candidates, CircleId, "CenterX").Reachability);
            Assert.AreEqual(ReferenceReachability.Guaranteed, Find(withUnreachable.Candidates, CameraId, "Image").Reachability);

            NodeReachabilityReport defaultMatching = FlowReferenceAnalyzer.AnalyzeNode(
                flow, MatchingId, BindingPhase.ComputeInput, descriptors, false);
            Assert.IsFalse(defaultMatching.Candidates.Any(c => c.SourceNodeId == MatchingId));
            Assert.IsFalse(defaultMatching.Candidates.Any(c => c.SourceNodeId == CircleId));
            Assert.IsFalse(defaultMatching.Candidates.Any(c => !c.IsVariable && c.SourceNodeId == MatchingId && c.PortName == "Coord"));

            NodeReachabilityReport overlay = FlowReferenceAnalyzer.AnalyzeNode(
                flow, CircleId, BindingPhase.DisplayOverlay, descriptors);
            List<LinkCandidateDescriptor> selfCandidates = overlay.Candidates
                .Where(c => c.SourceNodeId == CircleId).ToList();
            Assert.AreEqual(descriptors[ToolTypeIds.MeasureCircle].Outputs.Count, selfCandidates.Count);
            foreach (LinkCandidateDescriptor candidate in selfCandidates)
            {
                Assert.AreEqual(ReferenceReachability.SelfOutput, candidate.Reachability);
                Assert.AreEqual("@n_0004:" + candidate.PortName, candidate.Expression);
            }

            NodeReachabilityReport missing = FlowReferenceAnalyzer.AnalyzeNode(
                flow, "not_exists", BindingPhase.ComputeInput, descriptors);
            Assert.AreEqual("not_exists", missing.TargetNodeId);
            Assert.AreEqual(0, missing.Candidates.Count);
            Assert.AreEqual(0, missing.ExistingReferences.Count);
        }

        [TestMethod]
        public void AnalyzeNode_ExistingReferences_ReportConditionalSelfDanglingAndLegacyDiagnostics()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateTestDescriptors();
            ProjectFlow<object> flow = BuildV3Flow();

            NodeReachabilityReport report = FlowReferenceAnalyzer.AnalyzeNode(
                flow, MatchingId, BindingPhase.ComputeInput, descriptors);
            Assert.AreEqual(1, report.ExistingReferences.Count);
            NodeInputReference upstream = report.ExistingReferences[0];
            Assert.AreEqual(MatchingId, upstream.SourceNodeId);
            Assert.AreEqual("Parameters.mImages", upstream.ParameterPath);
            Assert.AreEqual("@n_0001:Image", upstream.RawText);
            Assert.IsFalse(upstream.IsVariable);
            Assert.AreEqual(CameraId, upstream.TargetNodeId);
            Assert.AreEqual("Image", upstream.TargetPortName);
            Assert.AreEqual(ReferenceReachability.Guaranteed, upstream.Reachability);
            Assert.AreEqual(string.Empty, upstream.DiagnosticMessage);

            var selfCompute = Node(CircleId, ToolTypeIds.MeasureCircle, "测圆0", new JObject
            {
                ["mImages"] = "@n_0004:Image",
                ["mCoordName"] = "@n_0003:Image"
            });
            flow.Nodes[3] = selfCompute;
            NodeReachabilityReport computeReport = FlowReferenceAnalyzer.AnalyzeNode(
                flow, CircleId, BindingPhase.ComputeInput, descriptors);
            NodeInputReference selfRef = computeReport.ExistingReferences.Single(r => r.RawText == "@n_0004:Image");
            Assert.AreEqual(ReferenceReachability.Unreachable, selfRef.Reachability);
            Assert.IsTrue(selfRef.DiagnosticMessage.Contains("自身"));
            NodeInputReference conditionalRef = computeReport.ExistingReferences.Single(r => r.RawText == "@n_0003:Image");
            Assert.AreEqual(ReferenceReachability.Conditional, conditionalRef.Reachability);
            Assert.IsTrue(conditionalRef.DiagnosticMessage.Contains("条件输出"));

            NodeReachabilityReport overlayReport = FlowReferenceAnalyzer.AnalyzeNode(
                flow, CircleId, BindingPhase.DisplayOverlay, descriptors);
            NodeInputReference selfOverlay = overlayReport.ExistingReferences.Single(r => r.RawText == "@n_0004:Image");
            Assert.AreEqual(ReferenceReachability.SelfOutput, selfOverlay.Reachability);
            Assert.AreEqual(string.Empty, selfOverlay.DiagnosticMessage);

            var danglingNode = Node(MatchingId, ToolTypeIds.Matching, "模板匹配0", new JObject
            {
                ["mImages"] = "@n_9999:Image",
                ["mStarX"] = "@bad",
                ["mStarY"] = "图像采集0:Image"
            });
            flow.Nodes[1] = danglingNode;
            NodeReachabilityReport dangling = FlowReferenceAnalyzer.AnalyzeNode(
                flow, MatchingId, BindingPhase.ComputeInput, descriptors);
            NodeInputReference missingNode = dangling.ExistingReferences.Single(r => r.ParameterPath == "Parameters.mImages");
            Assert.AreEqual(ReferenceReachability.Unreachable, missingNode.Reachability);
            Assert.IsTrue(missingNode.DiagnosticMessage.Contains("不存在"));
            NodeInputReference malformed = dangling.ExistingReferences.Single(r => r.ParameterPath == "Parameters.mStarX");
            Assert.AreEqual(ReferenceReachability.Unreachable, malformed.Reachability);
            Assert.IsTrue(malformed.DiagnosticMessage.Contains("格式无效"));
            NodeInputReference legacyInV3 = dangling.ExistingReferences.Single(r => r.ParameterPath == "Parameters.mStarY");
            Assert.AreEqual(ReferenceReachability.Unreachable, legacyInV3.Reachability);
            Assert.IsTrue(legacyInV3.DiagnosticMessage.Contains("schemaVersion 3"));
        }

        [TestMethod]
        public void AnalyzeNode_LegacyFlowWithoutIds_UsesNamePortExpressionsAndResolvesByName()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateTestDescriptors();
            var flow = new ProjectFlow<object> { Name = "legacy" };
            flow.Variables.Numbers["scale"] = 1.5;
            flow.Nodes.Add(Node(null, ToolTypeIds.Camera, "图像采集0"));
            flow.Nodes.Add(Node(null, ToolTypeIds.Matching, "模板匹配0", new JObject
            {
                ["mImages"] = "图像采集0:Image"
            }));

            NodeReachabilityReport report = FlowReferenceAnalyzer.AnalyzeNode(
                flow, "模板匹配0", BindingPhase.ComputeInput, descriptors);
            Assert.AreEqual("模板匹配0", report.TargetNodeId);
            LinkCandidateDescriptor camera = Find(report.Candidates, "图像采集0", "Image");
            Assert.AreEqual("图像采集0:Image", camera.Expression);
            Assert.AreEqual(ReferenceReachability.Guaranteed, camera.Reachability);
            Assert.IsTrue(report.Candidates.Any(c => c.IsVariable && c.Expression == "$scale"));

            NodeInputReference existing = report.ExistingReferences.Single();
            Assert.AreEqual("图像采集0", existing.TargetNodeId);
            Assert.AreEqual("Image", existing.TargetPortName);
            Assert.AreEqual(ReferenceReachability.Guaranteed, existing.Reachability);

            string reason;
            Assert.AreEqual(ReferenceReachability.Guaranteed,
                FlowReferenceAnalyzer.EvaluateNodeReachability(flow, "图像采集0", "模板匹配0", BindingPhase.ComputeInput, out reason));
        }

        [TestMethod]
        public void AnalyzeNode_AppendsFlowVariablesAsCandidatesAndExtractsVariableReferences()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateTestDescriptors();
            var flow = new ProjectFlow<object> { Name = "变量候选" };
            flow.Variables.Numbers["offset"] = 1.5;
            flow.Variables.Integers["count"] = 2;
            flow.Variables.Flags["enabled"] = true;
            flow.Variables.Text["label"] = "A";
            flow.Nodes.Add(Node(CameraId, ToolTypeIds.Camera, "图像采集0"));
            flow.Nodes.Add(Node(MatchingId, ToolTypeIds.DataCompute, "数据计算0", new JObject
            {
                ["expression"] = "$offset + @n_0001:Image"
            }));

            NodeReachabilityReport report = FlowReferenceAnalyzer.AnalyzeNode(
                flow, MatchingId, BindingPhase.ComputeInput, descriptors);
            List<LinkCandidateDescriptor> variables = report.Candidates.Where(c => c.IsVariable).ToList();
            Assert.AreEqual(4, variables.Count);
            CollectionAssert.AreEqual(new[] { "count", "enabled", "label", "offset" }, variables.Select(v => v.PortName).ToList());
            foreach (LinkCandidateDescriptor variable in variables)
            {
                Assert.AreEqual("$Variables", variable.SourceNodeId);
                Assert.AreEqual("流程变量", variable.SourceNodeName);
                Assert.AreEqual("流程变量", variable.GroupName);
                Assert.AreEqual("$" + variable.PortName, variable.Expression);
                Assert.AreEqual(ReferenceReachability.Guaranteed, variable.Reachability);
            }

            Assert.AreEqual(ToolPortValueKind.Integer, variables[0].ValueKind);
            Assert.AreEqual(ToolPortValueKind.Boolean, variables[1].ValueKind);
            Assert.AreEqual(ToolPortValueKind.Text, variables[2].ValueKind);
            Assert.AreEqual(ToolPortValueKind.Number, variables[3].ValueKind);
            Assert.AreEqual(1, report.ExistingReferences.Count(r => r.IsVariable));
            NodeInputReference variableRef = report.ExistingReferences.Single(r => r.IsVariable);
            Assert.AreEqual("$offset", variableRef.RawText);
            Assert.AreEqual("offset", variableRef.TargetPortName);
            Assert.AreEqual(string.Empty, variableRef.TargetNodeId);
            Assert.AreEqual(ReferenceReachability.Guaranteed, variableRef.Reachability);
            Assert.AreEqual(string.Empty, variableRef.DiagnosticMessage);
        }

        [TestMethod]
        public void ExtractNodeReferences_AllFifteenBuiltInTools_UseStructuredSchema()
        {
            const string refImage = "@n_0001:Image";
            const string varRef = "$gain";

            AssertExtraction(ToolTypeIds.Camera, new JObject
            {
                ["mLikeDistCal"] = refImage,
                ["mLikeMeasCal"] = varRef
            }, 2, 1);

            AssertExtraction(ToolTypeIds.Matching, new JObject
            {
                ["mImages"] = refImage,
                ["mLinkRoi"] = refImage,
                ["mStarX"] = refImage,
                ["mStarY"] = refImage,
                ["mEndX"] = refImage,
                ["mEndY"] = refImage
            }, 6, 0);

            AssertExtraction(ToolTypeIds.PositionCorrection, new JObject
            {
                ["mImages"] = refImage,
                ["mCoordName"] = refImage,
                ["mPositionX"] = refImage,
                ["mPositionY"] = refImage,
                ["mPositionPhi"] = refImage
            }, 5, 0);

            AssertExtraction(ToolTypeIds.MeasureCircle, new JObject
            {
                ["mImages"] = refImage,
                ["mCoordName"] = refImage
            }, 2, 0);

            AssertExtraction(ToolTypeIds.BuildPp, new JObject
            {
                ["mImages"] = refImage,
                ["mPointX1"] = refImage,
                ["mPointY1"] = refImage,
                ["mPointX2"] = refImage,
                ["mPointY2"] = refImage
            }, 5, 0);

            AssertExtraction(ToolTypeIds.CreateROI, new JObject
            {
                ["mImages"] = refImage,
                ["mCoordName"] = refImage,
                ["mCentreX"] = refImage,
                ["mCentreY"] = refImage
            }, 4, 0);

            AssertExtraction(ToolTypeIds.LumaCheck, new JObject
            {
                ["mImages"] = refImage,
                ["mRoi"] = refImage
            }, 2, 0);

            AssertExtraction(ToolTypeIds.MeasureCalib, new JObject
            {
                ["mImages"] = refImage
            }, 1, 0);

            AssertExtraction(ToolTypeIds.CalibCoord, new JObject
            {
                ["mInputX"] = refImage,
                ["mInputY"] = refImage
            }, 2, 0);

            AssertExtraction(ToolTypeIds.AffineTransform, new JObject
            {
                ["mImages"] = refImage,
                ["mFormX"] = refImage,
                ["mFormY"] = refImage,
                ["mFormR"] = refImage,
                ["mToX"] = refImage,
                ["mToY"] = refImage,
                ["mToR"] = refImage,
                ["mMapPointX"] = refImage,
                ["mMapPointY"] = refImage
            }, 9, 0);

            AssertExtraction(ToolTypeIds.Condition, new JObject
            {
                ["mFuncStr1"] = refImage,
                ["mFuncData1"] = refImage,
                ["mFuncStr2"] = refImage,
                ["mFuncData2"] = refImage
            }, 4, 0);

            AssertExtraction(ToolTypeIds.Loop, new JObject
            {
                ["mStarStr"] = refImage,
                ["mOverStr"] = refImage
            }, 2, 0);

            IReadOnlyList<NodeInputReference> assignRefs = ExtractAssignAndDataCompute();
            Assert.AreEqual(3, assignRefs.Count);
            Assert.AreEqual("Parameters.value", assignRefs[0].ParameterPath);
            Assert.AreEqual("Parameters.mChar_Info[0].Link1", assignRefs[1].ParameterPath);
            Assert.AreEqual("Parameters.mChar_Info[0].Link2", assignRefs[2].ParameterPath);
            Assert.IsTrue(assignRefs[2].IsVariable);
            Assert.AreEqual("gain", assignRefs[2].TargetPortName);

            IReadOnlyList<NodeInputReference> computeRefs = ExtractDataCompute();
            Assert.AreEqual(3, computeRefs.Count);
            Assert.AreEqual("Parameters.expression", computeRefs[0].ParameterPath);
            Assert.AreEqual("@n_0001:Image", computeRefs[0].RawText);
            Assert.AreEqual("Parameters.expression", computeRefs[1].ParameterPath);
            Assert.IsTrue(computeRefs[1].IsVariable);
            Assert.AreEqual("gain", computeRefs[1].TargetPortName);
            Assert.AreEqual("Parameters.operations[0].Link1", computeRefs[2].ParameterPath);

            AssertExtraction(ToolTypeIds.Delay, new JObject { ["durationMs"] = 100 }, 0, 0);
        }

        [TestMethod]
        public void ExtractNodeReferences_DraftNodeNotInFlow_ResolvesUpstreamAndSelfRules()
        {
            Dictionary<string, VisionToolDescriptor> descriptors = CreateTestDescriptors();
            ProjectFlow<object> flow = BuildV3Flow();

            var draft = Node("n_0100", ToolTypeIds.MeasureCircle, "草稿测圆", new JObject
            {
                ["mImages"] = "@n_0001:Image",
                ["mCoordName"] = "@n_0003:Coord"
            });
            IReadOnlyList<NodeInputReference> draftRefs = FlowReferenceAnalyzer.ExtractNodeReferences(
                flow, draft, BindingPhase.ComputeInput, descriptors);
            Assert.AreEqual(2, draftRefs.Count);
            Assert.AreEqual(CameraId, draftRefs[0].TargetNodeId);
            Assert.AreEqual(ReferenceReachability.Guaranteed, draftRefs[0].Reachability);
            Assert.AreEqual(string.Empty, draftRefs[0].DiagnosticMessage);
            Assert.AreEqual(PositionId, draftRefs[1].TargetNodeId);
            Assert.AreEqual(ReferenceReachability.Guaranteed, draftRefs[1].Reachability);

            var selfDraft = Node(MatchingId, ToolTypeIds.Matching, "模板匹配0", new JObject
            {
                ["mImages"] = "@n_0002:Overlays"
            });
            IReadOnlyList<NodeInputReference> computeRefs = FlowReferenceAnalyzer.ExtractNodeReferences(
                flow, selfDraft, BindingPhase.ComputeInput, descriptors);
            Assert.AreEqual(ReferenceReachability.Unreachable, computeRefs.Single().Reachability);
            Assert.IsTrue(computeRefs.Single().DiagnosticMessage.Contains("自身"));

            IReadOnlyList<NodeInputReference> overlayRefs = FlowReferenceAnalyzer.ExtractNodeReferences(
                flow, selfDraft, BindingPhase.DisplayOverlay, descriptors);
            Assert.AreEqual(ReferenceReachability.SelfOutput, overlayRefs.Single().Reachability);
            Assert.AreEqual(string.Empty, overlayRefs.Single().DiagnosticMessage);
        }

        [TestMethod]
        public void ExtractNodeReferences_IgnoresUnconfiguredSentinelsAndUnknownTools()
        {
            var flow = new ProjectFlow<object> { Name = "占位与未知工具" };
            flow.Nodes.Add(Node(CameraId, ToolTypeIds.Camera, "图像采集0"));
            var matching = Node(MatchingId, ToolTypeIds.Matching, "模板匹配0", new JObject
            {
                ["mImages"] = "数据链接",
                ["mStarX"] = "链接数据",
                ["mEndX"] = "0"
            });
            flow.Nodes.Add(matching);
            IReadOnlyList<NodeInputReference> refs = FlowReferenceAnalyzer.ExtractNodeReferences(
                flow, matching, BindingPhase.ComputeInput, null);
            Assert.AreEqual(0, refs.Count);

            var custom = Node("n_0003", "CustomTool", "自定义0", new JObject
            {
                ["mImages"] = "@n_0001:Image"
            });
            IReadOnlyList<NodeInputReference> customRefs = FlowReferenceAnalyzer.ExtractNodeReferences(
                flow, custom, BindingPhase.ComputeInput, null);
            Assert.AreEqual(0, customRefs.Count);
        }

        [TestMethod]
        public void ParameterValidationContracts_ResultAndValidators_BehaveDeterministically()
        {
            Assert.IsTrue(ParameterValidationResult.Valid.IsValid);
            Assert.AreEqual(0, ParameterValidationResult.Valid.Issues.Count);
            Assert.IsNull(ParameterValidationResult.Valid.FirstError);
            Assert.AreSame(ParameterValidationResult.Valid, ParameterValidationResult.FromIssues());

            var warning = new ParameterValidationIssue("mMinScore", "basic", ParameterValidationSeverity.Warning, "W001", "分数偏低");
            var errorOne = new ParameterValidationIssue("mImages", "basic", ParameterValidationSeverity.Error, "E001", "缺少图像");
            var errorTwo = new ParameterValidationIssue("mMaxOffsetX", "run", ParameterValidationSeverity.Error, "E002", "超出范围");
            var result = new ParameterValidationResult(new[] { warning, errorOne, errorTwo });
            Assert.IsFalse(result.IsValid);
            Assert.AreEqual(3, result.Issues.Count);
            Assert.AreSame(errorOne, result.FirstError);
            Assert.AreEqual("mImages", result.FirstError.FieldKey);

            var warningOnly = ParameterValidationResult.FromIssues(warning);
            Assert.IsTrue(warningOnly.IsValid);
            Assert.IsNull(warningOnly.FirstError);
            Assert.AreEqual(1, warningOnly.Issues.Count);

            IParameterRowValidator required = new RequiredNumberValidator();
            Assert.IsNull(required.Validate("mMinScore", "basic", 0.6));
            Assert.IsNull(required.Validate("mMinScore", "basic", " 12.5 "));
            Assert.IsNull(required.Validate("mMinScore", "basic", 3));
            Assert.IsNull(required.Validate("mMinScore", "basic", new JValue(2.5)));
            AssertError(required.Validate("mMinScore", "basic", null), "mMinScore", "basic", "PARAM_REQUIRED_NUMBER");
            AssertError(required.Validate("mMinScore", "basic", "   "), "mMinScore", "basic", "PARAM_REQUIRED_NUMBER");
            AssertError(required.Validate("mMinScore", "basic", "abc"), "mMinScore", "basic", "PARAM_REQUIRED_NUMBER");
            AssertError(required.Validate("mMinScore", "basic", double.NaN), "mMinScore", "basic", "PARAM_REQUIRED_NUMBER");
            AssertError(required.Validate("mMinScore", "basic", double.PositiveInfinity), "mMinScore", "basic", "PARAM_REQUIRED_NUMBER");
            AssertError(required.Validate("mFlag", "basic", true), "mFlag", "basic", "PARAM_REQUIRED_NUMBER");
            AssertError(required.Validate("mMinScore", "basic", JValue.CreateNull()), "mMinScore", "basic", "PARAM_REQUIRED_NUMBER");

            IParameterRowValidator range = new NumberRangeValidator(0.0, 1.0);
            Assert.IsNull(range.Validate("mMinScore", "basic", 0.0));
            Assert.IsNull(range.Validate("mMinScore", "basic", 1.0));
            Assert.IsNull(range.Validate("mMinScore", "basic", "0.75"));
            ParameterValidationIssue low = range.Validate("mMinScore", "basic", -0.1);
            AssertError(low, "mMinScore", "basic", "PARAM_OUT_OF_RANGE");
            Assert.IsTrue(low.Message.Contains("范围"));
            AssertError(range.Validate("mMinScore", "basic", 1.1), "mMinScore", "basic", "PARAM_OUT_OF_RANGE");
            AssertError(range.Validate("mMinScore", "basic", null), "mMinScore", "basic", "PARAM_REQUIRED_NUMBER");
            AssertError(range.Validate("mMinScore", "basic", "NaN"), "mMinScore", "basic", "PARAM_REQUIRED_NUMBER");

            IParameterRowValidator exclusive = new NumberRangeValidator(0.0, 1.0, false, false, false);
            Assert.IsNull(exclusive.Validate("mRatio", "run", null));
            Assert.IsNull(exclusive.Validate("mRatio", "run", string.Empty));
            AssertError(exclusive.Validate("mRatio", "run", 0.0), "mRatio", "run", "PARAM_OUT_OF_RANGE");
            AssertError(exclusive.Validate("mRatio", "run", 1.0), "mRatio", "run", "PARAM_OUT_OF_RANGE");
            Assert.IsNull(exclusive.Validate("mRatio", "run", 0.5));

            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new NumberRangeValidator(2.0, 1.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new NumberRangeValidator(double.NaN, 1.0));
        }

        private static ProjectFlow<object> BuildV3Flow()
        {
            var flow = new ProjectFlow<object> { Name = "v3" };
            flow.Nodes.Add(Node(CameraId, ToolTypeIds.Camera, "图像采集0"));
            flow.Nodes.Add(Node(MatchingId, ToolTypeIds.Matching, "模板匹配0", new JObject
            {
                ["mImages"] = "@n_0001:Image"
            }));
            flow.Nodes.Add(Node(PositionId, ToolTypeIds.PositionCorrection, "位置修正0"));
            flow.Nodes.Add(Node(CircleId, ToolTypeIds.MeasureCircle, "测圆0"));
            return flow;
        }

        private static ProjectNode Node(string id, string toolTypeId, string name, JObject parameters = null)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = toolTypeId,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
        }

        private static PortDescriptor Port(
            string name,
            ToolPortValueKind kind,
            string unit = "",
            bool isConditional = false,
            string groupName = "")
        {
            return new PortDescriptor(name, name, kind, unit, isConditional, groupName);
        }

        private static Dictionary<string, VisionToolDescriptor> CreateTestDescriptors()
        {
            var map = new Dictionary<string, VisionToolDescriptor>(StringComparer.Ordinal);
            map[ToolTypeIds.Camera] = new VisionToolDescriptor(
                ToolTypeIds.Camera, "采集", "图像采集", null, null,
                new[]
                {
                    Port("Image", ToolPortValueKind.Image, "", false, "图像"),
                    Port("Width", ToolPortValueKind.Integer, "px", false, "图像")
                }, null);
            map[ToolTypeIds.Matching] = new VisionToolDescriptor(
                ToolTypeIds.Matching, "定位", "模板匹配",
                null,
                new[] { Port("Image", ToolPortValueKind.Image, "", false, "输入") },
                new[]
                {
                    Port("Coord", ToolPortValueKind.Pose, "", false, "位姿"),
                    Port("X", ToolPortValueKind.Number, "px", false, "位姿"),
                    Port("Phi", ToolPortValueKind.Number, "rad", false, "位姿"),
                    Port("Overlays", ToolPortValueKind.Any, "", false, "叠加")
                }, null);
            map[ToolTypeIds.PositionCorrection] = new VisionToolDescriptor(
                ToolTypeIds.PositionCorrection, "定位", "位置修正",
                null,
                new[] { Port("Image", ToolPortValueKind.Image, "", false, "输入") },
                new[]
                {
                    Port("Image", ToolPortValueKind.Image, "", true, "图像"),
                    Port("X", ToolPortValueKind.Number, "px", false, "位姿"),
                    Port("OffsetX", ToolPortValueKind.Number, "px", false, "偏移"),
                    Port("Result", ToolPortValueKind.Boolean, "", false, "结果")
                }, null);
            map[ToolTypeIds.MeasureCircle] = new VisionToolDescriptor(
                ToolTypeIds.MeasureCircle, "测量", "测圆",
                null,
                new[] { Port("Image", ToolPortValueKind.Image, "", false, "输入") },
                new[]
                {
                    Port("CenterX", ToolPortValueKind.Number, "px", false, "圆心"),
                    Port("CenterY", ToolPortValueKind.Number, "px", false, "圆心"),
                    Port("Radius", ToolPortValueKind.Number, "px", false, "圆心"),
                    Port("Circle", ToolPortValueKind.Circle, "", false, "结果"),
                    Port("Overlays", ToolPortValueKind.Any, "", false, "叠加")
                }, null);
            map[ToolTypeIds.DataCompute] = new VisionToolDescriptor(
                ToolTypeIds.DataCompute, "数据", "数据计算",
                null,
                new[] { Port("Value", ToolPortValueKind.Any, "", false, "输入") },
                new[] { Port("Result", ToolPortValueKind.Number, "", false, "结果") }, null);
            map[ToolTypeIds.Delay] = new VisionToolDescriptor(
                ToolTypeIds.Delay, "控制", "延时",
                null,
                new[] { Port("Duration", ToolPortValueKind.Number, "ms", false, "参数") },
                null, null);
            return map;
        }

        private static LinkCandidateDescriptor Find(
            IReadOnlyList<LinkCandidateDescriptor> candidates,
            string sourceNodeId,
            string portName)
        {
            LinkCandidateDescriptor found = candidates.FirstOrDefault(c =>
                !c.IsVariable && c.SourceNodeId == sourceNodeId && c.PortName == portName);
            Assert.IsNotNull(found, "未找到候选：" + sourceNodeId + ":" + portName);
            return found;
        }

        private static void AssertReach(
            ProjectFlow<object> flow,
            string producerId,
            string consumerId,
            ReferenceReachability expected,
            string expectedReasonPart,
            out string reason)
        {
            ReferenceReachability actual = FlowReferenceAnalyzer.EvaluateNodeReachability(
                flow, producerId, consumerId, BindingPhase.ComputeInput, out reason);
            Assert.AreEqual(expected, actual, producerId + " -> " + consumerId);
            if (expectedReasonPart == null)
            {
                Assert.AreEqual(string.Empty, reason, producerId + " -> " + consumerId);
            }
            else
            {
                Assert.IsTrue(reason.Contains(expectedReasonPart),
                    producerId + " -> " + consumerId + " 原因应包含 " + expectedReasonPart + "，实际：" + reason);
            }
        }

        private static void AssertPort(
            VisionToolDescriptor descriptor,
            bool input,
            string portName,
            string expectedUnit,
            string expectedGroup,
            bool expectedConditional)
        {
            IReadOnlyList<PortDescriptor> ports = input ? descriptor.Inputs : descriptor.Outputs;
            PortDescriptor port = ports.SingleOrDefault(p => p.Name == portName);
            Assert.IsNotNull(port, descriptor.ToolTypeId + " 缺少端口 " + portName);
            Assert.AreEqual(expectedUnit, port.Unit, descriptor.ToolTypeId + "." + portName + " 单位");
            Assert.AreEqual(expectedGroup, port.GroupName, descriptor.ToolTypeId + "." + portName + " 分组");
            Assert.AreEqual(expectedConditional, port.IsConditional, descriptor.ToolTypeId + "." + portName + " 条件输出标志");
        }

        private static void AssertDefaultsUnchanged(Dictionary<string, VisionToolDescriptor> descriptors)
        {
            JObject camera = descriptors[ToolTypeIds.Camera].CreateDefaultParameters();
            Assert.AreEqual("指定图像", (string)camera["mImageSource"]);
            Assert.AreEqual("None", (string)camera["mCameraNo"]);
            Assert.AreEqual("数据链接", (string)camera["mLikeDistCal"]);

            JObject matching = descriptors[ToolTypeIds.Matching].CreateDefaultParameters();
            Assert.AreEqual(0.6, (double)matching["mMinScore"]);
            Assert.AreEqual(1, (int)matching["mMathNumb"]);

            JObject position = descriptors[ToolTypeIds.PositionCorrection].CreateDefaultParameters();
            Assert.AreEqual("数据链接", (string)position["mCoordName"]);
            Assert.AreEqual(true, (bool)position["mAngleInDegrees"]);
            Assert.AreEqual(0.0, (double)position["mMaxOffsetX"]);

            JObject circle = descriptors[ToolTypeIds.MeasureCircle].CreateDefaultParameters();
            Assert.AreEqual("数据链接", (string)circle["mCoordName"]);

            JObject buildPp = descriptors[ToolTypeIds.BuildPp].CreateDefaultParameters();
            Assert.AreEqual(string.Empty, (string)buildPp["mPointX1"]);
            Assert.AreEqual(string.Empty, (string)buildPp["mPointY2"]);

            JObject createRoi = descriptors[ToolTypeIds.CreateROI].CreateDefaultParameters();
            Assert.AreEqual(1, (int)createRoi["mROIType"]);
            Assert.IsTrue((bool)createRoi["mCropImage"]);
            Assert.AreEqual("数据链接", (string)createRoi["mCentreX"]);

            JObject luma = descriptors[ToolTypeIds.LumaCheck].CreateDefaultParameters();
            Assert.AreEqual(0.0, (double)luma["mMinThreshod"]);
            Assert.AreEqual(255.0, (double)luma["mMaxThreshod"]);

            JObject calib = descriptors[ToolTypeIds.MeasureCalib].CreateDefaultParameters();
            Assert.AreEqual(0, (int)calib["BoardType"]);
            Assert.AreEqual(60.0, (double)calib["Threshold"]);
            Assert.AreEqual(1.0, (double)calib["Distance"]);

            JObject calibCoord = descriptors[ToolTypeIds.CalibCoord].CreateDefaultParameters();
            Assert.AreEqual(string.Empty, (string)calibCoord["mImages"]);

            JObject affine = descriptors[ToolTypeIds.AffineTransform].CreateDefaultParameters();
            Assert.AreEqual("0", (string)affine["mFormX"]);
            Assert.AreEqual("数据链接", (string)affine["mMapPointX"]);

            JObject condition = descriptors[ToolTypeIds.Condition].CreateDefaultParameters();
            Assert.AreEqual("等于", (string)condition["mFuncType1"]);

            JObject loop = descriptors[ToolTypeIds.Loop].CreateDefaultParameters();
            Assert.AreEqual(0, loop.Count);

            JObject assign = descriptors[ToolTypeIds.Assign].CreateDefaultParameters();
            Assert.AreEqual(string.Empty, (string)assign["target"]);
            Assert.AreEqual(0.0, (double)assign["value"]);

            JObject dataCompute = descriptors[ToolTypeIds.DataCompute].CreateDefaultParameters();
            Assert.AreEqual("0", (string)dataCompute["expression"]);

            JObject delay = descriptors[ToolTypeIds.Delay].CreateDefaultParameters();
            Assert.AreEqual(100, (int)delay["durationMs"]);
        }

        private static void AssertExtraction(
            string toolTypeId,
            JObject parameters,
            int expectedCount,
            int expectedVariables)
        {
            var flow = new ProjectFlow<object> { Name = "提取-" + toolTypeId };
            flow.Nodes.Add(Node(CameraId, ToolTypeIds.Camera, "图像采集0"));
            var owner = Node("n_0099", toolTypeId, toolTypeId + "0", parameters);
            flow.Nodes.Add(owner);

            IReadOnlyList<NodeInputReference> refs = FlowReferenceAnalyzer.ExtractNodeReferences(
                flow, owner, BindingPhase.ComputeInput, null);
            Assert.AreEqual(expectedCount, refs.Count, toolTypeId + " 引用提取数量");
            Assert.AreEqual(expectedVariables, refs.Count(r => r.IsVariable), toolTypeId + " 变量引用数量");
            foreach (NodeInputReference reference in refs)
            {
                Assert.AreEqual("n_0099", reference.SourceNodeId, toolTypeId);
                Assert.IsTrue(reference.ParameterPath.StartsWith("Parameters.", StringComparison.Ordinal), toolTypeId);
                if (reference.IsVariable)
                {
                    Assert.AreEqual(string.Empty, reference.TargetNodeId, toolTypeId);
                    Assert.AreEqual("gain", reference.TargetPortName, toolTypeId);
                    Assert.AreEqual(ReferenceReachability.Guaranteed, reference.Reachability, toolTypeId);
                }
                else
                {
                    Assert.AreEqual(CameraId, reference.TargetNodeId, toolTypeId);
                    Assert.AreEqual(ReferenceReachability.Guaranteed, reference.Reachability, toolTypeId);
                    Assert.AreEqual(string.Empty, reference.DiagnosticMessage, toolTypeId);
                }
            }
        }

        private static IReadOnlyList<NodeInputReference> ExtractAssignAndDataCompute()
        {
            var flow = new ProjectFlow<object> { Name = "Assign提取" };
            flow.Nodes.Add(Node(CameraId, ToolTypeIds.Camera, "图像采集0"));
            var owner = Node("n_0099", ToolTypeIds.Assign, "变量赋值0", new JObject
            {
                ["value"] = "@n_0001:Image",
                ["mChar_Info"] = new JArray
                {
                    new JObject
                    {
                        ["Link1"] = "@n_0001:Image",
                        ["Link2"] = "$gain"
                    }
                }
            });
            flow.Nodes.Add(owner);
            return FlowReferenceAnalyzer.ExtractNodeReferences(flow, owner, BindingPhase.ComputeInput, null);
        }

        private static IReadOnlyList<NodeInputReference> ExtractDataCompute()
        {
            var flow = new ProjectFlow<object> { Name = "DataCompute提取" };
            flow.Nodes.Add(Node(CameraId, ToolTypeIds.Camera, "图像采集0"));
            var owner = Node("n_0099", ToolTypeIds.DataCompute, "数据计算0", new JObject
            {
                ["expression"] = "@n_0001:Image + $gain",
                ["operations"] = new JArray
                {
                    new JObject { ["Link1"] = "@n_0001:Image" }
                }
            });
            flow.Nodes.Add(owner);
            return FlowReferenceAnalyzer.ExtractNodeReferences(flow, owner, BindingPhase.ComputeInput, null);
        }

        private static void AssertError(
            ParameterValidationIssue issue,
            string fieldKey,
            string tabKey,
            string errorCode)
        {
            Assert.IsNotNull(issue, "应返回校验问题");
            Assert.AreEqual(ParameterValidationSeverity.Error, issue.Severity);
            Assert.AreEqual(fieldKey, issue.FieldKey);
            Assert.AreEqual(tabKey, issue.TabKey);
            Assert.AreEqual(errorCode, issue.ErrorCode);
            Assert.IsFalse(string.IsNullOrWhiteSpace(issue.Message));
        }
    }
}
