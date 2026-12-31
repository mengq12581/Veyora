using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Inspection;
using Veyora.Station6418.Domain.Teaching;

namespace Veyora.Tests.Integration
{
    /// <summary>
    /// 外圈示教服务回归：只读不污染运行中流程、右/下边界严格小于校验、尺寸不匹配防御与句柄安全释放。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class RimTeachingRegressionTests
    {
        private const string GoldenRoot = @"E:\jst\6418-bot-work\golden-baseline";

        [TestMethod]
        public async Task TeachShiftedRim_ReadOnlyAndMatchesSavedProductRim()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectDocument<StationData> document = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-products.rvproj.json")));
            string beforeJson = ProjectJson.Write(document);
            ProjectFlow<StationData> flow = document.Flows.Single();
            TaughtRim savedRim = flow.Station.Recipe.Points[0].Rim;
            Assert.IsNotNull(savedRim);

            string shiftPreImage = Path.Combine(GoldenRoot, "sandbox", "before", "shift.png");
            var service = new RimTeachingService();

            OperationResult<RimTeachingSession> prepared = await service.PrepareSessionAsync(
                flow,
                migratedDir,
                shiftPreImage,
                CancellationToken.None);
            Assert.IsTrue(prepared.IsSuccess, prepared.Message);

            TaughtRim fitted;
            using (RimTeachingSession session = prepared.Value)
            {
                Assert.AreEqual(640, session.ImageWidthPx);
                Assert.AreEqual(480, session.ImageHeightPx);
                Assert.IsFalse(session.IsDisposed);
                Assert.IsNotNull(session.DisplayFrame);
                Assert.IsFalse(session.DisplayFrame.HasReducedDomain, "示教显示帧须已展开全图定义域防止黑屏。");

                OperationResult<TaughtRim> fitResult = service.FitRim(
                    session,
                    savedRim.CenterColumnPx,
                    savedRim.CenterRowPx,
                    84.0);
                Assert.IsTrue(fitResult.IsSuccess, fitResult.Message);
                fitted = fitResult.Value;

                Assert.IsTrue(Math.Abs(fitted.CenterColumnPx - savedRim.CenterColumnPx) < 0.1,
                    $"X 差过大：{fitted.CenterColumnPx} vs {savedRim.CenterColumnPx}");
                Assert.IsTrue(Math.Abs(fitted.CenterRowPx - savedRim.CenterRowPx) < 0.1,
                    $"Y 差过大：{fitted.CenterRowPx} vs {savedRim.CenterRowPx}");
                Assert.IsTrue(Math.Abs(fitted.RadiusPx - savedRim.RadiusPx) < 0.1,
                    $"Radius 差过大：{fitted.RadiusPx} vs {savedRim.RadiusPx}");
                Assert.AreEqual(640, fitted.ImageWidthPx);
                Assert.AreEqual(480, fitted.ImageHeightPx);

                // 右/下边界严格小于：x + r == width 或 y + r == height 必须拒绝。
                Assert.AreEqual(
                    OperationFailureKind.ValidationError,
                    service.FitRim(session, 640.0 - 50.0, 240.0, 50.0).FailureKind);
                Assert.AreEqual(
                    OperationFailureKind.ValidationError,
                    service.FitRim(session, 320.0, 480.0 - 50.0, 50.0).FailureKind);
            }

            // 释放后再次调用必须返回验证错误且可重复 Dispose。
            prepared.Value.Dispose();
            Assert.IsTrue(prepared.Value.IsDisposed);
            Assert.AreEqual(
                OperationFailureKind.ValidationError,
                service.FitRim(prepared.Value, 320, 240, 84).FailureKind);

            // 确认工程文档全程未被任何示教操作修改。
            Assert.AreEqual(beforeJson, ProjectJson.Write(document));

            // 用刚示教出的外圈跑单孔回放，确认完整通过。
            var orchestrator = new PartInspectionOrchestrator();
            var pointWithTaughtRim = new HolePoint
            {
                Face = "A",
                Hole = "01",
                Color = ScrewColor.Silver,
                Rim = fitted
            };
            OperationResult<HoleInspectionResult> single = await orchestrator.InspectSingleHoleAsync(
                new SingleHoleInspectionRequest(
                    flow,
                    migratedDir,
                    "A/01",
                    shiftPreImage,
                    Path.Combine(GoldenRoot, "sandbox", "after", "shift.png"),
                    ScrewColor.Silver,
                    recipe: flow.Station.Recipe,
                    point: pointWithTaughtRim));
            Assert.IsTrue(single.IsSuccess, single.Message);
            Assert.AreEqual(StageCodes.Ok, single.Value.BeforeStatus);
            Assert.AreEqual(StageCodes.Ok, single.Value.AfterStatus);
        }

