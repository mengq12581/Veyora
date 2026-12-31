using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;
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
using Veyora.Station6418.Domain.Teaching;

namespace Veyora.Tests.Integration
{
    /// <summary>
    /// 60 轮端到端长稳内存/句柄/守卫归零回归 + 设备故障止损、取消与扩展算子适配器回归。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class SoakAndAdapterRegressionTests
    {
        private const string GoldenRoot = @"E:\jst\6418-bot-work\golden-baseline";

        [DllImport("user32.dll")]
        private static extern int GetGuiResources(IntPtr process, int flags);

        [TestMethod]
        public async Task SixtyRoundsFullPipeline_ZeroActiveGuardsAndStableMemoryAndHandles()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-demo.rvproj.json"))).Flows.Single();

            var trackingImageService = new GuardTrackingImageService(new HalconImageService());
            var trackingPositionService = new GuardTrackingPositionService(new PositionCorrectionService());
            var trackingRoiService = new GuardTrackingRoiService(new RoiCreationService());
            var renderer = new HeadlessOverlayRenderer();

            var deps = new StationFlowDependencies
            {
                ImageService = trackingImageService,
                PositionCorrectionService = trackingPositionService,
                RoiCreationService = trackingRoiService
            };
            var orchestrator = new PartInspectionOrchestrator(deps);

            string prePath = Path.Combine(GoldenRoot, "sandbox", "before", "01.png");
            string postPath = Path.Combine(GoldenRoot, "sandbox", "after", "01.png");
            var recipe = new PartRecipe
            {
                Product = "SOAK",
                Revision = "V1",
                Points = new List<HolePoint>
                {
                    new HolePoint { Face = "A", Hole = "01", Color = ScrewColor.Silver }
                }
            };

            string tempDir = Path.Combine(@"E:\jst\6418-bot-work\tmp\slice1f-tests", "soak-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string manifestPath = Path.Combine(tempDir, "soak.tsv");
                File.WriteAllLines(manifestPath, new[]
                {
                    PartManifestLoader.ExpectedHeader,
                    "C-SOAK\tS-SOAK\tA\t01\tR0\t" + prePath + "\t" + postPath
                });

                async Task RunOneRoundAsync()
                {
                    var req = new PartInspectionRequest(flow, migratedDir, recipe, manifestPath, generatePreviewSnapshots: true);
                    OperationResult<PartInspectionResult> run = await orchestrator.InspectPartAsync(
                        req,
                        (ev, ct) =>
                        {
                            if (ev.IsCompleted)
                            {
                                Assert.IsNotNull(ev.PreRawSnapshot);
                                Assert.IsNotNull(ev.PostRawSnapshot);
                                OperationResult<HeadlessRenderResult> jpg = renderer.RenderAnnotatedJpeg(
                                    ev.PostAnnotatedSnapshot,
                                    new HeadlessRenderOptions(ev.Result.IsPass));
                                Assert.IsTrue(jpg.IsSuccess && jpg.Value.JpegBytes.Length > 1000);
                            }

                            return Task.CompletedTask;
                        },
                        CancellationToken.None);
                    Assert.IsTrue(run.IsSuccess && run.Value.IsPass, run.Message);
                    Assert.AreEqual(0, trackingImageService.ActiveGuards, "ImageService 守卫未归零");
                    Assert.AreEqual(0, trackingPositionService.ActiveGuards, "PositionCorrectionService 守卫未归零");
                    Assert.AreEqual(0, trackingRoiService.ActiveGuards, "RoiCreationService 守卫未归零");
                }

                // 10 轮预热
                for (int i = 0; i < 10; i++)
                {
                    await RunOneRoundAsync();
                }

                using (Process process = Process.GetCurrentProcess())
                {
                    process.Refresh();
                    long baseMemory = process.PrivateMemorySize64;
                    int baseHandles = process.HandleCount;
                    int baseGdi = GetGuiResources(process.Handle, 0);
                    var samples = new List<long>(6);

                    for (int i = 0; i < 60; i++)
                    {
                        await RunOneRoundAsync();
                        if (i % 10 == 9)
                        {
                            process.Refresh();
                            samples.Add(process.PrivateMemorySize64);
                        }
                    }

                    double slopePerRound = samples.Select((bytes, idx) => (idx - 2.5) * bytes).Sum() / 17.5 / 10.0;
                    process.Refresh();
                    long memDelta = process.PrivateMemorySize64 - baseMemory;
                    int handleDelta = process.HandleCount - baseHandles;
                    int gdiDelta = GetGuiResources(process.Handle, 0) - baseGdi;

                    Console.WriteLine("60轮私有字节采样: " + string.Join(",", samples));
                    Console.WriteLine($"60轮汇总: 每轮斜率={slopePerRound:F1} B, 内存差={memDelta} B, 句柄差={handleDelta}, GDI差={gdiDelta}");

                    Assert.AreEqual(0, trackingImageService.ActiveGuards);
                    Assert.AreEqual(0, trackingPositionService.ActiveGuards);
                    Assert.AreEqual(0, trackingRoiService.ActiveGuards);
                    Assert.IsTrue(slopePerRound < 512 * 1024, "私有内存每轮爬升过大: " + slopePerRound);
                    Assert.IsTrue(memDelta < 64L * 1024 * 1024, "60 轮总内存增量超 64 MB: " + memDelta);
                    Assert.IsTrue(gdiDelta <= 0, "GDI 句柄泄漏: " + gdiDelta);
                    Assert.IsTrue(handleDelta <= 10, "OS 句柄增量过高: " + handleDelta);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }

        [TestMethod]
        public async Task MissingCameraImage_ReturnsDeviceFaultAndAbortsImmediately()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-demo.rvproj.json"))).Flows.Single();

            var orchestrator = new PartInspectionOrchestrator();
            OperationResult<HoleInspectionResult> run = await orchestrator.InspectSingleHoleAsync(
                new SingleHoleInspectionRequest(
                    flow,
                    migratedDir,
                    "01",
                    Path.Combine(GoldenRoot, "sandbox", "before", "does-not-exist-999.png"),
                    Path.Combine(GoldenRoot, "sandbox", "after", "01.png"),
                    ScrewColor.Silver));

            Assert.IsFalse(run.IsSuccess);
            Assert.AreEqual(OperationFailureKind.DeviceFault, run.FailureKind);
            Assert.IsNull(run.Value);
        }

        [TestMethod]
        public async Task AffineTransformAndCalibCoordAdapters_WorkInFlowExecutor()
        {
            var flow = new ProjectFlow<StationData>
            {
                Name = "adapter-check",
                Nodes = new List<ProjectNode>
                {
                    new ProjectNode
                    {
                        ToolTypeId = ToolTypeIds.CalibCoord,
                        Name = "九点标定0",
                        Parameters = new JObject()
                    },
                    new ProjectNode
                    {
                        ToolTypeId = ToolTypeIds.AffineTransform,
                        Name = "仿射变换0",
                        Parameters = new JObject
                        {
                            ["mFormX"] = "0",
                            ["mFormY"] = "0",
                            ["mFormR"] = "0",
                            ["mToX"] = "10",
                            ["mToY"] = "20",
                            ["mToR"] = "0",
                            ["mMapPointX"] = "3",
                            ["mMapPointY"] = "4"
                        }
                    }
                }
            };

            var pixels = new[]
            {
                new ImageCoordinate(0, 0),
                new ImageCoordinate(0, 10),
                new ImageCoordinate(10, 0),
                new ImageCoordinate(10, 10)
            };
            var robot = new[]
            {
                new Point2D(0, 0),
                new Point2D(20, 0),
                new Point2D(0, 20),
                new Point2D(20, 20)
            };
            var overrides = new FlowRunOverrides(
                new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal)
                {
                    ["九点标定0"] = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["Request"] = new NinePointCalibRequest(pixels, robot)
                    }
                },
                null);

