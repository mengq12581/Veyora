using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Devices;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Platform.FlowAdapters;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.FlowAdapters;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Tests.Platform
{
    /// <summary>
    /// 目录完整性、真实输出端口一致性、默认参数实际绑定、统一模块注册与注册事务性回归。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class PlatformToolCatalogTests
    {
        private const string MatchingNodeName = "模板匹配0";

        [TestMethod]
        public void TempRootResolver_HandlesEmptyEnvironmentAndEDriveConstraint()
        {
            string oldTemp = Environment.GetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT");
            string oldBaseline = Environment.GetEnvironmentVariable("VEYORA_BASELINE");
            try
            {
                Environment.SetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT", string.Empty);
                Assert.AreEqual(Path.GetFullPath(PlatformTestKit.DefaultTempRoot), PlatformTestKit.ResolveTempRoot());
                Environment.SetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT", "   ");
                Assert.AreEqual(Path.GetFullPath(PlatformTestKit.DefaultTempRoot), PlatformTestKit.ResolveTempRoot());
                Environment.SetEnvironmentVariable("VEYORA_BASELINE", string.Empty);
                Assert.AreEqual(Path.GetFullPath(PlatformTestKit.DefaultBaselineRoot), PlatformTestKit.ResolveBaselineRoot());

                Environment.SetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT", @"E:\jst\6418-bot-work\B0\custom-temp");
                Assert.AreEqual(@"E:\jst\6418-bot-work\B0\custom-temp", PlatformTestKit.ResolveTempRoot());
                Environment.SetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT", @"C:\temp");
                Assert.ThrowsException<InvalidOperationException>(() => PlatformTestKit.ResolveTempRoot());
            }
            finally
            {
                Environment.SetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT", oldTemp);
                Environment.SetEnvironmentVariable("VEYORA_BASELINE", oldBaseline);
            }
        }

        [TestMethod]
        public void BuiltInCatalog_IsCompleteAndConsistentWithRegistries()
        {
            using (var cache = new HalconModelCache())
            {
                PlatformToolRegistry platform = PlatformToolRegistry.Create(null, cache, null);
                List<string> builtInIds = ToolTypeIds.BuiltInToolIds.ToList();
                Assert.AreEqual(15, builtInIds.Count);
                CollectionAssert.AreEquivalent(builtInIds, platform.Descriptors.Select(d => d.ToolTypeId).ToList());
                foreach (string toolId in builtInIds)
                {
                    VisionToolDescriptor descriptor;
                    IFlowNodeHandler handler;
                    IToolParameterBinder binder;
                    Assert.IsTrue(platform.TryGetDescriptor(toolId, out descriptor), "缺少描述 " + toolId);
                    Assert.IsTrue(platform.TryGetHandler(toolId, out handler), "缺少处理器 " + toolId);
                    Assert.IsTrue(platform.TryGetParameterBinder(toolId, out binder), "缺少参数绑定 " + toolId);
                    Assert.AreEqual(toolId, handler.ToolTypeId);
                    Assert.AreEqual(toolId, binder.ToolTypeId);
                    Assert.IsNotNull(descriptor.CreateDefaultParameters(), "默认参数工厂不得返回 null：" + toolId);
                    Assert.AreEqual(descriptor.Outputs.Count, descriptor.Outputs.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count(),
                        "输出端口名重复：" + toolId);
                }

                Assert.IsFalse(platform.TryGetDescriptor(Station6418ToolIds.ScrewResult, out _));
                Assert.IsFalse(platform.TryGetHandler(Station6418ToolIds.ScrewResult, out _));
                Assert.IsFalse(platform.TryGetParameterBinder(Station6418ToolIds.ScrewResult, out _));

                PlatformToolRegistry station = StationFlowRegistry.CreateToolRegistry(cache);
                Assert.AreEqual(16, station.Descriptors.Count);
                Assert.IsTrue(station.TryGetDescriptor(Station6418ToolIds.ScrewResult, out _));
                Assert.IsTrue(station.TryGetHandler(Station6418ToolIds.ScrewResult, out _));
                Assert.IsTrue(station.TryGetParameterBinder(Station6418ToolIds.ScrewResult, out _));
            }
        }

        [TestMethod]
        public void AllBuiltInTools_DefaultParameters_BindWithActualTemplateValues()
        {
            using (var cache = new HalconModelCache())
            {
                PlatformToolRegistry platform = PlatformToolRegistry.Create(null, cache, null);
                foreach (string toolId in ToolTypeIds.BuiltInToolIds)
                {
                    VisionToolDescriptor descriptor;
                    Assert.IsTrue(platform.TryGetDescriptor(toolId, out descriptor));
                    JObject first = descriptor.CreateDefaultParameters();
                    first["__mutation_probe__"] = 1;
                    JObject template = descriptor.CreateDefaultParameters();
                    Assert.IsNull(template["__mutation_probe__"], "默认参数必须返回独立副本：" + toolId);

                    var node = new ProjectNode { ToolTypeId = toolId, Name = toolId + "0", Parameters = template };
                    OperationResult generic = platform.ParameterBinders.Bind(node);
                    Assert.IsTrue(generic.IsSuccess, toolId + " 默认参数绑定失败：" + generic.ErrorCode + " " + generic.Message);
                    AssertDefaultBinding(toolId, node, template);
                }
            }
        }

        [TestMethod]
        public async Task AllBuiltInTools_DescriptorOutputs_MatchActualPublishedPorts()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("catalog-ports");
            try
            {
                string imagePath = PlatformTestKit.CreateSyntheticCircleImage(Path.Combine(workDirectory, "images"), "circle.png", 64, 10.0);
                string baselineProjectDir = Path.Combine(PlatformTestKit.ResolveBaselineRoot(), "migrated-rvproj");
                using (var cache = new HalconModelCache())
                {
                    PlatformToolRegistry platform = PlatformToolRegistry.Create(CreateStubDependencies(), cache, baselineProjectDir);
                    List<string> toolIds = ToolTypeIds.BuiltInToolIds.OrderBy(id => id, StringComparer.Ordinal).ToList();
                    foreach (string toolId in toolIds)
                    {
                        FlowRunOverrides overrides;
                        ProjectFlow<object> flow = BuildPortFlow(toolId, imagePath, out overrides);
                        string targetName = flow.Nodes[flow.Nodes.Count - 1].Name;
                        List<string> actual = await RunAndGetPortsAsync(platform, flow, targetName, overrides);
                        VisionToolDescriptor descriptor;
                        Assert.IsTrue(platform.TryGetDescriptor(toolId, out descriptor));
                        List<string> declared = descriptor.Outputs.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                        CollectionAssert.AreEqual(declared, actual, toolId + " 目录端口与真实输出不一致");
                    }
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public async Task ConditionalOutputTools_PublishOnlyDeclaredOptionalPortsWhenDisabled()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("catalog-conditional");
            try
            {
                string imagePath = PlatformTestKit.CreateSyntheticCircleImage(Path.Combine(workDirectory, "images"), "circle.png", 64, 10.0);
                string baselineProjectDir = Path.Combine(PlatformTestKit.ResolveBaselineRoot(), "migrated-rvproj");
                using (var cache = new HalconModelCache())
                {
                    PlatformToolRegistry platform = PlatformToolRegistry.Create(CreateStubDependencies(), cache, baselineProjectDir);

                    var positionFlow = new ProjectFlow<object> { Name = "条件输出-位置修正" };
                    positionFlow.Nodes.Add(CameraNode(imagePath));
                    positionFlow.Nodes.Add(new ProjectNode
                    {
                        ToolTypeId = ToolTypeIds.PositionCorrection,
                        Name = "位置修正0",
                        Parameters = new JObject
                        {
                            ["mImages"] = "图像采集0:Image",
                            ["mCoordName"] = "数据链接",
                            ["mAngleInDegrees"] = true,
                            ["mCorrectImage"] = false,
                            ["mUseCoord"] = false,
                            ["mPositionX"] = "10",
                            ["mPositionY"] = "20",
                            ["mPositionPhi"] = "0",
                            ["mReference"] = new JObject { ["X"] = 0.0, ["Y"] = 0.0, ["Phi"] = 0.0, ["Status"] = true }
                        }
                    });
                    FlowRunOverrides positionOverrides = AmbientOverrides(baselineProjectDir);
                    List<string> actualPosition = await RunAndGetPortsAsync(platform, positionFlow, "位置修正0", positionOverrides);
                    VisionToolDescriptor positionDescriptor;
                    Assert.IsTrue(platform.TryGetDescriptor(ToolTypeIds.PositionCorrection, out positionDescriptor));
                    List<string> expectedPosition = positionDescriptor.Outputs.Select(p => p.Name)
                        .Where(name => name != PlatformFlowPorts.Image).OrderBy(n => n, StringComparer.Ordinal).ToList();
                    CollectionAssert.AreEqual(expectedPosition, actualPosition, "CorrectImage=false 时不应发布 Image 端口");

                    var affineFlow = new ProjectFlow<object> { Name = "条件输出-仿射变换" };
                    affineFlow.Nodes.Add(new ProjectNode
                    {
                        ToolTypeId = ToolTypeIds.AffineTransform,
                        Name = "仿射变换0",
                        Parameters = new JObject
                        {
                            ["mFormX"] = "0",
                            ["mFormY"] = "0",
                            ["mFormR"] = "0",
                            ["mToX"] = "1",
                            ["mToY"] = "2",
                            ["mToR"] = "0"
                        }
                    });
                    List<string> actualAffine = await RunAndGetPortsAsync(platform, affineFlow, "仿射变换0", AmbientOverrides(baselineProjectDir));
                    CollectionAssert.AreEquivalent(
                        new[] { PlatformFlowPorts.Matrix, PlatformFlowPorts.HomMat2D },
                        actualAffine,
                        "未配置 MapPoint 时不得发布 OutX/OutY");
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public async Task Station6418ScrewResult_DescriptorOutputsMatchPublishedPorts_AndRegistersAsUnifiedModule()
        {
            using (var cache = new HalconModelCache())
            using (var executorBus = new TypedDataBus())
            {
                Assert.IsTrue(typeof(IVisionToolModule).IsAssignableFrom(typeof(Station6418ToolPackage)),
                    "Station6418ToolPackage 必须实现 IVisionToolModule 统一模块契约");
                var judge = new StubScrewJudgeService();
                PlatformToolRegistry platform = PlatformToolRegistry.Create(null, cache, null);
                IVisionToolModule module = CreateStation6418Module(judge, new CircleMeasurementService());
                platform.RegisterModule(module);

                VisionToolDescriptor descriptor;
                Assert.IsTrue(platform.TryGetDescriptor(Station6418ToolIds.ScrewResult, out descriptor));
                Assert.IsTrue(platform.TryGetParameterBinder(Station6418ToolIds.ScrewResult, out IToolParameterBinder binder));
                var screwNode = new ProjectNode
                {
                    ToolTypeId = Station6418ToolIds.ScrewResult,
                    Name = "锁付判定0",
                    Parameters = descriptor.CreateDefaultParameters()
                };
                Assert.IsTrue(binder.Bind(screwNode, FlowRunOverrides.Empty).IsSuccess);

                var ambient = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    [StationAmbientKeys.FlowDefinition] = new ProjectFlow<StationData> { Name = "判定流程", Station = new StationData() },
                    [StationAmbientKeys.HoleKey] = "A/01"
                };
                var overrides = new FlowRunOverrides(null, ambient);
                using (var executor = new FlowExecutor(platform.Handlers, null))
                {
                    OperationResult<FlowRunReport> run = await executor.ExecuteFlowAsync(
                        new ProjectFlow<object>
                        {
                            Name = "6418判定输出",
                            Nodes = new List<ProjectNode> { screwNode }
                        },
                        new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, overrides, "screw-output"),
                        CancellationToken.None);
                    Assert.IsTrue(run.IsSuccess, run.Message);
                    List<string> actual = executor.DataBus.GetPortNames("锁付判定0").ToList();
                    List<string> declared = descriptor.Outputs.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                    CollectionAssert.AreEqual(declared, actual, "6418 判定目录输出与真实发布端口不一致");
                }
            }
        }

        [TestMethod]
        public void Station6418ToolPackage_UnifiedModule_BindsAllLegacyProjects()
        {
            string baselineDir = PlatformTestKit.ResolveBaselineRoot();
            string[] projectNames = { "6418-demo", "6418-multi", "6418-products", "6418-双件模拟验收", "carrier-54" };
            using (var cache = new HalconModelCache())
            {
                PlatformToolRegistry platform = PlatformToolRegistry.Create(null, cache, Path.Combine(baselineDir, "migrated-rvproj"));
                platform.RegisterModule(CreateStation6418Module(new StubScrewJudgeService(), new CircleMeasurementService()));
                foreach (string projectName in projectNames)
                {
                    string path = Path.Combine(baselineDir, "migrated-rvproj", projectName + ".rvproj.json");
                    ProjectDocument<JObject> document = ProjectJson.Read<JObject>(File.ReadAllText(path));
                    List<ProjectNode> nodes = PlatformTestKit.Walk(document.Flows.Single().Nodes).ToList();
                    Assert.AreEqual(19, nodes.Count, projectName);
                    foreach (ProjectNode node in nodes)
                    {
                        OperationResult result = platform.ParameterBinders.Bind(node);
                        Assert.IsTrue(result.IsSuccess,
                            projectName + " 节点 " + node.Name + "(" + node.ToolTypeId + ") 绑定失败：" + result.ErrorCode + " " + result.Message);
                    }
                }
            }
        }

        [TestMethod]
        public void RegisterModule_ConflictOrInvalidState_LeavesNoPartialRegistration()
        {
            using (var cache = new HalconModelCache())
            {
                PlatformToolRegistry platform = PlatformToolRegistry.Create(null, cache, null);
                int initialDescriptorCount = platform.Descriptors.Count;
                var existingHandlerIds = platform.Descriptors.Select(d => d.ToolTypeId).ToList();

                // 模块内第一个工具合法、第二个工具与已有 Camera 冲突。
                IVisionToolModule conflictingModule = new TestToolModule(
                    "test.conflict",
                    new[]
                    {
                        new TestToolDefinition("Sample.FirstGood", null, true, true, true),
                        new TestToolDefinition(ToolTypeIds.Camera, null, true, true, true)
                    });
                Assert.ThrowsException<InvalidOperationException>(() => platform.RegisterModule(conflictingModule));
                AssertNoResidue(platform, initialDescriptorCount, existingHandlerIds, "Sample.FirstGood");

                // 模块内重复工具标识。
                IVisionToolModule duplicateInModule = new TestToolModule(
                    "test.duplicate-in-module",
                    new[]
                    {
                        new TestToolDefinition("Sample.Dup", null, true, true, true),
                        new TestToolDefinition("Sample.Dup", "Sample.Dup", true, true, true)
                    });
                Assert.ThrowsException<InvalidOperationException>(() => platform.RegisterModule(duplicateInModule));
                AssertNoResidue(platform, initialDescriptorCount, existingHandlerIds, "Sample.Dup");

                // 处理器引用未声明工具标识。
                IVisionToolModule orphanHandler = new TestToolModule(
                    "test.orphan-handler",
                    new[]
                    {
                        new TestToolDefinition("Sample.ValidTool", "Sample.MissingHandlerTool", true, true, true)
                    });
                Assert.ThrowsException<InvalidOperationException>(() => platform.RegisterModule(orphanHandler));
                AssertNoResidue(platform, initialDescriptorCount, existingHandlerIds, "Sample.ValidTool");

                // 重复处理器标识（同一工具两个处理器）。
                IVisionToolModule duplicateHandler = new TestToolModule(
                    "test.duplicate-handler",
                    new[]
                    {
                        new TestToolDefinition("Sample.HandlerDup", "Sample.HandlerDup", true, true, true)
                    },
                    duplicateHandlerForSameTool: true);
                Assert.ThrowsException<InvalidOperationException>(() => platform.RegisterModule(duplicateHandler));
                AssertNoResidue(platform, initialDescriptorCount, existingHandlerIds, "Sample.HandlerDup");

                // RegisterTool 自身也必须先完成全部校验再落盘：处理器标识不匹配时不得留下描述。
                Assert.ThrowsException<ArgumentException>(() => platform.RegisterTool(
                    new VisionToolDescriptor("Sample.MismatchHandler", "测试", "错误处理器"),
                    new DelegateHandler(ToolTypeIds.Camera),
                    null,
                    null));
                AssertNoResidue(platform, initialDescriptorCount, existingHandlerIds, "Sample.MismatchHandler");
            }
        }

        [TestMethod]
        public void StationFlowRegistry_DefaultCircleService_IsSharedByMeasureCircleAndScrewResult()
        {
            using (var cache = new HalconModelCache())
            {
                PlatformToolRegistry registry = StationFlowRegistry.CreateToolRegistry(cache);
                IFlowNodeHandler measureHandler;
                IFlowNodeHandler screwHandler;
                Assert.IsTrue(registry.TryGetHandler(ToolTypeIds.MeasureCircle, out measureHandler));
                Assert.IsTrue(registry.TryGetHandler(Station6418ToolIds.ScrewResult, out screwHandler));
                object measureCircleService = ReadPrivateField(measureHandler, "_circleService");
                object screwCircleService = ReadPrivateField(screwHandler, "_circleService");
                Assert.IsNotNull(measureCircleService);
                Assert.AreSame(measureCircleService, screwCircleService,
                    "默认依赖下 MeasureCircle 与 ScrewResult 必须共享同一测圆服务实例");
                object resolvedCircleService = ReadPropertyValue(registry, "CircleMeasurementService");
                Assert.IsNotNull(resolvedCircleService, "平台注册表应暴露已解析的共享测圆服务实例");
                Assert.AreSame(resolvedCircleService, measureCircleService,
                    "平台注册表应暴露已解析的共享测圆服务实例");
            }
        }

        private static void AssertDefaultBinding(string toolId, ProjectNode node, JObject template)
        {
            if (toolId == ToolTypeIds.Camera)
            {
                CameraNodeParams p = NodeParameterBinder.BindCamera(node).Value;
                Assert.AreEqual("指定图像", p.Source);
                Assert.AreEqual("None", p.CameraNo);
                Assert.IsTrue(p.ForRead);
                Assert.IsFalse(p.ShowText);
                Assert.AreEqual(0, p.Screen);
                Assert.AreEqual(0, p.Index);
                Assert.AreEqual("数据链接", p.DistCalLink);
                Assert.AreEqual("数据链接", p.MeasCalLink);
                Assert.AreEqual(string.Empty, p.ImagePath);
                Assert.AreEqual(string.Empty, p.Directory);
            }
            else if (toolId == ToolTypeIds.Matching)
            {
                Assert.IsTrue(template.ContainsKey("mMathNumb"), "Matching 默认模板必须使用绑定器识别的 mMathNumb");
                Assert.IsFalse(template.ContainsKey("mMatchCount"));
                MatchingNodeParams p = NodeParameterBinder.BindMatching(node).Value;
                Assert.AreEqual("形状模板", p.ModelType);
                Assert.AreEqual(0.6, p.MinScore);
                Assert.AreEqual(1, p.MatchCount);
                Assert.AreEqual(0, p.Rois.Count);
                node.Parameters["mMathNumb"] = 3;
                Assert.AreEqual(3, NodeParameterBinder.BindMatching(node).Value.MatchCount, "mMathNumb 必须实际生效");
            }
            else if (toolId == ToolTypeIds.PositionCorrection)
            {
                Assert.IsFalse(template.ContainsKey("mEnableRot"), "PositionCorrection 不得保留未绑定键 mEnableRot");
                Assert.IsTrue(template.ContainsKey("mUseCoord"));
                PositionCorrectionNodeParams p = NodeParameterBinder.BindPositionCorrection(node).Value;
                Assert.AreEqual("数据链接", p.CoordLink);
                Assert.IsTrue(p.AngleInDegrees);
                Assert.IsTrue(p.CorrectImage);
                Assert.IsTrue(p.UseCoord);
                Assert.AreEqual("0", p.PositionXLink);
                Assert.AreEqual("0", p.PositionYLink);
                Assert.AreEqual("0", p.PositionPhiLink);
                node.Parameters["mUseCoord"] = false;
                Assert.IsFalse(NodeParameterBinder.BindPositionCorrection(node).Value.UseCoord, "mUseCoord 必须实际生效");
            }
            else if (toolId == ToolTypeIds.MeasureCircle)
            {
                MeasureCircleNodeParams p = NodeParameterBinder.BindMeasureCircle(node).Value;
                Assert.AreEqual("数据链接", p.CoordLink);
                Assert.IsNotNull(p.Circle);
                Assert.AreEqual(0.0, p.Circle.Radius);
                Assert.IsNotNull(p.MeasureInfo);
                Assert.AreEqual(0.0, p.MeasureInfo.Threshold);
            }
            else if (toolId == ToolTypeIds.BuildPp)
            {
                BuildPpNodeParams p = NodeParameterBinder.BindBuildPp(node).Value;
                Assert.AreEqual(string.Empty, p.PointX1);
                Assert.AreEqual(string.Empty, p.PointY2);
            }
            else if (toolId == ToolTypeIds.CreateROI)
            {
                Assert.IsTrue(template.ContainsKey("mROIType"), "CreateROI 默认模板必须使用绑定器识别的 mROIType");
                Assert.IsFalse(template.ContainsKey("mRoiType"));
                CreateRoiNodeParams p = NodeParameterBinder.BindCreateRoi(node).Value;
                Assert.AreEqual(1, p.RoiType);
                Assert.IsTrue(p.CropImage);
                Assert.AreEqual("数据链接", p.CenterXLink);
                Assert.AreEqual("数据链接", p.CenterYLink);
                Assert.IsNotNull(p.Circle);
                node.Parameters["mROIType"] = 0;
                Assert.AreEqual(0, NodeParameterBinder.BindCreateRoi(node).Value.RoiType, "mROIType 必须实际生效");
            }
            else if (toolId == ToolTypeIds.LumaCheck)
            {
                LumaCheckNodeParams p = NodeParameterBinder.BindLumaCheck(node).Value;
                Assert.AreEqual(0.0, p.MinThreshold);
                Assert.AreEqual(255.0, p.MaxThreshold);
                Assert.AreEqual(string.Empty, p.ImageLink);
                Assert.AreEqual(string.Empty, p.RoiLink);
            }
            else if (toolId == ToolTypeIds.MeasureCalib)
            {
                MeasureCalibNodeParams p = NodeParameterBinder.BindMeasureCalib(node).Value;
                Assert.AreEqual(0, p.BoardType);
                Assert.AreEqual(60.0, p.Threshold);
                Assert.AreEqual(1.0, p.Distance);
                Assert.AreEqual(string.Empty, p.ImageLink);
            }
            else if (toolId == ToolTypeIds.CalibCoord)
            {
                CalibCoordNodeParams p = NodeParameterBinder.BindCalibCoord(node).Value;
                Assert.AreEqual(string.Empty, p.PointType);
                Assert.AreEqual(0.0, p.SpaceX);
                Assert.IsTrue(p.RotateCentre);
                Assert.IsFalse(p.AngleNot);
                Assert.IsFalse(p.AutoClear);
                Assert.IsFalse(p.CheckCalResult);
            }
            else if (toolId == ToolTypeIds.AffineTransform)
            {
                AffineTransformNodeParams p = NodeParameterBinder.BindAffineTransform(node).Value;
                Assert.IsFalse(p.HasMatrix);
                Assert.AreEqual("0", p.FromX);
                Assert.AreEqual("0", p.FromY);
                Assert.AreEqual("0", p.FromR);
                Assert.AreEqual("0", p.ToX);
                Assert.AreEqual("0", p.ToY);
                Assert.AreEqual("0", p.ToR);
                Assert.AreEqual("数据链接", p.MapPointX);
                Assert.AreEqual("数据链接", p.MapPointY);
            }
            else if (toolId == ToolTypeIds.Condition)
            {
                ConditionNodeParams p = NodeParameterBinder.BindCondition(node).Value;
                Assert.AreEqual(string.Empty, p.First.LeftExpression);
                Assert.AreEqual(ConditionComparison.Equals, p.First.Comparison);
                Assert.AreEqual(string.Empty, p.First.RightExpression);
                Assert.IsFalse(p.HasSecondClause);
            }
            else if (toolId == ToolTypeIds.Loop)
            {
                LoopNodeParams p = NodeParameterBinder.BindLoop(node).Value;
                Assert.AreEqual(LoopMode.Increment, p.Mode);
                Assert.AreEqual(string.Empty, p.StartExpression);
                Assert.AreEqual(string.Empty, p.EndExpression);
                Assert.AreEqual(0, p.MaxIterations);
            }
            else if (toolId == ToolTypeIds.Assign)
            {
                AssignNodeParams p = NodeParameterBinder.BindAssign(node).Value;
                Assert.AreEqual(string.Empty, p.Target);
                Assert.IsTrue(p.HasValue);
                Assert.AreEqual(0.0, p.LiteralValue);
                Assert.AreEqual(AssignValueKind.Number, p.LiteralKind);
            }
            else if (toolId == ToolTypeIds.DataCompute)
            {
                DataComputeNodeParams p = NodeParameterBinder.BindDataCompute(node).Value;
                Assert.AreEqual("0", p.Expression);
                Assert.IsTrue(p.HasExpression);
                Assert.AreEqual(0, p.LegacyOperations.Count);
            }
            else if (toolId == ToolTypeIds.Delay)
            {
                DelayNodeParams p = NodeParameterBinder.BindDelay(node).Value;
                Assert.AreEqual(100, p.DurationMs);
            }
            else
            {
                Assert.Fail("未覆盖的默认参数绑定断言：" + toolId);
            }
        }

        private static PlatformFlowDependencies CreateStubDependencies()
        {
            return new PlatformFlowDependencies
            {
                MatchingService = new StubMatchingService(),
                PositionCorrectionService = new StubPositionCorrectionService(),
                CircleMeasurementService = new StubCircleMeasurementService(),
                RoiCreationService = new StubRoiCreationService(),
                LumaCheckService = new StubLumaCheckService(),
                MeasureCalibrationService = new StubMeasureCalibrationService(),
                NinePointCalibrationService = new StubNinePointService(),
                AffineTransformService = new StubAffineService()
            };
        }

        private static ProjectNode CameraNode(string imagePath)
        {
            return new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集0",
                Parameters = new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = imagePath,
                    ["mForRead"] = true
                }
            };
        }

        private static ProjectFlow<object> BuildPortFlow(string toolId, string imagePath, out FlowRunOverrides overrides)
        {
            string baselineProjectDir = Path.Combine(PlatformTestKit.ResolveBaselineRoot(), "migrated-rvproj");
            overrides = AmbientOverrides(baselineProjectDir);
            var flow = new ProjectFlow<object> { Name = "输出目录-" + toolId };
            if (toolId == ToolTypeIds.Camera)
            {
                flow.Nodes.Add(CameraNode(imagePath));
            }
            else if (toolId == ToolTypeIds.Condition)
            {
                flow.Nodes.Add(new ConditionBlockNode
                {
                    Name = "条件0",
                    Parameters = new JObject
                    {
                        ["mFuncStr1"] = "1",
                        ["mFuncType1"] = "等于",
                        ["mFuncData1"] = "1"
                    }
                });
            }
            else if (toolId == ToolTypeIds.Loop)
            {
                flow.Nodes.Add(new LoopBlockNode
                {
                    Name = "循环0",
                    Parameters = new JObject { ["mStarStr"] = "1", ["mOverStr"] = "2" }
                });
            }
            else if (toolId == ToolTypeIds.BuildPp || toolId == ToolTypeIds.Assign || toolId == ToolTypeIds.Delay
                || toolId == ToolTypeIds.DataCompute || toolId == ToolTypeIds.AffineTransform || toolId == ToolTypeIds.CalibCoord)
            {
                flow.Nodes.Add(CreateNodeForTool(toolId, out overrides, baselineProjectDir));
            }
            else
            {
                flow.Nodes.Add(CameraNode(imagePath));
                flow.Nodes.Add(CreateNodeForTool(toolId, out overrides, baselineProjectDir));
            }

            return flow;
        }

        private static ProjectNode CreateNodeForTool(string toolId, out FlowRunOverrides overrides, string baselineProjectDir)
        {
            overrides = AmbientOverrides(baselineProjectDir);
            if (toolId == ToolTypeIds.Matching)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = MatchingNodeName,
                    ModelPath = "models/6418-demo-0-1.shm",
                    Parameters = new JObject
                    {
                        ["mImages"] = "图像采集0:Image",
                        ["mModelType"] = "形状模板",
                        ["mRoiList"] = new JObject
                        {
                            ["模板匹配0Search"] = new JObject
                            {
                                ["Type"] = 0,
                                ["row1"] = 0.0,
                                ["col1"] = 0.0,
                                ["row2"] = 32.0,
                                ["col2"] = 32.0,
                                ["Color"] = "cyan"
                            }
                        }
                    }
                };
            }

            if (toolId == ToolTypeIds.PositionCorrection)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "位置修正0",
                    Parameters = new JObject
                    {
                        ["mImages"] = "图像采集0:Image",
                        ["mCoordName"] = "数据链接",
                        ["mAngleInDegrees"] = true,
                        ["mCorrectImage"] = true,
                        ["mUseCoord"] = false,
                        ["mPositionX"] = "10",
                        ["mPositionY"] = "20",
                        ["mPositionPhi"] = "0",
                        ["mReference"] = new JObject { ["X"] = 0.0, ["Y"] = 0.0, ["Phi"] = 0.0, ["Status"] = true }
                    }
                };
            }

            if (toolId == ToolTypeIds.MeasureCircle)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "圆心测量0",
                    Parameters = new JObject
                    {
                        ["mImages"] = "图像采集0:Image",
                        ["mIntCircle"] = new JObject { ["CenterX"] = 32.0, ["CenterY"] = 32.0, ["Radius"] = 10.0, ["Status"] = true },
                        ["mMeasInfo"] = new JObject { ["Length1"] = 5.0, ["Length2"] = 2.0, ["MeasDis"] = 1.0, ["PointsOrder"] = 0, ["Threshold"] = 10.0 }
                    }
                };
            }

            if (toolId == ToolTypeIds.CreateROI)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "创建区域0",
                    Parameters = new JObject
                    {
                        ["mImages"] = "图像采集0:Image",
                        ["mROIType"] = 1,
                        ["mCropImage"] = true,
                        ["mIntCircle"] = new JObject { ["CenterX"] = 32.0, ["CenterY"] = 32.0, ["Radius"] = 10.0, ["Status"] = true },
                        ["mCentreX"] = "数据链接",
                        ["mCentreY"] = "数据链接"
                    }
                };
            }

            if (toolId == ToolTypeIds.LumaCheck)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "亮度检查0",
                    Parameters = new JObject
                    {
                        ["mImages"] = "图像采集0:Image",
                        ["mRoi"] = "图像采集0:Image",
                        ["mMinThreshod"] = 0.0,
                        ["mMaxThreshod"] = 255.0
                    }
                };
            }

            if (toolId == ToolTypeIds.MeasureCalib)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "测量标定0",
                    Parameters = new JObject { ["mImages"] = "图像采集0:Image" }
                };
            }

            if (toolId == ToolTypeIds.CalibCoord)
            {
                var node = new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "九点标定0",
                    Parameters = new JObject()
                };
                var pixels = new[] { new ImageCoordinate(0, 0), new ImageCoordinate(0, 10), new ImageCoordinate(10, 0), new ImageCoordinate(10, 10) };
                var robot = new[] { new Point2D(0, 0), new Point2D(20, 0), new Point2D(0, 20), new Point2D(20, 20) };
                overrides = NodeAndAmbientOverrides(
                    baselineProjectDir,
                    "九点标定0",
                    new Dictionary<string, object>(StringComparer.Ordinal) { ["Request"] = new NinePointCalibRequest(pixels, robot) });
                return node;
            }

            if (toolId == ToolTypeIds.AffineTransform)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "仿射变换0",
                    Parameters = new JObject
                    {
                        ["mFormX"] = "0",
                        ["mFormY"] = "0",
                        ["mFormR"] = "0",
                        ["mToX"] = "1",
                        ["mToY"] = "2",
                        ["mToR"] = "0",
                        ["mMapPointX"] = "3",
                        ["mMapPointY"] = "4"
                    }
                };
            }

            if (toolId == ToolTypeIds.BuildPp)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "点点构建0",
                    Parameters = new JObject
                    {
                        ["mPointX1"] = "0",
                        ["mPointY1"] = "0",
                        ["mPointX2"] = "3",
                        ["mPointY2"] = "4"
                    }
                };
            }

            if (toolId == ToolTypeIds.Assign)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "变量赋值0",
                    Parameters = new JObject { ["target"] = "x", ["value"] = 1.0 }
                };
            }

            if (toolId == ToolTypeIds.DataCompute)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "数据计算0",
                    Parameters = new JObject { ["expression"] = "1 + 2" }
                };
            }

            if (toolId == ToolTypeIds.Delay)
            {
                return new ProjectNode
                {
                    ToolTypeId = toolId,
                    Name = "延时0",
                    Parameters = new JObject { ["durationMs"] = 0 }
                };
            }

            throw new InvalidOperationException("未构造输出端口用例：" + toolId);
        }

        private static FlowRunOverrides AmbientOverrides(string baseDirectory)
        {
            return new FlowRunOverrides(
                null,
                new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    [PlatformAmbientKeys.ProjectBaseDirectory] = baseDirectory
                });
        }

        private static FlowRunOverrides NodeAndAmbientOverrides(
            string baseDirectory,
            string nodeName,
            Dictionary<string, object> nodeParameters)
        {
            return new FlowRunOverrides(
                new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal)
                {
                    [nodeName] = nodeParameters
                },
                new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    [PlatformAmbientKeys.ProjectBaseDirectory] = baseDirectory
                });
        }

        private static async Task<List<string>> RunAndGetPortsAsync(
            PlatformToolRegistry platform,
            ProjectFlow<object> flow,
            string targetNodeName,
            FlowRunOverrides overrides)
        {
            using (var executor = new FlowExecutor(platform.Handlers, null))
            {
                OperationResult<FlowRunReport> run = await executor.ExecuteFlowAsync(
                    flow,
                    new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, overrides, "catalog-" + targetNodeName),
                    CancellationToken.None);
                Assert.IsTrue(run.IsSuccess, targetNodeName + " 执行失败：" + run.Message);
                return executor.DataBus.GetPortNames(targetNodeName).ToList();
            }
        }

        private static IVisionToolModule CreateStation6418Module(IScrewJudgeService judge, ICircleMeasurementService circle)
        {
            return (IVisionToolModule)Activator.CreateInstance(typeof(Station6418ToolPackage), judge, circle);
        }

        private static object ReadPrivateField(object instance, string fieldName)
        {
            var field = instance.GetType().GetField(fieldName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(field, instance.GetType().Name + " 缺少字段 " + fieldName);
            return field.GetValue(instance);
        }

        private static object ReadPropertyValue(object instance, string propertyName)
        {
            var property = instance.GetType().GetProperty(propertyName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            return property == null ? null : property.GetValue(instance);
        }

        private static void AssertNoResidue(PlatformToolRegistry platform, int descriptorCount, List<string> existingHandlerIds, string toolId)
        {
            Assert.AreEqual(descriptorCount, platform.Descriptors.Count, "失败后描述数量必须保持不变");
            Assert.IsFalse(platform.TryGetDescriptor(toolId, out _), "失败后不得残留描述 " + toolId);
            Assert.IsFalse(platform.TryGetHandler(toolId, out _), "失败后不得残留处理器 " + toolId);
            Assert.IsFalse(platform.TryGetParameterBinder(toolId, out _), "失败后不得残留参数绑定 " + toolId);
            Assert.IsFalse(platform.TryGetEditorFactory(toolId, out _), "失败后不得残留编辑器工厂 " + toolId);
            foreach (string handlerId in existingHandlerIds)
            {
                Assert.IsTrue(platform.TryGetHandler(handlerId, out _), "既有处理器被破坏：" + handlerId);
            }
        }

        private static HalconObjectGuard<HImage> CreateGuard()
        {
            OperationResult<HalconObjectGuard<HImage>> created =
                new HalconImageService().CreateFromMono8Buffer(new byte[] { 1 }, 1, 1);
            Assert.IsTrue(created.IsSuccess, created.Message);
            return created.Value;
        }

        private sealed class StubMatchingService : IMatchingService
        {
            public OperationResult<HalconHandleGuard<HHandle>> TrainModel(HImage image, MatchingTrainRequest request)
            {
                return OperationResult<HalconHandleGuard<HHandle>>.Fail(OperationFailureKind.AlgorithmFailed, "STUB", "not used");
            }

            public OperationResult<HalconHandleGuard<HHandle>> LoadModel(string path, MatchingModelKind kind)
            {
                return OperationResult<HalconHandleGuard<HHandle>>.Fail(OperationFailureKind.AlgorithmFailed, "STUB", "not used");
            }

            public OperationResult SaveModel(HHandle model, string path)
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "STUB", "not used");
            }

            public OperationResult<MatchingResult> FindModel(HImage image, HHandle model, MatchingFindRequest request)
            {
                return OperationResult<MatchingResult>.Ok(
                    new MatchingResult(new ImagePosePx(10, 20, 0.1), 0.9, 1.0, new OverlayShapeDescriptor[0]));
            }
        }

        private sealed class StubPositionCorrectionService : IPositionCorrectionService
        {
            public OperationResult<PositionCorrectionResult> Correct(HImage image, PositionCorrectionRequest request)
            {
                var identity = new AffineMatrix2D(1, 0, 0, 0, 1, 0);
                return OperationResult<PositionCorrectionResult>.Ok(
                    new PositionCorrectionResult(
                        request.Current,
                        1.0,
                        2.0,
                        3.0,
                        identity,
                        identity,
                        request.CorrectImage ? CreateGuard() : null));
            }
        }

        private sealed class StubCircleMeasurementService : ICircleMeasurementService
        {
            public OperationResult<CircleMeasurementResult> MeasureCircle(HImage image, CircleMeasurementRequest request)
            {
                return OperationResult<CircleMeasurementResult>.Ok(
                    new CircleMeasurementResult(
                        new ImageCirclePx(32, 32, 10),
                        false,
                        new[] { new ImageCoordinate(1, 1), new ImageCoordinate(2, 2) },
                        new OverlayShapeDescriptor[0]));
            }
        }

        private sealed class StubRoiCreationService : IRoiCreationService
        {
            public OperationResult<CreateRoiResult> CreateRoi(HImage image, CreateRoiRequest request)
            {
                return OperationResult<CreateRoiResult>.Ok(new CreateRoiResult(CreateGuard(), request.Shape, 10, 20));
            }
        }

        private sealed class StubLumaCheckService : ILumaCheckService
        {
            public OperationResult<LumaCheckResult> CheckLuma(HImage image, LumaCheckRequest request)
            {
                return OperationResult<LumaCheckResult>.Ok(new LumaCheckResult(100, 120, 100, 140, 40));
            }
        }

        private sealed class StubMeasureCalibrationService : IMeasureCalibrationService
        {
            public Task<OperationResult<MeasureCalibResult>> CalibrateGridAsync(HImage image, MeasureCalibRequest request, CancellationToken ct)
            {
                var points = new[]
                {
                    new BoardPoint(new ImageCoordinate(0, 0), new Point2D(0, 0)),
                    new BoardPoint(new ImageCoordinate(1, 1), new Point2D(1, 1))
                };
                return Task.FromResult(OperationResult<MeasureCalibResult>.Ok(new MeasureCalibResult(0.01, 0.01, 0.1, points)));
            }
        }

        private sealed class StubNinePointService : INinePointCalibrationService
        {
            public OperationResult<NinePointCalibResult> Calibrate(NinePointCalibRequest request)
            {
                var matrix = new AffineMatrix2D(1, 0, 0, 0, 1, 0);
                return OperationResult<NinePointCalibResult>.Ok(
                    new NinePointCalibResult(matrix, 0.1, 0.01, 0.01, 0, 0, matrix, 0, 0));
            }
        }

        private sealed class StubAffineService : IAffineTransformService
        {
            public OperationResult<AffineMatrix2D> BuildRigidMatrix(double fromX, double fromY, double fromPhiRad, double toX, double toY, double toPhiRad)
            {
                return OperationResult<AffineMatrix2D>.Ok(new AffineMatrix2D(1, 0, 0, 0, 1, 0));
            }

            public OperationResult<(double OutX, double OutY)> TransformPoint(AffineMatrix2D matrix, double x, double y)
            {
                return OperationResult<(double OutX, double OutY)>.Ok((13.0, 24.0));
            }
        }

        private sealed class StubScrewJudgeService : IScrewJudgeService
        {
            public OperationResult<EffectiveLimitsSnapshot> ResolveAndValidateLimits(
                ScrewSettings projectSettings,
                double projectPreLimitPx,
                double projectPostLimitPx,
                double projectSilverLower,
                double projectGlareUpper,
                double boreSearchRadiusPx,
                PartRecipe recipe,
                HolePoint point)
            {
                return OperationResult<EffectiveLimitsSnapshot>.Fail(OperationFailureKind.AlgorithmFailed, "STUB", "not used");
            }

            public OperationResult<HoleInspectionResult> EvaluateSingleHole(
                SingleHoleEvaluationInput input,
                Func<OperationResult<CircleMeasurementResult>> emptyHoleRecheck)
            {
                var result = new HoleInspectionResult(
                    "A/01",
                    "req",
                    ScrewColor.Silver,
                    "pre.png",
                    "post.png",
                    StageCodes.Ok,
                    StageCodes.Ok,
                    true,
                    "OK",
                    null,
                    null,
                    null,
                    null,
                    1.0,
                    0.1,
                    0.2,
                    3.0,
                    0.3,
                    0.4,
                    120.0,
                    200.0,
                    50.0,
                    null,
                    new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
                return OperationResult<HoleInspectionResult>.Ok(result);
            }
        }

        private sealed class TestToolDefinition
        {
            public TestToolDefinition(string toolId, string handlerId, bool addBinder, bool addEditor, bool addHandler)
            {
                ToolId = toolId;
                HandlerId = handlerId ?? toolId;
                AddBinder = addBinder;
                AddEditor = addEditor;
                AddHandler = addHandler;
            }

            public string ToolId { get; }

            public string HandlerId { get; }

            public bool AddBinder { get; }

            public bool AddEditor { get; }

            public bool AddHandler { get; }
        }

        private sealed class TestToolModule : IVisionToolModule
        {
            private readonly List<TestToolDefinition> _definitions;
            private readonly bool _duplicateHandlerForSameTool;
            private readonly string _moduleId;

            public TestToolModule(string moduleId, IEnumerable<TestToolDefinition> definitions, bool duplicateHandlerForSameTool = false)
            {
                _moduleId = moduleId;
                _definitions = definitions.ToList();
                _duplicateHandlerForSameTool = duplicateHandlerForSameTool;
            }

            public string ModuleId
            {
                get { return _moduleId; }
            }

            public IEnumerable<VisionToolDescriptor> Tools
            {
                get { return _definitions.Select(d => new VisionToolDescriptor(d.ToolId, "测试", d.ToolId)); }
            }

            public IEnumerable<IFlowNodeHandler> Handlers
            {
                get
                {
                    foreach (TestToolDefinition definition in _definitions)
                    {
                        if (definition.AddHandler)
                        {
                            yield return new DelegateHandler(definition.HandlerId);
                        }

                        if (_duplicateHandlerForSameTool)
                        {
                            yield return new DelegateHandler(definition.ToolId);
                        }
                    }
                }
            }

            public IEnumerable<IToolParameterBinder> ParameterBinders
            {
                get
                {
                    return _definitions.Where(d => d.AddBinder).Select(d => (IToolParameterBinder)new TestBinder(d.ToolId));
                }
            }

            public IEnumerable<IOperatorEditorFactory> EditorFactories
            {
                get
                {
                    return _definitions.Where(d => d.AddEditor).Select(d => (IOperatorEditorFactory)new TestEditorFactory(d.ToolId));
                }
            }
        }

        private sealed class DelegateHandler : IFlowNodeHandler
        {
            public DelegateHandler(string toolTypeId)
            {
                ToolTypeId = toolTypeId;
            }

            public string ToolTypeId { get; }

            public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
            {
                return Task.FromResult(OperationResult.Ok());
            }
        }

        private sealed class TestBinder : IToolParameterBinder
        {
            public TestBinder(string toolTypeId)
            {
                ToolTypeId = toolTypeId;
            }

            public string ToolTypeId { get; }

            public OperationResult Bind(ProjectNode node, FlowRunOverrides overrides)
            {
                return OperationResult.Ok();
            }
        }

        private sealed class TestEditorFactory : IOperatorEditorFactory
        {
            public TestEditorFactory(string toolTypeId)
            {
                ToolTypeId = toolTypeId;
            }

            public string ToolTypeId { get; }

            public object CreateEditor(ProjectNode node)
            {
                return new object();
            }
        }
    }
}
