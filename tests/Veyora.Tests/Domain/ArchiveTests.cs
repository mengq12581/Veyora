using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;

namespace Veyora.Tests.Domain
{
    /// <summary>
    /// 追溯归档测试：磁盘告警/满拒止、路径穿越与分段净化、只增不覆冲突、
    /// 先落盘文件后写 SQLite 索引、分页筛选与 SQLite 取消中断。
    /// </summary>
    [TestClass]
    public sealed class ArchiveTests
    {
        private const string TempParent = @"E:\jst\6418-bot-work\tmp\slice1e-tests";
        private static string _classRoot;

        public TestContext TestContext { get; set; }

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            _classRoot = Path.Combine(TempParent, "archive");
            Directory.CreateDirectory(_classRoot);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            DeleteDirectoryRobustly(_classRoot);
            if (Directory.Exists(TempParent) && Directory.GetFileSystemEntries(TempParent).Length == 0)
            {
                DeleteDirectoryRobustly(TempParent);
            }
        }

        [TestInitialize]
        public void TestInitialize()
        {
            Assert.IsNotNull(_classRoot);
            _testRoot = Path.Combine(_classRoot, "t-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(_testRoot);
        }

        [TestCleanup]
        public void TestCleanup()
        {
            DeleteDirectoryRobustly(_testRoot);
        }

        private string _testRoot;

        [TestMethod]
        public void DiskCapacityInfo_FlagsWarningAt85PercentAndFullAtZero()
        {
            var below = new DiskCapacityInfo("E:\\", 84.99, 1024);
            Assert.IsFalse(below.IsWarning);
            Assert.IsFalse(below.IsFull);

            var boundary = new DiskCapacityInfo("E:\\", 85.0, 1024);
            Assert.IsTrue(boundary.IsWarning);
            Assert.IsFalse(boundary.IsFull);

            var above = new DiskCapacityInfo("E:\\", 93.25, 1);
            Assert.IsTrue(above.IsWarning);
            Assert.IsFalse(above.IsFull);

            Assert.IsTrue(new DiskCapacityInfo("E:\\", 99.0, 0).IsFull);
            Assert.IsTrue(new DiskCapacityInfo("E:\\", 99.0, -5).IsFull);
        }

        [TestMethod]
        public void CheckDiskCapacity_UsesInjectedProbe_AndDefaultProbesDriveRoot()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            string probed = null;
            var service = new TraceArchiveService(
                traceRoot,
                NewClock(new DateTime(2026, 12, 30, 8, 0, 0)),
                root =>
                {
                    probed = root;
                    return new DiskCapacityInfo("E:\\", 91.5, 123456789L);
                });

            OperationResult<DiskCapacityInfo> injected = service.CheckDiskCapacity();
            Assert.IsTrue(injected.IsSuccess, injected.Message);
            Assert.AreEqual(Path.GetFullPath(traceRoot), probed);
            Assert.AreEqual("E:\\", injected.Value.DriveRoot);
            Assert.AreEqual(91.5, injected.Value.UsedPercent);
            Assert.AreEqual(123456789L, injected.Value.FreeBytes);
            Assert.IsTrue(injected.Value.IsWarning);
            Assert.IsFalse(injected.Value.IsFull);

            var real = new TraceArchiveService(traceRoot);
            OperationResult<DiskCapacityInfo> actual = real.CheckDiskCapacity();
            Assert.IsTrue(actual.IsSuccess, actual.Message);
            Assert.AreEqual(Path.GetPathRoot(Path.GetFullPath(traceRoot)), actual.Value.DriveRoot);
            Assert.IsTrue(actual.Value.UsedPercent >= 0.0 && actual.Value.UsedPercent <= 100.0);
            Assert.IsTrue(actual.Value.FreeBytes >= 0L);
            Assert.AreEqual(actual.Value.FreeBytes <= 0L, actual.Value.IsFull);
        }

        [TestMethod]
        public async Task BeginRun_WhenDiskFull_IsRejectedWithoutCreatingRunFolder()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = new TraceArchiveService(
                traceRoot,
                NewClock(new DateTime(2026, 12, 30, 8, 0, 0)),
                root => new DiskCapacityInfo("E:\\", 99.9, 0));

