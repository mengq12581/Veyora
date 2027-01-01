using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using HalconDotNet;
using Veyora.Core;
using Veyora.Halcon;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.ViewModels.LiveRun;
using Veyora.Tests.Station6418.SubPages;
using Veyora.Tests.Wpf.Canvas;

namespace Veyora.Tests.Station6418.Verification
{
    /// <summary>阻塞式图像读取桩：模拟 HALCON 原生调用卡死，验证停止与关窗仍有界完成。</summary>
    internal sealed class BlockingImageService : IHalconImageService
    {
        private readonly ManualResetEventSlim _release = new ManualResetEventSlim(false);

        public void Release() => _release.Set();

        public OperationResult<HalconObjectGuard<HImage>> ReadImageFromFile(string path)
        {
            _release.Wait();
            return OperationResult<HalconObjectGuard<HImage>>.Fail(
                OperationFailureKind.DeviceFault, "TEST_IMAGE_BLOCKED", "模拟读图阻塞");
        }

        public OperationResult<HalconObjectGuard<HImage>> CreateFromMono8Buffer(byte[] data, int width, int height)
            => OperationResult<HalconObjectGuard<HImage>>.Fail(
                OperationFailureKind.DeviceFault, "TEST_IMAGE_BLOCKED", "模拟读图阻塞");

        public OperationResult WriteLosslessPng(HImage image, string path)
            => OperationResult.Fail(OperationFailureKind.DeviceFault, "TEST_IMAGE_BLOCKED", "模拟读图阻塞");
    }

    [TestClass, DoNotParallelize]
    public sealed class StationCloseBoundedTests : StationFixture
    {
        private BlockingImageService _blocker;

        protected override IHalconImageService CreateImages()
        {
            _blocker = new BlockingImageService();
            return _blocker;
        }

        [TestMethod]
        public void StopAndCloseCompleteBoundedWhenImageDecodeStalls() => Run(async () =>
        {
            try
            {
                await PrepareAsync("6418-multi", "good");
                Live.Mode = 1;
                Task running = Live.StartAsync();
                await UntilAsync(() => Live.Holes.Any(h => h.Point != null));
                var watch = Stopwatch.StartNew();
                await Live.StopAndDrainAsync();
                Assert.IsTrue(watch.ElapsedMilliseconds < 8000, "StopAndDrain 必须在有界时间内完成，实际 " + watch.ElapsedMilliseconds + " ms");
                Host.Close();
                await UntilAsync(() => !Host.IsVisible);
                Assert.IsFalse(Host.IsVisible);
                await running;
                Assert.IsTrue(watch.ElapsedMilliseconds < 10000, "停止与关窗合计必须在有界时间内完成，实际 " + watch.ElapsedMilliseconds + " ms");
            }
            finally
            {
                _blocker?.Release();
            }
        });
    }

    [TestClass, DoNotParallelize]
    public sealed class StationArchiveConcurrencyTests
    {
        private static string RootBase => Environment.GetEnvironmentVariable("VEYORA_ARCHIVE_TEST_ROOT")
            ?? @"E:\jst\6418-bot-work\tmp\";

        [TestMethod]
        public async Task QueryBeforeFirstSchemaCommitReturnsEmptyWithoutCreatingDatabase()
        {
            string root = Path.Combine(RootBase, "archive-init-" + Guid.NewGuid().ToString("N"));
            try
            {
                var archive = new TraceArchiveService(root);
                string path = Path.Combine(root, "history.db");
                var missing = await archive.QueryRunsAsync(AllRunsFilter(), CancellationToken.None);
                Assert.IsTrue(missing.IsSuccess, missing.Message);
                Assert.AreEqual(0, missing.Value.Count);
                Assert.IsFalse(File.Exists(path));

                Directory.CreateDirectory(root);
                // 保持首个写连接打开，精确停在建文件与建表之间。
                using (SafeSqliteHandle.Open(path))
                {
                    Assert.IsTrue(File.Exists(path));
                    var initial = await archive.QueryRunsAsync(AllRunsFilter(), CancellationToken.None);
                    Assert.IsTrue(initial.IsSuccess, initial.Message);
                    Assert.AreEqual(0, initial.Value.Count);
                    Assert.AreEqual(0L, new FileInfo(path).Length);
                    var canceled = await archive.QueryRunsAsync(AllRunsFilter(), new CancellationToken(true));
                    Assert.AreEqual(OperationFailureKind.UserCanceled, canceled.FailureKind);
                }
            }
            finally
            {
                SubPagesPaths.DeleteDirectoryRobustly(root);
            }
        }

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int sqlite3_exec(SafeSqliteHandle db, string sql, IntPtr callback, IntPtr state, IntPtr error);