            using (var cache = new HalconModelCache())
            using (var executor = new FlowExecutor(StationFlowRegistry.Create(cache), null))
            {
                OperationResult<FlowRunReport> run = await executor.ExecuteFlowAsync(
                    flow,
                    new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, overrides),
                    CancellationToken.None);

                Assert.IsTrue(run.IsSuccess, run.Message);
                double rms;
                Assert.IsTrue(executor.DataBus.TryGet<double>("九点标定0", PlatformFlowPorts.Rms, out rms));
                Assert.IsTrue(rms < 1e-6);

                double outX;
                double outY;
                Assert.IsTrue(executor.DataBus.TryGet<double>("仿射变换0", PlatformFlowPorts.OutX, out outX));
                Assert.IsTrue(executor.DataBus.TryGet<double>("仿射变换0", PlatformFlowPorts.OutY, out outY));
                Assert.IsTrue(Math.Abs(outX - 13.0) < 1e-6);
                Assert.IsTrue(Math.Abs(outY - 24.0) < 1e-6);
            }
        }

        [TestMethod]
        public async Task Cancellation_StopsPartInspectionAndReleasesGuards()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-multi.rvproj.json"))).Flows.Single();

            var tracker = new GuardTrackingImageService(new HalconImageService());
            var orchestrator = new PartInspectionOrchestrator(new StationFlowDependencies { ImageService = tracker });
            var cts = new CancellationTokenSource();

            OperationResult<PartInspectionResult> result = await orchestrator.InspectPartAsync(
                new PartInspectionRequest(
                    flow,
                    migratedDir,
                    flow.Station.Recipe,
                    Path.Combine(GoldenRoot, "sandbox", "good.tsv"),
                    generatePreviewSnapshots: true),
                (ev, ct) =>
                {
                    if (ev.IsCompleted && ev.HoleIndex == 0)
                    {
                        cts.Cancel();
                    }

                    return Task.CompletedTask;
                },
                cts.Token);

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
            Assert.AreEqual(0, tracker.ActiveGuards);
        }

        [TestMethod]
        public void StationFlowRegistry_RegistersEveryNodeType()
        {
            using (var cache = new HalconModelCache())
            {
                FlowNodeHandlerRegistry registry = StationFlowRegistry.Create(cache);
                var expected = new List<string>(ToolTypeIds.BuiltInToolIds) { Station6418ToolIds.ScrewResult };
                foreach (string toolTypeId in expected)
                {
                    IFlowNodeHandler handler;
                    Assert.IsTrue(registry.TryGetHandler(toolTypeId, out handler), "缺少节点处理器：" + toolTypeId);
                    Assert.AreEqual(toolTypeId, handler.ToolTypeId);
                }
            }
        }

        [TestMethod]
        public async Task StandaloneFlowExecutor_RunsFullDemoFlowIncludingInlineScrewResult()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-demo.rvproj.json"))).Flows.Single();

            string prePath = Path.Combine(GoldenRoot, "sandbox", "before", "01.png");
            string postPath = Path.Combine(GoldenRoot, "sandbox", "after", "01.png");

            var overrides = new FlowRunOverrides(
                new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal)
                {
                    ["图像采集0"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["mImagePath"] = prePath },
                    ["图像采集1"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["mImagePath"] = postPath }
                },
                new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    [PlatformAmbientKeys.ProjectBaseDirectory] = migratedDir,
                    [StationAmbientKeys.FlowDefinition] = flow,
                    [StationAmbientKeys.HoleKey] = "01",
                    [StationAmbientKeys.PreImagePath] = prePath,
                    [StationAmbientKeys.PostImagePath] = postPath
                });

            using (var cache = new HalconModelCache())
            using (var executor = new FlowExecutor(StationFlowRegistry.Create(cache, migratedDir), null))
            {
                OperationResult<FlowRunReport> run = await executor.ExecuteFlowAsync(
                    flow,
                    new FlowExecutionOptions(NodeFailurePolicy.ContinueAlgorithmFailureForJudge, overrides),
                    CancellationToken.None);

                Assert.IsTrue(run.IsSuccess, run.Message);
                bool pass;
                string before;
                string after;
                Assert.IsTrue(executor.DataBus.TryGet<bool>("锁付判定0", StationFlowPorts.Pass, out pass));
                Assert.IsTrue(executor.DataBus.TryGet<string>("锁付判定0", StationFlowPorts.Before, out before));
                Assert.IsTrue(executor.DataBus.TryGet<string>("锁付判定0", StationFlowPorts.After, out after));
                Assert.IsTrue(pass);
                Assert.AreEqual(StageCodes.Ok, before);
                Assert.AreEqual(StageCodes.Ok, after);
            }
        }

        [TestMethod]
        public async Task RimTeachingService_PreCanceledToken_ReturnsCanceledResult()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-products.rvproj.json"))).Flows.Single();

            var cts = new CancellationTokenSource();
            cts.Cancel();
            var service = new RimTeachingService();
            OperationResult<RimTeachingSession> result = await service.PrepareSessionAsync(
                flow,
                migratedDir,
                Path.Combine(GoldenRoot, "sandbox", "before", "shift.png"),
                cts.Token);

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
        }

        [TestMethod]
        public async Task MissingSettingsHeadOrDatum_ReturnsValidationErrorWithoutThrowing()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            string json = File.ReadAllText(Path.Combine(migratedDir, "6418-multi.rvproj.json"));
            var orchestrator = new PartInspectionOrchestrator();

            // 1. settings.Head 指向不存在的节点名 -> 必须返回 ValidationError 而非抛 KeyNotFoundException。
            ProjectFlow<StationData> missingHeadFlow = ProjectJson.Read<StationData>(json).Flows.Single();
            missingHeadFlow.Station.Settings.Head = "不存在的钉头节点";

            OperationResult<PartInspectionResult> partRes = await orchestrator.InspectPartAsync(
                new PartInspectionRequest(missingHeadFlow, migratedDir, missingHeadFlow.Station.Recipe, Path.Combine(GoldenRoot, "sandbox", "good.tsv")),
                null,
                CancellationToken.None);
            Assert.IsFalse(partRes.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, partRes.FailureKind);
            Assert.AreEqual("ORCH_REQUIRED_NODE_MISSING", partRes.ErrorCode);

            // 2. settings.Head 为空 -> 单孔入口也必须返回 ValidationError 而非抛 ArgumentNullException。
            missingHeadFlow.Station.Settings.Head = null;
            OperationResult<HoleInspectionResult> singleRes = await orchestrator.InspectSingleHoleAsync(
                new SingleHoleInspectionRequest(
                    missingHeadFlow,
                    migratedDir,
                    "A/01",
                    Path.Combine(GoldenRoot, "sandbox", "before", "01.png"),
                    Path.Combine(GoldenRoot, "sandbox", "after", "01.png"),
                    ScrewColor.Silver));
            Assert.IsFalse(singleRes.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, singleRes.FailureKind);
            Assert.AreEqual("ORCH_REQUIRED_NODE_MISSING", singleRes.ErrorCode);

            // 3. settings.Datum 指向不存在的节点名 -> 同样返回 ValidationError。
            ProjectFlow<StationData> missingDatumFlow = ProjectJson.Read<StationData>(json).Flows.Single();
            missingDatumFlow.Station.Settings.Datum = "缺失基准节点";
            OperationResult<PartInspectionResult> datumRes = await orchestrator.InspectPartAsync(
                new PartInspectionRequest(missingDatumFlow, migratedDir, missingDatumFlow.Station.Recipe, Path.Combine(GoldenRoot, "sandbox", "good.tsv")),
                null,
                CancellationToken.None);
            Assert.IsFalse(datumRes.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, datumRes.FailureKind);
            Assert.AreEqual("ORCH_REQUIRED_NODE_MISSING", datumRes.ErrorCode);
        }

        [TestMethod]
        public async Task PreviewSnapshotCreationFailure_PropagatesErrorAndDisposesPriorSnapshots()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-multi.rvproj.json"))).Flows.Single();

            var imageTracker = new GuardTrackingImageService(new HalconImageService());
            int callCount = 0;
            VisionFrameSnapshot firstCreatedSnapshot = null;

            var deps = new StationFlowDependencies
            {
                ImageService = imageTracker,
                SnapshotFactory = (img, nodeName, overlays, normalize) =>
                {
                    callCount++;
                    if (callCount == 1)
                    {
                        OperationResult<VisionFrameSnapshot> ok = VisionFrameSnapshot.CreateOwnedCopy(
                            img, nodeName, overlays, null, normalize);
                        firstCreatedSnapshot = ok.Value;
                        return ok;
                    }

                    return OperationResult<VisionFrameSnapshot>.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        "SNAPSHOT_MOCK_FAILURE",
                        "模拟第二张预览快照复制失败");
                }
            };

            var orchestrator = new PartInspectionOrchestrator(deps);
            OperationResult<PartInspectionResult> run = await orchestrator.InspectPartAsync(
                new PartInspectionRequest(
                    flow,
                    migratedDir,
                    flow.Station.Recipe,
                    Path.Combine(GoldenRoot, "sandbox", "good.tsv"),
                    generatePreviewSnapshots: true),
                null,
                CancellationToken.None);

            Assert.IsFalse(run.IsSuccess, "生成预览快照失败时禁止静默报成功。");
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, run.FailureKind);
            Assert.AreEqual("SNAPSHOT_MOCK_FAILURE", run.ErrorCode);
            Assert.AreEqual(0, imageTracker.ActiveGuards, "失败退出后所有图像守卫必须归零。");
            Assert.IsNotNull(firstCreatedSnapshot);
            Assert.ThrowsException<ObjectDisposedException>(() => firstCreatedSnapshot.Image, "已创建的首张快照必须在 finally 中释放。");
        }

        private sealed class GuardTrackingImageService : IHalconImageService
        {
            private readonly IHalconImageService _inner;
            private readonly List<HalconObjectGuard<HImage>> _guards = new List<HalconObjectGuard<HImage>>();

            public GuardTrackingImageService(IHalconImageService inner)
            {
                _inner = inner;
            }

            public int ActiveGuards
            {
                get
                {
                    lock (_guards)
                    {
                        return _guards.Count(g => g.HasValue);
                    }
                }
            }

            public OperationResult<HalconObjectGuard<HImage>> ReadImageFromFile(string path)
            {
                OperationResult<HalconObjectGuard<HImage>> res = _inner.ReadImageFromFile(path);
                if (res.IsSuccess)
                {
                    lock (_guards)
                    {
                        _guards.Add(res.Value);
                    }
                }

                return res;
            }

            public OperationResult<HalconObjectGuard<HImage>> CreateFromMono8Buffer(byte[] data, int width, int height)
            {
                OperationResult<HalconObjectGuard<HImage>> res = _inner.CreateFromMono8Buffer(data, width, height);
                if (res.IsSuccess)
                {
                    lock (_guards)
                    {
                        _guards.Add(res.Value);
                    }
                }

                return res;
            }

            public OperationResult WriteLosslessPng(HImage image, string path)
            {
                return _inner.WriteLosslessPng(image, path);
            }
        }

        private sealed class GuardTrackingPositionService : IPositionCorrectionService
        {
            private readonly IPositionCorrectionService _inner;
            private readonly List<HalconObjectGuard<HImage>> _guards = new List<HalconObjectGuard<HImage>>();

            public GuardTrackingPositionService(IPositionCorrectionService inner)
            {
                _inner = inner;
            }

            public int ActiveGuards
            {
                get
                {
                    lock (_guards)
                    {
                        return _guards.Count(g => g.HasValue);
                    }
                }
            }

            public OperationResult<PositionCorrectionResult> Correct(HImage image, PositionCorrectionRequest request)
            {
                OperationResult<PositionCorrectionResult> res = _inner.Correct(image, request);
                if (res.IsSuccess && res.Value.CorrectedImage != null)
                {
                    lock (_guards)
                    {
                        _guards.Add(res.Value.CorrectedImage);
                    }
                }

                return res;
            }
        }

        private sealed class GuardTrackingRoiService : IRoiCreationService
        {
            private readonly IRoiCreationService _inner;
            private readonly List<HalconObjectGuard<HImage>> _guards = new List<HalconObjectGuard<HImage>>();

            public GuardTrackingRoiService(IRoiCreationService inner)
            {
                _inner = inner;
            }

            public int ActiveGuards
            {
                get
                {
                    lock (_guards)
                    {
                        return _guards.Count(g => g.HasValue);
                    }
                }
            }

            public OperationResult<CreateRoiResult> CreateRoi(HImage image, CreateRoiRequest request)
            {
                OperationResult<CreateRoiResult> res = _inner.CreateRoi(image, request);
                if (res.IsSuccess && res.Value.CroppedImage != null)
                {
                    lock (_guards)
                    {
                        _guards.Add(res.Value.CroppedImage);
                    }
                }

                return res;
            }
        }
    }
}