            OperationResult<ITraceRunWriter> result = await service.BeginRunAsync(
                new TraceRunHeader("SN-001", "QA", startedLocal: new DateTime(2026, 12, 30, 8, 0, 0)),
                CancellationToken.None);

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
            Assert.AreEqual("ARCHIVE_DISK_FULL", result.ErrorCode);
            StringAssert.Contains(result.Message, "归档盘已满");
            Assert.IsFalse(Directory.Exists(traceRoot));
        }

        [TestMethod]
        public async Task BeginRun_WhenDiskIsWarning_StillAllowsArchive()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = new TraceArchiveService(
                traceRoot,
                NewClock(new DateTime(2026, 12, 30, 8, 0, 0)),
                root => new DiskCapacityInfo("E:\\", 92.0, 1024L * 1024 * 1024));

            OperationResult<ITraceRunWriter> result = await service.BeginRunAsync(
                new TraceRunHeader("SN-002", "QA", startedLocal: new DateTime(2026, 12, 30, 8, 1, 2)),
                CancellationToken.None);

            Assert.IsTrue(result.IsSuccess, result.Message);
            using (result.Value)
            {
                Assert.IsTrue(Directory.Exists(Path.Combine(traceRoot, result.Value.Folder)));
            }
        }

        [TestMethod]
        public async Task BeginRun_RejectsMissingSerialAndUnsafeRunId()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = NewService(traceRoot);

            OperationResult<ITraceRunWriter> nullHeader = await service.BeginRunAsync(null, CancellationToken.None);
            Assert.IsFalse(nullHeader.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, nullHeader.FailureKind);
            Assert.AreEqual("ARCHIVE_INVALID_HEADER", nullHeader.ErrorCode);

            OperationResult<ITraceRunWriter> missingSerial = await service.BeginRunAsync(
                new TraceRunHeader("   ", "QA"), CancellationToken.None);
            Assert.IsFalse(missingSerial.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, missingSerial.FailureKind);
            Assert.AreEqual("ARCHIVE_SERIAL_REQUIRED", missingSerial.ErrorCode);

            OperationResult<ITraceRunWriter> badRunId = await service.BeginRunAsync(
                new TraceRunHeader("SN-003", "QA", runId: "../escape"), CancellationToken.None);
            Assert.IsFalse(badRunId.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, badRunId.FailureKind);
            Assert.AreEqual("ARCHIVE_INVALID_RUN_ID", badRunId.ErrorCode);
            Assert.IsFalse(Directory.Exists(traceRoot));
        }

        [TestMethod]
        public async Task BeginRun_SanitizesAndTruncatesFolderSegments()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var clock = NewClock(new DateTime(2026, 12, 30, 10, 11, 12, 123));
            var service = NewService(traceRoot, clock);

            string illegal = "QA:不良/名称?*<>|\"" + new string('P', 40);
            string illegalSerial = new string('S', 30) + "<01>|/:\\" + new string('Z', 20);
            DateTime started = new DateTime(2026, 12, 30, 10, 11, 12, 123);
            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(
                new TraceRunHeader(illegalSerial, illegal, "C1", startedLocal: started, runId: "run001"),
                CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);

            using (ITraceRunWriter writer = begin.Value)
            {
                string[] segments = writer.Folder.Split(Path.DirectorySeparatorChar);
                Assert.AreEqual(4, segments.Length);
                Assert.AreEqual("20261230", segments[0]);
                Assert.AreEqual("101112123_run001", segments[3]);

                char[] invalid = Path.GetInvalidFileNameChars();
                foreach (string segment in segments)
                {
                    Assert.IsFalse(segment.Any(c => Array.IndexOf(invalid, c) >= 0), "目录分段含非法字符：" + segment);
                    Assert.IsTrue(segment.Length <= 36, "目录分段最多 36 字符（前缀 + 35）：" + segment);
                }

                Assert.IsTrue(segments[1].StartsWith("_", StringComparison.Ordinal), "产品分段必须以 _ 前缀：" + segments[1]);
                Assert.IsTrue(segments[2].StartsWith("_", StringComparison.Ordinal), "序列号分段必须以 _ 前缀：" + segments[2]);
                Assert.AreEqual(36, segments[1].Length);
                Assert.AreEqual(36, segments[2].Length);
                string fullFolder = Path.GetFullPath(Path.Combine(traceRoot, writer.Folder));
                Assert.IsTrue(Directory.Exists(fullFolder));
                StringAssert.StartsWith(fullFolder, Path.GetFullPath(traceRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }

            OperationResult<ITraceRunWriter> trailing = await service.BeginRunAsync(
                new TraceRunHeader(new string('.', 50), new string('Q', 50), startedLocal: started, runId: "run002"),
                CancellationToken.None);
            Assert.IsTrue(trailing.IsSuccess, trailing.Message);
            using (ITraceRunWriter writer = trailing.Value)
            {
                string[] segments = writer.Folder.Split(Path.DirectorySeparatorChar);
                Assert.AreEqual("_" + new string('Q', 35), segments[1]);
                Assert.AreEqual("_", segments[2]);
            }
        }

        [TestMethod]
        public async Task BeginRun_PathTraversalInputs_StayInsideRoot()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = NewService(traceRoot);

            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(
                new TraceRunHeader("../../escape", "..\\..\\escape", startedLocal: new DateTime(2026, 12, 30, 9, 0, 0), runId: "trav1"),
                CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);

            using (ITraceRunWriter writer = begin.Value)
            {
                string rootFull = Path.GetFullPath(traceRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string fullFolder = Path.GetFullPath(Path.Combine(traceRoot, writer.Folder));
                StringAssert.StartsWith(fullFolder, rootFull, StringComparison.OrdinalIgnoreCase);
                Assert.IsFalse(fullFolder.Contains(".." + Path.DirectorySeparatorChar));
                Assert.IsTrue(Directory.Exists(fullFolder));
                Assert.IsFalse(Directory.Exists(Path.Combine(_testRoot, "escape")));
                Assert.IsFalse(Directory.Exists(Path.Combine(_classRoot, "escape")));
            }
        }

        [TestMethod]
        public async Task LoadRunDetail_RejectsUnsafeOrMissingFolders()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = NewService(traceRoot);
            Directory.CreateDirectory(traceRoot);

            OperationResult<TraceRunRecord> traversal = await service.LoadRunDetailAsync(
                new TraceRunSummary { Id = "x", Folder = "..\\..\\outside" }, CancellationToken.None);
            Assert.IsFalse(traversal.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, traversal.FailureKind);
            Assert.AreEqual("ARCHIVE_PATH_UNSAFE", traversal.ErrorCode);

            OperationResult<TraceRunRecord> absolute = await service.LoadRunDetailAsync(
                new TraceRunSummary { Id = "x", Folder = Path.Combine(_testRoot, "abs") }, CancellationToken.None);
            Assert.IsFalse(absolute.IsSuccess);
            Assert.AreEqual("ARCHIVE_PATH_UNSAFE", absolute.ErrorCode);

            OperationResult<TraceRunRecord> empty = await service.LoadRunDetailAsync(
                new TraceRunSummary { Id = "x", Folder = "  " }, CancellationToken.None);
            Assert.IsFalse(empty.IsSuccess);
            Assert.AreEqual("ARCHIVE_PATH_UNSAFE", empty.ErrorCode);

            OperationResult<TraceRunRecord> missing = await service.LoadRunDetailAsync(
                new TraceRunSummary { Id = "x", Folder = Path.Combine("20261230", "_P", "_S", "000000000_x") },
                CancellationToken.None);
            Assert.IsFalse(missing.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, missing.FailureKind);
            StringAssert.Contains(missing.Message, "归档明细缺失");

            OperationResult<TraceRunRecord> nullSummary = await service.LoadRunDetailAsync(null, CancellationToken.None);
            Assert.IsFalse(nullSummary.IsSuccess);
            Assert.AreEqual("ARCHIVE_INVALID_SUMMARY", nullSummary.ErrorCode);
        }

        [TestMethod]
        public async Task PathResolution_HandlesDriveRootIllegalCharsAndAdsStreams()
        {
            string driveRoot = Path.GetPathRoot(Path.GetFullPath(_testRoot));
            string resolved = InvokeResolveUnderRoot(driveRoot, Path.Combine("20261230", "_P", "_S", "000000000_x"));
            Assert.AreEqual(
                Path.GetFullPath(Path.Combine(driveRoot, "20261230", "_P", "_S", "000000000_x")),
                resolved,
                "盘符根必须带分隔符组合，不能退化为盘符相对路径");

            foreach (string invalidRelative in new[] { "bad|name", "bad<name", "bad>name", "a:b", "P\\_S\\a:b" })
            {
                Exception error = InvokeResolveUnderRootError(_testRoot, invalidRelative);
                Assert.IsNotNull(error, "应拒绝非法检索路径：" + invalidRelative);
                Assert.IsInstanceOfType(error, typeof(InvalidDataException), invalidRelative + " -> " + error.GetType().Name);
                StringAssert.Contains(error.Message, "归档路径异常", invalidRelative);
            }

            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = NewService(traceRoot);
            foreach (string invalidRelative in new[] { "bad|name", "a:b" })
            {
                OperationResult<TraceRunRecord> result = await service.LoadRunDetailAsync(
                    new TraceRunSummary { Id = "x", Folder = invalidRelative }, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess, invalidRelative);
                Assert.AreEqual(OperationFailureKind.ValidationError, result.FailureKind, invalidRelative);
                Assert.AreEqual("ARCHIVE_PATH_UNSAFE", result.ErrorCode, invalidRelative);
            }
        }

        [TestMethod]
        public async Task BeginRun_SnapshotsHeaderFields_AndSerializesConcurrentAppends()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var clock = NewClock(new DateTime(2026, 12, 30, 8, 0, 0));
            var service = NewService(traceRoot, clock);
            var header = new TraceRunHeader("SN-SNAP", "QA · V1", "CARR-SNAP", "proj.rvproj", "manifest.tsv", "snap1",
                new DateTime(2026, 12, 30, 8, 0, 0));

            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(header, CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);
            header.Serial = "MUTATED-SERIAL";
            header.Product = "MUTATED-PRODUCT";
            header.Carrier = "MUTATED-CARRIER";
            header.Project = "mutated-project";
            header.Manifest = "mutated-manifest";

            using (ITraceRunWriter writer = begin.Value)
            {
                Task<OperationResult>[] appends = new Task<OperationResult>[10];
                for (int i = 0; i < appends.Length; i++)
                {
                    string key = "A/" + (i + 1).ToString("D2", CultureInfo.InvariantCulture);
                    appends[i] = writer.AppendHoleAsync(
                        new TraceHoleWriteRequest
                        {
                            Hole = new TraceHoleRecord { Key = key, Before = "OK", After = "OK", Pass = true, Pre = 0.1, Post = 0.1 }
                        },
                        CancellationToken.None);
                }

                OperationResult[] results = await Task.WhenAll(appends);
                Assert.IsTrue(results.All(result => result.IsSuccess), "并发追加孔位必须串行化成功");
                Assert.AreEqual(10, writer.HoleCount);

                OperationResult<TraceRunSummary> commit = await writer.CommitAsync(
                    new TraceRunCommit { IsPass = true }, CancellationToken.None);
                Assert.IsTrue(commit.IsSuccess, commit.Message);
            }

            TraceRunSummary summary = QueryAll(service).Single();
            Assert.AreEqual("SN-SNAP", summary.Serial);
            Assert.AreEqual("QA · V1", summary.Product);
            Assert.AreEqual("CARR-SNAP", summary.Carrier);

            OperationResult<TraceRunRecord> detailResult = await service.LoadRunDetailAsync(summary, CancellationToken.None);
            Assert.IsTrue(detailResult.IsSuccess, detailResult.Message);
            TraceRunRecord detail = detailResult.Value;
            Assert.AreEqual("SN-SNAP", detail.Serial);
            Assert.AreEqual("QA · V1", detail.Product);
            Assert.AreEqual("CARR-SNAP", detail.Carrier);
            Assert.AreEqual("proj.rvproj", detail.Project);
            Assert.AreEqual("manifest.tsv", detail.Manifest);
            Assert.AreEqual(10, detail.Rows.Count);
            Assert.AreEqual(10, detail.Rows.Select(row => row.Key).Distinct().Count());
        }

        [TestMethod]
        public void SafeSqliteHandle_DisposedConnection_RejectsOperations()
        {
            string dbPath = Path.Combine(_testRoot, "guard.db");
            SafeSqliteHandle handle = SafeSqliteHandle.Open(dbPath);
            handle.Dispose();
            Assert.IsTrue(handle.IsClosed);

            Type type = typeof(SafeSqliteHandle);
            MethodInfo execute = type.GetMethod("ExecuteNonQuery", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(execute);
            TargetInvocationException thrown = Assert.ThrowsException<TargetInvocationException>(
                () => execute.Invoke(handle, new object[] { "CREATE TABLE t(x TEXT)", CancellationToken.None, new object[0] }));
            Assert.IsInstanceOfType(thrown.InnerException, typeof(ObjectDisposedException));
        }

        [TestMethod]
        public async Task AppendHole_WritesPngAndJpg_AndLoadRoundTripsAppliedLimits()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var clock = NewClock(new DateTime(2026, 12, 30, 8, 0, 0));
            var service = NewService(traceRoot, clock);
            byte[] png = { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3 };
            byte[] jpg = { 255, 216, 255, 224, 0, 16, 74, 70 };
            DateTime started = new DateTime(2026, 12, 30, 8, 0, 0);

            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(
                new TraceRunHeader("SN-100", "QA · V1", "CARR-1", "proj.rvproj", "manifest.tsv", "run100", started),
                CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);

            using (ITraceRunWriter writer = begin.Value)
            {
                clock.LocalNow = new DateTime(2026, 12, 30, 8, 0, 1);
                var limits = new TraceAppliedLimits
                {
                    PreOffsetLimitPx = 1.5,
                    PostOffsetLimitPx = 3.0,
                    BlackMeanUpperLimit = 80.0,
                    SilverMeanLowerLimit = 120.0,
                    GlareMaxLowerLimit = 250.0,
                    EmptyHoleRadiusTolerancePx = 1.25,
                    TargetColor = ScrewColor.Black
                };
                var hole = new TraceHoleRecord
                {
                    Key = "A/01",
                    Request = "REQ-1",
                    Target = "黑色",
                    Before = "OK",
                    After = "OK",
                    Pass = true,
                    Detail = "通过",
                    Pre = 0.1234,
                    Post = 0.5678,
                    Mean = 101.5,
                    Max = 230.0,
                    HoleDeltaXPx = 0.1,
                    HoleDeltaYPx = 0.2,
                    HeadDeltaXPx = 0.3,
                    HeadDeltaYPx = 0.4,
                    LumaValidAreaPx = 7556.0,
                    AppliedLimits = limits
                };
                OperationResult appended = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest
                    {
                        Hole = hole,
                        BeforeRawPng = png,
                        BeforeAnnotatedJpg = jpg,
                        AfterRawPng = png,
                        AfterAnnotatedJpg = jpg
                    },
                    CancellationToken.None);
                Assert.IsTrue(appended.IsSuccess, appended.Message);
                Assert.AreEqual(1, writer.HoleCount);

                string folder = Path.Combine(traceRoot, writer.Folder);
                CollectionAssert.AreEqual(png, File.ReadAllBytes(Path.Combine(folder, "0001_OK_before.png")));
                CollectionAssert.AreEqual(jpg, File.ReadAllBytes(Path.Combine(folder, "0001_OK_before.jpg")));
                CollectionAssert.AreEqual(png, File.ReadAllBytes(Path.Combine(folder, "0001_OK_after.png")));
                CollectionAssert.AreEqual(jpg, File.ReadAllBytes(Path.Combine(folder, "0001_OK_after.jpg")));

                var second = new TraceHoleRecord
                {
                    Key = "A/02",
                    Before = "OFFSET",
                    After = "OK",
                    Pass = false,
                    Detail = "锁前偏心",
                    Pre = 2.25,
                    Post = 0.5
                };
                OperationResult secondResult = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest { Hole = second }, CancellationToken.None);
                Assert.IsTrue(secondResult.IsSuccess, secondResult.Message);
                Assert.AreEqual(2, writer.HoleCount);

                clock.LocalNow = new DateTime(2026, 12, 30, 8, 0, 2);
                OperationResult<TraceRunSummary> commit = await writer.CommitAsync(
                    new TraceRunCommit { IsPass = false, FailedHoleKeys = "A/02" }, CancellationToken.None);
                Assert.IsTrue(commit.IsSuccess, commit.Message);
                Assert.AreEqual("A/02", commit.Value.Failed);
                Assert.AreEqual("NG", commit.Value.Verdict);
            }

            string runFolder = Path.Combine(traceRoot, QueryAll(service).Single().Folder);
            byte[] jsonBytes = File.ReadAllBytes(Path.Combine(runFolder, "result.json"));
            Assert.IsFalse(jsonBytes.Length >= 3 && jsonBytes[0] == 0xEF && jsonBytes[1] == 0xBB && jsonBytes[2] == 0xBF,
                "result.json 必须为 UTF-8 无 BOM");
            string jsonText = Encoding.UTF8.GetString(jsonBytes);
            StringAssert.Contains(jsonText, "\"AppliedLimits\"");
            StringAssert.Contains(jsonText, "\"TargetColor\":\"黑色\"");
            StringAssert.Contains(jsonText, "\"EmptyHoleRadiusTolerancePx\":1.25");

            TraceRunSummary summary = QueryAll(service).Single();
            OperationResult<TraceRunRecord> detailResult = await service.LoadRunDetailAsync(summary, CancellationToken.None);
            Assert.IsTrue(detailResult.IsSuccess, detailResult.Message);
            TraceRunRecord detail = detailResult.Value;
            Assert.AreEqual("run100", detail.Id);
            Assert.AreEqual("SN-100", detail.Serial);
            Assert.AreEqual("QA · V1", detail.Product);
            Assert.AreEqual("CARR-1", detail.Carrier);
            Assert.AreEqual("proj.rvproj", detail.Project);
            Assert.AreEqual("manifest.tsv", detail.Manifest);
            Assert.AreEqual("2026-12-30 08:00:00.000", detail.Started);
            Assert.AreEqual("2026-12-30 08:00:02.000", detail.Finished);
            Assert.AreEqual("NG", detail.Verdict);
            Assert.AreEqual(2, detail.Rows.Count);

            TraceHoleRecord firstRow = detail.Rows[0];
            Assert.AreEqual("A/01", firstRow.Key);
            Assert.AreEqual("SN-100", firstRow.Serial);
            Assert.AreEqual("CARR-1", firstRow.Carrier);
            Assert.AreEqual("2026-12-30 08:00:01.000", firstRow.Inspected);
            Assert.AreEqual("0001_OK_before", firstRow.Left);
            Assert.AreEqual("0001_OK_after", firstRow.Right);
            Assert.IsTrue(firstRow.Pass);
            Assert.AreEqual(0.1234, firstRow.Pre.Value, 1e-12);
            Assert.AreEqual(0.5678, firstRow.Post.Value, 1e-12);
            Assert.AreEqual(101.5, firstRow.Mean.Value, 1e-12);
            Assert.AreEqual(230.0, firstRow.Max.Value, 1e-12);
            Assert.AreEqual(0.1, firstRow.HoleDeltaXPx.Value, 1e-12);
            Assert.AreEqual(0.4, firstRow.HeadDeltaYPx.Value, 1e-12);
            Assert.AreEqual(7556.0, firstRow.LumaValidAreaPx.Value, 1e-12);
            Assert.IsNotNull(firstRow.AppliedLimits);
            Assert.AreEqual(1.5, firstRow.AppliedLimits.PreOffsetLimitPx, 1e-12);
            Assert.AreEqual(3.0, firstRow.AppliedLimits.PostOffsetLimitPx, 1e-12);
            Assert.AreEqual(80.0, firstRow.AppliedLimits.BlackMeanUpperLimit, 1e-12);
            Assert.AreEqual(120.0, firstRow.AppliedLimits.SilverMeanLowerLimit, 1e-12);
            Assert.AreEqual(250.0, firstRow.AppliedLimits.GlareMaxLowerLimit, 1e-12);
            Assert.AreEqual(1.25, firstRow.AppliedLimits.EmptyHoleRadiusTolerancePx, 1e-12);
            Assert.AreEqual(ScrewColor.Black, firstRow.AppliedLimits.TargetColor);

            TraceHoleRecord secondRow = detail.Rows[1];
            Assert.AreEqual("A/02", secondRow.Key);
            Assert.IsNull(secondRow.Left);
            Assert.IsNull(secondRow.Right);
            Assert.IsFalse(secondRow.Pass);
            Assert.IsNull(secondRow.AppliedLimits);
        }

        [TestMethod]
        public async Task AppendHole_RejectsDuplicateKey_MismatchedPass_AndPartialImagePairs()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = NewService(traceRoot);
            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(
                new TraceRunHeader("SN-101", "QA", startedLocal: new DateTime(2026, 12, 30, 8, 0, 0)),
                CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);

            using (ITraceRunWriter writer = begin.Value)
            {
                OperationResult first = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true } },
                    CancellationToken.None);
                Assert.IsTrue(first.IsSuccess, first.Message);

                OperationResult duplicate = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true } },
                    CancellationToken.None);
                Assert.IsFalse(duplicate.IsSuccess);
                Assert.AreEqual("ARCHIVE_DUPLICATE_HOLE", duplicate.ErrorCode);
                Assert.AreEqual(1, writer.HoleCount);

                OperationResult mismatched = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = "A/02", Before = "OK", After = "OK", Pass = false } },
                    CancellationToken.None);
                Assert.IsFalse(mismatched.IsSuccess);
                Assert.AreEqual(OperationFailureKind.ValidationError, mismatched.FailureKind);
                Assert.AreEqual("ARCHIVE_INVALID_HOLE", mismatched.ErrorCode);

                OperationResult partialImages = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest
                    {
                        Hole = new TraceHoleRecord { Key = "A/03", Before = "OK", After = "OK", Pass = true },
                        BeforeRawPng = new byte[] { 1, 2, 3 }
                    },
                    CancellationToken.None);
                Assert.IsFalse(partialImages.IsSuccess);
                Assert.AreEqual("ARCHIVE_INVALID_HOLE", partialImages.ErrorCode);

                OperationResult nullRequest = await writer.AppendHoleAsync(null, CancellationToken.None);
                Assert.IsFalse(nullRequest.IsSuccess);
                Assert.AreEqual("ARCHIVE_INVALID_HOLE", nullRequest.ErrorCode);

                OperationResult emptyKey = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = " ", Before = "OK", After = "OK", Pass = true } },
                    CancellationToken.None);
                Assert.IsFalse(emptyKey.IsSuccess);
                Assert.AreEqual("ARCHIVE_INVALID_HOLE", emptyKey.ErrorCode);

                Assert.AreEqual(1, writer.HoleCount);
                string folder = Path.Combine(traceRoot, writer.Folder);
                Assert.AreEqual(0, Directory.GetFiles(folder, "0002_*").Length);
                Assert.AreEqual(0, Directory.GetFiles(folder, "0003_*").Length);
            }
        }

        [TestMethod]
        public async Task AppendHole_AndCommit_NeverOverwriteExistingFiles()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = NewService(traceRoot);

            OperationResult<ITraceRunWriter> first = await service.BeginRunAsync(
                new TraceRunHeader("SN-102", "QA", startedLocal: new DateTime(2026, 12, 30, 8, 0, 0), runId: "conflict1"),
                CancellationToken.None);
            Assert.IsTrue(first.IsSuccess, first.Message);
            using (ITraceRunWriter writer = first.Value)
            {
                string folder = Path.Combine(traceRoot, writer.Folder);
                string existingImage = Path.Combine(folder, "0001_OK_before.png");
                File.WriteAllBytes(existingImage, new byte[] { 9, 9, 9 });

                OperationResult append = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest
                    {
                        Hole = new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true },
                        BeforeRawPng = new byte[] { 1, 2, 3 },
                        BeforeAnnotatedJpg = new byte[] { 4, 5, 6 }
                    },
                    CancellationToken.None);
                Assert.IsFalse(append.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, append.FailureKind);
                CollectionAssert.AreEqual(new byte[] { 9, 9, 9 }, File.ReadAllBytes(existingImage));
                Assert.AreEqual(0, writer.HoleCount);
            }

            OperationResult<ITraceRunWriter> second = await service.BeginRunAsync(
                new TraceRunHeader("SN-103", "QA", startedLocal: new DateTime(2026, 12, 30, 8, 0, 1), runId: "conflict2"),
                CancellationToken.None);
            Assert.IsTrue(second.IsSuccess, second.Message);
            using (ITraceRunWriter writer = second.Value)
            {
                string folder = Path.Combine(traceRoot, writer.Folder);
                string existingJson = Path.Combine(folder, "result.json");
                File.WriteAllText(existingJson, "KEEP", new UTF8Encoding(false));
                OperationResult append = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true } },
                    CancellationToken.None);
                Assert.IsTrue(append.IsSuccess, append.Message);

                OperationResult<TraceRunSummary> commit = await writer.CommitAsync(
                    new TraceRunCommit { IsPass = true }, CancellationToken.None);
                Assert.IsFalse(commit.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, commit.FailureKind);
                Assert.AreEqual("KEEP", File.ReadAllText(existingJson, Encoding.UTF8));
            }

            Assert.AreEqual(0, QueryAll(service).Count);
        }

        [TestMethod]
        public async Task Commit_WritesFilesBeforeIndexingSqlite_AndIndexFailureKeepsFiles()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var clock = NewClock(new DateTime(2026, 12, 30, 8, 0, 0));
            var service = NewService(traceRoot, clock);
            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(
                new TraceRunHeader("SN-104", "QA", "C1", startedLocal: new DateTime(2026, 12, 30, 8, 0, 0), runId: "order1"),
                CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);

            ITraceRunWriter activeWriter = begin.Value;
            try
            {
                OperationResult append = await activeWriter.AppendHoleAsync(
                    new TraceHoleWriteRequest
                    {
                        Hole = new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true, Pre = 0.1, Post = 0.2 },
                        BeforeRawPng = new byte[] { 1, 1, 1 },
                        BeforeAnnotatedJpg = new byte[] { 2, 2, 2 }
                    },
                    CancellationToken.None);
                Assert.IsTrue(append.IsSuccess, append.Message);

                Assert.AreEqual(0, QueryAll(service).Count, "提交前不应出现在 SQLite 索引中");

                string blocker = Path.Combine(traceRoot, "history.db");
                Directory.CreateDirectory(blocker);

                OperationResult<TraceRunSummary> failedCommit = await activeWriter.CommitAsync(
                    new TraceRunCommit { IsPass = true }, CancellationToken.None);
                Assert.IsFalse(failedCommit.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, failedCommit.FailureKind);

                string runFolder = Path.Combine(traceRoot, activeWriter.Folder);
                Assert.IsTrue(File.Exists(Path.Combine(runFolder, "result.json")), "索引失败时 result.json 应已按先落盘顺序存在");
                Assert.IsTrue(File.Exists(Path.Combine(runFolder, "0001_OK_before.png")));
                Assert.AreEqual(0, QueryAll(service).Count);
            }
            finally
            {
                activeWriter.Dispose();
                string blockerDir = Path.Combine(traceRoot, "history.db");
                if (Directory.Exists(blockerDir))
                {
                    Directory.Delete(blockerDir, true);
                }
            }

            Assert.AreEqual(0, QueryAll(service).Count);
        }

        [TestMethod]
        public async Task Commit_WritesResultJsonAndThenInsertsIndexRow()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var clock = NewClock(new DateTime(2026, 12, 30, 8, 30, 0));
            var service = NewService(traceRoot, clock);
            DateTime started = new DateTime(2026, 12, 30, 8, 30, 0);
            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(
                new TraceRunHeader("SN-105", "Beta", "CARR-9", "p", "m", "commit1", started),
                CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);

            using (ITraceRunWriter writer = begin.Value)
            {
                Assert.IsTrue((await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = "B/02", Before = "OK", After = "OK", Pass = true } },
                    CancellationToken.None)).IsSuccess);
                clock.LocalNow = new DateTime(2026, 12, 30, 8, 30, 5);
                OperationResult<TraceRunSummary> commit = await writer.CommitAsync(
                    new TraceRunCommit { IsPass = true, FailedHoleKeys = "" }, CancellationToken.None);
                Assert.IsTrue(commit.IsSuccess, commit.Message);

                TraceRunSummary summary = commit.Value;
                Assert.AreEqual("commit1", summary.Id);
                Assert.AreEqual("2026-12-30 08:30:00.000", summary.Started);
                Assert.AreEqual("2026-12-30 08:30:05.000", summary.Finished);
                Assert.AreEqual("Beta", summary.Product);
                Assert.AreEqual("SN-105", summary.Serial);
                Assert.AreEqual("CARR-9", summary.Carrier);
                Assert.AreEqual("OK", summary.Verdict);
                Assert.AreEqual("", summary.Failed);
                Assert.AreEqual(writer.Folder, summary.Folder);

                // 二次提交必须被拒绝，避免重复插入索引。
                OperationResult<TraceRunSummary> again = await writer.CommitAsync(
                    new TraceRunCommit { IsPass = true }, CancellationToken.None);
                Assert.IsFalse(again.IsSuccess);
                Assert.AreEqual("ARCHIVE_ALREADY_COMMITTED", again.ErrorCode);

                OperationResult appendAfterCommit = await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = "B/03", Before = "OK", After = "OK", Pass = true } },
                    CancellationToken.None);
                Assert.IsFalse(appendAfterCommit.IsSuccess);
                Assert.AreEqual("ARCHIVE_ALREADY_COMMITTED", appendAfterCommit.ErrorCode);
            }

            Assert.IsTrue(File.Exists(Path.Combine(traceRoot, "history.db")));
            TraceRunSummary indexed = QueryAll(service).Single();
            Assert.AreEqual("commit1", indexed.Id);
            Assert.AreEqual("Beta", indexed.Product);
            Assert.AreEqual("SN-105", indexed.Serial);
            Assert.AreEqual("CARR-9", indexed.Carrier);
            Assert.AreEqual("OK", indexed.Verdict);
            Assert.AreEqual("2026-12-30 08:30:00.000", indexed.Started);
            string indexedFolder = Path.Combine(traceRoot, indexed.Folder);
            Assert.IsTrue(File.Exists(Path.Combine(indexedFolder, "result.json")));
            Assert.IsFalse(File.Exists(Path.Combine(indexedFolder, "0001_OK_before.png")));
        }

        [TestMethod]
        public async Task Commit_RejectsEmptyRows_InconsistentVerdict_AndDisposedWriter()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = NewService(traceRoot);
            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(
                new TraceRunHeader("SN-106", "QA", startedLocal: new DateTime(2026, 12, 30, 8, 0, 0)),
                CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);
            ITraceRunWriter writer = begin.Value;

            OperationResult<TraceRunSummary> empty = await writer.CommitAsync(
                new TraceRunCommit { IsPass = true }, CancellationToken.None);
            Assert.IsFalse(empty.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, empty.FailureKind);
            Assert.AreEqual("ARCHIVE_INCOMPLETE", empty.ErrorCode);
            Assert.IsFalse(File.Exists(Path.Combine(traceRoot, writer.Folder, "result.json")));

            Assert.IsTrue((await writer.AppendHoleAsync(
                new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true } },
                CancellationToken.None)).IsSuccess);

            OperationResult<TraceRunSummary> wrongVerdict = await writer.CommitAsync(
                new TraceRunCommit { IsPass = false }, CancellationToken.None);
            Assert.IsFalse(wrongVerdict.IsSuccess);
            Assert.AreEqual("ARCHIVE_INCOMPLETE", wrongVerdict.ErrorCode);

            OperationResult<TraceRunSummary> nullCommit = await writer.CommitAsync(null, CancellationToken.None);
            Assert.IsFalse(nullCommit.IsSuccess);
            Assert.AreEqual("ARCHIVE_INVALID_COMMIT", nullCommit.ErrorCode);

            writer.Dispose();
            OperationResult appendDisposed = await writer.AppendHoleAsync(
                new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = "A/02", Before = "OK", After = "OK", Pass = true } },
                CancellationToken.None);
            Assert.IsFalse(appendDisposed.IsSuccess);
            Assert.AreEqual("ARCHIVE_WRITER_DISPOSED", appendDisposed.ErrorCode);

            OperationResult<TraceRunSummary> commitDisposed = await writer.CommitAsync(
                new TraceRunCommit { IsPass = true }, CancellationToken.None);
            Assert.IsFalse(commitDisposed.IsSuccess);
            Assert.AreEqual("ARCHIVE_WRITER_DISPOSED", commitDisposed.ErrorCode);
        }

        [TestMethod]
        public async Task QueryRuns_FiltersByKeywordVerdictDateAndPagesNewestFirst()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var clock = NewClock(new DateTime(2026, 12, 30, 8, 0, 0));
            var service = NewService(traceRoot, clock);
            DateTime day = new DateTime(2026, 12, 30, 8, 0, 0);

            await SeedRunAsync(service, clock, "Alpha", "SN-001", "C1", day.AddMinutes(0), false);
            await SeedRunAsync(service, clock, "Alpha", "SN-002", "C2", day.AddMinutes(1), true);
            await SeedRunAsync(service, clock, "Beta", "SN-003", "C1", day.AddMinutes(2), true);
            await SeedRunAsync(service, clock, "Alpha", "SN-004", "C3", day.AddMinutes(3), false);
            await SeedRunAsync(service, clock, "Beta", "SN-005", "C2", day.AddMinutes(4), true);
            await SeedRunAsync(service, clock, "Gamma", "SN-006", "C1", day.AddMinutes(5), true);

            DateTime until = new DateTime(2026, 12, 31);
            OperationResult<IReadOnlyList<TraceRunSummary>> all = await service.QueryRunsAsync(
                new TraceQueryFilter(day.Date, until), CancellationToken.None);
            Assert.IsTrue(all.IsSuccess, all.Message);
            CollectionAssert.AreEqual(
                new[] { "SN-006", "SN-005", "SN-004", "SN-003", "SN-002", "SN-001" },
                all.Value.Select(row => row.Serial).ToArray());
            Assert.IsTrue(all.Value.All(row => row.Finished == string.Empty));

            var page0 = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, pageIndex: 0, pageSize: 2), CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "SN-006", "SN-005" }, page0.Value.Select(row => row.Serial).ToArray());
            var page1 = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, pageIndex: 1, pageSize: 2), CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "SN-004", "SN-003" }, page1.Value.Select(row => row.Serial).ToArray());
            var page2 = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, pageIndex: 2, pageSize: 2), CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "SN-002", "SN-001" }, page2.Value.Select(row => row.Serial).ToArray());
            var page3 = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, pageIndex: 3, pageSize: 2), CancellationToken.None);
            Assert.AreEqual(0, page3.Value.Count);

            var snapshot = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, pageSize: -1), CancellationToken.None);
            Assert.AreEqual(6, snapshot.Value.Count);

            var keywordSerial = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, keyword: "sn-00"), CancellationToken.None);
            Assert.AreEqual(6, keywordSerial.Value.Count);
            var keywordProduct = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, keyword: "ALPHA"), CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "SN-004", "SN-002", "SN-001" }, keywordProduct.Value.Select(row => row.Serial).ToArray());
            var keywordCarrier = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, keyword: " c2 "), CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "SN-005", "SN-002" }, keywordCarrier.Value.Select(row => row.Serial).ToArray());

            var ng = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, verdictFilter: "NG"), CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "SN-004", "SN-001" }, ng.Value.Select(row => row.Serial).ToArray());
            var ok = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, verdictFilter: "ok"), CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "SN-006", "SN-005", "SN-003", "SN-002" }, ok.Value.Select(row => row.Serial).ToArray());

            var ranged = await service.QueryRunsAsync(
                new TraceQueryFilter(day.AddMinutes(2), day.AddMinutes(4)), CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "SN-004", "SN-003" }, ranged.Value.Select(row => row.Serial).ToArray());

            var none = await service.QueryRunsAsync(new TraceQueryFilter(day.Date, until, keyword: "no-such"), CancellationToken.None);
            Assert.IsTrue(none.IsSuccess);
            Assert.AreEqual(0, none.Value.Count);

            OperationResult<IReadOnlyList<TraceRunSummary>> defaultSize = await service.QueryRunsAsync(
                new TraceQueryFilter(day.Date, until, pageSize: 0), CancellationToken.None);
            Assert.AreEqual(6, defaultSize.Value.Count);
        }

        [TestMethod]
        public async Task QueryRuns_ValidatesFilter_AndMissingDatabaseReturnsEmpty()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = NewService(traceRoot);
            DateTime from = new DateTime(2026, 12, 30);
            DateTime until = new DateTime(2026, 12, 31);

            OperationResult<IReadOnlyList<TraceRunSummary>> missingDb = await service.QueryRunsAsync(
                new TraceQueryFilter(from, until), CancellationToken.None);
            Assert.IsTrue(missingDb.IsSuccess, missingDb.Message);
            Assert.AreEqual(0, missingDb.Value.Count);

            var invalidRange = await service.QueryRunsAsync(new TraceQueryFilter(until, from), CancellationToken.None);
            Assert.IsFalse(invalidRange.IsSuccess);
            Assert.AreEqual("ARCHIVE_INVALID_FILTER", invalidRange.ErrorCode);

            var sameRange = await service.QueryRunsAsync(new TraceQueryFilter(from, from), CancellationToken.None);
            Assert.IsFalse(sameRange.IsSuccess);

            var badVerdict = await service.QueryRunsAsync(new TraceQueryFilter(from, until, verdictFilter: "MAYBE"), CancellationToken.None);
            Assert.IsFalse(badVerdict.IsSuccess);
            Assert.AreEqual("ARCHIVE_INVALID_VERDICT", badVerdict.ErrorCode);

            var badPage = await service.QueryRunsAsync(new TraceQueryFilter(from, until, pageIndex: -1), CancellationToken.None);
            Assert.IsFalse(badPage.IsSuccess);

            var badSize = await service.QueryRunsAsync(new TraceQueryFilter(from, until, pageSize: -2), CancellationToken.None);
            Assert.IsFalse(badSize.IsSuccess);

            var nullFilter = await service.QueryRunsAsync(null, CancellationToken.None);
            Assert.IsFalse(nullFilter.IsSuccess);
            Assert.AreEqual("ARCHIVE_INVALID_FILTER", nullFilter.ErrorCode);
        }

        [TestMethod]
        public async Task Cancellation_PreCanceledToken_ReturnsUserCanceledWithoutSideEffects()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var service = NewService(traceRoot);
            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                CancellationToken token = canceled.Token;
                DateTime day = new DateTime(2026, 12, 30, 8, 0, 0);

                OperationResult<DiskCapacityInfo> capacity = await Task.Run(() => service.CheckDiskCapacity());
                Assert.IsTrue(capacity.IsSuccess);

                OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(new TraceRunHeader("SN-200", "QA"), token);
                Assert.IsFalse(begin.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, begin.FailureKind);
                Assert.AreEqual("USER_CANCELED", begin.ErrorCode);

                OperationResult<IReadOnlyList<TraceRunSummary>> query = await service.QueryRunsAsync(
                    new TraceQueryFilter(day, day.AddDays(1)), token);
                Assert.IsFalse(query.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, query.FailureKind);

                OperationResult<TraceRunRecord> detail = await service.LoadRunDetailAsync(
                    new TraceRunSummary { Id = "x", Folder = "f" }, token);
                Assert.IsFalse(detail.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, detail.FailureKind);

                OperationResult<ITraceRunWriter> active = await service.BeginRunAsync(
                    new TraceRunHeader("SN-201", "QA", startedLocal: day, runId: "cancel1"), CancellationToken.None);
                Assert.IsTrue(active.IsSuccess, active.Message);
                using (ITraceRunWriter writer = active.Value)
                {
                    OperationResult append = await writer.AppendHoleAsync(
                        new TraceHoleWriteRequest
                        {
                            Hole = new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true },
                            BeforeRawPng = new byte[] { 1, 2 },
                            BeforeAnnotatedJpg = new byte[] { 3, 4 }
                        },
                        token);
                    Assert.IsFalse(append.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.UserCanceled, append.FailureKind);
                    Assert.AreEqual(0, writer.HoleCount);
                    Assert.AreEqual(0, Directory.GetFiles(Path.Combine(traceRoot, writer.Folder)).Length);

                    OperationResult<TraceRunSummary> commit = await writer.CommitAsync(new TraceRunCommit { IsPass = true }, token);
                    Assert.IsFalse(commit.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.UserCanceled, commit.FailureKind);
                    Assert.AreEqual(0, Directory.GetFiles(Path.Combine(traceRoot, writer.Folder)).Length);
                }
            }
        }

        [TestMethod]
        public async Task SqliteCancellation_LockedDatabaseCommitIsInterrupted()
        {
            string traceRoot = Path.Combine(_testRoot, "trace");
            var clock = NewClock(new DateTime(2026, 12, 30, 8, 0, 0));
            var service = NewService(traceRoot, clock);
            DateTime started = new DateTime(2026, 12, 30, 8, 0, 0);
            await SeedRunAsync(service, clock, "QA", "SN-SEED", "C1", started, true);

            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(
                new TraceRunHeader("SN-300", "QA", startedLocal: started.AddMinutes(1), runId: "locked1"),
                CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);
            using (ITraceRunWriter writer = begin.Value)
            {
                Assert.IsTrue((await writer.AppendHoleAsync(
                    new TraceHoleWriteRequest { Hole = new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true } },
                    CancellationToken.None)).IsSuccess);

                string dbPath = Path.Combine(traceRoot, "history.db");
                IntPtr lockDb = NativeSqlite.OpenExclusive(dbPath);
                try
                {
                    using (var cts = new CancellationTokenSource())
                    {
                        cts.CancelAfter(150);
                        var stopwatch = Stopwatch.StartNew();
                        OperationResult<TraceRunSummary> result = await writer.CommitAsync(
                            new TraceRunCommit { IsPass = true }, cts.Token);
                        stopwatch.Stop();
                        Assert.IsFalse(result.IsSuccess);
                        Assert.AreEqual(
                            OperationFailureKind.UserCanceled,
                            result.FailureKind,
                            result.ErrorCode + " " + result.Message + " elapsed=" + stopwatch.ElapsedMilliseconds);
                        Assert.AreEqual("USER_CANCELED", result.ErrorCode);
                        Assert.IsTrue(stopwatch.ElapsedMilliseconds < 4000,
                            "取消应在 2500ms 忙等待后及时收敛，实际 {0} ms", stopwatch.ElapsedMilliseconds);
                    }
                }
                finally
                {
                    NativeSqlite.CloseLock(lockDb);
                }
            }
        }

        private static string InvokeResolveUnderRoot(string root, string relativePath)
        {
            try
            {
                object value = InvokeResolveUnderRootMethod().Invoke(null, new object[] { root, relativePath });
                return (string)value;
            }
            catch (TargetInvocationException ex)
            {
                throw ex.InnerException;
            }
        }

        private static Exception InvokeResolveUnderRootError(string root, string relativePath)
        {
            try
            {
                InvokeResolveUnderRootMethod().Invoke(null, new object[] { root, relativePath });
                return null;
            }
            catch (TargetInvocationException ex)
            {
                return ex.InnerException;
            }
        }

        private static MethodInfo InvokeResolveUnderRootMethod()
        {
            Type type = typeof(TraceArchiveService).Assembly.GetType(
                "Veyora.Station6418.Domain.Archive.TraceArchivePaths", true);
            MethodInfo method = type.GetMethod("ResolveUnderRoot", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method);
            return method;
        }

        private static FixedClock NewClock(DateTime local)
        {
            return new FixedClock { LocalNow = local, UtcNow = new DateTimeOffset(local, TimeSpan.FromHours(8)).ToUniversalTime() };
        }

        private static TraceArchiveService NewService(string traceRoot, FixedClock clock = null)
        {
            return new TraceArchiveService(
                traceRoot,
                clock ?? NewClock(new DateTime(2026, 12, 30, 8, 0, 0)),
                root => new DiskCapacityInfo("E:\\", 10.0, 100L * 1024 * 1024 * 1024));
        }

        private static List<TraceRunSummary> QueryAll(TraceArchiveService service)
        {
            DateTime day = new DateTime(2020, 1, 1);
            OperationResult<IReadOnlyList<TraceRunSummary>> result = service
                .QueryRunsAsync(new TraceQueryFilter(day, day.AddYears(20), pageSize: -1), CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            Assert.IsTrue(result.IsSuccess, result.Message);
            return result.Value.ToList();
        }

        private static async Task<TraceRunSummary> SeedRunAsync(
            TraceArchiveService service,
            FixedClock clock,
            string product,
            string serial,
            string carrier,
            DateTime started,
            bool pass)
        {
            clock.LocalNow = started;
            OperationResult<ITraceRunWriter> begin = await service.BeginRunAsync(
                new TraceRunHeader(serial, product, carrier, startedLocal: started), CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);
            using (ITraceRunWriter writer = begin.Value)
            {
                TraceHoleRecord hole = pass
                    ? new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true, Pre = 0.5, Post = 0.5 }
                    : new TraceHoleRecord { Key = "A/01", Before = "OFFSET", After = "OK", Pass = false, Pre = 2.0, Post = 0.5, Detail = "偏心" };
                OperationResult append = await writer.AppendHoleAsync(new TraceHoleWriteRequest { Hole = hole }, CancellationToken.None);
                Assert.IsTrue(append.IsSuccess, append.Message);
                clock.LocalNow = started.AddMilliseconds(500);
                OperationResult<TraceRunSummary> commit = await writer.CommitAsync(
                    new TraceRunCommit { IsPass = pass, FailedHoleKeys = pass ? "" : "A/01" }, CancellationToken.None);
                Assert.IsTrue(commit.IsSuccess, commit.Message);
                return commit.Value;
            }
        }

        private static void DeleteDirectoryRobustly(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                return;
            }

            for (int attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    Directory.Delete(path, true);
                    return;
                }
                catch (IOException)
                {
                    SpinWait.SpinUntil(() => false, 25);
                }
                catch (UnauthorizedAccessException)
                {
                    SpinWait.SpinUntil(() => false, 25);
                }
            }
        }

        private sealed class FixedClock : IClock
        {
            public DateTimeOffset UtcNow { get; set; }

            public DateTime LocalNow { get; set; }
        }

        private static class NativeSqlite
        {
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int sqlite3_open16(string filename, out IntPtr db);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int byteCount, out IntPtr statement, IntPtr tail);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_step(IntPtr statement);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_finalize(IntPtr statement);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_close(IntPtr db);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);

            internal static IntPtr OpenExclusive(string dbPath)
            {
                IntPtr db;
                Assert.AreEqual(0, sqlite3_open16(dbPath, out db), "打开测试锁定连接失败");
                Assert.AreEqual(0, sqlite3_busy_timeout(db, 0));
                Execute(db, "BEGIN EXCLUSIVE");
                return db;
            }

            internal static void CloseLock(IntPtr db)
            {
                if (db == IntPtr.Zero)
                {
                    return;
                }

                Execute(db, "ROLLBACK");
                sqlite3_close(db);
            }

            private static void Execute(IntPtr db, string sql)
            {
                IntPtr statement;
                Assert.AreEqual(0, sqlite3_prepare16_v2(db, sql, -1, out statement, IntPtr.Zero), "准备测试 SQL 失败：" + sql);
                try
                {
                    int rc = sqlite3_step(statement);
                    Assert.IsTrue(rc == 101 || rc == 100, "执行测试 SQL 失败 " + rc + "：" + sql);
                }
                finally
                {
                    sqlite3_finalize(statement);
                }
            }
        }
    }
}
