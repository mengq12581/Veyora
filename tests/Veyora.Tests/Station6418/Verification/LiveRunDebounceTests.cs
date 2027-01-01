using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Core;
using Veyora.Halcon;
using Veyora.Station6418.Wpf.ViewModels.LiveRun;

namespace Veyora.Tests.Station6418.Verification
{
    /// <summary>
    /// 主操作页选点防抖与读图收敛的专项回归：
    /// 连点只保留最后一次手动选择，锁前锁后共用一次 35 ms 防抖等待，过期请求须被取消，切换/关窗不得回灌。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class LiveRunDebounceTests : StationFixture
    {
        private const int DebounceMs = 35;
        private readonly TrackingImageService _images = new TrackingImageService();

        protected override IHalconImageService CreateImages() => _images;

        [TestMethod]
        public void RapidSelections_CancelSupersededDebounce_OnlyLatestPairLoads() => Run(async () =>
        {
            await PrepareAsync();
            await InspectAsync(true);
            _images.ResetCounters();
            _images.EnablePairGate();

            var superseded = new List<Task>();
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 60; i++)
            {
                Live.Locate(Live.Holes[i % 6]);
                superseded.Add(Live.ImagesReady);
                Live.Raw = i % 2 == 1;
                superseded.Add(Live.ImagesReady);
            }

            Task latest = Live.ImagesReady;
            long latestSelectedAt = watch.ElapsedMilliseconds;
            long burstMs = watch.ElapsedMilliseconds;
            superseded.Remove(latest);
            Assert.IsTrue(superseded.Count >= 100, "突发连点应产生大量过期选点请求，实际 " + superseded.Count + "。");
            Assert.AreEqual(0, _images.CallCount, "防抖窗口内的连点不得提前触发任何图像解码。");
            Assert.IsFalse(latest.IsCompleted, "末次选择应保留 35 ms 防抖等待，而不是立即解码。");

            // 取消回调按 Normal 优先级排在本让出之前；只需一次调度器让出即可确认旧请求已全部收敛，
            // 无需等到 35 ms 自然到期，因此以 35 ms 防抖窗口作为界限判定过期等待确实被提前取消。
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            long settleMs = watch.ElapsedMilliseconds - burstMs;
            int pending = 0;
            foreach (Task task in superseded)
            {
                if (!task.IsCompleted)
                    pending++;
            }
            Assert.AreEqual(0, pending, "连续选点后过期防抖等待未及时取消，仍有 " + pending + " 个请求在突发 " + burstMs + " ms 后、" + settleMs + " ms 让出时仍未结束。");
            Assert.IsTrue(settleMs < DebounceMs, "过期等待应在 35 ms 防抖窗口前取消并收敛，突发 " + burstMs + " ms 后仍用 " + settleMs + " ms 才结束。");

            await latest;
            long latestMs = watch.ElapsedMilliseconds - latestSelectedAt;
            Assert.IsTrue(latestMs >= 25, "末次选择应保留 35 ms 防抖交互，实际 " + latestMs + " ms。");
            Assert.IsTrue(latestMs < 2000, "末次选择读图应正常完成，实际 " + latestMs + " ms。");
            Assert.IsFalse(Live.Follow);
            Assert.AreEqual(2, _images.CallCount, "突发连点只应解码末次选择的锁前与锁后两图。");
            Assert.AreEqual(2, _images.MaxActive, "同一选点的锁前与锁后应共用一次防抖等待后并行开始读取。");
            var calls = _images.SnapshotCalls();
            Assert.IsTrue(calls[0].Path.EndsWith(Live.Selected.Point.PreRawFile) || calls[0].Path.EndsWith(Live.Selected.Point.PostRawFile), calls[0].Path);
            Assert.IsTrue(calls[1].Path.EndsWith(Live.Selected.Point.PreRawFile) || calls[1].Path.EndsWith(Live.Selected.Point.PostRawFile), calls[1].Path);
            Assert.AreNotEqual(calls[0].Path, calls[1].Path);
            StringAssert.EndsWith(Live.Pre.SourceNodeName, Live.Selected.Point.PreRawFile);
            StringAssert.EndsWith(Live.Post.SourceNodeName, Live.Selected.Point.PostRawFile);
            Assert.AreEqual("", Live.PreHint);
            Assert.AreEqual("", Live.PostHint);
        });