        [TestMethod]
        public void ValidateRimBounds_EnforcesStrictRightAndBottomInequalities()
        {
            // 左/上允许 >=，右/下严格 <。
            Assert.IsTrue(RimTeachingService.ValidateRimBounds(50.0, 50.0, 50.0, 640, 480).IsSuccess);
            Assert.IsTrue(RimTeachingService.ValidateRimBounds(589.999, 429.999, 50.0, 640, 480).IsSuccess);

            Assert.IsFalse(RimTeachingService.ValidateRimBounds(49.999, 50.0, 50.0, 640, 480).IsSuccess);
            Assert.IsFalse(RimTeachingService.ValidateRimBounds(50.0, 49.999, 50.0, 640, 480).IsSuccess);
            Assert.IsFalse(RimTeachingService.ValidateRimBounds(590.0, 240.0, 50.0, 640, 480).IsSuccess);
            Assert.IsFalse(RimTeachingService.ValidateRimBounds(320.0, 430.0, 50.0, 640, 480).IsSuccess);
            Assert.IsFalse(RimTeachingService.ValidateRimBounds(320.0, 240.0, 0.0, 640, 480).IsSuccess);
            Assert.IsFalse(RimTeachingService.ValidateRimBounds(double.NaN, 240.0, 50.0, 640, 480).IsSuccess);
        }

        [TestMethod]
        public async Task TaughtRim_ImageSizeMismatch_FailsPreRimMeasureCircle()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-products.rvproj.json"))).Flows.Single();

            var mismatchedRim = new TaughtRim
            {
                CenterColumnPx = 320.0,
                CenterRowPx = 240.0,
                RadiusPx = 84.0,
                ImageWidthPx = 800,
                ImageHeightPx = 600
            };
            var point = new HolePoint { Face = "A", Hole = "01", Color = ScrewColor.Silver, Rim = mismatchedRim };
            var orchestrator = new PartInspectionOrchestrator();
            OperationResult<HoleInspectionResult> run = await orchestrator.InspectSingleHoleAsync(
                new SingleHoleInspectionRequest(
                    flow,
                    migratedDir,
                    "A/01",
                    Path.Combine(GoldenRoot, "sandbox", "before", "01.png"),
                    Path.Combine(GoldenRoot, "sandbox", "after", "01.png"),
                    ScrewColor.Silver,
                    point: point));

