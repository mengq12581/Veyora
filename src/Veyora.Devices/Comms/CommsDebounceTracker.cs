using System;
using System.Collections.Generic;

using Veyora.Core.Contracts;

namespace Veyora.Devices.Comms
{
    /// <summary>
    /// 通信抖动去抖跟踪器：基于注入的 <see cref="IClock"/> 判定同一键在去抖窗口内是否重复，零线程休眠。
    /// 重复事件不延长窗口（固定窗口）；时钟回拨按仍在窗口内处理。
    /// </summary>
    public sealed class CommsDebounceTracker
    {
        private readonly int _windowMs;
        private readonly IClock _clock;
        private readonly Dictionary<string, DateTimeOffset> _lastAccepted = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        private readonly object _gate = new object();

        /// <summary>
        /// 初始化去抖跟踪器。
        /// </summary>
        /// <param name="windowMs">去抖窗口（毫秒），0 表示始终接受，负数非法。</param>
        /// <param name="clock">可注入时钟；为 null 时使用系统时钟。</param>
        public CommsDebounceTracker(int windowMs, IClock clock = null)
        {
            if (windowMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(windowMs), "去抖窗口不能为负数。");
            }

            _windowMs = windowMs;
            _clock = clock ?? SystemClock.Instance;
        }

        /// <summary>
        /// 去抖窗口（毫秒）。
        /// </summary>
        public int WindowMs => _windowMs;

        /// <summary>
        /// 当前正在跟踪的键数量。
        /// </summary>
        public int TrackedKeyCount
        {
            get
            {
                lock (_gate)
                {
                    return _lastAccepted.Count;
                }
            }
        }

        /// <summary>
        /// 判定并记录：首次出现或距上次接受已超过窗口时返回 true，否则返回 false 且不延长窗口。
        /// </summary>
        public bool ShouldAccept(string key)
        {
            ValidateKey(key);
            lock (_gate)
            {
                DateTimeOffset now = _clock.UtcNow;
                DateTimeOffset last;
                if (_lastAccepted.TryGetValue(key, out last) && _windowMs > 0)
                {
                    TimeSpan elapsed = now - last;
                    if (elapsed < TimeSpan.Zero || elapsed.TotalMilliseconds < _windowMs)
                    {
                        return false;
                    }
                }

                _lastAccepted[key] = now;
                return true;
            }
        }

        /// <summary>
        /// 只读判定指定键当前是否仍在去抖窗口内。
        /// </summary>
        public bool IsWithinWindow(string key)
        {
            ValidateKey(key);
            lock (_gate)
            {
                if (_windowMs <= 0)
                {
                    return false;
                }

                DateTimeOffset last;
                if (!_lastAccepted.TryGetValue(key, out last))
                {
                    return false;
                }

                TimeSpan elapsed = _clock.UtcNow - last;
                return elapsed < TimeSpan.Zero || elapsed.TotalMilliseconds < _windowMs;
            }
        }

        /// <summary>
        /// 移除单个键的跟踪记录。
        /// </summary>
        public bool Reset(string key)
        {
            ValidateKey(key);
            lock (_gate)
            {
                return _lastAccepted.Remove(key);
            }
        }

        /// <summary>
        /// 清空全部跟踪记录。
        /// </summary>
        public void Clear()
        {
            lock (_gate)
            {
                _lastAccepted.Clear();
            }
        }

        private static void ValidateKey(string key)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("去抖键不能为空。", nameof(key));
            }
        }
    }
}