        [TestMethod]
        public void Rebuild_CancelsPendingDebounceWithoutBackfill() => Run(async () =>
        {
            await PrepareAsync();
            await InspectAsync(true);
            _images.ResetCounters();

            Live.Locate(Live.Holes[1]);
            Task pending = Live.ImagesReady;
            Assert.IsFalse(pending.IsCompleted, "手动选点应先进入 35 ms 防抖等待。");

            var watch = Stopwatch.StartNew();
            Live.Mode = 1;
            Task rebuilt = Live.ImagesReady;
            Assert.IsTrue(rebuilt.IsCompleted, "重建后无孔位数据时应立即完成 ImagesReady，不得继续等待旧选点。");
            await Task.WhenAny(pending, Task.Delay(25));
            Assert.IsTrue(pending.IsCompleted, "切换重建后旧选区的防抖等待应已取消结束，不再悬挂到 35 ms。");
            Assert.IsTrue(watch.ElapsedMilliseconds < DebounceMs, "旧等待应在切换时立即取消，实际 " + watch.ElapsedMilliseconds + " ms。");
            Assert.IsNull(Live.Pre);
            Assert.IsNull(Live.Post);
            Assert.AreEqual("等待检测", Live.PreHint);
            Assert.AreEqual("等待检测", Live.PostHint);

            await Task.Delay(80);
            Assert.AreEqual(0, _images.CallCount, "已取消的旧选区在切换后不得回灌读图。");
            Assert.IsNull(Live.Pre);
            Assert.IsNull(Live.Post);
        });

        [TestMethod]
        public void StopAndDrain_WaitsForInFlightReads_ThenClosesWithoutBackfill() => Run(async () =>
        {
            await PrepareAsync();
            await InspectAsync(true);
            _images.ResetCounters();
            _images.BlockReads();

            Live.Raw = !Live.Raw;
            await UntilAsync(() => _images.ActiveCount == 2);
            Task imagesReady = Live.ImagesReady;
            Task drain = Live.StopAndDrainAsync();
            await Task.Delay(100);
            Assert.IsFalse(drain.IsCompleted, "已开始的读图应在排空阶段被等待到结束，而不是直接返回。");

            _images.ReleaseReads();
            Assert.AreSame(drain, await Task.WhenAny(drain, Task.Delay(1500)), "已开始读图排空不应超时。");
            await drain;
            Assert.AreEqual(0, _images.ActiveCount, "排空完成后不得残留已开始读图。");
            Assert.IsTrue(imagesReady.IsCompleted, "关窗后 ImagesReady 不得悬挂。");
            Assert.AreEqual(2, _images.CallCount, "关窗只应等待已开始的锁前锁后两图，不得新起读取。");
            Assert.IsNull(Live.Pre, "关窗后已排空的读图不得回灌锁前快照。");
            Assert.IsNull(Live.Post, "关窗后已排空的读图不得回灌锁后快照。");

            await Task.Delay(80);
            Assert.AreEqual(2, _images.CallCount, "关窗静置超过防抖窗口后不得再触发回灌读图。");
            Assert.IsNull(Live.Pre);
            Assert.IsNull(Live.Post);
        });

        [TestMethod]
        public void ReadFailure_IsReportedWithoutBreakingOtherImageAndRecovers() => Run(async () =>
        {
            await PrepareAsync();
            await InspectAsync(true);
            _images.ResetCounters();

            string postFile = Live.Holes[0].Point.PostAnnotatedFile;
            _images.ThrowOnPathSuffix(postFile);
            Live.Locate(Live.Holes[0]);
            await Live.ImagesReady;
            Assert.IsNotNull(Live.Pre, "锁后读图异常不得影响锁前图像正常接管。");
            StringAssert.EndsWith(Live.Pre.SourceNodeName, Live.Holes[0].Point.PreAnnotatedFile);
            Assert.IsNull(Live.Post);
            Assert.AreEqual("", Live.PreHint);
            StringAssert.StartsWith(Live.PostHint, "读图失败");
            Assert.AreEqual(2, _images.CallCount);

            _images.ThrowOnPathSuffix(null);
            Live.Locate(Live.Holes[1]);
            await Live.ImagesReady;
            StringAssert.EndsWith(Live.Pre.SourceNodeName, Live.Holes[1].Point.PreAnnotatedFile);
            StringAssert.EndsWith(Live.Post.SourceNodeName, Live.Holes[1].Point.PostAnnotatedFile);
            Assert.AreEqual("", Live.PreHint);
            Assert.AreEqual("", Live.PostHint);
        });

