using System;
using System.Threading;
using Veyora.Core;
using Veyora.Station6418.Domain.Archive;

namespace Veyora.Station6418.Wpf.Services
{
    /// <summary>共享定时巡检与轮次边界复查，探测失败时禁止继续归档。</summary>
    public sealed class DiskMonitorService : IDisposable
    {
        private readonly Func<OperationResult<DiskCapacityInfo>> _probe;
        private readonly Timer _timer;
        private readonly object _sync = new object();
        private volatile DiskCapacityInfo _current;
        private bool _disposed;

        public DiskMonitorService(Func<OperationResult<DiskCapacityInfo>> probe, int intervalMs = 10000)
        {
            _probe = probe ?? throw new ArgumentNullException(nameof(probe));
            Refresh();
            _timer = new Timer(_ => Refresh(), null, intervalMs, intervalMs);
        }

        public event Action Changed;
        public DiskCapacityInfo Current => _current;
        public bool IsDiskFull => _current?.IsFull ?? true;
        public bool IsDiskWarning => _current?.IsWarning ?? false;
        public string LastError { get; private set; }

        public void Refresh()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;
                try
                {
                    var result = _probe();
                    _current = result.IsSuccess ? result.Value : null;
                    LastError = result.IsSuccess ? null : result.Message;
                }
                catch (Exception ex)
                {
                    _current = null;
                    LastError = ex.Message;
                }
            }
            Changed?.Invoke();
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
                _current = null;
                _timer.Dispose();
                Changed = null;
            }
        }
    }
}
