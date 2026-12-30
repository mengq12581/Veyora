using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Domain.Statistics;
using Veyora.Station6418.Wpf.ViewModels.Statistics;
using Veyora.Station6418.Wpf.Views.Statistics;
using Veyora.Tests.Wpf.Canvas;
using Veyora.Wpf.Common.Controls;

namespace Veyora.Tests.Station6418.SubPages
{
    /// <summary>
    /// 生产统计页回归测试：53 轮超页与重复序列号、99.7% 整数精确比较、Cpk 0.3333 / 零方差 / 样本不足、
    /// 筛选变化置脏禁用导出、输入校验、9 文件 ZIP 导出与公式注入防护、拒覆既有文件、
    /// 导出中途取消无残缺 ZIP 与 0 .tmp、空结果清空 6 表回 Tab 0 并可恢复、STA 真实渲染。
    /// </summary>
    [TestClass]
    public sealed class StatisticsViewModelAndViewTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 30, 12, 0, 0);
        private static readonly DateTime Today = Now.Date;
        private static string _classRoot;
        private string _testRoot;

        private sealed class FakeExportDialogAdapter : IStatisticsExportDialogAdapter
        {
            public int Calls;
            public string LastSuggested;
            public string NextPath;

            public string PickExportPath(string suggestedFileName)
            {
                Calls++;
                LastSuggested = suggestedFileName;
                return NextPath;
            }
        }

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            _classRoot = SubPagesPaths.CreateClassRoot("statistics");
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            SubPagesPaths.DeleteDirectoryRobustly(_classRoot);
            SubPagesPaths.DeleteEmptyParentIfNeeded();
        }

        [TestInitialize]
        public void TestInitialize()
        {
            _testRoot = SubPagesPaths.CreateTestRoot(_classRoot);
        }

        [TestCleanup]
        public void TestCleanup()
        {
            SubPagesPaths.DeleteDirectoryRobustly(_testRoot);
        }

        private static async Task WaitTaskAsync(Task task, int timeoutMs = 120000)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.AreSame(task, completed, "等待异步任务超时（" + timeoutMs + " ms）");
            await task;
        }

        private StatisticsViewModel CreateViewModel(
            IProductionStatisticsService service,
            IStatisticsExportDialogAdapter adapter = null,
            Func<DateTime> nowProvider = null)
        {
            return new StatisticsViewModel(service, adapter, nowProvider ?? (() => Now));
        }

        private static FixedClock NewClock()
        {
            return new FixedClock();
        }

        private Task<TraceRunSummary> SeedHoleRunAsync(
            TraceArchiveService archive,
            FixedClock clock,
            string product,
            string serial,
            string carrier,
            DateTime started,
            TraceHoleRecord[] holes,
            string runId = null)
        {
            return ArchiveFixture.SeedRunAsync(archive, clock, product, serial, carrier, started, holes, false, null, runId);
        }

        [TestMethod]
        public void DefaultFilters_UseWindow500_Spec0To3_AndLast7Days_WithExportDisabled()
        {
            string root = Path.Combine(_testRoot, "trace");
            var vm = CreateViewModel(new ProductionStatisticsService(root));
            try
            {
                Assert.AreEqual("500", vm.WindowText);
                Assert.AreEqual("0.00", vm.LowerSpecLimitText);
                Assert.AreEqual("3.00", vm.UpperSpecLimitText);
                Assert.AreEqual(StatisticsDatePreset.Last7Days, vm.SelectedPreset);
                Assert.IsTrue(vm.IsPresetLast7Days);
                Assert.AreEqual(Today.AddDays(-6), vm.FromDate);
                Assert.AreEqual(Today, vm.UntilDate);
                Assert.IsFalse(vm.IsFilterDirty);
                Assert.IsFalse(vm.HasResult);
                Assert.IsFalse(vm.CanExportZip);
                Assert.IsFalse(vm.ExportZipCommand.CanExecute(null));
                Assert.AreEqual(0, vm.SelectedTabIndex);
                Assert.AreEqual(0, vm.ProductRows.Count);
                Assert.AreEqual(0, vm.CapabilityRows.Count);
                Assert.AreEqual("—", vm.YieldCard.Value);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task Compute_53RunsAcrossPages_WithDuplicateSerials_ProjectsAllSixSheetsAndKpis()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = NewClock();
            var archive = ArchiveFixture.NewService(root, clock);
            for (int i = 0; i < 53; i++)
            {
                double value = 1.5 + (i % 3) * 0.01;
                TraceHoleRecord hole = ArchiveFixture.PassHole("A/01", value, value, ArchiveFixture.SilverLimits());
                await SeedHoleRunAsync(
                    archive,
                    clock,
                    "QA · V1",
                    "=QA,001",
                    "C1",
                    Today.AddSeconds(i),
                    new[] { hole },
                    "run53-" + i.ToString(CultureInfo.InvariantCulture));
            }

            var vm = CreateViewModel(new ProductionStatisticsService(root));
            try
            {
                vm.WindowText = "53";
                await WaitTaskAsync(vm.ComputeAsync());

                Assert.IsNotNull(vm.LastReport);
                Assert.AreEqual(53, vm.LastReport.Records.Count);
                Assert.IsTrue(vm.HasResult);
                Assert.IsFalse(vm.IsFilterDirty);
                Assert.IsTrue(vm.CanExportZip);
                Assert.IsTrue(vm.ExportZipCommand.CanExecute(null));
                Assert.AreEqual(0, vm.SelectedTabIndex);

                Assert.AreEqual(1, vm.ProductRows.Count);
                StatisticsRowViewModel product = vm.ProductRows[0];
                Assert.AreEqual("QA · V1", product.GetCell(0));
                Assert.AreEqual("53", product.GetCell(1));
                Assert.AreEqual("1", product.GetCell(2), "重复序列号应去重计数为 1。");
                Assert.AreEqual("53", product.GetCell(3));
                Assert.AreEqual("0", product.GetCell(4));
                Assert.AreEqual("100.000%", product.GetCell(5));
                Assert.AreEqual("53", product.GetCell(6));
                Assert.AreEqual("100.000%", product.GetCell(7));
                Assert.AreEqual("达到", product.GetCell(8));
                Assert.AreEqual(StatisticsCellLevel.Reached, StatisticsCellSemantics.Classify(product.GetCell(8)));

                Assert.AreEqual(0, vm.DefectRows.Count);
                Assert.AreEqual(1, vm.HoleRows.Count);
                Assert.AreEqual("A/01", vm.HoleRows[0].GetCell(1));
                Assert.AreEqual("53", vm.HoleRows[0].GetCell(2));
                Assert.AreEqual("53", vm.HoleRows[0].GetCell(3));
                Assert.AreEqual("0", vm.HoleRows[0].GetCell(4));
                Assert.AreEqual("100.000%", vm.HoleRows[0].GetCell(5));

                Assert.AreEqual(1, vm.BatchRows.Count);
                Assert.AreEqual("1", vm.BatchRows[0].GetCell(1));
                Assert.AreEqual("53", vm.BatchRows[0].GetCell(4));
                Assert.AreEqual("达到", vm.BatchRows[0].GetCell(8));

                Assert.AreEqual(2, vm.CapabilityRows.Count, "偏移 Cpk 表应含锁前与锁后两行。");
                Assert.AreEqual(2, vm.BatchCapabilityRows.Count);

                Assert.AreEqual("53", vm.TotalRunsCard.Value);
                StringAssert.Contains(vm.TotalRunsCard.Subtitle, "OK 53");
                StringAssert.Contains(vm.TotalRunsCard.Subtitle, "NG 0");
                StringAssert.Contains(vm.TotalRunsCard.Subtitle, "检孔 53");

                Assert.AreEqual("100.000%", vm.YieldCard.Value);
                Assert.IsTrue(vm.YieldCard.HasBadge);
                Assert.AreEqual(StatusSeverity.Ok, vm.YieldCard.BadgeSeverity);
                StringAssert.Contains(vm.YieldCard.BadgeText, "达到");

                StringAssert.Contains(vm.NgMainCauseCard.Value, "无缺陷");
                StringAssert.Contains(vm.NgMainCauseCard.Subtitle, "零异常");

                Assert.AreEqual(StatusSeverity.Ok, vm.CpkCard.BadgeSeverity);
                Assert.AreEqual("达到", vm.CpkCard.Value);
                StringAssert.Contains(vm.CpkCard.Subtitle, "达到 2");
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task Compute_YieldReference_IntegerExactBoundary_332Of333IsBelow()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = NewClock();
            var archive = ArchiveFixture.NewService(root, clock);
            for (int i = 0; i < 333; i++)
            {
                TraceHoleRecord hole = i == 332
                    ? new TraceHoleRecord
                    {
                        Key = "A/01",
                        Target = "银色",
                        Before = "OFFSET",
                        After = "OK",
                        Pass = false,
                        Pre = 2.0,
                        Post = 1.0
                    }
                    : ArchiveFixture.PassHole("A/01", 1.5, 1.5, ArchiveFixture.SilverLimits());
                await SeedHoleRunAsync(
                    archive,
                    clock,
                    "QA · V1",
                    "SN-333",
                    "C1",
                    Today.AddSeconds(i),
                    new[] { hole },
                    "run333-" + i.ToString(CultureInfo.InvariantCulture));
            }

            var vm = CreateViewModel(new ProductionStatisticsService(root));
            try
            {
                vm.WindowText = "333";
                await WaitTaskAsync(vm.ComputeAsync(), 180000);

                Assert.AreEqual(333, vm.LastReport.Records.Count);
                Assert.AreEqual(1, vm.ProductRows.Count);
                StatisticsRowViewModel row = vm.ProductRows[0];
                Assert.AreEqual("332", row.GetCell(3));
                Assert.AreEqual("1", row.GetCell(4));
                Assert.AreEqual("99.700%", row.GetCell(5), "332/333 显示舍入为 99.700%。");
                Assert.AreEqual("低于", row.GetCell(8), "332/333 必须按整数精确比较判低于 99.7%。");

                Assert.AreEqual("99.700%", vm.YieldCard.Value);
                Assert.AreEqual(StatusSeverity.Ng, vm.YieldCard.BadgeSeverity);
                StringAssert.Contains(vm.YieldCard.BadgeText, "低于");
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task Compute_Cpk_Maps03333Below_ZeroVariance_AndInsufficientSamples()
        {
            // a) Cpk = 1/3 = 0.3333 → 低于。
            string rootBelow = Path.Combine(_testRoot, "cpk-below");
            var clockBelow = NewClock();
            var archiveBelow = ArchiveFixture.NewService(rootBelow, clockBelow);
            double[] values = { 1.0, 2.0, 3.0 };
            for (int i = 0; i < values.Length; i++)
            {
                await SeedHoleRunAsync(
                    archiveBelow,
                    clockBelow,
                    "QA · V1",
                    "SN-CPK",
                    "C1",
                    Today.AddSeconds(i),
                    new[] { ArchiveFixture.PassHole("A/01", values[i], values[i]) },
                    "below-" + i);
            }

            var vmBelow = CreateViewModel(new ProductionStatisticsService(rootBelow));
            try
            {
                vmBelow.WindowText = "3";
                await WaitTaskAsync(vmBelow.ComputeAsync());
                Assert.AreEqual(2, vmBelow.CapabilityRows.Count);
                foreach (StatisticsRowViewModel row in vmBelow.CapabilityRows)
                {
                    Assert.AreEqual("2.0000", row.GetCell(5));
                    Assert.AreEqual("1.0000", row.GetCell(6));
                    Assert.AreEqual("0.3333", row.GetCell(7));
                    Assert.AreEqual("低于", row.GetCell(8));
                }

                Assert.AreEqual(StatusSeverity.Ng, vmBelow.CpkCard.BadgeSeverity);
                Assert.AreEqual("低于", vmBelow.CpkCard.Value);
                StringAssert.Contains(vmBelow.CpkCard.Subtitle, "低于 2");
            }
            finally
            {
                vmBelow.Dispose();
            }

            // b) 零方差 → Cpk "—" 且参考为 "零方差"（中性）。
            string rootZero = Path.Combine(_testRoot, "cpk-zero");
            var clockZero = NewClock();
            var archiveZero = ArchiveFixture.NewService(rootZero, clockZero);
            for (int i = 0; i < 3; i++)
            {
                await SeedHoleRunAsync(
                    archiveZero,
                    clockZero,
                    "QA · V1",
                    "SN-ZERO",
                    "C1",
                    Today.AddSeconds(i),
                    new[] { ArchiveFixture.PassHole("A/01", 1.0, 1.0) },
                    "zero-" + i);
            }

            var vmZero = CreateViewModel(new ProductionStatisticsService(rootZero));
            try
            {
                vmZero.WindowText = "3";
                await WaitTaskAsync(vmZero.ComputeAsync());
                Assert.AreEqual(2, vmZero.CapabilityRows.Count);
                foreach (StatisticsRowViewModel row in vmZero.CapabilityRows)
                {
                    Assert.AreEqual("—", row.GetCell(7));
                    Assert.AreEqual("零方差", row.GetCell(8));
                }

                Assert.AreEqual(StatusSeverity.Neutral, vmZero.CpkCard.BadgeSeverity);
                Assert.AreEqual("零方差", vmZero.CpkCard.Value);
                StringAssert.Contains(vmZero.CpkCard.Subtitle, "零方差 2");
            }
            finally
            {
                vmZero.Dispose();
            }

            // c) 样本不足：3 轮 < 窗口 5 → "样本不足"（警告）。
            string rootIns = Path.Combine(_testRoot, "cpk-insufficient");
            var clockIns = NewClock();
            var archiveIns = ArchiveFixture.NewService(rootIns, clockIns);
            for (int i = 0; i < 3; i++)
            {
                await SeedHoleRunAsync(
                    archiveIns,
                    clockIns,
                    "QA · V1",
                    "SN-INS",
                    "C1",
                    Today.AddSeconds(i),
                    new[] { ArchiveFixture.PassHole("A/01", values[i], values[i]) },
                    "ins-" + i);
            }

            var vmIns = CreateViewModel(new ProductionStatisticsService(rootIns));
            try
            {
                vmIns.WindowText = "5";
                await WaitTaskAsync(vmIns.ComputeAsync());
                Assert.AreEqual(2, vmIns.CapabilityRows.Count);
                foreach (StatisticsRowViewModel row in vmIns.CapabilityRows)
                {
                    Assert.AreEqual("3", row.GetCell(3));
                    Assert.AreEqual("3", row.GetCell(4));
                    Assert.AreEqual("样本不足", row.GetCell(8));
                }

                Assert.AreEqual(StatusSeverity.Warning, vmIns.CpkCard.BadgeSeverity);
                Assert.AreEqual("样本不足", vmIns.CpkCard.Value);
                StringAssert.Contains(vmIns.CpkCard.Subtitle, "样本不足 2");
            }
            finally
            {
                vmIns.Dispose();
            }
        }

        [TestMethod]
        public async Task Compute_NgMainCause_ShowsTopDefectWithCountAndShare()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = NewClock();
            var archive = ArchiveFixture.NewService(root, clock);
            var holes = new TraceHoleRecord[4][];
            holes[0] = new[] { new TraceHoleRecord { Key = "A/01", Target = "银色", Before = "OFFSET", After = "OK", Pass = false, Pre = 2.0, Post = 0.5 } };
            holes[1] = new[] { new TraceHoleRecord { Key = "A/01", Target = "银色", Before = "OFFSET", After = "OK", Pass = false, Pre = 2.0, Post = 0.5 } };
            holes[2] = new[] { new TraceHoleRecord { Key = "A/01", Target = "银色", Before = "OK", After = "OFFSET", Pass = false, Pre = 0.5, Post = 2.5 } };
            holes[3] = new[] { ArchiveFixture.PassHole("A/01", 1.0, 1.0) };
            for (int i = 0; i < holes.Length; i++)
            {
                await SeedHoleRunAsync(archive, clock, "QA · V1", "SN-NG-" + i, "C1", Today.AddSeconds(i), holes[i], "ng-" + i);
            }

            var vm = CreateViewModel(new ProductionStatisticsService(root));
            try
            {
                vm.WindowText = "4";
                await WaitTaskAsync(vm.ComputeAsync());

                Assert.AreEqual("锁前 · 偏心 (OFFSET)", vm.NgMainCauseCard.Value);
                StringAssert.Contains(vm.NgMainCauseCard.Subtitle, "A/01");
                StringAssert.Contains(vm.NgMainCauseCard.Subtitle, "2");
                StringAssert.Contains(vm.NgMainCauseCard.Subtitle, "66.7%");
                Assert.AreEqual(2, vm.DefectRows.Count, "缺陷分类表应含锁前与锁后两条 OFFSET 记录。");
                Assert.AreEqual("OFFSET", vm.DefectRows[0].GetCell(4));
                Assert.AreEqual("2", vm.DefectRows[0].GetCell(5));
                Assert.AreEqual("25.000%", vm.YieldCard.Value);
                Assert.AreEqual(StatusSeverity.Ng, vm.YieldCard.BadgeSeverity);
                StringAssert.Contains(vm.YieldCard.BadgeText, "低于");
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task FilterChange_MarksDirtyAndDisablesExport_RecomputeRestores()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = NewClock();
            var archive = ArchiveFixture.NewService(root, clock);
            for (int i = 0; i < 2; i++)
            {
                await SeedHoleRunAsync(
                    archive,
                    clock,
                    "QA · V1",
                    "SN-DIRTY-" + i,
                    "C1",
                    Today.AddSeconds(i),
                    new[] { ArchiveFixture.PassHole("A/01") },
                    "dirty-" + i);
            }

            var vm = CreateViewModel(new ProductionStatisticsService(root));
            try
            {
                vm.WindowText = "2";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.IsFalse(vm.IsFilterDirty);
                Assert.IsTrue(vm.CanExportZip);
                Assert.IsTrue(vm.ExportZipCommand.CanExecute(null));

                vm.Keyword = "SN-DIRTY-0";
                Assert.IsTrue(vm.IsFilterDirty, "关键字变化应立即置脏。");
                Assert.IsFalse(vm.CanExportZip);
                Assert.IsFalse(vm.ExportZipCommand.CanExecute(null));
                StringAssert.Contains(vm.StatusMessage, "重新统计");

                await WaitTaskAsync(vm.ComputeAsync());
                Assert.IsFalse(vm.IsFilterDirty);
                Assert.IsTrue(vm.CanExportZip);
                Assert.AreEqual(1, vm.LastReport.Records.Count);

                vm.WindowText = "10";
                Assert.IsTrue(vm.IsFilterDirty);
                Assert.IsFalse(vm.ExportZipCommand.CanExecute(null));
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.IsFalse(vm.IsFilterDirty);

                vm.LowerSpecLimitText = "0.10";
                Assert.IsTrue(vm.IsFilterDirty);
                Assert.IsFalse(vm.CanExportZip);
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.IsFalse(vm.IsFilterDirty);

                vm.UpperSpecLimitText = "4.00";
                Assert.IsTrue(vm.IsFilterDirty);
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.IsFalse(vm.IsFilterDirty);

                vm.SelectPresetCommand.Execute("Today");
                Assert.IsTrue(vm.IsFilterDirty, "快捷日期变化也应置脏。");
                Assert.AreEqual(StatisticsDatePreset.Today, vm.SelectedPreset);
                Assert.IsFalse(vm.CanExportZip);

                vm.UntilDate = Today.AddDays(-1);
                Assert.AreEqual(StatisticsDatePreset.Custom, vm.SelectedPreset);
                Assert.IsTrue(vm.IsFilterDirty);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task Compute_InvalidInputs_ReportValidationErrorsWithoutCallingService()
        {
            string root = Path.Combine(_testRoot, "trace");
            var counting = new CountingStatisticsService(new ProductionStatisticsService(root));
            var vm = CreateViewModel(counting);
            try
            {
                vm.WindowText = "1";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.AreEqual(0, counting.ComputeCalls);
                Assert.IsFalse(vm.IsBusy);
                StringAssert.Contains(vm.StatusMessage, "窗口");

                vm.WindowText = "abc";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.AreEqual(0, counting.ComputeCalls);
                StringAssert.Contains(vm.StatusMessage, "窗口");

                vm.WindowText = "100001";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.AreEqual(0, counting.ComputeCalls);

                vm.WindowText = "500";
                vm.LowerSpecLimitText = "-1";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.AreEqual(0, counting.ComputeCalls);
                StringAssert.Contains(vm.StatusMessage, "规格");

                vm.LowerSpecLimitText = "0.00";
                vm.UpperSpecLimitText = "0.00";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.AreEqual(0, counting.ComputeCalls);
                StringAssert.Contains(vm.StatusMessage, "规格");

                vm.UpperSpecLimitText = "3.00";
                vm.FromDate = Today;
                vm.UntilDate = Today.AddDays(-1);
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.AreEqual(0, counting.ComputeCalls);
                StringAssert.Contains(vm.StatusMessage, "日期");

                vm.FromDate = Today;
                vm.UntilDate = Today;
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.AreEqual(1, counting.ComputeCalls, "合法输入应调用统计服务。");
                Assert.IsFalse(vm.IsBusy);
                Assert.IsFalse(vm.HasResult);
                Assert.IsFalse(vm.ExportZipCommand.CanExecute(null));
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task ExportZip_WritesNineEntriesWithFormulaGuard_RefusesOverwriteAndDirty()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = NewClock();
            var archive = ArchiveFixture.NewService(root, clock);
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "=1+1",
                "=QA,001",
                "@cmd",
                Today.AddHours(9),
                new[] { ArchiveFixture.PassHole("=A1", 0.5, 0.8) },
                false,
                null,
                "run-export");

            var counting = new CountingStatisticsService(new ProductionStatisticsService(root));
            var adapter = new FakeExportDialogAdapter();
            var vm = CreateViewModel(counting, adapter);
            try
            {
                vm.WindowText = "2";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.IsTrue(vm.ExportZipCommand.CanExecute(null));

                string exportDir = Path.Combine(_testRoot, "out");
                string zipPath = Path.Combine(exportDir, "report.zip");
                adapter.NextPath = zipPath;
                await WaitTaskAsync(vm.ExportZipCommand.ExecuteAsync(null));

                Assert.AreEqual(1, adapter.Calls);
                StringAssert.Contains(adapter.LastSuggested, ".zip");
                Assert.AreEqual(1, counting.ExportCalls);
                Assert.IsTrue(File.Exists(zipPath), "应生成目标 ZIP。");
                Assert.AreEqual(zipPath, vm.LastExportPath);
                StringAssert.Contains(vm.StatusMessage, "导出完成");
                Assert.IsFalse(vm.IsExporting);
                Assert.IsFalse(vm.IsBusy);
                Assert.AreEqual(0, Directory.GetFiles(exportDir, "*.tmp").Length);

                using (var zip = new ZipInspector(zipPath))
                {
                    Assert.AreEqual(9, zip.EntryNames().Count);
                    StringAssert.Contains(zip.ReadText("逐孔明细.csv"), "\"'=QA,001\"");
                    StringAssert.Contains(zip.ReadText("逐孔明细.csv"), "\"'=A1\"");
                    StringAssert.Contains(zip.ReadText("整件明细.csv"), "\"'@cmd\"");
                    StringAssert.Contains(zip.ReadText("产品良率.csv"), "\"'=1+1\"");
                    StringAssert.Contains(zip.ReadText("统计口径.txt"), "归档轮次 1");
                }

                // 既有文件拒绝覆盖且不调用导出服务。
                string existingPath = Path.Combine(exportDir, "existing.zip");
                File.WriteAllText(existingPath, "SENTINEL", new UTF8Encoding(false));
                adapter.NextPath = existingPath;
                await WaitTaskAsync(vm.ExportZipCommand.ExecuteAsync(null));
                Assert.AreEqual(2, adapter.Calls);
                Assert.AreEqual(1, counting.ExportCalls, "目标已存在时不得触达导出服务。");
                Assert.AreEqual("SENTINEL", File.ReadAllText(existingPath, Encoding.UTF8));
                StringAssert.Contains(vm.StatusMessage, "已存在");
                Assert.AreEqual(0, Directory.GetFiles(exportDir, "*.tmp").Length);
                Assert.IsFalse(vm.IsBusy);

                // 保存对话框取消：不改状态、不调用服务。
                adapter.NextPath = null;
                await WaitTaskAsync(vm.ExportZipCommand.ExecuteAsync(null));
                Assert.AreEqual(1, counting.ExportCalls);
                StringAssert.Contains(vm.StatusMessage, "取消");
                Assert.IsFalse(vm.IsExporting);

                // 筛选变脏后命令禁用，直接调用也不得导出。
                vm.Keyword = "=QA";
                Assert.IsFalse(vm.ExportZipCommand.CanExecute(null));
                int adapterCallsBefore = adapter.Calls;
                await WaitTaskAsync(vm.ExportZipAsync());
                Assert.AreEqual(adapterCallsBefore, adapter.Calls);
                Assert.AreEqual(1, counting.ExportCalls);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task Compute_EmptyResult_ClearsSixTablesResetsTabZero_DisablesExport_ThenRecovers()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = NewClock();
            var archive = ArchiveFixture.NewService(root, clock);
            await SeedHoleRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-RECOVER",
                "C1",
                Today.AddHours(8),
                new[] { ArchiveFixture.PassHole("A/01") },
                "run-recover");

            var counting = new CountingStatisticsService(new ProductionStatisticsService(root));
            var adapter = new FakeExportDialogAdapter { NextPath = Path.Combine(_testRoot, "should-not-export.zip") };
            var vm = CreateViewModel(counting, adapter);
            try
            {
                vm.Keyword = "SN-RECOVER";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.IsTrue(vm.HasResult);
                Assert.IsTrue(vm.ProductRows.Count == 1);
                Assert.IsTrue(vm.HoleRows.Count == 1);
                Assert.IsTrue(vm.CapabilityRows.Count == 2);
                Assert.IsTrue(vm.BatchRows.Count == 1);
                Assert.IsTrue(vm.BatchCapabilityRows.Count == 2);
                vm.SelectedTabIndex = 3;

                vm.Keyword = "NO-SUCH-RECORD";
                await WaitTaskAsync(vm.ComputeAsync());

                Assert.IsNotNull(vm.LastReport);
                Assert.AreEqual(0, vm.LastReport.Records.Count);
                Assert.AreEqual(0, vm.ProductRows.Count);
                Assert.AreEqual(0, vm.DefectRows.Count);
                Assert.AreEqual(0, vm.HoleRows.Count);
                Assert.AreEqual(0, vm.BatchRows.Count);
                Assert.AreEqual(0, vm.CapabilityRows.Count);
                Assert.AreEqual(0, vm.BatchCapabilityRows.Count);
                Assert.AreEqual(0, vm.SelectedTabIndex, "空结果必须重置回 Tab 0。");
                Assert.IsFalse(vm.HasResult);
                Assert.IsFalse(vm.CanExportZip);
                Assert.IsFalse(vm.ExportZipCommand.CanExecute(null));
                Assert.IsFalse(vm.IsFilterDirty);
                Assert.AreEqual("0", vm.TotalRunsCard.Value);
                Assert.AreEqual("—", vm.YieldCard.Value);
                Assert.AreEqual("无缺陷", vm.NgMainCauseCard.Value);

                int adapterBefore = adapter.Calls;
                await WaitTaskAsync(vm.ExportZipAsync());
                Assert.AreEqual(adapterBefore, adapter.Calls, "空结果不得弹出导出对话框。");
                Assert.AreEqual(0, counting.ExportCalls);
                Assert.IsFalse(File.Exists(adapter.NextPath));

                vm.Keyword = "SN-RECOVER";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.IsTrue(vm.HasResult);
                Assert.AreEqual(1, vm.ProductRows.Count);
                Assert.AreEqual(1, vm.HoleRows.Count);
                Assert.AreEqual(2, vm.CapabilityRows.Count);
                Assert.AreEqual(1, vm.BatchRows.Count);
                Assert.AreEqual(2, vm.BatchCapabilityRows.Count);
                Assert.IsTrue(vm.CanExportZip);
                Assert.IsTrue(vm.ExportZipCommand.CanExecute(null));
                Assert.AreEqual(0, vm.SelectedTabIndex);
                Assert.AreEqual("1", vm.TotalRunsCard.Value);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task ExportZip_CancelMidway_LeavesNoZipAndNoTmp()
        {
            string root = Path.Combine(_testRoot, "trace");
            var clock = NewClock();
            var archive = ArchiveFixture.NewService(root, clock);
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

            await SeedHoleRunAsync(archive, clock, "P", "SN-BIG", "C1", Today.AddHours(9), holes, "run-big");

            string exportDir = Path.Combine(_testRoot, "cancel-export");
            Directory.CreateDirectory(exportDir);
            string zipPath = Path.Combine(exportDir, "canceled.zip");
            var adapter = new FakeExportDialogAdapter { NextPath = zipPath };
            var vm = CreateViewModel(new ProductionStatisticsService(root), adapter);
            try
            {
                vm.WindowText = "500";
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.AreEqual(2000, vm.LastReport.Points);

                Task exportTask = vm.ExportZipAsync();
                bool sawTmp = SpinWait.SpinUntil(() => Directory.GetFiles(exportDir, "*.tmp").Length > 0, 15000);
                Assert.IsTrue(sawTmp, "导出开始后应出现 .tmp 临时文件。");
                vm.CancelCommand.Execute(null);
                await WaitTaskAsync(exportTask, 30000);

                Assert.IsFalse(File.Exists(zipPath), "取消后不得生成目标 ZIP。");
                Assert.AreEqual(0, Directory.GetFiles(exportDir, "*.tmp").Length, "取消后不得残留 .tmp。");
                Assert.AreEqual(0, Directory.GetFiles(exportDir).Length);
                Assert.IsFalse(vm.IsExporting);
                Assert.IsFalse(vm.IsBusy);
                Assert.IsFalse(vm.CanCancel);
                StringAssert.Contains(vm.StatusMessage, "取消");
                Assert.IsNull(vm.LastExportPath);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public void StatisticsView_Sta_RendersKpiCardsSixVirtualizedTabsAndExportEnablement()
        {
            string root = Path.Combine(_testRoot, "trace-sta");
            var clock = NewClock();
            var archive = ArchiveFixture.NewService(root, clock);
            for (int i = 0; i < 5; i++)
            {
                ArchiveFixture.SeedRunAsync(
                    archive,
                    clock,
                    "QA · V1",
                    "SN-STA-" + i,
                    "C1",
                    Today.AddSeconds(i),
                    new[] { ArchiveFixture.PassHole("A/01", 1.5 + i * 0.01, 1.5 + i * 0.01, ArchiveFixture.SilverLimits()) },
                    false,
                    null,
                    "sta-" + i).GetAwaiter().GetResult();
            }

            var vm = CreateViewModel(new ProductionStatisticsService(root));
            StatisticsView view = null;
            Window window = null;
            StaSubPageRunner.Run(() =>
            {
                try
                {
                    vm.WindowText = "5";
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                    Task compute = vm.ComputeAsync();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(dispatcher, () => compute.IsCompleted, 30000), "统计计算超时。");
                    compute.GetAwaiter().GetResult();
                    Assert.IsTrue(vm.HasResult);

                    view = new StatisticsView { DataContext = vm };
                    window = StaSubPageRunner.CreateThemedHostWindow(view, 1400, 900);
                    window.Show();
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);
                    view.UpdateLayout();
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);

                    TabControl tabs = view.FindName("SheetTabs") as TabControl;
                    Assert.IsNotNull(tabs, "缺少 SheetTabs。");
                    Assert.AreEqual(6, tabs.Items.Count);
                    Assert.AreEqual(0, tabs.SelectedIndex);

                    string[] gridNames =
                    {
                        "ProductsGrid", "DefectsGrid", "HolesGrid", "BatchesGrid", "CapabilityGrid", "BatchCapabilityGrid"
                    };
                    foreach (string name in gridNames)
                    {
                        DataGrid grid = view.FindName(name) as DataGrid;
                        Assert.IsNotNull(grid, "缺少 " + name + "。");
                        Assert.IsTrue(grid.EnableRowVirtualization, name + " 未开启行虚拟化。");
                        Assert.AreEqual(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(grid), name + " 未启用回收虚拟化。");
                    }

                    DataGrid productsGrid = view.FindName("ProductsGrid") as DataGrid;
                    DataGrid capabilityGrid = view.FindName("CapabilityGrid") as DataGrid;
                    Assert.AreEqual(1, productsGrid.Items.Count);
                    Assert.AreEqual(2, capabilityGrid.Items.Count);

                    TextBlock totalValue = view.FindName("TotalRunsValueText") as TextBlock;
                    TextBlock yieldValue = view.FindName("YieldValueText") as TextBlock;
                    TextBlock ngValue = view.FindName("NgCauseValueText") as TextBlock;
                    TextBlock cpkValue = view.FindName("CpkValueText") as TextBlock;
                    Assert.IsNotNull(totalValue);
                    Assert.IsNotNull(yieldValue);
                    Assert.IsNotNull(ngValue);
                    Assert.IsNotNull(cpkValue);
                    Assert.AreEqual("5", totalValue.Text);
                    Assert.AreEqual("100.000%", yieldValue.Text);
                    StringAssert.Contains(ngValue.Text, "无缺陷");
                    Assert.AreEqual("达到", cpkValue.Text);

                    Button exportButton = view.FindName("ExportZipButton") as Button;
                    Assert.IsNotNull(exportButton, "缺少 ExportZipButton。");
                    Assert.IsTrue(exportButton.IsEnabled, "统计完成且未变脏时导出按钮应可用。");

                    vm.Keyword = "changed";
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);
                    Assert.IsFalse(exportButton.IsEnabled, "筛选变化后导出按钮必须立即禁用。");
                }
                finally
                {
                    if (window != null)
                    {
                        window.Close();
                    }

                    if (view != null)
                    {
                        view.Dispose();
                    }

                    vm.Dispose();
                }
            });
        }

        [TestMethod]
        public async Task FilterChangedWhileComputeInFlight_KeepsDirtyAndExportDisabled()
        {
            string root = Path.Combine(_testRoot, "trace-gated");
            var clock = NewClock();
            var archive = ArchiveFixture.NewService(root, clock);
            for (int i = 0; i < 2; i++)
            {
                await SeedHoleRunAsync(
                    archive,
                    clock,
                    "QA · V1",
                    "SN-GATE-" + i,
                    "C1",
                    Today.AddSeconds(i),
                    new[] { ArchiveFixture.PassHole("A/01") },
                    "gate-" + i);
            }

            var gated = new GatedStatisticsService(new ProductionStatisticsService(root));
            var adapter = new FakeExportDialogAdapter { NextPath = Path.Combine(_testRoot, "gated.zip") };
            var vm = CreateViewModel(gated, adapter);
            try
            {
                vm.WindowText = "2";
                Task compute = vm.ComputeAsync();
                Assert.IsTrue(await Task.WhenAny(gated.Entered, Task.Delay(5000)) == gated.Entered, "统计未进入服务调用。");
                await gated.Entered;

                // 统计在途期间修改筛选：版本递增并置脏。
                vm.Keyword = "SN-GATE-0";
                Assert.IsTrue(vm.IsFilterDirty);
                gated.Release();
                await WaitTaskAsync(compute, 30000);

                Assert.IsNotNull(vm.LastReport, "旧条件统计结果仍应落表展示。");
                Assert.AreEqual(2, vm.LastReport.Records.Count);
                Assert.IsTrue(vm.IsFilterDirty, "在途修改筛选后统计完成不得清除脏态。");
                Assert.IsFalse(vm.CanExportZip);
                Assert.IsFalse(vm.ExportZipCommand.CanExecute(null));
                StringAssert.Contains(vm.StatusMessage, "重新统计");

                gated.PassThrough = true;
                await WaitTaskAsync(vm.ComputeAsync());
                Assert.IsFalse(vm.IsFilterDirty, "按当前条件重新统计后应清除脏态。");
                Assert.IsTrue(vm.CanExportZip);
                Assert.IsTrue(vm.ExportZipCommand.CanExecute(null));
                Assert.AreEqual(1, vm.LastReport.Records.Count);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public void StatisticsView_UnloadedByTabSwitch_StillDisposesOnHostWindowClose()
        {
            string root = Path.Combine(_testRoot, "trace-tab");
            var vm = CreateViewModel(new ProductionStatisticsService(root));
            StatisticsView view = null;
            Window window = null;
            bool unloaded = false;
            StaSubPageRunner.Run(() =>
            {
                try
                {
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                    view = new StatisticsView { DataContext = vm };
                    var tabs = new TabControl();
                    tabs.Items.Add(new TabItem { Header = "历史追溯", Content = new Border() });
                    tabs.Items.Add(new TabItem { Header = "生产统计", Content = view });
                    tabs.SelectedIndex = 1;
                    window = StaSubPageRunner.CreateThemedHostWindow(tabs, 1200, 800);
                    view.Unloaded += (sender, e) => unloaded = true;
                    window.Show();
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);
                    Assert.IsFalse(view.IsDisposed);

                    tabs.SelectedIndex = 0;
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);
                    Assert.IsTrue(unloaded, "切页签应触发视图 Unloaded。");
                    Assert.IsFalse(view.IsDisposed, "仅切页签不应立即销毁页面。");
                    Assert.IsFalse(vm.IsDisposed);

                    window.Close();
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);

                    Assert.IsTrue(view.IsDisposed, "切页签后关闭宿主窗口仍必须释放视图与 ViewModel。");
                    Assert.IsTrue(vm.IsDisposed, "宿主窗口关闭后 StatisticsViewModel 必须被释放。");
                }
                finally
                {
                    if (window != null && window.IsVisible)
                    {
                        window.Close();
                    }

                    if (view != null)
                    {
                        view.Dispose();
                    }

                    vm.Dispose();
                }
            });
        }
    }
}
