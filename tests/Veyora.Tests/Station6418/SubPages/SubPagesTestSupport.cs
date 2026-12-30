using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Halcon;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Domain.Statistics;
using Veyora.Station6418.Wpf.ViewModels.History;
using Veyora.Tests.Wpf.Canvas;
using Veyora.Tests.Wpf.CommonUi;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Station6418.SubPages
{
    /// <summary>Slice 3B 子页测试临时目录与清理辅助（一律落 E 盘，测试完清理）。</summary>
    internal static class SubPagesPaths
    {
        public const string TempParent = @"E:\jst\6418-bot-work\tmp\slice3b-tests";

        public static string CreateClassRoot(string name)
        {
            string root = Path.Combine(TempParent, name);
            DeleteDirectoryRobustly(root);
            Directory.CreateDirectory(root);
            return root;
        }

        public static string CreateTestRoot(string classRoot)
        {
            string root = Path.Combine(classRoot, "t-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(root);
            return root;
        }

        public static void DeleteDirectoryRobustly(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                return;
            }

            for (int attempt = 0; attempt < 40; attempt++)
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

        public static void DeleteEmptyParentIfNeeded()
        {
            if (Directory.Exists(TempParent) && Directory.GetFileSystemEntries(TempParent).Length == 0)
            {
                DeleteDirectoryRobustly(TempParent);
            }
        }
    }

    /// <summary>可注入固定时钟。</summary>
    internal sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; }

        public DateTime LocalNow { get; set; }
    }

    /// <summary>归档测试夹具：经真实 TraceArchiveService 写入 PNG/JPG 与 SQLite 索引。</summary>
    internal static class ArchiveFixture
    {
        public static readonly byte[] PngBytes = { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4 };
        public static readonly byte[] JpgBytes = { 255, 216, 255, 224, 0, 16, 74, 70, 73, 70, 0, 1 };

        public static TraceArchiveService NewService(string root, IClock clock)
        {
            return new TraceArchiveService(
                root,
                clock,
                probeRoot => new DiskCapacityInfo("E:\\", 10.0, 100L * 1024 * 1024 * 1024));
        }

        public static TraceAppliedLimits SilverLimits()
        {
            return new TraceAppliedLimits
            {
                PreOffsetLimitPx = 1.5,
                PostOffsetLimitPx = 3.0,
                BlackMeanUpperLimit = 80.0,
                SilverMeanLowerLimit = 120.0,
                GlareMaxLowerLimit = 250.0,
                EmptyHoleRadiusTolerancePx = 1.25,
                TargetColor = ScrewColor.Silver
            };
        }

        public static TraceAppliedLimits BlackLimits()
        {
            return new TraceAppliedLimits
            {
                PreOffsetLimitPx = 1.0,
                PostOffsetLimitPx = 2.0,
                BlackMeanUpperLimit = 80.0,
                SilverMeanLowerLimit = 120.0,
                GlareMaxLowerLimit = 250.0,
                EmptyHoleRadiusTolerancePx = 1.25,
                TargetColor = ScrewColor.Black
            };
        }

        public static TraceHoleRecord PassHole(string key, double pre = 1.0, double post = 1.0, TraceAppliedLimits limits = null)
        {
            return new TraceHoleRecord
            {
                Key = key,
                Target = "银色",
                Before = "OK",
                After = "OK",
                Pass = true,
                Pre = pre,
                Post = post,
                Mean = 120.0,
                Max = 200.0,
                AppliedLimits = limits
            };
        }

        public static async Task<TraceRunSummary> SeedRunAsync(
            TraceArchiveService archive,
            FixedClock clock,
            string product,
            string serial,
            string carrier,
            DateTime started,
            TraceHoleRecord[] holes,
            bool withImages = false,
            string failedHoleKeys = null,
            string runId = null)
        {
            clock.LocalNow = started;
            OperationResult<ITraceRunWriter> begin = await archive.BeginRunAsync(
                new TraceRunHeader(serial, product, carrier, "proj.rvproj.json", "manifest.tsv", runId, started),
                CancellationToken.None);
            Assert.IsTrue(begin.IsSuccess, begin.Message);
            using (ITraceRunWriter writer = begin.Value)
            {
                foreach (TraceHoleRecord hole in holes)
                {
                    var request = new TraceHoleWriteRequest { Hole = hole };
                    if (withImages)
                    {
                        if (!string.IsNullOrEmpty(hole.Before) && !string.Equals(hole.Before, "SKIP", StringComparison.Ordinal))
                        {
                            request.BeforeRawPng = PngBytes;
                            request.BeforeAnnotatedJpg = JpgBytes;
                        }

                        if (!string.IsNullOrEmpty(hole.After) && !string.Equals(hole.After, "SKIP", StringComparison.Ordinal))
                        {
                            request.AfterRawPng = PngBytes;
                            request.AfterAnnotatedJpg = JpgBytes;
                        }
                    }

                    OperationResult append = await writer.AppendHoleAsync(request, CancellationToken.None);
                    Assert.IsTrue(append.IsSuccess, append.Message);
                }

                bool allPass = holes.Length > 0 && holes.All(hole => hole.Pass);
                string failed = failedHoleKeys
                    ?? string.Join(",", holes.Where(hole => !hole.Pass).Select(hole => hole.Key));
                clock.LocalNow = started.AddMilliseconds(500);
                OperationResult<TraceRunSummary> commit = await writer.CommitAsync(
                    new TraceRunCommit { IsPass = allPass, FailedHoleKeys = failed },
                    CancellationToken.None);
                Assert.IsTrue(commit.IsSuccess, commit.Message);
                return commit.Value;
            }
        }
    }

    /// <summary>记录请求路径并返回独立 HALCON 测试快照的图像加载器替身。</summary>
    internal sealed class RecordingImageLoader : IHistoryImageLoader
    {
        private readonly object _sync = new object();
        private readonly List<string> _paths = new List<string>();

        public Func<string, CancellationToken, Task<OperationResult<VisionFrameSnapshot>>> Handler { get; set; }

        public IReadOnlyList<string> RequestedPaths
        {
            get
            {
                lock (_sync)
                {
                    return _paths.ToList();
                }
            }
        }

        public int CallCount
        {
            get
            {
                lock (_sync)
                {
                    return _paths.Count;
                }
            }
        }

        public Task<OperationResult<VisionFrameSnapshot>> LoadAsync(string imagePath, CancellationToken ct)
        {
            lock (_sync)
            {
                _paths.Add(imagePath ?? string.Empty);
            }

            if (Handler != null)
            {
                return Handler(imagePath, ct);
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult<VisionFrameSnapshot>.Canceled("已取消加载归档图像"));
            }

            return Task.FromResult(OperationResult<VisionFrameSnapshot>.Ok(CreateSnapshot()));
        }

        public static VisionFrameSnapshot CreateSnapshot(byte gray = 128)
        {
            return WpfStaTestHelper.CreateConstantSnapshot(16, 16, gray, "HistoryTest");
        }
    }

    /// <summary>统计服务调用计数装饰器（用于断言脏标记/校验失败时不触达服务）。</summary>
    internal sealed class CountingStatisticsService : IProductionStatisticsService
    {
        private readonly IProductionStatisticsService _inner;
        private int _computeCalls;
        private int _exportCalls;

        public CountingStatisticsService(IProductionStatisticsService inner)
        {
            _inner = inner;
        }

        public int ComputeCalls
        {
            get { return Volatile.Read(ref _computeCalls); }
        }

        public int ExportCalls
        {
            get { return Volatile.Read(ref _exportCalls); }
        }

        public Task<OperationResult<ProductionStatisticsReport>> ComputeAsync(
            StatisticsQueryRequest request,
            CancellationToken ct)
        {
            Interlocked.Increment(ref _computeCalls);
            return _inner.ComputeAsync(request, ct);
        }

        public Task<OperationResult> ExportZipAsync(
            ProductionStatisticsReport report,
            string destinationZipPath,
            CancellationToken ct)
        {
            Interlocked.Increment(ref _exportCalls);
            return _inner.ExportZipAsync(report, destinationZipPath, ct);
        }
    }

    /// <summary>可在统计中途暂停的门控服务：用于验证在途修改筛选后不得误解锁导出。</summary>
    internal sealed class GatedStatisticsService : IProductionStatisticsService
    {
        private readonly IProductionStatisticsService _inner;
        private readonly TaskCompletionSource<bool> _entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public GatedStatisticsService(IProductionStatisticsService inner)
        {
            _inner = inner;
        }

        /// <summary>为 true 时后续调用直接透传（用于恢复后的重新统计）。</summary>
        public bool PassThrough { get; set; }

        public Task<bool> Entered
        {
            get { return _entered.Task; }
        }

        public void Release()
        {
            _release.TrySetResult(true);
        }

        public async Task<OperationResult<ProductionStatisticsReport>> ComputeAsync(
            StatisticsQueryRequest request,
            CancellationToken ct)
        {
            if (PassThrough)
            {
                return await _inner.ComputeAsync(request, ct);
            }

            _entered.TrySetResult(true);
            await _release.Task;
            return await _inner.ComputeAsync(request, ct);
        }

        public Task<OperationResult> ExportZipAsync(
            ProductionStatisticsReport report,
            string destinationZipPath,
            CancellationToken ct)
        {
            return _inner.ExportZipAsync(report, destinationZipPath, ct);
        }
    }

    /// <summary>归档服务调用计数装饰器（用于断言防抖只加载最新选中行）。</summary>
    internal sealed class CountingArchiveService : ITraceArchiveService
    {
        private readonly ITraceArchiveService _inner;
        private int _queryCalls;
        private int _loadDetailCalls;

        public CountingArchiveService(ITraceArchiveService inner)
        {
            _inner = inner;
        }

        public int QueryCalls
        {
            get { return Volatile.Read(ref _queryCalls); }
        }

        public int LoadDetailCalls
        {
            get { return Volatile.Read(ref _loadDetailCalls); }
        }

        public string LastLoadedId { get; private set; }

        public OperationResult<DiskCapacityInfo> CheckDiskCapacity()
        {
            return _inner.CheckDiskCapacity();
        }

        public Task<OperationResult<ITraceRunWriter>> BeginRunAsync(TraceRunHeader header, CancellationToken ct)
        {
            return _inner.BeginRunAsync(header, ct);
        }

        public Task<OperationResult<IReadOnlyList<TraceRunSummary>>> QueryRunsAsync(
            TraceQueryFilter filter,
            CancellationToken ct)
        {
            Interlocked.Increment(ref _queryCalls);
            return _inner.QueryRunsAsync(filter, ct);
        }

        public Task<OperationResult<TraceRunRecord>> LoadRunDetailAsync(TraceRunSummary summary, CancellationToken ct)
        {
            Interlocked.Increment(ref _loadDetailCalls);
            LastLoadedId = summary != null ? summary.Id : null;
            return _inner.LoadRunDetailAsync(summary, ct);
        }
    }

    /// <summary>STA 子页测试运行器：安装 DispatcherSynchronizationContext 并复用在既有 WPF 测试工具。</summary>
    internal static class StaSubPageRunner
    {
        public static void Run(Action action, int timeoutMs = 90000)
        {
            WpfStaTestHelper.RunOnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                action();
            }, timeoutMs);
        }

        public static Window CreateThemedHostWindow(FrameworkElement content, double width = 1280, double height = 800)
        {
            var resources = new ResourceDictionary();
            resources.MergedDictionaries.Add(ThemeTestHelper.Load(ThemeTestHelper.ThemeUri));
            return new Window
            {
                Width = width,
                Height = height,
                Left = -3200,
                Top = -2400,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                Resources = resources,
                Content = content
            };
        }
    }

    /// <summary>以 BEGIN EXCLUSIVE 独占锁定 history.db，验证 SQLite 阻塞期间取消查询。</summary>
    internal static class NativeSqliteLock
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

        public static IntPtr OpenExclusive(string dbPath)
        {
            IntPtr db;
            int rc = sqlite3_open16(dbPath, out db);
            if (rc != 0)
            {
                throw new InvalidOperationException("打开测试锁定连接失败 " + rc);
            }

            sqlite3_busy_timeout(db, 0);
            Execute(db, "BEGIN EXCLUSIVE");
            return db;
        }

        public static void CloseLock(IntPtr db)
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
            int rc = sqlite3_prepare16_v2(db, sql, -1, out statement, IntPtr.Zero);
            if (rc != 0)
            {
                throw new InvalidOperationException("准备测试 SQL 失败：" + sql + " rc=" + rc);
            }

            try
            {
                int step = sqlite3_step(statement);
                if (step != 100 && step != 101)
                {
                    throw new InvalidOperationException("执行测试 SQL 失败 " + step + "：" + sql);
                }
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }
    }

    /// <summary>只读 ZIP 检查器（测试项目未直接引用 System.IO.Compression，经反射读取条目）。</summary>
    internal sealed class ZipInspector : IDisposable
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
}