            Assert.IsFalse(run.IsSuccess);
            Assert.AreEqual(StageCodes.Invalid, run.Value.BeforeStatus);
            Assert.AreEqual(StageCodes.Skip, run.Value.AfterStatus);
        }

        [TestMethod]
        public async Task PrepareSession_InvalidPathCharacters_ReturnsValidationErrorInsteadOfThrowing()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-products.rvproj.json"))).Flows.Single();

            var service = new RimTeachingService();
            OperationResult<RimTeachingSession> badImagePath = await service.PrepareSessionAsync(
                flow,
                migratedDir,
                "bad\0|<>path?.png",
                CancellationToken.None);

            Assert.IsFalse(badImagePath.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, badImagePath.FailureKind);
            Assert.AreEqual("TEACH_PATH_INVALID", badImagePath.ErrorCode);

            // 模板路径非法时同样返回 ValidationError 而非抛出未捕获异常。
            ProjectFlow<StationData> badModelFlow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-products.rvproj.json"))).Flows.Single();
            ProjectNode matchingNode = badModelFlow.Nodes.First(n => n.ToolTypeId == ToolTypeIds.Matching);
            matchingNode.ModelPath = "models/bad\0|<>model.shm";

            OperationResult<RimTeachingSession> badModelResult = await service.PrepareSessionAsync(
                badModelFlow,
                migratedDir,
                Path.Combine(GoldenRoot, "sandbox", "before", "shift.png"),
                CancellationToken.None);

            Assert.IsFalse(badModelResult.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, badModelResult.FailureKind);
            Assert.AreEqual("TEACH_PATH_INVALID", badModelResult.ErrorCode);
        }

        [TestMethod]
        public async Task PrepareSession_SnapshotFailureOrException_ReleasesAlignedGuardCleanly()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-products.rvproj.json"))).Flows.Single();
            string shiftPreImage = Path.Combine(GoldenRoot, "sandbox", "before", "shift.png");

            Veyora.Halcon.HalconObjectGuard<HalconDotNet.HImage> trackedGuard = null;
            var posTracker = new SingleGuardCapturingPositionService(
                new Veyora.Halcon.PositionCorrectionService(),
                g => trackedGuard = g);

            // 1. SnapshotFactory 返回失败结果 -> 返回失败且 alignedGuard 已释放。
            var failService = new RimTeachingService(
                positionService: posTracker,
                snapshotFactory: (img, name) => OperationResult<Veyora.Halcon.VisionFrameSnapshot>.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    "MOCK_SNAPSHOT_FAIL",
                    "模拟显示快照创建失败"));

            OperationResult<RimTeachingSession> failRes = await failService.PrepareSessionAsync(
                flow, migratedDir, shiftPreImage, CancellationToken.None);
            Assert.IsFalse(failRes.IsSuccess);
            Assert.AreEqual("MOCK_SNAPSHOT_FAIL", failRes.ErrorCode);
            Assert.IsNotNull(trackedGuard);
            Assert.IsFalse(trackedGuard.HasValue, "快照失败时 alignedGuard 必须已被释放。");

            // 2. SnapshotFactory 抛出异常 -> 转为 OperationResult 且 alignedGuard 已释放。
            trackedGuard = null;
            var throwService = new RimTeachingService(
                positionService: posTracker,
                snapshotFactory: (img, name) => throw new InvalidOperationException("模拟快照异常"));

            OperationResult<RimTeachingSession> throwRes = await throwService.PrepareSessionAsync(
                flow, migratedDir, shiftPreImage, CancellationToken.None);
            Assert.IsFalse(throwRes.IsSuccess);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, throwRes.FailureKind);
            Assert.IsNotNull(trackedGuard);
            Assert.IsFalse(trackedGuard.HasValue, "快照异常时 alignedGuard 必须已被释放。");
        }

        private sealed class SingleGuardCapturingPositionService : Veyora.Halcon.IPositionCorrectionService
        {
            private readonly Veyora.Halcon.IPositionCorrectionService _inner;
            private readonly Action<Veyora.Halcon.HalconObjectGuard<HalconDotNet.HImage>> _onCreated;

            public SingleGuardCapturingPositionService(
                Veyora.Halcon.IPositionCorrectionService inner,
                Action<Veyora.Halcon.HalconObjectGuard<HalconDotNet.HImage>> onCreated)
            {
                _inner = inner;
                _onCreated = onCreated;
            }

            public OperationResult<Veyora.Halcon.PositionCorrectionResult> Correct(
                HalconDotNet.HImage image,
                Veyora.Halcon.PositionCorrectionRequest request)
            {
                OperationResult<Veyora.Halcon.PositionCorrectionResult> res = _inner.Correct(image, request);
                if (res.IsSuccess && res.Value.CorrectedImage != null)
                {
                    _onCreated(res.Value.CorrectedImage);
                }

                return res;
            }
        }
    }
}
