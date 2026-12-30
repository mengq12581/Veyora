using System;
using System.Collections;
using System.Collections.Generic;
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
using Veyora.Station6418.Domain.Statistics;

namespace Veyora.Tests.Domain
{
    /// <summary>
    /// 生产统计与 9 文件 ZIP 导出测试：Welford 口径、99.7% 整数边界、Cpk 判定、
    /// 53 轮跨页统计与重复序列号、SKIP 缺项、公式注入防护、取消导出不留残缺文件。
    /// </summary>
    [TestClass]
    public sealed class StatisticsTests
    {
        private const string TempParent = @"E:\jst\6418-bot-work\tmp\slice1e-tests";
        private static readonly DateTime ProbeDay = new DateTime(2026, 12, 30);
        private static string _classRoot;
        private static string _probeRoot;

        public TestContext TestContext { get; set; }

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            _classRoot = Path.Combine(TempParent, "statistics");
            Directory.CreateDirectory(_classRoot);
            _probeRoot = Path.Combine(_classRoot, "probe-fixture");
            BuildProbeFixture(_probeRoot);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            DeleteDirectoryRobustly(_classRoot);
            DeleteEmptyParentIfNeeded();
        }

        [TestInitialize]
        public void TestInitialize()
        {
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
        public void WelfordAccumulator_ComputesMeanAndSampleStandardDeviation()
        {
            var empty = new WelfordAccumulator();
            Assert.AreEqual(0, empty.Count);
            Assert.AreEqual(0.0, empty.Mean);
            Assert.AreEqual(0.0, empty.SampleStandardDeviation);
            Assert.IsNull(empty.ComputeCpk(0.0, 3.0));

            var single = new WelfordAccumulator();
            single.Add(2.0);
            Assert.AreEqual(1, single.Count);
            Assert.AreEqual(2.0, single.Mean);
            Assert.AreEqual(0.0, single.SampleStandardDeviation);
            Assert.IsNull(single.ComputeCpk(0.0, 3.0));

            var sample = new WelfordAccumulator();
            foreach (double value in new[] { 2.0, 4.0, 4.0, 4.0, 5.0, 5.0, 7.0, 9.0 })
            {
                sample.Add(value);
            }

            Assert.AreEqual(8, sample.Count);
            Assert.AreEqual(5.0, sample.Mean, 1e-12);
            Assert.AreEqual(Math.Sqrt(32.0 / 7.0), sample.SampleStandardDeviation, 1e-12);

            Assert.ThrowsException<ArgumentOutOfRangeException>(() => sample.Add(double.NaN));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => sample.Add(double.PositiveInfinity));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => sample.Add(double.NegativeInfinity));
            Assert.AreEqual(8, sample.Count);
        }

        [TestMethod]
        public void WelfordAccumulator_ComputeCpk_MatchesFormulaAndReturnsNullOnZeroVariance()
        {
            var accumulator = new WelfordAccumulator();
            accumulator.Add(1.0);
            accumulator.Add(2.0);
            accumulator.Add(3.0);

            Assert.AreEqual(2.0, accumulator.Mean, 1e-12);
            Assert.AreEqual(1.0, accumulator.SampleStandardDeviation, 1e-12);
            Assert.AreEqual(1.0 / 3.0, accumulator.ComputeCpk(0.0, 3.0).Value, 1e-12);
            Assert.AreEqual(1.0, accumulator.ComputeCpk(-1.0, 5.0).Value, 1e-12);
            Assert.AreEqual(1.0 / 6.0, accumulator.ComputeCpk(1.5, 2.5).Value, 1e-12);
            Assert.IsNull(accumulator.ComputeCpk(double.NaN, 3.0));
            Assert.IsNull(accumulator.ComputeCpk(0.0, double.PositiveInfinity));
            Assert.IsNull(accumulator.ComputeCpk(double.NegativeInfinity, 3.0));
            Assert.IsNull(accumulator.ComputeCpk(3.0, 0.0));

            var zeroVariance = new WelfordAccumulator();
            zeroVariance.Add(1.0);
            zeroVariance.Add(1.0);
            zeroVariance.Add(1.0);
            Assert.AreEqual(0.0, zeroVariance.SampleStandardDeviation);
            Assert.IsNull(zeroVariance.ComputeCpk(0.0, 3.0));
        }

        [TestMethod]
        public void CompareYieldToReference_UsesIntegerExactBoundary()
        {
            Assert.AreEqual("样本不足", ProductionStatisticsService.CompareYieldToReference(5, 4, 5));
            Assert.AreEqual("样本不足", ProductionStatisticsService.CompareYieldToReference(0, 0, 3));
            Assert.AreEqual("达到", ProductionStatisticsService.CompareYieldToReference(3, 3, 3));
            Assert.AreEqual("低于", ProductionStatisticsService.CompareYieldToReference(2, 3, 3));
            Assert.AreEqual("达到", ProductionStatisticsService.CompareYieldToReference(997, 1000, 1000));
            Assert.AreEqual("低于", ProductionStatisticsService.CompareYieldToReference(996, 1000, 1000));
            Assert.AreEqual("达到", ProductionStatisticsService.CompareYieldToReference(1994, 2000, 2000));
            Assert.AreEqual("低于", ProductionStatisticsService.CompareYieldToReference(1993, 2000, 2000));
            // 332/333 = 99.6997%，显示为 99.700%，但整数精确比较必须判低于 99.7%。
            Assert.AreEqual("低于", ProductionStatisticsService.CompareYieldToReference(332, 333, 333));
            Assert.AreEqual("达到", ProductionStatisticsService.CompareYieldToReference(333, 333, 333));
        }

        [TestMethod]
        public async Task Compute_ProbeFixture_MatchesLegacyStatisticsCaliber()
        {
            var service = new ProductionStatisticsService(_probeRoot);
            DateTime today = ProbeDay;
            ProductionStatisticsReport report = await ComputeAsync(
                service, today, today.AddDays(1), "QA", 3, 0.0, 3.0);

            Assert.AreEqual(53, report.Records.Count);
            Assert.AreEqual(52, report.Passed);
            Assert.AreEqual(1, report.Failed);
            Assert.AreEqual(53, report.Points);
            Assert.AreEqual(1, report.FailedPoints);
            Assert.AreEqual("98.113%", report.OverallYield);
            StringAssert.Contains(report.Scope, "N=3");
            StringAssert.Contains(report.Scope, "临时规格 [0, 3] px");
            Assert.AreEqual(6, report.Sheets.Count);

            AssertCells(
                report.Products.Rows.Single(),
                "QA", "53", "1", "52", "1", "98.113%", "3", "100.000%", "达到");

            Assert.AreEqual(2, report.Defects.Rows.Count);
            Assert.IsTrue(report.Defects.Rows.Any(row => AssertCellsMatch(row, "QA", "A/01", "锁前", "偏心", "OFFSET", "1")));
            Assert.IsTrue(report.Defects.Rows.Any(row => AssertCellsMatch(row, "QA", "A/01", "锁后", "偏心", "OFFSET", "1")));

            AssertCells(report.Holes.Rows.Single(), "QA", "A/01", "53", "52", "1", "98.113%");

            Assert.AreEqual(18, report.Batches.Rows.Count);
            AssertCells(
                report.Batches.Rows[0],
                "QA", "1", Time(today), Time(today.AddSeconds(2)), "3", "2", "1", "66.667%", "低于");
            AssertCells(
                report.Batches.Rows[17],
                "QA", "18", Time(today.AddSeconds(51)), Time(today.AddSeconds(52)), "2", "2", "0", "100.000%", "样本不足");

            Assert.AreEqual(2, report.Capability.Rows.Count);
            AssertCells(report.Capability.Rows[0], "QA", "A/01", "锁前", "3", "3", "2.0000", "1.0000", "0.3333", "低于");
            AssertCells(report.Capability.Rows[1], "QA", "A/01", "锁后", "3", "3", "1.0000", "0.0000", "—", "零方差");

            Assert.AreEqual(36, report.BatchCapability.Rows.Count);
            AssertCells(report.BatchCapability.Rows[0], "QA", "1", "A/01", "锁前", "3", "3", "2.0000", "1.0000", "0.3333", "低于");
            AssertCells(report.BatchCapability.Rows[1], "QA", "1", "A/01", "锁后", "3", "3", "1.0000", "0.0000", "—", "零方差");
            AssertCells(report.BatchCapability.Rows[34], "QA", "18", "A/01", "锁前", "2", "2", "1.5000", "0.7071", "0.7071", "样本不足");
            AssertCells(report.BatchCapability.Rows[35], "QA", "18", "A/01", "锁后", "2", "2", "1.0000", "0.0000", "—", "样本不足");
        }

        [TestMethod]
        public async Task Compute_RepeatedSerialCountsOnce_AndRollingYieldUsesChronologicalTail()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = NewArchive(root, clock);
            DateTime day = new DateTime(2026, 12, 30, 8, 0, 0);
            bool[] passes = { true, true, true, false, true };
            for (int i = 0; i < passes.Length; i++)
            {
                TraceHoleRecord hole = passes[i]
                    ? new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true, Pre = 1.0, Post = 1.0 }
                    : new TraceHoleRecord { Key = "A/01", Before = "OFFSET", After = "OK", Pass = false, Pre = 2.0, Post = 0.5, Detail = "偏心" };
                await SeedRunAsync(archive, clock, "P", "SAME-SERIAL", "C1", day.AddMinutes(i), new[] { hole });
            }

            var service = new ProductionStatisticsService(root);
            ProductionStatisticsReport report = await ComputeAsync(service, day.Date, day.Date.AddDays(1), "", 2, 0.0, 3.0);

            Assert.AreEqual(5, report.Records.Count);
            Assert.AreEqual(4, report.Passed);
            Assert.AreEqual(1, report.Failed);
            AssertCells(report.Products.Rows.Single(), "P", "5", "1", "4", "1", "80.000%", "2", "50.000%", "低于");

            Assert.AreEqual(3, report.Batches.Rows.Count);
            AssertCells(report.Batches.Rows[0], "P", "1", Time(day), Time(day.AddMinutes(1)), "2", "2", "0", "100.000%", "达到");
            AssertCells(report.Batches.Rows[1], "P", "2", Time(day.AddMinutes(2)), Time(day.AddMinutes(3)), "2", "1", "1", "50.000%", "低于");
            AssertCells(report.Batches.Rows[2], "P", "3", Time(day.AddMinutes(4)), Time(day.AddMinutes(4)), "1", "1", "0", "100.000%", "样本不足");
        }

        [TestMethod]
        public async Task Compute_BothStagesSkip_RecordsMissingDefectAndExcludesFromWelford()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = NewArchive(root, clock);
            DateTime day = new DateTime(2026, 12, 30, 8, 0, 0);

            await SeedRunAsync(archive, clock, "P", "SN-1", "C1", day, new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "SKIP", After = "SKIP", Pass = false, Pre = 0.5, Post = 0.5, Detail = "缺项" }
            });
            await SeedRunAsync(archive, clock, "P", "SN-2", "C1", day.AddSeconds(1), new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true, Pre = 1.0, Post = 1.0 }
            });
            await SeedRunAsync(archive, clock, "P", "SN-3", "C1", day.AddSeconds(2), new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true, Pre = 2.0, Post = 2.0 }
            });

            var service = new ProductionStatisticsService(root);
            ProductionStatisticsReport report = await ComputeAsync(service, day.Date, day.Date.AddDays(1), "", 2, 0.0, 3.0);

            AssertCells(report.Products.Rows.Single(), "P", "3", "3", "2", "1", "66.667%", "2", "100.000%", "达到");
            AssertCells(report.Holes.Rows.Single(), "P", "A/01", "3", "2", "1", "66.667%");

            Assert.AreEqual(1, report.Defects.Rows.Count);
            AssertCells(report.Defects.Rows[0], "P", "A/01", "锁前", "缺项", "缺项", "1");

            Assert.AreEqual(2, report.Capability.Rows.Count);
            AssertCells(report.Capability.Rows[0], "P", "A/01", "锁前", "2", "2", "1.5000", "0.7071", "0.7071", "低于");
            AssertCells(report.Capability.Rows[1], "P", "A/01", "锁后", "2", "2", "1.5000", "0.7071", "0.7071", "低于");

            Assert.AreEqual(4, report.BatchCapability.Rows.Count);
            AssertCells(report.BatchCapability.Rows[0], "P", "1", "A/01", "锁前", "2", "1", "1.0000", "—", "—", "样本不足");
            AssertCells(report.BatchCapability.Rows[2], "P", "2", "A/01", "锁前", "1", "1", "2.0000", "—", "—", "样本不足");

            Assert.AreEqual(2, report.Batches.Rows.Count);
            AssertCells(report.Batches.Rows[0], "P", "1", Time(day), Time(day.AddSeconds(1)), "2", "1", "1", "50.000%", "低于");
            AssertCells(report.Batches.Rows[1], "P", "2", Time(day.AddSeconds(2)), Time(day.AddSeconds(2)), "1", "1", "0", "100.000%", "样本不足");
        }

        [TestMethod]
        public async Task Compute_WelfordInclusion_FiltersStatusesNegativeAndNull()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = NewArchive(root, clock);
            DateTime day = new DateTime(2026, 12, 30, 8, 0, 0);

            TraceHoleRecord[] holes =
            {
                new TraceHoleRecord { Key = "B/02", Before = "OK", After = "OK", Pass = true, Pre = 1.5, Post = 0.5 },
                new TraceHoleRecord { Key = "B/02", Before = "OFFSET", After = "OK", Pass = false, Pre = -1.0, Post = 1.0 },
                new TraceHoleRecord { Key = "B/02", Before = "WRONG", After = "OK", Pass = false, Pre = 2.5, Post = 2.0 },
                new TraceHoleRecord { Key = "B/02", Before = "INVALID", After = "OK", Pass = false, Pre = 9.0, Post = 3.0 },
                new TraceHoleRecord { Key = "B/02", Before = "OK", After = "OK", Pass = true, Pre = null, Post = 4.0 },
                new TraceHoleRecord { Key = "B/02", Before = "MISSING", After = "OK", Pass = false, Pre = 4.0, Post = null }
            };
            for (int i = 0; i < holes.Length; i++)
            {
                await SeedRunAsync(archive, clock, "P", "SN-" + i, "C1", day.AddSeconds(i), new[] { holes[i] });
            }

            var service = new ProductionStatisticsService(root);
            ProductionStatisticsReport report = await ComputeAsync(service, day.Date, day.Date.AddDays(1), "", 6, 0.0, 10.0);

            Assert.AreEqual(2, report.Capability.Rows.Count);
            AssertCells(report.Capability.Rows[0], "P", "B/02", "锁前", "6", "2", "2.0000", "0.7071", "0.9428", "样本不足");
            AssertCells(report.Capability.Rows[1], "P", "B/02", "锁后", "6", "5", "2.1000", "1.4318", "0.4889", "样本不足");

            Assert.AreEqual(4, report.Defects.Rows.Count);
            var defectMap = report.Defects.Rows.ToDictionary(row => row[3] + "/" + row[4], row => row[5]);
            Assert.AreEqual("1", defectMap["偏心/OFFSET"]);
            Assert.AreEqual("1", defectMap["异色/WRONG"]);
            Assert.AreEqual("1", defectMap["不可判/INVALID"]);
            Assert.AreEqual("1", defectMap["漏锁/MISSING"]);
        }

        [TestMethod]
        public async Task Compute_Defects_UseLegacyLabelsAndSortByCountDescending()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = NewArchive(root, clock);
            DateTime day = new DateTime(2026, 12, 30, 8, 0, 0);

            await SeedRunAsync(archive, clock, "P", "S1", "C1", day, new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "OFFSET", After = "OFFSET", Pass = false, Pre = 1.0, Post = 1.0 }
            });
            await SeedRunAsync(archive, clock, "P", "S2", "C1", day.AddSeconds(1), new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "OFFSET", After = "OFFSET", Pass = false, Pre = 1.0, Post = 1.0 }
            });
            await SeedRunAsync(archive, clock, "P", "S3", "C1", day.AddSeconds(2), new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "NO_DATUM", After = "SKIP", Pass = false }
            });
            await SeedRunAsync(archive, clock, "P", "S4", "C1", day.AddSeconds(3), new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "NO_HOLE", After = "SKIP", Pass = false }
            });
            await SeedRunAsync(archive, clock, "P", "S5", "C1", day.AddSeconds(4), new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = null, After = "SKIP", Pass = false }
            });

            var service = new ProductionStatisticsService(root);
            ProductionStatisticsReport report = await ComputeAsync(service, day.Date, day.Date.AddDays(1), "", 5, 0.0, 3.0);

            Assert.AreEqual(5, report.Defects.Rows.Count);
            Assert.AreEqual("2", report.Defects.Rows[0][5]);
            Assert.AreEqual("2", report.Defects.Rows[1][5]);
            for (int i = 2; i < 5; i++)
            {
                Assert.AreEqual("1", report.Defects.Rows[i][5]);
            }

            Assert.IsTrue(report.Defects.Rows.Any(row => AssertCellsMatch(row, "P", "A/01", "锁前", "偏心", "OFFSET", "2")));
            Assert.IsTrue(report.Defects.Rows.Any(row => AssertCellsMatch(row, "P", "A/01", "锁后", "偏心", "OFFSET", "2")));
            Assert.IsTrue(report.Defects.Rows.Any(row => AssertCellsMatch(row, "P", "A/01", "锁前", "无基准", "NO_DATUM", "1")));
            Assert.IsTrue(report.Defects.Rows.Any(row => AssertCellsMatch(row, "P", "A/01", "锁前", "无孔", "NO_HOLE", "1")));
            Assert.IsTrue(report.Defects.Rows.Any(row => AssertCellsMatch(row, "P", "A/01", "锁前", "未知", "未知", "1")));
            Assert.IsFalse(report.Defects.Rows.Any(row => row[2] == "锁后" && row[4] == "SKIP"));
        }

        [TestMethod]
        public async Task Compute_InvalidRequests_ReturnValidationErrors()
        {
            string root = Path.Combine(_testRoot, "trace");
            var service = new ProductionStatisticsService(root);
            DateTime from = new DateTime(2026, 12, 30);
            DateTime until = new DateTime(2026, 12, 31);

            await AssertValidationFailureAsync(service, null);
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(until, from));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, from));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, until, window: 1));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, until, window: 100001));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, until, lowerSpecLimitPx: -0.1, upperSpecLimitPx: 3.0));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, until, lowerSpecLimitPx: 3.0, upperSpecLimitPx: 3.0));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, until, lowerSpecLimitPx: 4.0, upperSpecLimitPx: 3.0));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, until, lowerSpecLimitPx: double.NaN, upperSpecLimitPx: 3.0));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, until, lowerSpecLimitPx: 0.0, upperSpecLimitPx: double.PositiveInfinity));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, until, lowerSpecLimitPx: 0.0, upperSpecLimitPx: double.NaN));
            await AssertValidationFailureAsync(service, new StatisticsQueryRequest(from, until, lowerSpecLimitPx: double.NegativeInfinity, upperSpecLimitPx: 3.0));
        }

        [TestMethod]
        public async Task Compute_EmptyArchive_ReturnsEmptyReportWithSixSheets()
        {
            string root = Path.Combine(_testRoot, "trace");
            var service = new ProductionStatisticsService(root);
            DateTime from = new DateTime(2026, 12, 30);
            ProductionStatisticsReport report = await ComputeAsync(
                service, from, from.AddDays(1), "K", 7, 0.5, 2.5);

            Assert.AreEqual(0, report.Records.Count);
            Assert.AreEqual(0, report.Passed);
            Assert.AreEqual(0, report.Failed);
            Assert.AreEqual(0, report.Points);
            Assert.AreEqual(0, report.FailedPoints);
            Assert.AreEqual("—", report.OverallYield);
            Assert.AreEqual("2026-12-30 至 2026-12-30  关键词 K  N=7  临时规格 [0.5, 2.5] px", report.Scope);
            CollectionAssert.AreEqual(
                new[] { "产品良率", "缺陷分类", "孔位分布", "分批统计", "偏移 Cpk", "分批 Cpk" },
                report.Sheets.Select(sheet => sheet.Name).ToArray());
            CollectionAssert.AreEqual(
                new[] { 9, 6, 6, 9, 9, 10 },
                report.Sheets.Select(sheet => sheet.Header.Count).ToArray());
            foreach (StatisticsSheet sheet in report.Sheets)
            {
                Assert.AreEqual(0, sheet.Rows.Count, sheet.Name);
            }
        }

        [TestMethod]
        public async Task Compute_ArchiveInconsistencyAndUnsafeFolder_ReturnFailure()
        {
            string tamperedRoot = Path.Combine(_testRoot, "tampered");
            var clock = new FixedClock();
            var archive = NewArchive(tamperedRoot, clock);
            DateTime day = new DateTime(2026, 12, 30, 8, 0, 0);
            TraceRunSummary summary = await SeedRunAsync(archive, clock, "P", "SN-T", "C1", day, new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true, Pre = 1.0, Post = 1.0 }
            });
            string resultPath = Path.Combine(tamperedRoot, summary.Folder, "result.json");
            string json = File.ReadAllText(resultPath, Encoding.UTF8);
            StringAssert.Contains(json, "\"Before\":\"OK\"");
            File.WriteAllText(resultPath, json.Replace("\"Before\":\"OK\"", "\"Before\":\"OFFSET\""), new UTF8Encoding(false));

            var tamperedService = new ProductionStatisticsService(tamperedRoot);
            OperationResult<ProductionStatisticsReport> tampered = await tamperedService.ComputeAsync(
                new StatisticsQueryRequest(day.Date, day.Date.AddDays(1), "", 5, 0.0, 3.0), CancellationToken.None);
            Assert.IsFalse(tampered.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, tampered.FailureKind);
            StringAssert.Contains(tampered.Message, "归档不一致");

            string traversalRoot = Path.Combine(_testRoot, "traversal");
            var traversalArchive = NewArchive(traversalRoot, clock);
            await SeedRunAsync(traversalArchive, clock, "P", "SN-OK", "C1", day, new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true, Pre = 1.0, Post = 1.0 }
            });
            NativeSqlite.Execute(
                Path.Combine(traversalRoot, "history.db"),
                "INSERT INTO runs(id,stamp,product,serial,carrier,verdict,failed,folder) VALUES(?1,?2,?3,?4,?5,?6,?7,?8)",
                "evil",
                "2026-12-30 09:00:00.000",
                "P",
                "SN-EVIL",
                "C1",
                "OK",
                "",
                "..\\..\\outside");

            var traversalService = new ProductionStatisticsService(traversalRoot);
            OperationResult<ProductionStatisticsReport> traversal = await traversalService.ComputeAsync(
                new StatisticsQueryRequest(day.Date, day.Date.AddDays(1), "", 5, 0.0, 3.0), CancellationToken.None);
            Assert.IsFalse(traversal.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, traversal.FailureKind);
            StringAssert.Contains(traversal.Message, "归档路径异常");
        }

        [TestMethod]
        public async Task Compute_Cancellation_ReturnsUserCanceled()
        {
            var service = new ProductionStatisticsService(_probeRoot);
            DateTime today = ProbeDay;
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                OperationResult<ProductionStatisticsReport> result = await service.ComputeAsync(
                    new StatisticsQueryRequest(today, today.AddDays(1), "QA", 3, 0.0, 3.0), cts.Token);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
                Assert.AreEqual("USER_CANCELED", result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task ExportZip_WritesNineFixedEntries_Utf8BomAndLegacyContent()
        {
            var service = new ProductionStatisticsService(_probeRoot);
            DateTime today = ProbeDay;
            ProductionStatisticsReport report = await ComputeAsync(service, today, today.AddDays(1), "QA", 3, 0.0, 3.0);
            string zipPath = Path.Combine(_testRoot, "out", "probe-report.zip");

            OperationResult export = await service.ExportZipAsync(report, zipPath, CancellationToken.None);
            Assert.IsTrue(export.IsSuccess, export.Message);
            Assert.IsTrue(File.Exists(zipPath));
            Assert.AreEqual(0, Directory.GetFiles(Path.Combine(_testRoot, "out"), "*.tmp").Length);

            using (var zip = new ZipInspector(zipPath))
            {
                string[] expectedNames =
                {
                    "统计口径.txt",
                    "产品良率.csv",
                    "缺陷分类.csv",
                    "孔位分布.csv",
                    "分批统计.csv",
                    "偏移 Cpk.csv",
                    "分批 Cpk.csv",
                    "整件明细.csv",
                    "逐孔明细.csv"
                };
                List<string> actualNames = zip.EntryNames();
                Assert.AreEqual(9, actualNames.Count);
                CollectionAssert.AreEqual(expectedNames, actualNames);
                CollectionAssert.AreEqual(expectedNames, ProductionStatisticsService.ZipEntryNames.ToArray());

                foreach (string entryName in actualNames)
                {
                    byte[] bom = zip.ReadHead(entryName, 3);
                    Assert.AreEqual(3, bom.Length, entryName);
                    Assert.AreEqual(0xEF, bom[0], entryName);
                    Assert.AreEqual(0xBB, bom[1], entryName);
                    Assert.AreEqual(0xBF, bom[2], entryName);
                }

                string note = ReadEntry(zip, "统计口径.txt");
                string[] noteLines = SplitLines(note);
                Assert.AreEqual(4, noteLines.Length);
                StringAssert.Contains(noteLines[0], "离线模拟，非现场验收。");
                StringAssert.Contains(noteLines[0], "N=3");
                Assert.AreEqual("归档轮次 53，OK 52，NG 1，良率 98.113%", noteLines[1]);
                StringAssert.Contains(noteLines[2], "参考值为良率 99.7%、Cpk 1.33。");

                string products = ReadEntry(zip, "产品良率.csv");
                string[] productLines = SplitLines(products);
                Assert.AreEqual(2, productLines.Length);
                Assert.AreEqual(
                    "\"产品版本\",\"轮次\",\"序列号数\",\"OK\",\"NG\",\"良率\",\"最近窗口数\",\"窗口良率\",\"99.7% 参考\"",
                    productLines[0]);
                Assert.AreEqual("\"QA\",\"53\",\"1\",\"52\",\"1\",\"98.113%\",\"3\",\"100.000%\",\"达到\"", productLines[1]);

                string capability = ReadEntry(zip, "偏移 Cpk.csv");
                StringAssert.Contains(capability, "\"0.3333\"");
                StringAssert.Contains(capability, "\"零方差\"");

                string batches = ReadEntry(zip, "分批统计.csv");
                Assert.AreEqual(19, SplitLines(batches).Length);

                string parts = ReadEntry(zip, "整件明细.csv");
                string[] partLines = SplitLines(parts);
                Assert.AreEqual(54, partLines.Length);
                Assert.AreEqual("\"轮次ID\",\"开始时间\",\"结束时间\",\"产品版本\",\"序列号\",\"载具\",\"判定\",\"异常孔位\"", partLines[0]);
                Assert.IsTrue(partLines.Skip(1).All(line => line.Contains("\"'=QA,001\"")));

                string points = ReadEntry(zip, "逐孔明细.csv");
                string[] pointLines = SplitLines(points);
                Assert.AreEqual(54, pointLines.Length);
                Assert.AreEqual(
                    "\"轮次ID\",\"序列号\",\"产品版本\",\"测量时间\",\"孔位\",\"目标\",\"锁前\",\"锁后\",\"孔偏移px\",\"钉偏移px\",\"均值\",\"峰值\",\"判定\",\"说明\"",
                    pointLines[0]);
                Assert.IsTrue(pointLines.Skip(1).All(line => line.Contains("\"'=QA,001\"")));
                StringAssert.Contains(points, "\"A/01\"");
                StringAssert.Contains(points, "\"OFFSET\"");
                StringAssert.Contains(points, "\"OK\"");
            }
        }

        [TestMethod]
        public async Task ExportZip_GuardsCsvFormulaInjection_AndEscapesQuotes()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = NewArchive(root, clock);
            DateTime day = new DateTime(2026, 12, 30, 9, 0, 0);
            TraceRunSummary summary = await SeedRunAsync(
                archive,
                clock,
                "=1+1",
                "+SUM(A1)",
                "@cmd",
                day,
                new[]
                {
                    new TraceHoleRecord
                    {
                        Key = "=A1",
                        Target = "-危险",
                        Before = "OFFSET",
                        After = "OK",
                        Pass = false,
                        Detail = "say \"hi\"",
                        Pre = -0.5,
                        Post = 1.25,
                        Mean = 100.0,
                        Max = 200.0
                    }
                },
                "=A1");

            var service = new ProductionStatisticsService(root);
            ProductionStatisticsReport report = await ComputeAsync(service, day.Date, day.Date.AddDays(1), "", 2, 0.0, 3.0);
            string zipPath = Path.Combine(_testRoot, "injection.zip");
            OperationResult export = await service.ExportZipAsync(report, zipPath, CancellationToken.None);
            Assert.IsTrue(export.IsSuccess, export.Message);

            using (var zip = new ZipInspector(zipPath))
            {
                string[] pointLines = SplitLines(ReadEntry(zip, "逐孔明细.csv"));
                Assert.AreEqual(2, pointLines.Length);
                string expectedPoint = "\"" + summary.Id + "\",\"'+SUM(A1)\",\"'=1+1\",\"2026-12-30 09:00:00.000\","
                    + "\"'=A1\",\"'-危险\",\"OFFSET\",\"OK\",\"-0.5\",\"1.25\",\"100\",\"200\",\"NG\",\"say \"\"hi\"\"\"";
                Assert.AreEqual(expectedPoint, pointLines[1]);

                string[] partLines = SplitLines(ReadEntry(zip, "整件明细.csv"));
                Assert.AreEqual(2, partLines.Length);
                string expectedPart = "\"" + summary.Id + "\",\"2026-12-30 09:00:00.000\",\"2026-12-30 09:00:00.500\","
                    + "\"'=1+1\",\"'+SUM(A1)\",\"'@cmd\",\"NG\",\"'=A1\"";
                Assert.AreEqual(expectedPart, partLines[1]);

                string products = ReadEntry(zip, "产品良率.csv");
                StringAssert.Contains(products, "\"'=1+1\"");
            }
        }

        [TestMethod]
        public async Task ExportZip_WhenDestinationExists_FailsWithoutOverwriteOrTemp()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = NewArchive(root, clock);
            DateTime day = new DateTime(2026, 12, 30, 9, 0, 0);
            await SeedRunAsync(archive, clock, "P", "SN-1", "C1", day, new[]
            {
                new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true, Pre = 1.0, Post = 1.0 }
            });
            var service = new ProductionStatisticsService(root);
            ProductionStatisticsReport report = await ComputeAsync(service, day.Date, day.Date.AddDays(1), "", 5, 0.0, 3.0);

            string directory = Path.Combine(_testRoot, "export");
            Directory.CreateDirectory(directory);
            string firstPath = Path.Combine(directory, "first.zip");
            OperationResult first = await service.ExportZipAsync(report, firstPath, CancellationToken.None);
            Assert.IsTrue(first.IsSuccess, first.Message);

            string existingPath = Path.Combine(directory, "existing.zip");
            File.WriteAllText(existingPath, "SENTINEL", new UTF8Encoding(false));
            OperationResult second = await service.ExportZipAsync(report, existingPath, CancellationToken.None);
            Assert.IsFalse(second.IsSuccess);
            Assert.AreEqual(OperationFailureKind.DeviceFault, second.FailureKind);
            Assert.AreEqual("SENTINEL", File.ReadAllText(existingPath, Encoding.UTF8));
            Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);
        }

        [TestMethod]
        public async Task ExportZip_CancellationMidway_LeavesNoPartialZipOrTemp()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = NewArchive(root, clock);
            DateTime day = new DateTime(2026, 12, 30, 9, 0, 0);
            var holes = new TraceHoleRecord[2000];
            for (int i = 0; i < holes.Length; i++)
            {
                holes[i] = new TraceHoleRecord
                {
                    Key = "A/" + (i + 1).ToString("D4", CultureInfo.InvariantCulture),
                    Before = "OK",
                    After = "OK",
                    Pass = true,
                    Pre = 1.0,
                    Post = 1.0
                };
            }

            await SeedRunAsync(archive, clock, "P", "SN-BIG", "C1", day, holes);
            var service = new ProductionStatisticsService(root);
            ProductionStatisticsReport report = await ComputeAsync(service, day.Date, day.Date.AddDays(1), "", 500, 0.0, 3.0);
            Assert.AreEqual(2000, report.Points);

            string directory = Path.Combine(_testRoot, "cancel-export");
            Directory.CreateDirectory(directory);
            string zipPath = Path.Combine(directory, "canceled.zip");

            using (var cts = new CancellationTokenSource())
            {
                var started = new TaskCompletionSource<bool>();
                Task watcher = Task.Run(() =>
                {
                    started.SetResult(true);
                    if (SpinWait.SpinUntil(() => Directory.GetFiles(directory, "*.tmp").Length > 0, 15000))
                    {
                        cts.Cancel();
                    }
                });
                await started.Task;
                OperationResult export = await service.ExportZipAsync(report, zipPath, cts.Token);
                await watcher;

                Assert.IsFalse(export.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, export.FailureKind);
                Assert.AreEqual("USER_CANCELED", export.ErrorCode);
            }

            Assert.IsFalse(File.Exists(zipPath));
            Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);
            Assert.AreEqual(0, Directory.GetFiles(directory).Length);
        }

        [TestMethod]
        public async Task ExportZip_EmptyReport_ProducesNineEntries_AndValidatesArguments()
        {
            string root = Path.Combine(_testRoot, "trace");
            var service = new ProductionStatisticsService(root);
            DateTime day = new DateTime(2026, 12, 30);
            ProductionStatisticsReport report = await ComputeAsync(service, day, day.AddDays(1), "", 500, 0.0, 3.0);

            OperationResult nullReport = await service.ExportZipAsync(null, Path.Combine(_testRoot, "x.zip"), CancellationToken.None);
            Assert.IsFalse(nullReport.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, nullReport.FailureKind);

            OperationResult emptyPath = await service.ExportZipAsync(report, "  ", CancellationToken.None);
            Assert.IsFalse(emptyPath.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, emptyPath.FailureKind);

            string zipPath = Path.Combine(_testRoot, "empty.zip");
            OperationResult export = await service.ExportZipAsync(report, zipPath, CancellationToken.None);
            Assert.IsTrue(export.IsSuccess, export.Message);

            using (var zip = new ZipInspector(zipPath))
            {
                Assert.AreEqual(9, zip.EntryNames().Count);
                string[] pointLines = SplitLines(ReadEntry(zip, "逐孔明细.csv"));
                Assert.AreEqual(1, pointLines.Length);
                string[] productLines = SplitLines(ReadEntry(zip, "产品良率.csv"));
                Assert.AreEqual(1, productLines.Length);
                StringAssert.Contains(ReadEntry(zip, "统计口径.txt"), "归档轮次 0，OK 0，NG 0，良率 —");
            }

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                string canceledPath = Path.Combine(_testRoot, "canceled-empty.zip");
                OperationResult canceled = await service.ExportZipAsync(report, canceledPath, cts.Token);
                Assert.IsFalse(canceled.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, canceled.FailureKind);
                Assert.IsFalse(File.Exists(canceledPath));
                Assert.AreEqual(0, Directory.GetFiles(_testRoot, "*.tmp").Length);
            }
        }

        private static TraceArchiveService BuildProbeFixture(string root)
        {
            DeleteDirectoryRobustly(root);
            var clock = new FixedClock();
            var service = NewArchive(root, clock);
            DateTime today = ProbeDay;
            for (int i = 0; i < 53; i++)
            {
                clock.LocalNow = today.AddSeconds(i);
                var header = new TraceRunHeader("=QA,001", "QA", "T", startedLocal: today.AddSeconds(i));
                OperationResult<ITraceRunWriter> begin = service.BeginRunAsync(header, CancellationToken.None).GetAwaiter().GetResult();
                Assert.IsTrue(begin.IsSuccess, begin.Message);
                using (ITraceRunWriter writer = begin.Value)
                {
                    var hole = new TraceHoleRecord
                    {
                        Key = "A/01",
                        Request = "REQ-" + i.ToString("D3", CultureInfo.InvariantCulture),
                        Target = "银色",
                        Before = i == 0 ? "OFFSET" : "OK",
                        After = i == 0 ? "OFFSET" : "OK",
                        Pass = i != 0,
                        Detail = i == 0 ? "锁前锁后偏心" : "",
                        Pre = i % 3 + 1,
                        Post = 1.0,
                        Mean = 100.0 + i,
                        Max = 200.0
                    };
                    OperationResult append = writer.AppendHoleAsync(
                        new TraceHoleWriteRequest { Hole = hole }, CancellationToken.None).GetAwaiter().GetResult();
                    Assert.IsTrue(append.IsSuccess, append.Message);
                    clock.LocalNow = today.AddSeconds(i).AddMilliseconds(500);
                    OperationResult<TraceRunSummary> commit = writer.CommitAsync(
                        new TraceRunCommit { IsPass = i != 0, FailedHoleKeys = i == 0 ? "A/01" : "" },
                        CancellationToken.None).GetAwaiter().GetResult();
                    Assert.IsTrue(commit.IsSuccess, commit.Message);
                }
            }

            return service;
        }

        private static TraceArchiveService NewArchive(string root, FixedClock clock)
        {
            return new TraceArchiveService(
                root,
                clock,
                probeRoot => new DiskCapacityInfo("E:\\", 10.0, 100L * 1024 * 1024 * 1024));
        }

        private static async Task<TraceRunSummary> SeedRunAsync(
            TraceArchiveService archive,
            FixedClock clock,
            string product,
            string serial,
            string carrier,
            DateTime started,
            TraceHoleRecord[] holes,
            string failedHoleKeys = null)
        {
            clock.LocalNow = started;
            OperationResult<ITraceRunWriter> begin = await archive.BeginRunAsync(
                new TraceRunHeader(serial, product, carrier, startedLocal: started), CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);
            using (ITraceRunWriter writer = begin.Value)
            {
                foreach (TraceHoleRecord hole in holes)
                {
                    OperationResult append = await writer.AppendHoleAsync(
                        new TraceHoleWriteRequest { Hole = hole }, CancellationToken.None);
                    Assert.IsTrue(append.IsSuccess, append.Message);
                }

                bool allPass = holes.Length > 0 && holes.All(hole => hole.Pass);
                string failed = failedHoleKeys
                    ?? string.Join(",", holes.Where(hole => !hole.Pass).Select(hole => hole.Key));
                clock.LocalNow = started.AddMilliseconds(500);
                OperationResult<TraceRunSummary> commit = await writer.CommitAsync(
                    new TraceRunCommit { IsPass = allPass, FailedHoleKeys = failed }, CancellationToken.None);
                Assert.IsTrue(commit.IsSuccess, commit.Message);
                return commit.Value;
            }
        }

        private static async Task<ProductionStatisticsReport> ComputeAsync(
            ProductionStatisticsService service,
            DateTime from,
            DateTime untilExclusive,
            string keyword,
            int window,
            double lower,
            double upper)
        {
            OperationResult<ProductionStatisticsReport> result = await service.ComputeAsync(
                new StatisticsQueryRequest(from, untilExclusive, keyword, window, lower, upper),
                CancellationToken.None);
            Assert.IsTrue(result.IsSuccess, result.Message);
            return result.Value;
        }

        private static async Task AssertValidationFailureAsync(
            ProductionStatisticsService service,
            StatisticsQueryRequest request)
        {
            OperationResult<ProductionStatisticsReport> result = await service.ComputeAsync(request, CancellationToken.None);
            Assert.IsFalse(result.IsSuccess, "非法请求必须失败");
            Assert.AreEqual(OperationFailureKind.ValidationError, result.FailureKind);
            Assert.AreEqual("EX_ArgumentException", result.ErrorCode);
        }

        private static void AssertCells(string[] row, params string[] expected)
        {
            Assert.AreEqual(expected.Length, row.Length, "列数不一致：" + string.Join("|", row));
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.AreEqual(expected[i], row[i], "第 " + i + " 列不一致：" + string.Join("|", row));
            }
        }

        private static bool AssertCellsMatch(string[] row, params string[] expected)
        {
            if (row.Length != expected.Length)
            {
                return false;
            }

            for (int i = 0; i < expected.Length; i++)
            {
                if (!string.Equals(row[i], expected[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static string ReadEntry(ZipInspector zip, string name)
        {
            return zip.ReadText(name);
        }

        private static string[] SplitLines(string text)
        {
            return text.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        }

        private static string Time(DateTime time)
        {
            return time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }

        private static void DeleteEmptyParentIfNeeded()
        {
            if (Directory.Exists(TempParent) && Directory.GetFileSystemEntries(TempParent).Length == 0)
            {
                DeleteDirectoryRobustly(TempParent);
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

        /// <summary>
        /// 测试项目未直接引用 System.IO.Compression，用反射打开只读 ZIP 校验 9 个条目与 BOM。
        /// </summary>
        private sealed class ZipInspector : IDisposable
        {
            private static readonly Assembly CompressionAssembly = Assembly.Load(
                "System.IO.Compression, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");

            private readonly FileStream _file;
            private readonly IDisposable _archive;
            private readonly object _instance;
            private readonly PropertyInfo _entriesProperty;
            private readonly MethodInfo _getEntryMethod;
            private readonly MethodInfo _openMethod;
            private readonly PropertyInfo _fullNameProperty;

            public ZipInspector(string path)
            {
                _file = File.OpenRead(path);
                Type archiveType = CompressionAssembly.GetType("System.IO.Compression.ZipArchive", true);
                Type modeType = CompressionAssembly.GetType("System.IO.Compression.ZipArchiveMode", true);
                Type entryType = CompressionAssembly.GetType("System.IO.Compression.ZipArchiveEntry", true);
                object mode = Enum.Parse(modeType, "Read");
                _instance = Activator.CreateInstance(archiveType, new object[] { _file, mode });
                _archive = (IDisposable)_instance;
                _entriesProperty = archiveType.GetProperty("Entries");
                _getEntryMethod = archiveType.GetMethod("GetEntry", new[] { typeof(string) });
                _openMethod = entryType.GetMethod("Open", Type.EmptyTypes);
                _fullNameProperty = entryType.GetProperty("FullName");
            }

            public List<string> EntryNames()
            {
                var names = new List<string>();
                foreach (object entry in (IEnumerable)_entriesProperty.GetValue(_instance, null))
                {
                    names.Add((string)_fullNameProperty.GetValue(entry, null));
                }

                return names;
            }

            public string ReadText(string name)
            {
                using (Stream stream = Open(name))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    return reader.ReadToEnd();
                }
            }

            public byte[] ReadHead(string name, int count)
            {
                using (Stream stream = Open(name))
                {
                    byte[] buffer = new byte[count];
                    int total = 0;
                    while (total < count)
                    {
                        int read = stream.Read(buffer, total, count - total);
                        if (read <= 0)
                        {
                            break;
                        }

                        total += read;
                    }

                    if (total == count)
                    {
                        return buffer;
                    }

                    byte[] shorter = new byte[total];
                    Array.Copy(buffer, shorter, total);
                    return shorter;
                }
            }

            public void Dispose()
            {
                _archive.Dispose();
                _file.Dispose();
            }

            private Stream Open(string name)
            {
                object entry = _getEntryMethod.Invoke(_instance, new object[] { name });
                Assert.IsNotNull(entry, "缺少 ZIP 条目 " + name);
                return (Stream)_openMethod.Invoke(entry, null);
            }
        }

        private static class NativeSqlite
        {
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int sqlite3_open16(string filename, out IntPtr db);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int byteCount, out IntPtr statement, IntPtr tail);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern int sqlite3_bind_text16(IntPtr statement, int index, string text, int byteCount, IntPtr destructor);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_step(IntPtr statement);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_finalize(IntPtr statement);

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_close(IntPtr db);

            internal static void Execute(string dbPath, string sql, params string[] args)
            {
                IntPtr db;
                Assert.AreEqual(0, sqlite3_open16(dbPath, out db), "打开测试数据库失败");
                try
                {
                    IntPtr statement;
                    Assert.AreEqual(0, sqlite3_prepare16_v2(db, sql, -1, out statement, IntPtr.Zero), "准备测试 SQL 失败");
                    try
                    {
                        for (int i = 0; i < args.Length; i++)
                        {
                            Assert.AreEqual(0, sqlite3_bind_text16(statement, i + 1, args[i] ?? string.Empty, -1, new IntPtr(-1)),
                                "绑定测试参数失败");
                        }

                        int rc = sqlite3_step(statement);
                        Assert.IsTrue(rc == 101 || rc == 100, "执行测试 SQL 失败 " + rc);
                    }
                    finally
                    {
                        sqlite3_finalize(statement);
                    }
                }
                finally
                {
                    sqlite3_close(db);
                }
            }
        }
    }
}