        [TestMethod]
        public async Task QueryReportsMissingRunsInExistingDatabaseAndCorruptFile()
        {
            string root = Path.Combine(RootBase, "archive-invalid-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                string path = Path.Combine(root, "history.db");
                var archive = new TraceArchiveService(root);
                using (var db = SafeSqliteHandle.Open(path))
                {
                    Assert.AreEqual(0, sqlite3_exec(db, "CREATE TABLE other(id TEXT)", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));
                }

                var missing = await archive.QueryRunsAsync(AllRunsFilter(), CancellationToken.None);
                Assert.IsFalse(missing.IsSuccess);
                StringAssert.Contains(missing.Message, "no such table: runs");

                File.WriteAllText(path, "broken SQLite file");
                var corrupt = await archive.QueryRunsAsync(AllRunsFilter(), CancellationToken.None);
                Assert.IsFalse(corrupt.IsSuccess);
                StringAssert.Contains(corrupt.Message, "not a database");
            }
            finally
            {
                SubPagesPaths.DeleteDirectoryRobustly(root);
            }
        }

        private static TraceQueryFilter AllRunsFilter()
            => new TraceQueryFilter(new DateTime(2026, 12, 1), new DateTime(2027, 1, 1), pageSize: -1);

        private static TraceHoleWriteRequest PassHole()
            => new TraceHoleWriteRequest
            {
                Hole = new TraceHoleRecord { Key = "A/01", Before = "OK", After = "OK", Pass = true }
            };