        private sealed class ReadCall
        {
            public string Path { get; set; }
        }

        /// <summary>包装真实 HALCON 读图，仅记录调用、并发与可控阻塞/异常，不改变解码结果。</summary>
        private sealed class TrackingImageService : IHalconImageService
        {
            private readonly HalconImageService _inner = new HalconImageService();
            private readonly object _sync = new object();
            private readonly List<ReadCall> _calls = new List<ReadCall>();
            private int _active;
            private int _maxActive;
            private int _pairArrivals;
            private volatile bool _blockReads;
            private ManualResetEventSlim _readGate;
            private ManualResetEventSlim _pairGate;
            private volatile string _throwPathSuffix;

            public int ActiveCount => Volatile.Read(ref _active);
            public int MaxActive => Volatile.Read(ref _maxActive);

            public int CallCount
            {
                get
                {
                    lock (_sync)
                        return _calls.Count;
                }
            }

            public void ResetCounters()
            {
                lock (_sync)
                    _calls.Clear();
                Interlocked.Exchange(ref _active, 0);
                Interlocked.Exchange(ref _maxActive, 0);
                Interlocked.Exchange(ref _pairArrivals, 0);
                _blockReads = false;
                _readGate = null;
                _pairGate = null;
                _throwPathSuffix = null;
            }

            public void EnablePairGate()
            {
                _pairGate = new ManualResetEventSlim(false);
                Interlocked.Exchange(ref _pairArrivals, 0);
            }

            public void BlockReads()
            {
                _readGate = new ManualResetEventSlim(false);
                _blockReads = true;
            }

            public void ReleaseReads()
            {
                _blockReads = false;
                _readGate?.Set();
            }

            public void ThrowOnPathSuffix(string suffix) => _throwPathSuffix = suffix;

            public List<ReadCall> SnapshotCalls()
            {
                lock (_sync)
                    return new List<ReadCall>(_calls);
            }

            public OperationResult<HalconObjectGuard<HImage>> ReadImageFromFile(string path)
            {
                lock (_sync)
                    _calls.Add(new ReadCall { Path = path });
                int active = Interlocked.Increment(ref _active);
                int observed = Volatile.Read(ref _maxActive);
                while (active > observed && Interlocked.CompareExchange(ref _maxActive, active, observed) != observed)
                    observed = Volatile.Read(ref _maxActive);
                try
                {
                    ManualResetEventSlim pair = _pairGate;
                    if (pair != null)
                    {
                        if (Interlocked.Increment(ref _pairArrivals) >= 2)
                            pair.Set();
                        if (!pair.Wait(2000))
                            throw new TimeoutException("同一选点的锁前与锁后读图未共用等待并并行开始：" + path);
                    }

                    ManualResetEventSlim gate = _readGate;
                    if (gate != null && _blockReads && !gate.Wait(4000))
                        throw new TimeoutException("等待读图闸门释放超时：" + path);

                    string suffix = _throwPathSuffix;
                    if (!string.IsNullOrEmpty(suffix) && path != null && path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("模拟读图异常 " + path);
                    return _inner.ReadImageFromFile(path);
                }
                finally
                {
                    Interlocked.Decrement(ref _active);
                }
            }

            public OperationResult<HalconObjectGuard<HImage>> CreateFromMono8Buffer(byte[] data, int width, int height)
                => _inner.CreateFromMono8Buffer(data, width, height);

            public OperationResult WriteLosslessPng(HImage image, string path)
                => _inner.WriteLosslessPng(image, path);
        }
    }
}
