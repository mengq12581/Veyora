using System;
using System.Diagnostics;

using Veyora.Halcon;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 帧提交到节流门控后的调度决策。
    /// </summary>
    public enum FrameSubmitDecision
    {
        /// <summary>
        /// 距离上次渲染已满足节流间隔，立即渲染该帧。
        /// </summary>
        RenderImmediately = 0,

        /// <summary>
        /// 处于节流合并窗口内，帧已暂存待定时器刷新（被覆盖的旧待命帧已立即释放）。
        /// </summary>
        Deferred = 1,

        /// <summary>
        /// 门控已释放，拒绝接收新帧（若托管所有权则已立即释放）。
        /// </summary>
        RejectedDisposed = 2
    }

    /// <summary>
    /// 视觉画布高频推图节流与最新帧合并器（默认 70 ms，落于 60–80 ms 设计窗口）。
    /// 当高频推图（例如 54 孔连续检测）到来时，只保留最新一帧，并在覆盖旧未渲染帧的瞬间立即释放旧帧，
    /// 防止非托管 <c>HImage</c> 积压至 GC 造成内存与句柄尖峰。
    /// </summary>
    public sealed class FrameThrottleGate : IDisposable
    {
        /// <summary>
        /// 默认 UI 帧合并节流周期（单位：ms），符合 60–80 ms 窗口设计。
        /// </summary>
        public const int DefaultRenderThrottleMs = 70;

        /// <summary>
        /// 允许配置的最小节流周期（单位：ms）。
        /// </summary>
        public const int MinThrottleIntervalMs = 1;

        /// <summary>
        /// 允许配置的最大节流周期（单位：ms）。
        /// </summary>
        public const int MaxThrottleIntervalMs = 5000;

        private readonly object _syncRoot = new object();
        private readonly int _throttleIntervalMs;
        private readonly Func<long> _clockMs;
        private readonly Stopwatch _fallbackStopwatch;

        private bool _hasRenderedOnce;
        private long _lastRenderTimestampMs;
        private VisionFrameSnapshot _pendingSnapshot;
        private bool _pendingOwnsSnapshot;
        private bool _disposed;

        /// <summary>
        /// 初始化帧合并节流门控。
        /// </summary>
        /// <param name="throttleIntervalMs">最小渲染间隔（单位：ms），默认 70 ms。</param>
        /// <param name="clockMs">可选单调毫秒时钟（用于确定性单元测试）。</param>
        public FrameThrottleGate(int throttleIntervalMs = DefaultRenderThrottleMs, Func<long> clockMs = null)
        {
            if (throttleIntervalMs < MinThrottleIntervalMs || throttleIntervalMs > MaxThrottleIntervalMs)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(throttleIntervalMs),
                    throttleIntervalMs,
                    "节流间隔必须位于 [1, 5000] ms 范围内。");
            }

            _throttleIntervalMs = throttleIntervalMs;
            if (clockMs != null)
            {
                _clockMs = clockMs;
            }
            else
            {
                _fallbackStopwatch = Stopwatch.StartNew();
                _clockMs = () => _fallbackStopwatch.ElapsedMilliseconds;
            }
        }

        /// <summary>
        /// 当前配置的节流间隔（单位：ms）。
        /// </summary>
        public int ThrottleIntervalMs => _throttleIntervalMs;

        /// <summary>
        /// 累计因新帧到来而被合并丢弃（并立即释放）的未渲染旧帧数。
        /// </summary>
        public long DroppedFrameCount
        {
            get
            {
                lock (_syncRoot)
                {
                    return _droppedFrameCount;
                }
            }
        }

        /// <summary>
        /// 累计立即直通渲染的帧数。
        /// </summary>
        public long ImmediateRenderCount
        {
            get
            {
                lock (_syncRoot)
                {
                    return _immediateRenderCount;
                }
            }
        }

        /// <summary>
        /// 累计经节流窗口到期后刷出的待命帧数。
        /// </summary>
        public long DeferredFlushCount
        {
            get
            {
                lock (_syncRoot)
                {
                    return _deferredFlushCount;
                }
            }
        }

        /// <summary>
        /// 当前是否存在尚未刷出的待命帧。
        /// </summary>
        public bool HasPendingFrame
        {
            get
            {
                lock (_syncRoot)
                {
                    return _pendingSnapshot != null;
                }
            }
        }

        private long _droppedFrameCount;
        private long _immediateRenderCount;
        private long _deferredFlushCount;

        /// <summary>
        /// 提交一帧并决定立即渲染还是合并暂存。
        /// </summary>
        /// <param name="snapshot">待显示帧快照；传入 null 表示清空画布，始终立即生效。</param>
        /// <param name="takeOwnership">是否由本门控/画布接管释放所有权。</param>
        /// <param name="delayRemainingMs">返回 <see cref="FrameSubmitDecision.Deferred"/> 时距离下次刷新的剩余毫秒数。</param>
        public FrameSubmitDecision Submit(VisionFrameSnapshot snapshot, bool takeOwnership, out long delayRemainingMs)
        {
            delayRemainingMs = 0L;
            VisionFrameSnapshot displacedToDispose = null;

            lock (_syncRoot)
            {
                if (_disposed)
                {
                    if (takeOwnership && snapshot != null)
                    {
                        displacedToDispose = snapshot;
                    }
                    else
                    {
                        return FrameSubmitDecision.RejectedDisposed;
                    }
                }
                else if (snapshot == null)
                {
                    // 清空画布（置 null）直接清空未渲染旧帧并立即执行，避免旧待命帧反向覆盖清空状态。
                    if (_pendingSnapshot != null && _pendingOwnsSnapshot)
                    {
                        displacedToDispose = _pendingSnapshot;
                        _droppedFrameCount++;
                    }

                    _pendingSnapshot = null;
                    _pendingOwnsSnapshot = false;
                    _hasRenderedOnce = true;
                    _lastRenderTimestampMs = _clockMs();
                    _immediateRenderCount++;
                }
                else
                {
                    long nowMs = _clockMs();
                    long elapsedMs = _hasRenderedOnce ? nowMs - _lastRenderTimestampMs : _throttleIntervalMs;
                    if (!_hasRenderedOnce || elapsedMs >= _throttleIntervalMs)
                    {
                        if (_pendingSnapshot != null && _pendingOwnsSnapshot)
                        {
                            displacedToDispose = _pendingSnapshot;
                            _droppedFrameCount++;
                        }

                        _pendingSnapshot = null;
                        _pendingOwnsSnapshot = false;
                        _hasRenderedOnce = true;
                        _lastRenderTimestampMs = nowMs;
                        _immediateRenderCount++;
                    }
                    else
                    {
                        // 处于节流窗口内：新帧覆盖待命槽，立即释放被覆盖的旧待命帧（如拥有所有权）。
                        if (_pendingSnapshot != null)
                        {
                            _droppedFrameCount++;
                            if (_pendingOwnsSnapshot && !ReferenceEquals(_pendingSnapshot, snapshot))
                            {
                                displacedToDispose = _pendingSnapshot;
                            }
                        }

                        _pendingSnapshot = snapshot;
                        _pendingOwnsSnapshot = takeOwnership;
                        delayRemainingMs = Math.Max(1L, _throttleIntervalMs - elapsedMs);
                        DisposeSnapshotSafely(displacedToDispose);
                        return FrameSubmitDecision.Deferred;
                    }
                }
            }

            if (_disposed)
            {
                DisposeSnapshotSafely(displacedToDispose);
                return FrameSubmitDecision.RejectedDisposed;
            }

            DisposeSnapshotSafely(displacedToDispose);
            return FrameSubmitDecision.RenderImmediately;
        }

        /// <summary>
        /// 节流定时器到期后取出最新待命帧；若无待命帧或已释放则返回 false。
        /// </summary>
        public bool TryTakePending(out VisionFrameSnapshot snapshot, out bool ownsSnapshot)
        {
            snapshot = null;
            ownsSnapshot = false;

            lock (_syncRoot)
            {
                if (_disposed || _pendingSnapshot == null)
                {
                    return false;
                }

                snapshot = _pendingSnapshot;
                ownsSnapshot = _pendingOwnsSnapshot;
                _pendingSnapshot = null;
                _pendingOwnsSnapshot = false;
                _hasRenderedOnce = true;
                _lastRenderTimestampMs = _clockMs();
                _deferredFlushCount++;
                return true;
            }
        }

        /// <summary>
        /// 清空并释放尚未渲染的待命帧（用于暂停或外部重置）。
        /// </summary>
        public void ClearPending()
        {
            VisionFrameSnapshot toDispose = null;
            lock (_syncRoot)
            {
                if (_pendingSnapshot != null && _pendingOwnsSnapshot)
                {
                    toDispose = _pendingSnapshot;
                }

                _pendingSnapshot = null;
                _pendingOwnsSnapshot = false;
            }

            DisposeSnapshotSafely(toDispose);
        }

        /// <summary>
        /// 终止门控并释放所有在途待命帧（幂等安全）。
        /// </summary>
        public void Dispose()
        {
            VisionFrameSnapshot toDispose = null;
            lock (_syncRoot)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (_pendingSnapshot != null && _pendingOwnsSnapshot)
                {
                    toDispose = _pendingSnapshot;
                }

                _pendingSnapshot = null;
                _pendingOwnsSnapshot = false;
            }

            DisposeSnapshotSafely(toDispose);
        }

        private static void DisposeSnapshotSafely(VisionFrameSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            try
            {
                snapshot.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("释放被节流覆盖的 VisionFrameSnapshot 失败：{0}", ex);
            }
        }
    }
}