        [TestMethod]
        public async Task ConcurrentWritersOnSharedArchiveRootAllCommit()
        {
            string root = Path.Combine(RootBase, "archive-shared-" + Guid.NewGuid().ToString("N"));
            try
            {
                const int writers = 4;
                const int runsPerWriter = 4;
                var start = new ManualResetEventSlim(false);
                var failures = new List<string>();
                var tasks = new List<Task>();
                for (int w = 0; w < writers; w++)
                {
                    int writer = w;
                    tasks.Add(Task.Run(async () =>
                    {
                        var archive = new TraceArchiveService(root);
                        start.Wait();
                        for (int i = 0; i < runsPerWriter; i++)
                        {
                            var header = new TraceRunHeader(
                                "SN-W" + writer + "-" + i, "QA", "C" + writer,
                                startedLocal: new DateTime(2026, 12, 31, 8, 0, 0).AddSeconds(writer * 100 + i),
                                runId: Guid.NewGuid().ToString("N"));
                            var begin = await archive.BeginRunAsync(header, CancellationToken.None);
                            if (!begin.IsSuccess)
                            {
                                lock (failures) failures.Add("begin " + begin.Message);
                                continue;
                            }

                            using (ITraceRunWriter writerHandle = begin.Value)
                            {
                                var append = await writerHandle.AppendHoleAsync(PassHole(), CancellationToken.None);
                                if (!append.IsSuccess)
                                {
                                    lock (failures) failures.Add("append " + append.Message);
                                    continue;
                                }

                                var commit = await writerHandle.CommitAsync(new TraceRunCommit { IsPass = true }, CancellationToken.None);
                                if (!commit.IsSuccess)
                                    lock (failures) failures.Add("commit " + commit.Message);
                            }
                        }
                    }));
                }

                for (int q = 0; q < 2; q++)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        var archive = new TraceArchiveService(root);
                        for (int i = 0; i < 10; i++)
                        {
                            var result = await archive.QueryRunsAsync(AllRunsFilter(), CancellationToken.None);
                            if (!result.IsSuccess)
                                lock (failures) failures.Add("query " + result.Message);
                            await Task.Delay(10);
                        }
                    }));
                }

                start.Set();
                await Task.WhenAll(tasks);
                Assert.AreEqual(0, failures.Count, string.Join(" | ", failures));
                var final = await new TraceArchiveService(root).QueryRunsAsync(AllRunsFilter(), CancellationToken.None);
                Assert.IsTrue(final.IsSuccess, final.Message);
                Assert.AreEqual(writers * runsPerWriter, final.Value.Count);
                var expectedSerials = new List<string>();
                for (int w = 0; w < writers; w++)
                {
                    for (int i = 0; i < runsPerWriter; i++)
                    {
                        expectedSerials.Add("SN-W" + w + "-" + i);
                    }
                }

                CollectionAssert.AreEquivalent(expectedSerials, final.Value.Select(row => row.Serial).ToList());
            }
            finally
            {
                SubPagesPaths.DeleteDirectoryRobustly(root);
            }
        }

        [TestMethod]
        public async Task CommitRetriesThroughTransientExclusiveLockAndFailsBoundedWhenLockPersists()
        {
            string root = Path.Combine(RootBase, "archive-retry-" + Guid.NewGuid().ToString("N"));
            try
            {
                var archive = new TraceArchiveService(root);
                var seedBegin = await archive.BeginRunAsync(
                    new TraceRunHeader("SN-SEED", "QA", "C1", startedLocal: new DateTime(2026, 12, 31, 8, 0, 0), runId: "seed"),
                    CancellationToken.None);
                Assert.IsTrue(seedBegin.IsSuccess, seedBegin.Message);
                using (ITraceRunWriter seedWriter = seedBegin.Value)
                {
                    Assert.IsTrue((await seedWriter.AppendHoleAsync(PassHole(), CancellationToken.None)).IsSuccess);
                    Assert.IsTrue((await seedWriter.CommitAsync(new TraceRunCommit { IsPass = true }, CancellationToken.None)).IsSuccess);
                }

                string dbPath = Path.Combine(root, "history.db");
                var begin = await archive.BeginRunAsync(
                    new TraceRunHeader("SN-RETRY", "QA", "C2", startedLocal: new DateTime(2026, 12, 31, 8, 1, 0), runId: "retry"),
                    CancellationToken.None);
                Assert.IsTrue(begin.IsSuccess, begin.Message);
                using (ITraceRunWriter writer = begin.Value)
                {
                    Assert.IsTrue((await writer.AppendHoleAsync(PassHole(), CancellationToken.None)).IsSuccess);
                    IntPtr lockDb = NativeSqliteLock.OpenExclusive(dbPath);
                    var watch = Stopwatch.StartNew();
                    Task<OperationResult<TraceRunSummary>> commitTask = writer.CommitAsync(new TraceRunCommit { IsPass = true }, CancellationToken.None);
                    try
                    {
                        // 独占锁持有 3.0s（超过单次 2.5s 忙等待），释放后依靠有界退避重试成功提交。
                        await Task.Delay(3000);
                    }
                    finally
                    {
                        NativeSqliteLock.CloseLock(lockDb);
                    }

                    var commit = await commitTask;
                    watch.Stop();
                    Assert.IsTrue(commit.IsSuccess, commit.ErrorCode + " " + commit.Message);
                    Assert.IsTrue(watch.ElapsedMilliseconds < 9000, "重试提交应在有界时间内完成，实际 " + watch.ElapsedMilliseconds + " ms");
                }

                var blockedBegin = await archive.BeginRunAsync(
                    new TraceRunHeader("SN-BLOCKED", "QA", "C3", startedLocal: new DateTime(2026, 12, 31, 8, 2, 0), runId: "blocked"),
                    CancellationToken.None);
                Assert.IsTrue(blockedBegin.IsSuccess, blockedBegin.Message);
                using (ITraceRunWriter writer = blockedBegin.Value)
                {
                    Assert.IsTrue((await writer.AppendHoleAsync(PassHole(), CancellationToken.None)).IsSuccess);
                    IntPtr lockDb = NativeSqliteLock.OpenExclusive(dbPath);
                    try
                    {
                        var watch = Stopwatch.StartNew();
                        var commit = await writer.CommitAsync(new TraceRunCommit { IsPass = true }, CancellationToken.None);
                        watch.Stop();
                        Assert.IsFalse(commit.IsSuccess);
                        Assert.AreEqual(OperationFailureKind.DeviceFault, commit.FailureKind);
                        StringAssert.Contains(commit.Message, "写入归档索引");
                        Assert.IsTrue(watch.ElapsedMilliseconds < 20000, "持续占锁时提交应在有界重试预算内失败，实际 " + watch.ElapsedMilliseconds + " ms");
                    }
                    finally
                    {
                        NativeSqliteLock.CloseLock(lockDb);
                    }
                }
            }
            finally
            {
                SubPagesPaths.DeleteDirectoryRobustly(root);
            }
        }
    }

    [TestClass, DoNotParallelize]
    public sealed class WpfStaTimeoutCleanupTests
    {
        private const string PwshOptions = "-NoLogo -NoProfile -NonInteractive -Command ";
        private const string RootBase = @"E:\jst\6418-bot-work\tmp\";

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        private static string FindPwsh()
        {
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            foreach (string candidate in new[]
            {
                Path.Combine(programFiles, @"PowerShell\7\pwsh.exe"),
                Path.Combine(programFilesX86, @"PowerShell\7\pwsh.exe")
            })
            {
                if (File.Exists(candidate))
                    return candidate;
            }

            string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(dir))
                        continue;
                    string candidate = Path.Combine(dir.Trim().Trim('"'), "pwsh.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch (ArgumentException)
                {
                    // 忽略 PATH 中的非法路径片段。
                }
            }

            return null;
        }

        [TestMethod]
        public void TimeoutPumpingStaThreadRunsCleanupAndHidesWindow()
        {
            IntPtr hwnd = IntPtr.Zero;
            bool cleanupRan = false;
            Assert.ThrowsException<TimeoutException>(() => WpfStaTestHelper.RunOnSta(() =>
            {
                var window = new Window
                {
                    Width = 240, Height = 140, Left = -3000, Top = -2000,
                    ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None,
                    Content = new System.Windows.Controls.TextBlock { Text = "timeout-cleanup" }
                };
                window.Show();
                hwnd = new WindowInteropHelper(window).Handle;
                WpfStaTestHelper.RegisterCleanup(() =>
                {
                    window.Close();
                    cleanupRan = true;
                });
                // 模拟业务任务永久等待且界面线程仍在泵送消息。
                Dispatcher.PushFrame(new DispatcherFrame());
            }, 1200));

            Assert.AreNotEqual(IntPtr.Zero, hwnd);
            Assert.IsTrue(cleanupRan, "超时路径应在 STA 线程回放注册的清理动作");
            Assert.IsFalse(IsWindowVisible(hwnd), "超时后桌面不得残留可见窗口");
        }

        [TestMethod]
        public void TimeoutNativeBlockedStaThreadReturnsBoundedHidesWindowAndKillsWorkers()
        {
            string pidFile = Path.Combine(RootBase, "wpf-timeout-" + Guid.NewGuid().ToString("N") + ".pid");
            string pwsh = FindPwsh();
            bool workerStarted = false;
            IntPtr hwnd = IntPtr.Zero;
            var gate = new ManualResetEvent(false);
            IntPtr gateHandle = gate.SafeWaitHandle.DangerousGetHandle();
            var watch = Stopwatch.StartNew();
            try
            {
                if (pwsh != null)
                {
                    var client = new IsolatedWorkerClient(
                        pwsh,
                        PwshOptions + "\"[IO.File]::WriteAllText('" + pidFile + "', [string]$PID); Start-Sleep 30\"",
                        60000,
                        1000);
                    _ = client.LoadCatalogAsync("ignored", CancellationToken.None);
                    var clock = Stopwatch.StartNew();
                    while (!File.Exists(pidFile) && clock.ElapsedMilliseconds < 5000)
                        Thread.Sleep(20);
                    workerStarted = File.Exists(pidFile);
                }

                Assert.ThrowsException<TimeoutException>(() => WpfStaTestHelper.RunOnSta(() =>
                {
                    var window = new Window
                    {
                        Width = 240, Height = 140, Left = -3000, Top = -2000,
                        ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None,
                        Content = new System.Windows.Controls.TextBlock { Text = "timeout-native-blocked" }
                    };
                    window.Show();
                    hwnd = new WindowInteropHelper(window).Handle;
                    // 原生 WaitForSingleObject 在内核态阻塞且不泵送任何 Win32 消息，模拟 STA 线程挂在原生代码；
                    // 若超时清理使用同步 ShowWindow，测试主线程会被无限期阻塞而无法返回。
                    WaitForSingleObject(gateHandle, 0xFFFFFFFFu);
                }, 1500));
                watch.Stop();

                Assert.AreNotEqual(IntPtr.Zero, hwnd);
                Assert.IsTrue(watch.ElapsedMilliseconds < 8000,
                    "超时清理必须在有限时间内返回且不挂测试主线程，实际 " + watch.ElapsedMilliseconds + " ms");
                if (workerStarted)
                {
                    int pid = int.Parse(File.ReadAllText(pidFile).Trim());
                    Assert.ThrowsException<ArgumentException>(() => Process.GetProcessById(pid));
                }
                else
                {
                    Trace.TraceWarning("未找到 PowerShell 7，跳过超时强杀子进程子项；窗口隐藏与有界返回仍继续断言。");
                }
            }
            finally
            {
                gate.Set();
                var hiddenClock = Stopwatch.StartNew();
                while (hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && hiddenClock.ElapsedMilliseconds < 3000)
                    Thread.Sleep(20);
                gate.Dispose();
                try
                {
                    if (File.Exists(pidFile))
                        File.Delete(pidFile);
                }
                catch (IOException)
                {
                    // 清理临时 pid 文件失败不影响断言。
                }
            }

            Assert.IsFalse(IsWindowVisible(hwnd), "原生阻塞 STA 线程超时后不得残留可见窗口");
        }
    }
}
