using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Station6418.Domain;
using Veyora.Platform.FlowAdapters;
using Veyora.Station6418.Domain.FlowAdapters;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Tests.Integration
{
    /// <summary>
    /// 232 例边界回归（直接消费 golden-results/boundaries.json）+ 空孔复核严格小于边界 + 三级阈值继承与 0.0 覆盖回归。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class BoundaryRegressionTests
    {
        private const string GoldenRoot = @"E:\jst\6418-bot-work\golden-baseline";

        [TestMethod]
        public async Task Boundaries232_AllScopesAndUlps_MatchGoldenExactly()
        {
            string boundariesPath = Path.Combine(GoldenRoot, "golden-results", "boundaries.json");
            JArray cases = JArray.Parse(File.ReadAllText(boundariesPath));
            Assert.AreEqual(232, cases.Count);

            string projPath = Path.Combine(GoldenRoot, "migrated-rvproj", "6418-demo.rvproj.json");
            ProjectDocument<StationData> document = ProjectJson.Read<StationData>(File.ReadAllText(projPath));
            ProjectFlow<StationData> flow = document.Flows.Single();
            string originalJson = ProjectJson.Write(document);

            var judgeService = new ScrewJudgeService();
            ProjectDefaultLimits defaults = ScrewJudgeService.ExtractProjectDefaults(flow).Value;
            ScrewSettings settings = flow.Station.Settings;

            var productRecipe = new PartRecipe
            {
                Product = "BOUNDARY",
                Revision = "V1",
                Limits = new RecipeLimits
                {
                    Pre = 1.25,
                    Post = 2.75,
                    Black = 75.25,
                    Silver = 142.5,
                    Glare = 240.0
                }
            };
            var productPoint = new HolePoint { Face = "A", Hole = "01" };
            var pointOverride = new HolePoint { Face = "A", Hole = "01", PreLimit = 0.5, PostLimit = 1.125 };

            // 使用注入测值处理器驱动真实 FlowExecutor + ConditionBlockNodeHandler，覆盖完整条件嵌套与 1-ULP 比较链。
            var registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            var stub = new BoundaryStubHandler();
            registry.Register(stub.For(ToolTypeIds.Camera));
            registry.Register(stub.For(ToolTypeIds.Matching));
            registry.Register(stub.For(ToolTypeIds.PositionCorrection));
            registry.Register(stub.For(ToolTypeIds.MeasureCircle));
            registry.Register(stub.For(ToolTypeIds.CreateROI));
            registry.Register(stub.For(ToolTypeIds.LumaCheck));
            registry.Register(stub.For(Station6418ToolIds.ScrewResult));

            // BuildPp 已在 CreateBuiltIn 中注册；用新注册表替换 BuildPp 以便精确注入 pre/post IEEE 754 边界值。
            var customRegistry = new FlowNodeHandlerRegistry();
            customRegistry.Register(new ConditionBlockNodeHandler());
            customRegistry.Register(new LoopBlockNodeHandler());
            customRegistry.Register(new AssignNodeHandler());
            customRegistry.Register(new DataComputeNodeHandler());
            customRegistry.Register(new DelayNodeHandler());
            customRegistry.Register(stub.For(ToolTypeIds.BuildPp));
            customRegistry.Register(stub.For(ToolTypeIds.Camera));
            customRegistry.Register(stub.For(ToolTypeIds.Matching));
            customRegistry.Register(stub.For(ToolTypeIds.PositionCorrection));
            customRegistry.Register(stub.For(ToolTypeIds.MeasureCircle));
            customRegistry.Register(stub.For(ToolTypeIds.CreateROI));
            customRegistry.Register(stub.For(ToolTypeIds.LumaCheck));
            customRegistry.Register(stub.For(Station6418ToolIds.ScrewResult));

            int verified = 0;
            using (var executor = new FlowExecutor(customRegistry, null))
            {
                for (int i = 0; i < cases.Count; i++)
                {
                    JObject row = (JObject)cases[i];
                    string scope = (string)row["scope"];
                    ScrewColor target = string.Equals((string)row["target"], "黑色", StringComparison.Ordinal)
                        ? ScrewColor.Black
                        : ScrewColor.Silver;
                    string caseName = (string)row["case"];
                    double pre = (double)row["pre"];
                    double post = (double)row["post"];
                    double mean = (double)row["mean"];
                    double max = (double)row["max"];
                    double area = (double)row["Area"];
                    bool wantGeometry = (bool)row["wantGeometry"];
                    bool wantLight = (bool)row["wantLight"];
                    string wantBefore = (string)row["wantBefore"];
                    string wantAfter = (string)row["wantAfter"];
                    bool wantPass = (bool)row["wantPass"];
                    string wantDetail = (string)row["detail"];

                    PartRecipe activeRecipe = null;
                    HolePoint activePoint = null;
                    if (string.Equals(scope, "product", StringComparison.Ordinal))
                    {
                        activeRecipe = productRecipe;
                        activePoint = new HolePoint { Face = productPoint.Face, Hole = productPoint.Hole, Color = target };
                    }
                    else if (string.Equals(scope, "point", StringComparison.Ordinal))
                    {
                        activeRecipe = productRecipe;
                        activePoint = new HolePoint
                        {
                            Face = pointOverride.Face,
                            Hole = pointOverride.Hole,
                            Color = target,
                            PreLimit = pointOverride.PreLimit,
                            PostLimit = pointOverride.PostLimit
                        };
                    }
                    else
                    {
                        activePoint = new HolePoint { Face = "A", Hole = "01", Color = target };
                    }

                    OperationResult<EffectiveLimitsSnapshot> resolved = judgeService.ResolveAndValidateLimits(
                        settings,
                        defaults.PreLimitPx,
                        defaults.PostLimitPx,
                        defaults.SilverLower,
                        defaults.GlareUpper,
                        defaults.BoreSearchRadiusPx,
                        activeRecipe,
                        activePoint);
                    Assert.IsTrue(resolved.IsSuccess, scope + "/" + caseName + " 阈值解析失败：" + resolved.Message);
                    EffectiveLimitsSnapshot limits = resolved.Value;

                    stub.Configure(pre, post, mean, max, area);

                    var nodeOverrides = new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal)
                    {
                        [settings.Geometry] = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            ["mFuncData1"] = limits.PreOffsetLimitPx,
                            ["mFuncData2"] = limits.PostOffsetLimitPx
                        },
                        [settings.Silver] = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            ["mFuncData1"] = limits.SilverMeanLowerLimit,
                            ["mFuncData2"] = limits.GlareMaxLowerLimit
                        }
                    };
                    var overrides = new FlowRunOverrides(nodeOverrides, null);
                    OperationResult<FlowRunReport> flowRun = await executor.ExecuteFlowAsync(
                        flow,
                        new FlowExecutionOptions(NodeFailurePolicy.ContinueAlgorithmFailureForJudge, overrides, "b_" + i),
                        CancellationToken.None);

                    Assert.IsTrue(flowRun.IsSuccess, scope + "/" + caseName + " 流程失败：" + flowRun.Message);
                    FlowRunReport report = flowRun.Value;

                    NodeExecutionReport geoReport;
                    Assert.IsTrue(report.TryGetNodeReport(settings.Geometry, out geoReport));
                    Assert.IsTrue(geoReport.WasExecuted && geoReport.Result.IsSuccess);
                    Assert.AreEqual(wantGeometry, geoReport.ConditionOutcome.Value, scope + "/" + target + "/" + caseName + " geometry");

                    NodeExecutionReport lightReport;
                    bool hasLight = report.TryGetNodeReport(settings.Silver, out lightReport) && lightReport.WasExecuted;
                    Assert.AreEqual(wantGeometry, hasLight, scope + "/" + target + "/" + caseName + " light executed");
                    bool actualLight = hasLight && lightReport.ConditionOutcome.GetValueOrDefault();
                    Assert.AreEqual(wantLight, actualLight, scope + "/" + target + "/" + caseName + " light outcome");

                    var input = new SingleHoleEvaluationInput(
                        flow,
                        report,
                        executor.DataBus,
                        overrides,
                        "A/01",
                        null,
                        string.Empty,
                        string.Empty,
                        target,
                        limits);

                    OperationResult<HoleInspectionResult> evaluated = judgeService.EvaluateSingleHole(input, null);
                    HoleInspectionResult hole = evaluated.Value;
                    Assert.IsNotNull(hole);
                    string tag = $"{scope}/{target}/{caseName}";
                    Assert.AreEqual(wantBefore, hole.BeforeStatus, tag + " Before");
                    Assert.AreEqual(wantAfter, hole.AfterStatus, tag + " After");
                    Assert.AreEqual(wantPass, hole.IsPass, tag + " Pass");
                    Assert.AreEqual(wantPass, evaluated.IsSuccess, tag + " Result.IsSuccess");
                    Assert.AreEqual(wantDetail, hole.Detail, tag + " Detail");
                    Assert.AreEqual(pre, hole.HoleDistancePx.Value, tag + " Pre");
                    Assert.AreEqual(post, hole.HeadDistancePx.Value, tag + " Post");
                    Assert.AreEqual(mean, hole.LumaMean.Value, tag + " Mean");
                    Assert.AreEqual(max, hole.LumaMax.Value, tag + " Max");
                    Assert.AreEqual(area, hole.LumaValidAreaPx.Value, tag + " Area");
                    verified++;
                }
            }

            Assert.AreEqual(232, verified);
            Assert.AreEqual(originalJson, ProjectJson.Write(document), "232 例边界回归不得篡改工程文档。");
        }

        [TestMethod]
        public async Task EmptyHoleRecheck_UsesStrictLessThanAgainstBoreSearchRadius()
        {
            string projPath = Path.Combine(GoldenRoot, "migrated-rvproj", "6418-demo.rvproj.json");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(File.ReadAllText(projPath)).Flows.Single();

            var judgeService = new ScrewJudgeService();
            var stub = new BoundaryStubHandler();
            stub.Configure(pre: 0.5, post: 0.0, mean: 180.0, max: 210.0, area: 100.0);
            stub.FailHeadWithNoFit = true;

            var registry = new FlowNodeHandlerRegistry();
            registry.Register(new ConditionBlockNodeHandler());
            registry.Register(new LoopBlockNodeHandler());
            registry.Register(new AssignNodeHandler());
            registry.Register(new DataComputeNodeHandler());
            registry.Register(new DelayNodeHandler());
            registry.Register(stub.For(ToolTypeIds.BuildPp));
            registry.Register(stub.For(ToolTypeIds.Camera));
            registry.Register(stub.For(ToolTypeIds.Matching));
            registry.Register(stub.For(ToolTypeIds.PositionCorrection));
            registry.Register(stub.For(ToolTypeIds.MeasureCircle));
            registry.Register(stub.For(ToolTypeIds.CreateROI));
            registry.Register(stub.For(ToolTypeIds.LumaCheck));
            registry.Register(stub.For(Station6418ToolIds.ScrewResult));

            // 锁前孔初始搜索半径为 37.0，容差为 2.0：差值严格 < 2.0 判 MISSING，== 2.0 判 INVALID。
            double exactBoundaryRadius = 37.0 + 2.0;
            long boundaryBits = BitConverter.DoubleToInt64Bits(exactBoundaryRadius);
            double justInsideRadius = BitConverter.Int64BitsToDouble(boundaryBits - 1);

            using (var executor = new FlowExecutor(registry, null))
            {
                OperationResult<FlowRunReport> flowRun = await executor.ExecuteFlowAsync(
                    flow,
                    new FlowExecutionOptions(NodeFailurePolicy.ContinueAlgorithmFailureForJudge),
                    CancellationToken.None);

                var input = new SingleHoleEvaluationInput(
                    flow,
                    flowRun.Value,
                    executor.DataBus,
                    FlowRunOverrides.Empty,
                    "A/01",
                    null,
                    string.Empty,
                    string.Empty,
                    ScrewColor.Silver);

                OperationResult<HoleInspectionResult> inside = judgeService.EvaluateSingleHole(
                    input,
                    () => OperationResult<CircleMeasurementResult>.Ok(
                        new CircleMeasurementResult(new ImageCirclePx(240, 320, justInsideRadius), false, null, null)));
                Assert.AreEqual(StageCodes.Missing, inside.Value.AfterStatus);
                Assert.AreEqual("漏锁，已复核空孔", inside.Value.Detail);

                OperationResult<HoleInspectionResult> atLimit = judgeService.EvaluateSingleHole(
                    input,
                    () => OperationResult<CircleMeasurementResult>.Ok(
                        new CircleMeasurementResult(new ImageCirclePx(240, 320, exactBoundaryRadius), false, null, null)));
                Assert.AreEqual(StageCodes.Invalid, atLimit.Value.AfterStatus);
                Assert.AreEqual("未找到钉头，也未确认空孔", atLimit.Value.Detail);
            }
        }

        [TestMethod]
        public void ResolveAndValidateLimits_ZeroExplicitlyOverridesWhileNullInherits()
        {
            var judge = new ScrewJudgeService();
            var settings = new ScrewSettings { Color = ScrewColor.Silver, BlackLimit = 80.0, RadiusTolerance = 2.0 };
            var recipe = new PartRecipe
            {
                Limits = new RecipeLimits { Pre = 0.0, Post = null, Black = 70.0, Silver = null, Glare = 245.0, Tolerance = null }
            };
            var point = new HolePoint { Face = "A", Hole = "01", Color = ScrewColor.Black, PreLimit = null, PostLimit = 0.0 };

            OperationResult<EffectiveLimitsSnapshot> result = judge.ResolveAndValidateLimits(
                settings, 3.0, 3.0, 135.0, 250.0, 37.0, recipe, point);

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual(0.0, result.Value.PreOffsetLimitPx);
            Assert.AreEqual(0.0, result.Value.PostOffsetLimitPx);
            Assert.AreEqual(70.0, result.Value.BlackMeanUpperLimit);
            Assert.AreEqual(135.0, result.Value.SilverMeanLowerLimit);
            Assert.AreEqual(245.0, result.Value.GlareMaxLowerLimit);
            Assert.AreEqual(2.0, result.Value.EmptyHoleRadiusTolerancePx);
            Assert.AreEqual(ScrewColor.Black, result.Value.TargetColor);

            // 非法阈值（Black >= Silver、Glare > 255、Tolerance >= BoreRadius、负偏移）必须拒绝。
            var badRecipe = new PartRecipe { Limits = new RecipeLimits { Black = 135.0 } };
            Assert.AreEqual(
                OperationFailureKind.ValidationError,
                judge.ResolveAndValidateLimits(settings, 3.0, 3.0, 135.0, 250.0, 37.0, badRecipe, null).FailureKind);

            var badPoint = new HolePoint { Face = "A", Hole = "01", PreLimit = -0.1 };
            Assert.AreEqual(
                OperationFailureKind.ValidationError,
                judge.ResolveAndValidateLimits(settings, 3.0, 3.0, 135.0, 250.0, 37.0, null, badPoint).FailureKind);
        }

        private sealed class BoundaryStubHandler
        {
            private double _pre;
            private double _post;
            private double _mean;
            private double _max;
            private double _area;

            public bool FailHeadWithNoFit { get; set; }

            public void Configure(double pre, double post, double mean, double max, double area)
            {
                _pre = pre;
                _post = post;
                _mean = mean;
                _max = max;
                _area = area;
            }

            public IFlowNodeHandler For(string toolTypeId)
            {
                return new TypedStub(this, toolTypeId);
            }

            private Task<OperationResult> Execute(FlowNodeExecutionRequest request)
            {
                string name = request.NodeName;
                switch (request.Node.ToolTypeId)
                {
                    case ToolTypeIds.Matching:
                        request.DataBus.Set<ImagePosePx>(name, PlatformFlowPorts.Coord, new ImagePosePx(156, 164, 0));
                        return Task.FromResult(OperationResult.Ok());
                    case ToolTypeIds.PositionCorrection:
                        request.DataBus.Set<bool>(name, PlatformFlowPorts.Result, true);
                        return Task.FromResult(OperationResult.Ok());
                    case ToolTypeIds.MeasureCircle:
                        if (FailHeadWithNoFit && string.Equals(name, "圆心测量3", StringComparison.Ordinal))
                        {
                            return Task.FromResult(OperationResult.Fail(
                                OperationFailureKind.AlgorithmFailed,
                                PlatformFlowErrorCodes.CircleNoFit,
                                "模拟钉头无拟合"));
                        }

                        var circle = new ImageCirclePx(240, 320, name == "圆心测量1" ? 37.0 : 59.0);
                        request.DataBus.Set<ImageCirclePx>(name, PlatformFlowPorts.Circle, circle);
                        request.DataBus.Set<double>(name, PlatformFlowPorts.CenterX, circle.CenterColumnPx);
                        request.DataBus.Set<double>(name, PlatformFlowPorts.CenterY, circle.CenterRowPx);
                        request.DataBus.Set<double>(name, PlatformFlowPorts.Radius, circle.RadiusPx);
                        return Task.FromResult(OperationResult.Ok());
                    case ToolTypeIds.BuildPp:
                        if (FailHeadWithNoFit && string.Equals(name, "点点构建1", StringComparison.Ordinal))
                        {
                            return Task.FromResult(OperationResult.Fail(
                                OperationFailureKind.AlgorithmFailed,
                                "BUILDPP_INVALID_POINT",
                                "钉头未拟合"));
                        }

                        double d = string.Equals(name, "点点构建0", StringComparison.Ordinal) ? _pre : _post;
                        request.DataBus.Set<double>(name, "Dis", d);
                        request.DataBus.Set<double>(name, "Distance", d);
                        request.DataBus.Set<double>(name, "DeltaX", d);
                        request.DataBus.Set<double>(name, "DeltaY", 0.0);
                        return Task.FromResult(OperationResult.Ok());
                    case ToolTypeIds.LumaCheck:
                        if (FailHeadWithNoFit)
                        {
                            return Task.FromResult(OperationResult.Fail(
                                OperationFailureKind.AlgorithmFailed,
                                PlatformFlowErrorCodes.UpstreamImageMissing,
                                "无 ROI"));
                        }

                        request.DataBus.Set<double>(name, PlatformFlowPorts.Mean, _mean);
                        request.DataBus.Set<double>(name, PlatformFlowPorts.Max, _max);
                        request.DataBus.Set<double>(name, PlatformFlowPorts.Min, 0.0);
                        request.DataBus.Set<double>(name, PlatformFlowPorts.ValidArea, _area);
                        request.DataBus.Set<double>(name, PlatformFlowPorts.Area, _area);
                        return Task.FromResult(OperationResult.Ok());
                    default:
                        return Task.FromResult(OperationResult.Ok());
                }
            }

            private sealed class TypedStub : IFlowNodeHandler
            {
                private readonly BoundaryStubHandler _owner;

                public TypedStub(BoundaryStubHandler owner, string toolTypeId)
                {
                    _owner = owner;
                    ToolTypeId = toolTypeId;
                }

                public string ToolTypeId { get; }

                public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
                {
                    return _owner.Execute(request);
                }
            }
        }
    }
}
