using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Halcon;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Wpf.ViewModels.History;
using Veyora.Station6418.Wpf.Views.History;
using Veyora.Tests.Wpf.Canvas;
using Veyora.Wpf.Common.Canvas;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;

namespace Veyora.Tests.Station6418.SubPages
{
    /// <summary>
    /// 历史追溯页回归测试：快捷日期、分页倒序、关键字大小写不敏感与 SQL 注入免疫、
    /// SQLite 独占锁期间取消查询、80ms 防抖与代次防陈旧、跳过阶段清空画布、
    /// 原图 PNG / 标注 JPG 切换、四项限值映射与 STA 真实渲染。
    /// </summary>
    [TestClass]
    public sealed class HistoryViewModelAndViewTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 30, 12, 0, 0);
        private static readonly DateTime Today = Now.Date;
        private static string _classRoot;
        private string _testRoot;

        private sealed class FakeShellAdapter : IHistoryShellAdapter
        {
            public int Calls;
            public string LastRoot;
            public OperationResult NextResult = OperationResult.Ok();

            public OperationResult OpenArchiveDirectory(string archiveRoot)
            {
                Calls++;
                LastRoot = archiveRoot;
                return NextResult;
            }
        }

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            _classRoot = SubPagesPaths.CreateClassRoot("history");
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

        private HistoryViewModel CreateViewModel(
            ITraceArchiveService archive,
            string root,
            IHistoryImageLoader loader = null,
            IHistoryShellAdapter shell = null,
            int pageSize = 50,
            int debounceMs = 80)
        {
            return new HistoryViewModel(
                archive,
                shell ?? new FakeShellAdapter(),
                loader ?? new RecordingImageLoader(),
                root,
                () => Now,
                pageSize,
                debounceMs);
        }

        private static async Task WaitTaskAsync(Task task, int timeoutMs = 8000)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.AreSame(task, completed, "等待异步任务超时（" + timeoutMs + " ms）");
            await task;
        }

        [TestMethod]
        public void Preset_DefaultsToLast7Days_AndManualDateChangeSwitchesToCustom()
        {
            var clock = new FixedClock();
            var root = Path.Combine(_testRoot, "trace");
            var vm = CreateViewModel(ArchiveFixture.NewService(root, clock), root);
            try
            {
                Assert.AreEqual(HistoryDatePreset.Last7Days, vm.SelectedPreset);
                Assert.IsTrue(vm.IsPresetLast7Days);
                Assert.AreEqual(Today.AddDays(-6), vm.FromDate);
                Assert.AreEqual(Today, vm.UntilDate);

                vm.SelectPresetCommand.Execute("Today");
                Assert.AreEqual(HistoryDatePreset.Today, vm.SelectedPreset);
                Assert.IsTrue(vm.IsPresetToday);
                Assert.AreEqual(Today, vm.FromDate);
                Assert.AreEqual(Today, vm.UntilDate);

                vm.SelectPresetCommand.Execute("Last30Days");
                Assert.AreEqual(HistoryDatePreset.Last30Days, vm.SelectedPreset);
                Assert.IsTrue(vm.IsPresetLast30Days);
                Assert.AreEqual(Today.AddDays(-29), vm.FromDate);
                Assert.AreEqual(Today, vm.UntilDate);

                vm.FromDate = Today.AddDays(-2);
                Assert.AreEqual(HistoryDatePreset.Custom, vm.SelectedPreset);
                Assert.IsTrue(vm.IsPresetCustom);
                Assert.AreEqual(Today.AddDays(-2), vm.FromDate);
                Assert.AreEqual(Today, vm.UntilDate);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task Search_PagesDescending_AndNavigatesPreviousNext()
        {
            var root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            await ArchiveFixture.SeedRunAsync(archive, clock, "QA · V1", "R1", "C1", Today.AddHours(8), new[] { ArchiveFixture.PassHole("A/01") }, false, null, "run-1");
            await ArchiveFixture.SeedRunAsync(archive, clock, "QA · V1", "R2", "C2", Today.AddHours(9), new[] { ArchiveFixture.PassHole("A/01") }, false, null, "run-2");
            await ArchiveFixture.SeedRunAsync(archive, clock, "QA · V1", "R3", "C3", Today.AddHours(10), new[] { ArchiveFixture.PassHole("A/01") }, false, null, "run-3");

            var vm = CreateViewModel(archive, root, null, null, 2);
            try
            {
                await WaitTaskAsync(vm.SearchAsync());

                Assert.AreEqual(2, vm.Runs.Count);
                Assert.AreEqual("R3", vm.Runs[0].Serial, "应按检测时间倒序。");
                Assert.AreEqual("R2", vm.Runs[1].Serial);
                Assert.AreEqual(0, vm.PageIndex);
                StringAssert.Contains(vm.PageText, "1");
                Assert.IsFalse(vm.CanGoPrevious);
                Assert.IsTrue(vm.CanGoNext);

                await WaitTaskAsync(vm.NextPageCommand.ExecuteAsync(null));
                Assert.AreEqual(1, vm.PageIndex);
                Assert.AreEqual(1, vm.Runs.Count);
                Assert.AreEqual("R1", vm.Runs[0].Serial);
                Assert.IsTrue(vm.CanGoPrevious);
                Assert.IsFalse(vm.CanGoNext);
                StringAssert.Contains(vm.PageText, "2");

                await WaitTaskAsync(vm.PreviousPageCommand.ExecuteAsync(null));
                Assert.AreEqual(0, vm.PageIndex);
                Assert.AreEqual(2, vm.Runs.Count);
                Assert.AreEqual("R3", vm.Runs[0].Serial);

                // 筛选条件变化：页码回到 0 且同步清空下一页标记，防止旧页可达状态残留。
                Assert.IsTrue(vm.CanGoNext);
                vm.Keyword = "R";
                Assert.AreEqual(0, vm.PageIndex);
                Assert.IsFalse(vm.CanGoNext, "筛选变化后应同步清除下一页可用标记。");
                Assert.IsFalse(vm.NextPageCommand.CanExecute(null));
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task Search_KeywordCaseInsensitive_AndSqlInjectionReturnsZeroAndClearsOldImages()
        {
            var root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-AbC-01",
                "CARR-A",
                Today.AddHours(8),
                new[] { ArchiveFixture.PassHole("A/01", 0.5, 0.8, ArchiveFixture.SilverLimits()) },
                true,
                null,
                "run-abc");
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "OTHER-9",
                "CARR-B",
                Today.AddHours(9),
                new[] { ArchiveFixture.PassHole("A/01") },
                false,
                null,
                "run-other");

            var loader = new RecordingImageLoader();
            var vm = CreateViewModel(archive, root, loader);
            try
            {
                await WaitTaskAsync(vm.SearchAsync());
                Assert.AreEqual(2, vm.Runs.Count);

                vm.Keyword = "abc";
                await WaitTaskAsync(vm.SearchAsync());
                Assert.AreEqual(1, vm.Runs.Count);
                Assert.AreEqual("SN-AbC-01", vm.Runs[0].Serial);

                // 先选中整件并加载双图，确保后续注入查询返回 0 行时必须清空旧图。
                vm.SelectedRun = vm.Runs[0];
                await WaitTaskAsync(vm.DetailLoadTask);
                await WaitTaskAsync(vm.ImageLoadTask);
                Assert.AreSame(vm.Runs[0], vm.SelectedRun);
                Assert.IsTrue(vm.HoleRows.Count >= 1);
                Assert.IsNotNull(vm.PreSnapshot);
                Assert.IsNotNull(vm.PostSnapshot);
                VisionFrameSnapshot oldPre = vm.PreSnapshot;
                VisionFrameSnapshot oldPost = vm.PostSnapshot;

                vm.Keyword = "' OR 1=1 --";
                await WaitTaskAsync(vm.SearchAsync());

                Assert.AreEqual(0, vm.Runs.Count, "SQL 注入关键字应参数化匹配到 0 行。");
                Assert.IsNull(vm.SelectedRun);
                Assert.AreEqual(0, vm.HoleRows.Count);
                Assert.AreEqual(0, vm.HoleMapItems.Count);
                Assert.IsNull(vm.PreSnapshot);
                Assert.IsNull(vm.PostSnapshot);
                Assert.ThrowsException<ObjectDisposedException>(() => { var unused = oldPre.Image; });
                Assert.ThrowsException<ObjectDisposedException>(() => { var unused = oldPost.Image; });
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task Search_CancelWhileSqliteExclusiveLock_InterruptsPromptly()
        {
            var root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-LOCK",
                "C1",
                Today.AddHours(8),
                new[] { ArchiveFixture.PassHole("A/01") },
                false,
                null,
                "run-lock");

            string dbPath = Path.Combine(root, "history.db");
            IntPtr lockDb = NativeSqliteLock.OpenExclusive(dbPath);
            var vm = CreateViewModel(archive, root);
            try
            {
                Task searchTask = vm.SearchAsync();
                Assert.IsTrue(vm.IsBusy, "查询启动后应立即进入忙碌态。");
                Assert.IsTrue(vm.CanCancel);
                Assert.IsTrue(vm.CancelCommand.CanExecute(null));

                var stopwatch = Stopwatch.StartNew();
                vm.CancelCommand.Execute(null);
                await WaitTaskAsync(searchTask, 5000);
                stopwatch.Stop();

                Assert.IsTrue(stopwatch.ElapsedMilliseconds < 4000, "取消应在忙等待上限内快速收敛，实际 " + stopwatch.ElapsedMilliseconds + " ms。");
                Assert.IsFalse(vm.IsBusy);
                Assert.IsFalse(vm.CanCancel);
                Assert.IsFalse(vm.CancelCommand.CanExecute(null));
                StringAssert.Contains(vm.StatusMessage, "取消");
                Assert.AreEqual(0, vm.Runs.Count);
            }
            finally
            {
                vm.Dispose();
                NativeSqliteLock.CloseLock(lockDb);
            }
        }

        [TestMethod]
        public async Task SelectRun_DebouncesAndLoadsOnlyLatestSelection()
        {
            var root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-A",
                "C1",
                Today.AddHours(8),
                new[] { ArchiveFixture.PassHole("A/01") },
                false,
                null,
                "run-a");
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-B",
                "C2",
                Today.AddHours(9),
                new[] { ArchiveFixture.PassHole("A/01"), ArchiveFixture.PassHole("B/02", 0.4, 0.6) },
                false,
                null,
                "run-b");

            var counting = new CountingArchiveService(archive);
            var vm = CreateViewModel(counting, root);
            try
            {
                await WaitTaskAsync(vm.SearchAsync());
                Assert.AreEqual(2, vm.Runs.Count);

                HistoryRunRowViewModel runA = vm.Runs.First(r => r.Serial == "SN-A");
                HistoryRunRowViewModel runB = vm.Runs.First(r => r.Serial == "SN-B");

                var stopwatch = Stopwatch.StartNew();
                vm.SelectedRun = runA;
                vm.SelectedRun = runB;
                await WaitTaskAsync(vm.DetailLoadTask);
                await WaitTaskAsync(vm.ImageLoadTask);
                stopwatch.Stop();

                Assert.AreEqual(1, counting.LoadDetailCalls, "80 ms 防抖内连续切换选中应只加载最后一次。");
                Assert.AreEqual("run-b", counting.LastLoadedId);
                Assert.IsTrue(stopwatch.ElapsedMilliseconds >= 50, "明细加载应经过 80 ms 防抖，实际 " + stopwatch.ElapsedMilliseconds + " ms。");
                Assert.AreEqual(2, vm.HoleRows.Count);
                Assert.AreEqual("A/01", vm.HoleRows[0].HoleKey);
                Assert.AreEqual("B/02", vm.HoleRows[1].HoleKey);
                Assert.AreEqual(2, vm.HoleMapItems.Count);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task SelectHole_LoadsJpgByDefault_ToggleOriginalSwitchesPng_DisposesOldSnapshots()
        {
            var root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-IMG",
                "C1",
                Today.AddHours(8),
                new[]
                {
                    ArchiveFixture.PassHole("A/01", 0.5, 0.8, ArchiveFixture.SilverLimits()),
                    ArchiveFixture.PassHole("A/02", 0.7, 1.1, ArchiveFixture.SilverLimits())
                },
                true,
                null,
                "run-img");

            var loader = new RecordingImageLoader();
            var vm = CreateViewModel(archive, root, loader);
            try
            {
                await WaitTaskAsync(vm.SearchAsync());
                vm.SelectedRun = vm.Runs[0];
                await WaitTaskAsync(vm.DetailLoadTask);
                await WaitTaskAsync(vm.ImageLoadTask);

                Assert.AreEqual(2, vm.HoleRows.Count);
                Assert.AreSame(vm.HoleRows[0], vm.SelectedHoleRow, "加载明细后应默认选中首孔。");
                Assert.AreEqual("A/01", vm.SelectedHoleKey);
                Assert.IsTrue(vm.HoleMapItems[0].IsSelected);
                Assert.IsFalse(vm.HoleMapItems[1].IsSelected);
                Assert.AreEqual(2, loader.CallCount);
                Assert.IsTrue(loader.RequestedPaths.All(p => p.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)), "默认应加载标注 JPG。");
                Assert.IsTrue(loader.RequestedPaths.Any(p => p.EndsWith("0001_OK_before.jpg", StringComparison.OrdinalIgnoreCase)));
                Assert.IsTrue(loader.RequestedPaths.Any(p => p.EndsWith("0001_OK_after.jpg", StringComparison.OrdinalIgnoreCase)));
                Assert.IsNotNull(vm.PreSnapshot);
                Assert.IsNotNull(vm.PostSnapshot);
                VisionFrameSnapshot firstPre = vm.PreSnapshot;
                VisionFrameSnapshot firstPost = vm.PostSnapshot;

                // 逐孔切换：加载第二孔双图并释放旧快照。
                vm.SelectHole(vm.HoleRows[1]);
                await WaitTaskAsync(vm.ImageLoadTask);
                Assert.AreEqual("A/02", vm.SelectedHoleRow.HoleKey);
                Assert.AreEqual("A/02", vm.SelectedHoleKey);
                Assert.IsTrue(vm.HoleMapItems[1].IsSelected);
                Assert.AreEqual(4, loader.CallCount);
                Assert.ThrowsException<ObjectDisposedException>(() => { var unused = firstPre.Image; });
                Assert.ThrowsException<ObjectDisposedException>(() => { var unused = firstPost.Image; });
                VisionFrameSnapshot secondPre = vm.PreSnapshot;
                VisionFrameSnapshot secondPost = vm.PostSnapshot;
                Assert.IsNotNull(secondPre);
                Assert.IsNotNull(secondPost);

                // 切换原图 PNG：重新加载 .png 并释放旧 JPG 快照。
                vm.ShowOriginalImage = true;
                await WaitTaskAsync(vm.ImageLoadTask);
                Assert.AreEqual(6, loader.CallCount);
                Assert.IsTrue(loader.RequestedPaths.Skip(4).All(p => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase)), "开启原图后应加载 PNG。");
                Assert.IsTrue(loader.RequestedPaths.Skip(4).Any(p => p.EndsWith("0002_OK_before.png", StringComparison.OrdinalIgnoreCase)));
                Assert.ThrowsException<ObjectDisposedException>(() => { var unused = secondPre.Image; });
                Assert.ThrowsException<ObjectDisposedException>(() => { var unused = secondPost.Image; });
                Assert.IsNotNull(vm.PreSnapshot);
                Assert.IsNotNull(vm.PostSnapshot);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task SelectHole_WhenStageSkipped_ClearsCanvasWithoutStaleImage()
        {
            var root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            var skipAfter = new TraceHoleRecord
            {
                Key = "A/02",
                Target = "银色",
                Before = "OK",
                After = "SKIP",
                Pass = false,
                Pre = 0.9,
                Post = 0.9,
                Mean = 120.0,
                Max = 200.0
            };
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-SKIP",
                "C1",
                Today.AddHours(8),
                new[] { ArchiveFixture.PassHole("A/01", 0.5, 0.8, ArchiveFixture.SilverLimits()), skipAfter },
                true,
                null,
                "run-skip");

            var loader = new RecordingImageLoader();
            var vm = CreateViewModel(archive, root, loader);
            try
            {
                await WaitTaskAsync(vm.SearchAsync());
                vm.SelectedRun = vm.Runs[0];
                await WaitTaskAsync(vm.DetailLoadTask);
                await WaitTaskAsync(vm.ImageLoadTask);

                Assert.IsNotNull(vm.PreSnapshot);
                Assert.IsNotNull(vm.PostSnapshot);
                VisionFrameSnapshot oldPost = vm.PostSnapshot;
                Assert.AreEqual(2, loader.CallCount);

                vm.SelectHole(vm.HoleRows[1]);
                await WaitTaskAsync(vm.ImageLoadTask);

                Assert.AreEqual("A/02", vm.SelectedHoleRow.HoleKey);
                Assert.IsNull(vm.PostSnapshot, "锁后跳过必须清空锁后画布，不得残留上一孔图像。");
                Assert.ThrowsException<ObjectDisposedException>(() => { var unused = oldPost.Image; });
                StringAssert.Contains(vm.PostPlaceholderText, "跳过");
                Assert.AreEqual(3, loader.CallCount, "跳过阶段不得发起图像加载。");
                Assert.IsTrue(loader.RequestedPaths[2].EndsWith("0002_NG_before.jpg", StringComparison.OrdinalIgnoreCase));
                Assert.IsNotNull(vm.PreSnapshot);
                StringAssert.Contains(vm.PostStageText, "SKIP");
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public async Task MetricLimits_MapAppliedLimits_AndMissingLimitsShowNull()
        {
            var root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            var silverHole = ArchiveFixture.PassHole("A/01", 0.8, 1.2, ArchiveFixture.SilverLimits());
            silverHole.Mean = 130.0;
            silverHole.Max = 210.0;
            var blackHole = ArchiveFixture.PassHole("A/02", 0.3, 0.6, ArchiveFixture.BlackLimits());
            blackHole.Target = "黑色";
            blackHole.Mean = 70.0;
            blackHole.Max = 190.0;
            var legacyHole = new TraceHoleRecord
            {
                Key = "A/03",
                Target = "银色",
                Before = "OK",
                After = "OK",
                Pass = true,
                Pre = 0.4,
                Post = 0.5,
                Mean = 111.0,
                Max = 222.0,
                AppliedLimits = null
            };
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-METRIC",
                "C1",
                Today.AddHours(8),
                new[] { silverHole, blackHole, legacyHole },
                false,
                null,
                "run-metric");

            var vm = CreateViewModel(archive, root);
            try
            {
                await WaitTaskAsync(vm.SearchAsync());
                vm.SelectedRun = vm.Runs[0];
                await WaitTaskAsync(vm.DetailLoadTask);

                // 银色孔：上限/下限语义与限值快照。
                Assert.AreEqual(0.8, vm.MetricPreActual);
                Assert.AreEqual(1.5, vm.MetricPreLimit);
                Assert.AreEqual(1.2, vm.MetricPostActual);
                Assert.AreEqual(3.0, vm.MetricPostLimit);
                Assert.AreEqual(130.0, vm.MetricMeanActual);
                Assert.AreEqual(120.0, vm.MetricMeanLimit);
                Assert.IsTrue(vm.MetricMeanIsInverted);
                StringAssert.Contains(vm.MetricMeanLabel, "银色");
                Assert.AreEqual(210.0, vm.MetricMaxActual);
                Assert.AreEqual(250.0, vm.MetricMaxLimit);

                // 黑色孔：亮度均值按上限约束。
                vm.SelectHole(vm.HoleRows[1]);
                Assert.AreEqual(70.0, vm.MetricMeanActual);
                Assert.AreEqual(80.0, vm.MetricMeanLimit);
                Assert.IsFalse(vm.MetricMeanIsInverted);
                StringAssert.Contains(vm.MetricMeanLabel, "黑色");
                Assert.AreEqual(1.0, vm.MetricPreLimit);
                Assert.AreEqual(2.0, vm.MetricPostLimit);

                // 旧数据缺少 AppliedLimits：限值一律 null（界面显示 "—"），绝不伪造 0。
                vm.SelectHole(vm.HoleRows[2]);
                Assert.AreEqual(0.4, vm.MetricPreActual);
                Assert.IsNull(vm.MetricPreLimit);
                Assert.IsNull(vm.MetricPostLimit);
                Assert.IsNull(vm.MetricMeanLimit);
                Assert.IsNull(vm.MetricMaxLimit);
                Assert.AreEqual(111.0, vm.MetricMeanActual);
                Assert.AreEqual(222.0, vm.MetricMaxActual);
                StringAssert.Contains(vm.MetricMeanLabel, "银色");
            }
            finally
            {
                vm.Dispose();
            }
        }

        [TestMethod]
        public void OpenArchiveDirectory_CallsAdapterOrReportsMissingDirectoryWithoutCrash()
        {
            string existing = Path.Combine(_testRoot, "archive-existing");
            Directory.CreateDirectory(existing);
            var shell = new FakeShellAdapter();
            var vm = CreateViewModel(ArchiveFixture.NewService(existing, new FixedClock()), existing, null, shell);
            try
            {
                vm.OpenArchiveDirectoryCommand.Execute(null);
                Assert.AreEqual(1, shell.Calls);
                Assert.AreEqual(existing, shell.LastRoot);
                StringAssert.Contains(vm.StatusMessage, "已打开");
            }
            finally
            {
                vm.Dispose();
            }

            string missing = Path.Combine(_testRoot, "archive-missing");
            var shellMissing = new FakeShellAdapter();
            var missingVm = CreateViewModel(ArchiveFixture.NewService(missing, new FixedClock()), missing, null, shellMissing);
            try
            {
                missingVm.OpenArchiveDirectoryCommand.Execute(null);
                Assert.AreEqual(0, shellMissing.Calls, "目录缺失时不得调用 Shell。");
                StringAssert.Contains(missingVm.StatusMessage, "不存在");
            }
            finally
            {
                missingVm.Dispose();
            }

            OperationResult direct = new SystemHistoryShellAdapter().OpenArchiveDirectory(missing);
            Assert.IsFalse(direct.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, direct.FailureKind);
        }

        [TestMethod]
        public async Task Dispose_ReleasesSnapshotsAndIgnoresSubsequentInput()
        {
            var root = Path.Combine(_testRoot, "trace");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            await ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-DISPOSE",
                "C1",
                Today.AddHours(8),
                new[] { ArchiveFixture.PassHole("A/01", 0.5, 0.8, ArchiveFixture.SilverLimits()) },
                true,
                null,
                "run-dispose");

            var vm = CreateViewModel(archive, root);
            await WaitTaskAsync(vm.SearchAsync());
            vm.SelectedRun = vm.Runs[0];
            await WaitTaskAsync(vm.DetailLoadTask);
            await WaitTaskAsync(vm.ImageLoadTask);
            VisionFrameSnapshot pre = vm.PreSnapshot;
            VisionFrameSnapshot post = vm.PostSnapshot;
            Assert.IsNotNull(pre);
            Assert.IsNotNull(post);

            vm.Dispose();

            Assert.IsNull(vm.PreSnapshot);
            Assert.IsNull(vm.PostSnapshot);
            Assert.ThrowsException<ObjectDisposedException>(() => { var unused = pre.Image; });
            Assert.ThrowsException<ObjectDisposedException>(() => { var unused = post.Image; });

            // 销毁后输入不得抛异常或重新启动后台任务。
            vm.SelectedRun = null;
            vm.Keyword = "after-dispose";
            await WaitTaskAsync(vm.SearchAsync());
            vm.Dispose();
        }

        [TestMethod]
        public void HistoryView_Sta_RendersHoleMapCanvasesMetricsAndVirtualizedGrids()
        {
            string root = Path.Combine(_testRoot, "trace-sta");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            var hole = ArchiveFixture.PassHole("A/01", 0.8, 1.2, ArchiveFixture.SilverLimits());
            hole.Mean = 130.0;
            hole.Max = 210.0;
            ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-STA",
                "C1",
                Today.AddHours(8),
                new[] { hole, ArchiveFixture.PassHole("B/02", 0.4, 0.5, ArchiveFixture.SilverLimits()) },
                true,
                null,
                "run-sta").GetAwaiter().GetResult();

            var loader = new RecordingImageLoader();
            var vm = CreateViewModel(archive, root, loader);
            HistoryView view = null;
            Window window = null;
            StaSubPageRunner.Run(() =>
            {
                try
                {
                    Task search = vm.SearchAsync();
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(dispatcher, () => search.IsCompleted, 15000), "查询超时。");
                    search.GetAwaiter().GetResult();
                    Assert.AreEqual(1, vm.Runs.Count);

                    view = new HistoryView { DataContext = vm };
                    window = StaSubPageRunner.CreateThemedHostWindow(view, 1280, 800);
                    window.Show();
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);

                    vm.SelectedRun = vm.Runs[0];
                    Assert.IsTrue(
                        WpfStaTestHelper.WaitUntil(
                            dispatcher,
                            () => vm.DetailLoadTask.IsCompleted
                                && vm.HoleRows.Count == 2
                                && vm.ImageLoadTask.IsCompleted
                                && vm.PreSnapshot != null
                                && vm.PostSnapshot != null,
                            15000),
                        "明细与图像加载超时。");
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);
                    view.UpdateLayout();
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);

                    DataGrid runGrid = view.FindName("RunGrid") as DataGrid;
                    Assert.IsNotNull(runGrid, "缺少 RunGrid。");
                    Assert.IsTrue(runGrid.EnableRowVirtualization);
                    Assert.AreEqual(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(runGrid));
                    Assert.AreEqual(1, runGrid.Items.Count);

                    DataGrid holeGrid = view.FindName("HoleGrid") as DataGrid;
                    Assert.IsNotNull(holeGrid, "缺少 HoleGrid。");
                    Assert.IsTrue(holeGrid.EnableRowVirtualization);
                    Assert.AreEqual(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(holeGrid));
                    Assert.AreEqual(2, holeGrid.Items.Count);

                    PartHoleMapControl map = view.FindName("HoleMap") as PartHoleMapControl;
                    Assert.IsNotNull(map, "缺少 HoleMap。");
                    Assert.IsNotNull(map.ItemsSource);
                    Assert.AreEqual(2, map.ItemsSource.Cast<HoleMapItem>().Count());

                    VisionCanvasControl preCanvas = view.FindName("PreCanvas") as VisionCanvasControl;
                    VisionCanvasControl postCanvas = view.FindName("PostCanvas") as VisionCanvasControl;
                    Assert.IsNotNull(preCanvas, "缺少 PreCanvas。");
                    Assert.IsNotNull(postCanvas, "缺少 PostCanvas。");
                    Assert.IsTrue(
                        WpfStaTestHelper.WaitUntil(dispatcher, () => preCanvas.HasFrame && postCanvas.HasFrame, 8000),
                        "双画布未渲染来自 ViewModel 的帧快照。");

                    MetricLimitBar preBar = view.FindName("MetricPreBar") as MetricLimitBar;
                    MetricLimitBar postBar = view.FindName("MetricPostBar") as MetricLimitBar;
                    MetricLimitBar meanBar = view.FindName("MetricMeanBar") as MetricLimitBar;
                    MetricLimitBar maxBar = view.FindName("MetricMaxBar") as MetricLimitBar;
                    Assert.IsNotNull(preBar);
                    Assert.IsNotNull(postBar);
                    Assert.IsNotNull(meanBar);
                    Assert.IsNotNull(maxBar);
                    Assert.AreEqual(0.8, preBar.ActualValue);
                    Assert.AreEqual(1.5, preBar.LimitValue);
                    Assert.AreEqual(1.2, postBar.ActualValue);
                    Assert.AreEqual(3.0, postBar.LimitValue);
                    Assert.AreEqual(130.0, meanBar.ActualValue);
                    Assert.AreEqual(120.0, meanBar.LimitValue);
                    Assert.AreEqual(210.0, maxBar.ActualValue);
                    Assert.AreEqual(250.0, maxBar.LimitValue);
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
        public void HistoryView_Sta_ClickingHoleMap_ReverseLinksSelectedHoleAndLoadsImages()
        {
            string root = Path.Combine(_testRoot, "trace-map");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-MAP",
                "C1",
                Today.AddHours(8),
                new[]
                {
                    ArchiveFixture.PassHole("A/01", 0.8, 1.2, ArchiveFixture.SilverLimits()),
                    ArchiveFixture.PassHole("B/02", 0.4, 0.5, ArchiveFixture.SilverLimits())
                },
                true,
                null,
                "run-map").GetAwaiter().GetResult();

            var loader = new RecordingImageLoader();
            var vm = CreateViewModel(archive, root, loader);
            HistoryView view = null;
            Window window = null;
            StaSubPageRunner.Run(() =>
            {
                try
                {
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                    Task search = vm.SearchAsync();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(dispatcher, () => search.IsCompleted, 15000), "查询超时。");
                    search.GetAwaiter().GetResult();

                    view = new HistoryView { DataContext = vm };
                    window = StaSubPageRunner.CreateThemedHostWindow(view, 1280, 800);
                    window.Show();
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);

                    vm.SelectedRun = vm.Runs[0];
                    Assert.IsTrue(
                        WpfStaTestHelper.WaitUntil(
                            dispatcher,
                            () => vm.DetailLoadTask.IsCompleted
                                && vm.HoleRows.Count == 2
                                && vm.ImageLoadTask.IsCompleted
                                && vm.PreSnapshot != null
                                && vm.PostSnapshot != null,
                            15000),
                        "明细与图像加载超时。");

                    PartHoleMapControl map = view.FindName("HoleMap") as PartHoleMapControl;
                    Assert.IsNotNull(map, "缺少 HoleMap。");
                    HoleMapItem second = map.ItemsSource.Cast<HoleMapItem>().ElementAt(1);
                    Assert.AreEqual("B/02", second.HoleKey);
                    int callsBefore = loader.CallCount;

                    // 模拟点击孔位图第二孔：走 HoleClicked + HoleClickedCommand 反向联动到明细区与双画布。
                    map.SelectHole(second, true);

                    Assert.IsTrue(
                        WpfStaTestHelper.WaitUntil(
                            dispatcher,
                            () => vm.SelectedHoleRow != null
                                && string.Equals(vm.SelectedHoleRow.HoleKey, "B/02", StringComparison.Ordinal)
                                && vm.ImageLoadTask.IsCompleted
                                && loader.CallCount >= callsBefore + 2,
                            10000),
                        "点击孔位图后应反向联动选中孔位并加载双图。");
                    Assert.AreEqual("B/02", vm.SelectedHoleKey);
                    Assert.AreEqual("B/02", map.SelectedHoleKey);
                    Assert.IsTrue(vm.HoleRows[1].IsSelected);
                    Assert.IsFalse(vm.HoleRows[0].IsSelected);
                    Assert.IsTrue(vm.HoleMapItems[1].IsSelected);
                    Assert.IsFalse(vm.HoleMapItems[0].IsSelected);
                    Assert.IsNotNull(vm.PreSnapshot);
                    Assert.IsNotNull(vm.PostSnapshot);
                    List<string> newPaths = loader.RequestedPaths.Skip(callsBefore).ToList();
                    Assert.IsTrue(newPaths.Any(p => p.EndsWith("0002_OK_before.jpg", StringComparison.OrdinalIgnoreCase)));
                    Assert.IsTrue(newPaths.Any(p => p.EndsWith("0002_OK_after.jpg", StringComparison.OrdinalIgnoreCase)));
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
        public void HistoryView_UnloadedByTabSwitch_StillDisposesOnHostWindowClose()
        {
            string root = Path.Combine(_testRoot, "trace-tab");
            var clock = new FixedClock();
            var archive = ArchiveFixture.NewService(root, clock);
            ArchiveFixture.SeedRunAsync(
                archive,
                clock,
                "QA · V1",
                "SN-TAB",
                "C1",
                Today.AddHours(8),
                new[] { ArchiveFixture.PassHole("A/01", 0.8, 1.2, ArchiveFixture.SilverLimits()) },
                true,
                null,
                "run-tab").GetAwaiter().GetResult();

            var vm = CreateViewModel(archive, root, new RecordingImageLoader());
            HistoryView view = null;
            Window window = null;
            bool unloaded = false;
            StaSubPageRunner.Run(() =>
            {
                try
                {
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                    Task search = vm.SearchAsync();
                    Assert.IsTrue(WpfStaTestHelper.WaitUntil(dispatcher, () => search.IsCompleted, 15000), "查询超时。");
                    search.GetAwaiter().GetResult();

                    view = new HistoryView { DataContext = vm };
                    var tabs = new TabControl();
                    tabs.Items.Add(new TabItem { Header = "历史追溯", Content = view });
                    tabs.Items.Add(new TabItem { Header = "生产统计", Content = new Border() });
                    window = StaSubPageRunner.CreateThemedHostWindow(tabs, 1100, 760);
                    view.Unloaded += (sender, e) => unloaded = true;
                    window.Show();
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);

                    vm.SelectedRun = vm.Runs[0];
                    Assert.IsTrue(
                        WpfStaTestHelper.WaitUntil(
                            dispatcher,
                            () => vm.DetailLoadTask.IsCompleted
                                && vm.HoleRows.Count >= 1
                                && vm.ImageLoadTask.IsCompleted
                                && vm.PreSnapshot != null
                                && vm.PostSnapshot != null,
                            15000),
                        "明细与图像加载超时。");
                    VisionFrameSnapshot pre = vm.PreSnapshot;
                    VisionFrameSnapshot post = vm.PostSnapshot;

                    tabs.SelectedIndex = 1;
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);
                    Assert.IsTrue(unloaded, "切页签应触发视图 Unloaded。");
                    Assert.IsFalse(view.IsDisposed, "仅切页签不应立即销毁页面。");

                    window.Close();
                    WpfStaTestHelper.PumpEventsOnce(dispatcher);

                    Assert.IsTrue(view.IsDisposed, "切页签后关闭宿主窗口仍必须释放画布与快照。");
                    Assert.IsNull(vm.PreSnapshot);
                    Assert.IsNull(vm.PostSnapshot);
                    Assert.ThrowsException<ObjectDisposedException>(() => { var unused = pre.Image; });
                    Assert.ThrowsException<ObjectDisposedException>(() => { var unused = post.Image; });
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

        [TestMethod]
        public async Task SelectHole_SkipStageWithStemOrUnsafeStem_NeverLoadsImage()
        {
            var summary = new TraceRunSummary
            {
                Id = "run-static",
                Started = "2026-12-30 08:00:00.000",
                Product = "QA · V1",
                Serial = "SN-STATIC",
                Carrier = "C1",
                Verdict = "NG",
                Failed = "A/01,B/02",
                Folder = "20261230/_QA/_SN-STATIC/080000000_run-static"
            };
            var record = new TraceRunRecord
            {
                Id = summary.Id,
                Started = summary.Started,
                Product = summary.Product,
                Serial = summary.Serial,
                Carrier = summary.Carrier,
                Verdict = summary.Verdict,
                Failed = summary.Failed,
                Folder = summary.Folder,
                Rows = new List<TraceHoleRecord>
                {
                    // 锁后状态为 SKIP 但残留 right stem：必须显式短路，不得拼路径加载陈旧图。
                    new TraceHoleRecord { Key = "A/01", Target = "银色", Before = "OK", After = "SKIP", Pass = false, Left = "0001_OK_before", Right = "0001_NG_after", Pre = 0.9, Post = 0.9, Mean = 120.0, Max = 200.0 },
                    // 含路径分隔符与 .. 的恶意 stem：必须校验拒绝，杜绝目录穿越。
                    new TraceHoleRecord { Key = "B/02", Target = "银色", Before = "OK", After = "OK", Pass = true, Left = "../escape", Right = "..\\escape2", Pre = 0.5, Post = 0.5, Mean = 120.0, Max = 200.0 }
                }
            };
            string root = Path.Combine(_testRoot, "static-root");
            Directory.CreateDirectory(root);
            var loader = new RecordingImageLoader();
            var vm = CreateViewModel(new StaticArchiveService(summary, record), root, loader);
            try
            {
                await WaitTaskAsync(vm.SearchAsync());
                vm.SelectedRun = vm.Runs[0];
                await WaitTaskAsync(vm.DetailLoadTask);
                await WaitTaskAsync(vm.ImageLoadTask);

                Assert.AreEqual(1, loader.CallCount, "锁后 SKIP 即使存在 stem 也不得拼路径加载。");
                Assert.IsTrue(loader.RequestedPaths[0].EndsWith("0001_OK_before.jpg", StringComparison.OrdinalIgnoreCase));
                Assert.IsNotNull(vm.PreSnapshot);
                Assert.IsNull(vm.PostSnapshot);
                StringAssert.Contains(vm.PostPlaceholderText, "跳过");

                vm.SelectHole(vm.HoleRows[1]);
                await WaitTaskAsync(vm.ImageLoadTask);
                Assert.AreEqual(1, loader.CallCount, "含路径分隔符或 .. 的 stem 必须拒绝加载。");
                Assert.IsNull(vm.PreSnapshot);
                Assert.IsNull(vm.PostSnapshot);
                Assert.IsFalse(loader.RequestedPaths.Any(p => p.IndexOf("escape", StringComparison.OrdinalIgnoreCase) >= 0));
            }
            finally
            {
                vm.Dispose();
            }
        }

        private sealed class StaticArchiveService : ITraceArchiveService
        {
            private readonly TraceRunSummary _summary;
            private readonly TraceRunRecord _record;

            public StaticArchiveService(TraceRunSummary summary, TraceRunRecord record)
            {
                _summary = summary;
                _record = record;
            }

            public OperationResult<DiskCapacityInfo> CheckDiskCapacity()
            {
                return OperationResult<DiskCapacityInfo>.Ok(new DiskCapacityInfo("E:\\", 10.0, 1024L));
            }

            public Task<OperationResult<ITraceRunWriter>> BeginRunAsync(TraceRunHeader header, CancellationToken ct)
            {
                return Task.FromResult(OperationResult<ITraceRunWriter>.Fail(
                    OperationFailureKind.ValidationError,
                    "STATIC_READ_ONLY",
                    "测试只读归档服务不支持写入"));
            }

            public Task<OperationResult<IReadOnlyList<TraceRunSummary>>> QueryRunsAsync(
                TraceQueryFilter filter,
                CancellationToken ct)
            {
                IReadOnlyList<TraceRunSummary> rows = new[] { _summary };
                return Task.FromResult(OperationResult<IReadOnlyList<TraceRunSummary>>.Ok(rows));
            }

            public Task<OperationResult<TraceRunRecord>> LoadRunDetailAsync(TraceRunSummary summary, CancellationToken ct)
            {
                return Task.FromResult(OperationResult<TraceRunRecord>.Ok(_record));
            }
        }
    }
}
