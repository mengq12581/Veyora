using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Tests.Integration
{
    /// <summary>
    /// 双件 54 孔载具隔离回归（对标原 Carrier54Probe）：
    /// 倒序 TSV 装载、左右双件按 (CarrierId, PartSerial, RunId) 隔离、只增不覆归档、
    /// 归档文件数 = stages*2 + 1、result.json 含生效阈值快照、以及清单非法输入防御。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class Carrier54IsolationTests
    {
        private const string GoldenRoot = @"E:\jst\6418-bot-work\golden-baseline";
        private const string TempBase = @"E:\jst\6418-bot-work\tmp\slice1f-tests";
        private static readonly string[] MixedAfter = { "MISSING", "WRONG", "OFFSET", "SKIP", "INVALID", "OK" };

        private string _tempDir;

        [TestInitialize]
        public void Setup()
        {
            _tempDir = Path.Combine(TempBase, "carrier54-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        [TestMethod]
        public async Task DualPart54Holes_ReversedManifests_IsolatedAndArchivedCorrectly()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectDocument<StationData> document = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "carrier-54.rvproj.json")));
            ProjectFlow<StationData> flow = document.Flows.Single();
            PartRecipe recipe = flow.Station.Recipe;

            string traceRoot = Path.Combine(_tempDir, "trace");
            var archiveService = new TraceArchiveService(traceRoot);
            var renderer = new HeadlessOverlayRenderer();
            var orchestrator = new PartInspectionOrchestrator();
            var runIds = new HashSet<string>(StringComparer.Ordinal);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int pair = 1; pair <= 2; pair++)
            {
                string carrier = "C54-" + pair.ToString("D5", CultureInfo.InvariantCulture);
                for (int side = 0; side < 2; side++)
                {
                    string serial = carrier + (side == 0 ? "-L" : "-R");
                    bool mixed = side == (pair % 2);
                    string sourceManifestPath = Path.Combine(GoldenRoot, "sandbox", "pair", mixed ? "mixed.tsv" : "good.tsv");
                    string[] rawLines = File.ReadAllLines(sourceManifestPath);
                    string[][] rows = rawLines.Skip(1).Select(l => l.Split('\t')).ToArray();
                    foreach (string[] cols in rows)
                    {
                        cols[0] = carrier;
                        cols[1] = serial;
                    }

                    // 故意倒序写入 TSV，验证编排器严格按 Face/Hole 键（保留前导零）匹配，绝不按行号对应。
                    string reversedManifest = Path.Combine(_tempDir, serial + ".tsv");
                    File.WriteAllLines(
                        reversedManifest,
                        new[] { rawLines[0] }.Concat(rows.Reverse().Select(r => string.Join("\t", r))));

                    // 交替验证：奇数对由外部传入统一 RunId 到 TraceRunHeader 与 PartInspectionRequest；
                    // 偶数对由归档服务生成 RunId 后透传给编排器，均保证 ArchiveRunId == InspectionRunId。
                    string explicitRunId = (pair % 2 == 1)
                        ? ("c54run" + pair.ToString(CultureInfo.InvariantCulture) + (side == 0 ? "L" : "R"))
                        : null;
                    OperationResult<ITraceRunWriter> writerResult = await archiveService.BeginRunAsync(
                        new TraceRunHeader(serial, recipe.ProductName + " · " + recipe.Version, carrier, "carrier-54", reversedManifest, runId: explicitRunId),
                        CancellationToken.None);
                    Assert.IsTrue(writerResult.IsSuccess, writerResult.Message);

                    PartInspectionResult part;
                    TraceRunSummary committedSummary;
                    using (ITraceRunWriter writer = writerResult.Value)
                    {
                        if (explicitRunId != null)
                        {
                            Assert.AreEqual(explicitRunId, writer.RunId);
                        }

                        var request = new PartInspectionRequest(
                            flow,
                            migratedDir,
                            recipe,
                            reversedManifest,
                            generatePreviewSnapshots: true,
                            runId: writer.RunId);
                        OperationResult<PartInspectionResult> run = await orchestrator.InspectPartAsync(
                            request,
                            async (ev, ct) =>
                            {
                                Assert.AreEqual(writer.RunId, ev.RunId, "进度事件 RunId 必须与归档写入器一致");
                                if (!ev.IsCompleted)
                                {
                                    return;
                                }

                                OperationResult appended = await PartArchiveBridge.AppendCompletedHoleAsync(writer, ev, renderer, ct);
                                Assert.IsTrue(appended.IsSuccess, serial + " " + ev.Result.HoleKey + " 归档失败：" + appended.Message);
                            },
                            CancellationToken.None);

                        Assert.IsTrue(run.IsSuccess, run.Message);
                        part = run.Value;
                        Assert.AreEqual(writer.RunId, part.RunId, "检测结果 RunId 必须与归档写入器一致");

                        OperationResult<TraceRunSummary> commit = await writer.CommitAsync(
                            new TraceRunCommit { IsPass = part.IsPass, FailedHoleKeys = part.FailedHoleKeys },
                            CancellationToken.None);
                        Assert.IsTrue(commit.IsSuccess, commit.Message);
                        committedSummary = commit.Value;
                        Assert.AreEqual(committedSummary.Id, part.RunId, "ArchiveRunId 必须严格等于 InspectionRunId");
                    }

                    Assert.AreEqual("SIM-54 · V1", part.ProductLabel);
                    Assert.AreEqual(carrier, part.CarrierId);
                    Assert.AreEqual(serial, part.PartSerial);
                    Assert.AreEqual(!mixed, part.IsPass);
                    Assert.AreEqual(27, part.Holes.Count);
                    Assert.IsTrue(runIds.Add(committedSummary.Id));
                    Assert.IsTrue(folders.Add(committedSummary.Folder));

                    OperationResult<TraceRunRecord> loaded = await archiveService.LoadRunDetailAsync(committedSummary, CancellationToken.None);
                    Assert.IsTrue(loaded.IsSuccess, loaded.Message);
                    TraceRunRecord record = loaded.Value;
                    Assert.AreEqual(27, record.Rows.Count);
                    Assert.AreEqual(mixed ? "NG" : "OK", record.Verdict);

                    int stages = 0;
                    for (int i = 0; i < 27; i++)
                    {
                        string expectedKey = rows[i][2] + "/" + rows[i][3];
                        string expectedBefore = mixed && (i % 6 == 3) ? StageCodes.NoDatum : StageCodes.Ok;
                        string expectedAfter = mixed ? MixedAfter[i % 6] : StageCodes.Ok;
                        bool expectedPass = expectedBefore == StageCodes.Ok && expectedAfter == StageCodes.Ok;

                        HoleInspectionResult live = part.Holes[i];
                        TraceHoleRecord archived = record.Rows[i];

                        Assert.AreEqual(expectedKey, live.HoleKey);
                        Assert.AreEqual(expectedKey, archived.Key);
                        Assert.AreEqual(rows[i][4], live.RequestId);
                        Assert.AreEqual(rows[i][4], archived.Request);
                        Assert.AreEqual(carrier, archived.Carrier);
                        Assert.AreEqual(serial, archived.Serial);
                        Assert.AreEqual(expectedBefore, live.BeforeStatus);
                        Assert.AreEqual(expectedBefore, archived.Before);
                        Assert.AreEqual(expectedAfter, live.AfterStatus);
                        Assert.AreEqual(expectedAfter, archived.After);
                        Assert.AreEqual(expectedPass, live.IsPass);
                        Assert.AreEqual(expectedPass, archived.Pass);
                        Assert.IsNotNull(archived.AppliedLimits, serial + " " + expectedKey + " result.json 缺少生效阈值快照");
                        Assert.AreEqual(3.0, archived.AppliedLimits.PreOffsetLimitPx);
                        Assert.AreEqual(3.0, archived.AppliedLimits.PostOffsetLimitPx);
                        Assert.AreEqual(80.0, archived.AppliedLimits.BlackMeanUpperLimit);
                        Assert.AreEqual(135.0, archived.AppliedLimits.SilverMeanLowerLimit);
                        Assert.AreEqual(250.0, archived.AppliedLimits.GlareMaxLowerLimit);
                        Assert.AreEqual(2.0, archived.AppliedLimits.EmptyHoleRadiusTolerancePx);

                        string stem = (i + 1).ToString("D4", CultureInfo.InvariantCulture) + (expectedPass ? "_OK" : "_NG");
                        Assert.AreEqual(stem + "_before", archived.Left);
                        stages++;
                        if (expectedAfter == StageCodes.Skip)
                        {
                            Assert.IsNull(archived.Right, serial + " " + expectedKey + " 锁后 SKIP 不得落锁后图");
                        }
                        else
                        {
                            Assert.AreEqual(stem + "_after", archived.Right);
                            stages++;
                        }
                    }

                    string runFolder = Path.Combine(traceRoot, committedSummary.Folder);
                    FileInfo[] archivedFiles = new DirectoryInfo(runFolder).GetFiles();
                    Assert.AreEqual(stages * 2 + 1, archivedFiles.Length, "归档文件数必须严格等于 stages*2 + 1");
                }
            }

            // 最终跨件对账：共 4 件（2 载具 × 左右件），每个载具恰有 1 OK 与 1 NG，零串数、零覆盖。
            OperationResult<IReadOnlyList<TraceRunSummary>> allRuns = await archiveService.QueryRunsAsync(
                new TraceQueryFilter(DateTime.Now.AddDays(-1), DateTime.Now.AddDays(1), pageSize: -1),
                CancellationToken.None);
            Assert.IsTrue(allRuns.IsSuccess, allRuns.Message);
            Assert.AreEqual(4, allRuns.Value.Count);
            foreach (IGrouping<string, TraceRunSummary> group in allRuns.Value.GroupBy(r => r.Carrier))
            {
                Assert.AreEqual(2, group.Count());
                Assert.AreEqual(1, group.Count(r => r.Verdict == "OK"));
                Assert.AreEqual(1, group.Count(r => r.Verdict == "NG"));
            }
        }

        [TestMethod]
        public async Task ManifestValidationAndMissingRequestOrImage_HandledExplicitly()
        {
            var recipe = new PartRecipe
            {
                Product = "CHK",
                Revision = "V1",
                Points = new List<HolePoint>
                {
                    new HolePoint { Face = "A", Hole = "01", Color = ScrewColor.Silver },
                    new HolePoint { Face = "A", Hole = "02", Color = ScrewColor.Black }
                }
            };

            // 1. 前导零严格区分："A/1" 不匹配 "A/01"，必须拒为点表外孔位。
            string badLeadingZero = Path.Combine(_tempDir, "leading-zero.tsv");
            File.WriteAllLines(badLeadingZero, new[]
            {
                PartManifestLoader.ExpectedHeader,
                "C1\tS1\tA\t1\tR0\tpre1.png\tpost1.png"
            });
            OperationResult<LoadedPartManifest> r1 = PartManifestLoader.Load(recipe, badLeadingZero);
            Assert.AreEqual(OperationFailureKind.ValidationError, r1.FailureKind);
            StringAssert.Contains(r1.Message, "点表外孔位");

            // 2. 混入他件载具或序列号必须拒绝。
            string mixedPart = Path.Combine(_tempDir, "mixed-part.tsv");
            File.WriteAllLines(mixedPart, new[]
            {
                PartManifestLoader.ExpectedHeader,
                "C1\tS1\tA\t01\tR0\tpre1.png\tpost1.png",
                "C1\tS2\tA\t02\tR1\tpre2.png\tpost2.png"
            });
            OperationResult<LoadedPartManifest> r2 = PartManifestLoader.Load(recipe, mixedPart);
            Assert.AreEqual(OperationFailureKind.ValidationError, r2.FailureKind);
            StringAssert.Contains(r2.Message, "混入其他载具或工件");

            // 3. 缺请求（A/02 未在 TSV 中）与缺图（A/01 路径不存在）在编排中输出 SKIP/SKIP。
            string missingFilesTsv = Path.Combine(_tempDir, "missing.tsv");
            File.WriteAllLines(missingFilesTsv, new[]
            {
                PartManifestLoader.ExpectedHeader,
                "C1\tS1\tA\t01\tR0\tnonexistent-pre.png\tnonexistent-post.png"
            });
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-multi.rvproj.json"))).Flows.Single();

            var orchestrator = new PartInspectionOrchestrator();
            OperationResult<PartInspectionResult> run = await orchestrator.InspectPartAsync(
                new PartInspectionRequest(flow, migratedDir, recipe, missingFilesTsv),
                null,
                CancellationToken.None);

            Assert.IsTrue(run.IsSuccess, run.Message);
            Assert.IsFalse(run.Value.IsPass);
            Assert.AreEqual(2, run.Value.Holes.Count);
            Assert.AreEqual(StageCodes.Skip, run.Value.Holes[0].BeforeStatus);
            Assert.AreEqual(StageCodes.Skip, run.Value.Holes[0].AfterStatus);
            Assert.AreEqual("缺少图像", run.Value.Holes[0].Detail);
            Assert.AreEqual(StageCodes.Skip, run.Value.Holes[1].BeforeStatus);
            Assert.AreEqual(StageCodes.Skip, run.Value.Holes[1].AfterStatus);
            Assert.AreEqual("缺少请求", run.Value.Holes[1].Detail);
        }

        [TestMethod]
        public async Task WrongWriterIdentity_RejectedByBridgeAndArchiveServiceWithoutCrossPartBleed()
        {
            string migratedDir = Path.Combine(GoldenRoot, "migrated-rvproj");
            ProjectFlow<StationData> flow = ProjectJson.Read<StationData>(
                File.ReadAllText(Path.Combine(migratedDir, "6418-multi.rvproj.json"))).Flows.Single();
            PartRecipe recipe = flow.Station.Recipe;

            string traceRoot = Path.Combine(_tempDir, "trace-mismatch");
            var archiveService = new TraceArchiveService(traceRoot);
            var renderer = new HeadlessOverlayRenderer();
            var orchestrator = new PartInspectionOrchestrator();

            string leftManifest = Path.Combine(_tempDir, "left-only.tsv");
            string[] goodLines = File.ReadAllLines(Path.Combine(GoldenRoot, "sandbox", "good.tsv"));
            string[][] rows = goodLines.Skip(1).Select(l => l.Split('\t')).ToArray();
            foreach (string[] cols in rows)
            {
                cols[0] = "C54-00099";
                cols[1] = "C54-00099-L";
                cols[5] = Path.Combine(GoldenRoot, "sandbox", cols[5].Replace('/', Path.DirectorySeparatorChar));
                cols[6] = Path.Combine(GoldenRoot, "sandbox", cols[6].Replace('/', Path.DirectorySeparatorChar));
            }

            File.WriteAllLines(leftManifest, new[] { goodLines[0] }.Concat(rows.Select(r => string.Join("\t", r))));

            DateTime baseTime = new DateTime(2026, 12, 30, 8, 0, 0);
            OperationResult<ITraceRunWriter> leftBegin = await archiveService.BeginRunAsync(
                new TraceRunHeader("C54-00099-L", "SIM-54 · V1", "C54-00099", "carrier-54", leftManifest, runId: "runLeft01", startedLocal: baseTime),
                CancellationToken.None);
            OperationResult<ITraceRunWriter> rightBegin = await archiveService.BeginRunAsync(
                new TraceRunHeader("C54-00099-R", "SIM-54 · V1", "C54-00099", "carrier-54", leftManifest, runId: "runRight01", startedLocal: baseTime.AddSeconds(1)),
                CancellationToken.None);
            OperationResult<ITraceRunWriter> diffRunBegin = await archiveService.BeginRunAsync(
                new TraceRunHeader("C54-00099-L", "SIM-54 · V1", "C54-00099", "carrier-54", leftManifest, runId: "runLeftOther", startedLocal: baseTime.AddSeconds(2)),
                CancellationToken.None);
            OperationResult<ITraceRunWriter> diffCarrierBegin = await archiveService.BeginRunAsync(
                new TraceRunHeader("C54-00099-L", "SIM-54 · V1", "C54-00088", "carrier-54", leftManifest, runId: "runLeft01", startedLocal: baseTime.AddSeconds(3)),
                CancellationToken.None);
            Assert.IsTrue(leftBegin.IsSuccess, leftBegin.Message);
            Assert.IsTrue(rightBegin.IsSuccess, rightBegin.Message);
            Assert.IsTrue(diffRunBegin.IsSuccess, diffRunBegin.Message);
            Assert.IsTrue(diffCarrierBegin.IsSuccess, diffCarrierBegin.Message);

            using (ITraceRunWriter leftWriter = leftBegin.Value)
            using (ITraceRunWriter rightWriter = rightBegin.Value)
            using (ITraceRunWriter diffRunWriter = diffRunBegin.Value)
            using (ITraceRunWriter diffCarrierWriter = diffCarrierBegin.Value)
            {
                bool checkedMismatch = false;
                var request = new PartInspectionRequest(
                    flow,
                    migratedDir,
                    recipe,
                    leftManifest,
                    generatePreviewSnapshots: true,
                    runId: leftWriter.RunId);

                OperationResult<PartInspectionResult> run = await orchestrator.InspectPartAsync(
                    request,
                    async (ev, ct) =>
                    {
                        if (!ev.IsCompleted || checkedMismatch)
                        {
                            return;
                        }

                        checkedMismatch = true;

                        // 1. 故意错接右件写入器（Serial + RunId 不匹配）：Bridge 必须显式拒绝。
                        OperationResult wrongRight = await PartArchiveBridge.AppendCompletedHoleAsync(rightWriter, ev, renderer, ct);
                        Assert.IsFalse(wrongRight.IsSuccess);
                        Assert.AreEqual(OperationFailureKind.ValidationError, wrongRight.FailureKind);
                        Assert.AreEqual("ARCHIVE_IDENTITY_MISMATCH", wrongRight.ErrorCode);
                        Assert.AreEqual(0, rightWriter.HoleCount);
                        Assert.AreEqual(0, Directory.GetFiles(Path.Combine(traceRoot, rightWriter.Folder)).Length);

                        // 2. 同载具同序列号但 RunId 不同：Bridge 必须显式拒绝。
                        OperationResult wrongRun = await PartArchiveBridge.AppendCompletedHoleAsync(diffRunWriter, ev, renderer, ct);
                        Assert.IsFalse(wrongRun.IsSuccess);
                        Assert.AreEqual("ARCHIVE_IDENTITY_MISMATCH", wrongRun.ErrorCode);
                        Assert.AreEqual(0, diffRunWriter.HoleCount);

                        // 3. 同序列号同 RunId 但载具不同：Bridge 必须显式拒绝。
                        OperationResult wrongCarrier = await PartArchiveBridge.AppendCompletedHoleAsync(diffCarrierWriter, ev, renderer, ct);
                        Assert.IsFalse(wrongCarrier.IsSuccess);
                        Assert.AreEqual("ARCHIVE_IDENTITY_MISMATCH", wrongCarrier.ErrorCode);
                        Assert.AreEqual(0, diffCarrierWriter.HoleCount);

                        // 4. 绕过 Bridge 直接向 TraceArchiveService 写入错配三元组：服务层自身也必须拒止而非覆盖。
                        OperationResult directBadRunId = await rightWriter.AppendHoleAsync(
                            new TraceHoleWriteRequest
                            {
                                ExpectedRunId = leftWriter.RunId,
                                Hole = new TraceHoleRecord
                                {
                                    Key = ev.Result.HoleKey,
                                    Serial = "C54-00099-R",
                                    Carrier = "C54-00099",
                                    Before = ev.Result.BeforeStatus,
                                    After = ev.Result.AfterStatus,
                                    Pass = ev.Result.IsPass
                                }
                            },
                            ct);
                        Assert.IsFalse(directBadRunId.IsSuccess);
                        Assert.AreEqual("ARCHIVE_IDENTITY_MISMATCH", directBadRunId.ErrorCode);

                        OperationResult directBadSerial = await rightWriter.AppendHoleAsync(
                            new TraceHoleWriteRequest
                            {
                                ExpectedRunId = rightWriter.RunId,
                                Hole = new TraceHoleRecord
                                {
                                    Key = ev.Result.HoleKey,
                                    Serial = "C54-00099-L",
                                    Carrier = "C54-00099",
                                    Before = ev.Result.BeforeStatus,
                                    After = ev.Result.AfterStatus,
                                    Pass = ev.Result.IsPass
                                }
                            },
                            ct);
                        Assert.IsFalse(directBadSerial.IsSuccess);
                        Assert.AreEqual("ARCHIVE_IDENTITY_MISMATCH", directBadSerial.ErrorCode);

                        OperationResult directBadCarrier = await rightWriter.AppendHoleAsync(
                            new TraceHoleWriteRequest
                            {
                                ExpectedRunId = rightWriter.RunId,
                                Hole = new TraceHoleRecord
                                {
                                    Key = ev.Result.HoleKey,
                                    Serial = "C54-00099-R",
                                    Carrier = "C54-OTHER",
                                    Before = ev.Result.BeforeStatus,
                                    After = ev.Result.AfterStatus,
                                    Pass = ev.Result.IsPass
                                }
                            },
                            ct);
                        Assert.IsFalse(directBadCarrier.IsSuccess);
                        Assert.AreEqual("ARCHIVE_IDENTITY_MISMATCH", directBadCarrier.ErrorCode);
                        Assert.AreEqual(0, rightWriter.HoleCount);
                    },
                    CancellationToken.None);

                Assert.IsTrue(run.IsSuccess, run.Message);
                Assert.IsTrue(checkedMismatch);
            }
        }
    }
}
