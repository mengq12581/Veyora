using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Overlay;

namespace Veyora.Halcon
{
    internal static class Kernel
    {
        internal static void Require(bool valid, string message)
        {
            if (!valid)
                throw new ArgumentException(message);
        }

        internal static void Finite(params double[] values)
        {
            Require(values.All(x => !double.IsNaN(x) && !double.IsInfinity(x)), "参数必须为有限数。");
        }

        internal static void Input(HImage image, object request)
        {
            Require(image != null && image.IsInitialized() && request != null, "图像或参数无效。");
        }

        internal static T Publish<T>(T resource, Action<T> initialize)
            where T : IDisposable
        {
            try
            {
                initialize(resource);
                return resource;
            }
            catch
            {
                resource.Dispose();
                throw;
            }
        }

        internal static OperationResult<T> Run<T>(string context, Func<T> execute)
        {
            try
            {
                HalconRuntime.EnsureInitialized();
                return OperationResult<T>.Ok(execute());
            }
            catch (ArgumentException ex)
            {
                return OperationResult<T>.FromException(ex, context, OperationFailureKind.ValidationError);
            }
            catch (Exception ex)
            {
                return OperationResult<T>.FromException(ex, context);
            }
        }

        internal static double Round(double value, bool enabled) => enabled ? Math.Round(value, 4, MidpointRounding.ToEven) : value;
    }

    /// <summary>18.11 模型均派生自 HHandle。借用者必须在所有者释放前停止使用。</summary>
    public sealed class HalconHandleGuard<THandle> : IDisposable where THandle : HHandle
    {
        private THandle _handle;
        private int _disposed;

        public HalconHandleGuard(THandle handle)
        {
            _handle = handle ?? throw new ArgumentNullException(nameof(handle));
        }

        public bool HasValue => Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _handle) != null;

        public THandle Value
        {
            get
            {
                if (Volatile.Read(ref _disposed) != 0)
                    throw new ObjectDisposedException(nameof(HalconHandleGuard<THandle>));
                var current = Volatile.Read(ref _handle);
                if (current == null)
                    throw new ObjectDisposedException(nameof(HalconHandleGuard<THandle>));
                return current;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            Interlocked.Exchange(ref _handle, null)?.Dispose();
        }
    }

    /// <summary>单轮资源栈，释放失败仍清理后续项，最终一起报告。</summary>
    public sealed class HalconResourceBag : IDisposable
    {
        private readonly Stack<IDisposable> _owned = new Stack<IDisposable>();

        private bool _closed;

        public int ActiveGuards
        {
            get
            {
                lock (_owned)
                    return _owned.Count;
            }
        }

        public T Own<T>(T resource)
            where T : class, IDisposable
        {
            lock (_owned)
            {
                if (_closed)
                    throw new ObjectDisposedException(nameof(HalconResourceBag));
                _owned.Push(resource ?? throw new ArgumentNullException(nameof(resource)));
                return resource;
            }
        }

        public void Dispose()
        {
            IDisposable[] items;
            lock (_owned)
            {
                if (_closed)
                    return;
                _closed = true;
                items = _owned.ToArray();
                _owned.Clear();
            }

            var errors = new List<Exception>();
            foreach (var item in items)
            {
                try
                {
                    item.Dispose();
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }

            if (errors.Count != 0)
                throw new AggregateException(errors);
        }
    }

    /// <summary>项目会话按绝对路径和模型种类缓存句柄。替换文件成功后须显式失效。</summary>
    public sealed class HalconModelCache : IDisposable
    {
        private readonly Dictionary<string, Dictionary<MatchingModelKind, Entry>> _models =
            new Dictionary<string, Dictionary<MatchingModelKind, Entry>>(StringComparer.OrdinalIgnoreCase);

        private readonly List<Entry> _retiredBorrows = new List<Entry>();
        private bool _closed;

        private sealed class Entry
        {
            public Entry(HalconHandleGuard<HHandle> guard)
            {
                Guard = guard;
            }

            public HalconHandleGuard<HHandle> Guard { get; }
            public int LeaseCount { get; set; }
            public bool IsBorrowed { get; set; }
            public bool IsRetired { get; set; }
        }

        /// <summary>调用方用 using 覆盖整个算子调用，不得自行释放句柄或在归还后访问。</summary>
        public sealed class ModelLease : IDisposable
        {
            private Action _release;
            private readonly HHandle _value;

            internal ModelLease(HHandle value, Action release)
            {
                _value = value;
                _release = release;
            }

            public HHandle Value => Volatile.Read(ref _release) != null
                ? _value : throw new ObjectDisposedException(nameof(ModelLease));

            public void Dispose()
            {
                Interlocked.Exchange(ref _release, null)?.Invoke();
            }
        }

        /// <summary>兼容旧调用方。裸借用没有归还通知，该代句柄至少保留到会话关闭。</summary>
        public OperationResult<HHandle> Borrow(string path, MatchingModelKind kind)
        {
            return Acquire(path, kind, entry =>
            {
                entry.IsBorrowed = true;
                return entry.Guard.Value;
            });
        }

        /// <summary>新调用方按次租用。失效或关闭不影响在途租约。</summary>
        public OperationResult<ModelLease> Rent(string path, MatchingModelKind kind)
        {
            return Acquire(path, kind, entry =>
            {
                var lease = new ModelLease(entry.Guard.Value, () => Release(entry));
                entry.LeaseCount++;
                return lease;
            });
        }

        private OperationResult<T> Acquire<T>(string path, MatchingModelKind kind, Func<Entry, T> acquire)
        {
            if (string.IsNullOrWhiteSpace(path))
                return OperationResult<T>.Fail(OperationFailureKind.ValidationError, "MODEL_PATH_EMPTY", "模板路径为空。");

            try
            {
                string fullPath = Path.GetFullPath(path);
                lock (_models)
                {
                    if (_closed)
                        throw new ObjectDisposedException(nameof(HalconModelCache));

                    _models.TryGetValue(fullPath, out var kinds);
                    if (kinds == null || !kinds.TryGetValue(kind, out var entry))
                    {
                        var loaded = new MatchingService().LoadModel(fullPath, kind);
                        if (!loaded.IsSuccess)
                            return OperationResult<T>.Fail(loaded.FailureKind, loaded.ErrorCode, loaded.Message);

                        if (kinds == null)
                        {
                            kinds = new Dictionary<MatchingModelKind, Entry>();
                            _models.Add(fullPath, kinds);
                        }

                        entry = new Entry(loaded.Value);
                        kinds.Add(kind, entry);
                    }

                    return OperationResult<T>.Ok(acquire(entry));
                }
            }
            catch (ArgumentException ex)
            {
                return OperationResult<T>.FromException(ex, "借用模板", OperationFailureKind.ValidationError);
            }
            catch (Exception ex)
            {
                return OperationResult<T>.FromException(ex, "借用模板");
            }
        }

        /// <summary>移除该路径所有种类的当前代。未缓存或已关闭时返回 false。</summary>
        public bool Invalidate(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("模板路径为空。", nameof(path));

            string fullPath = Path.GetFullPath(path);
            using (var cleanup = new HalconResourceBag())
            {
                lock (_models)
                {
                    if (!_models.TryGetValue(fullPath, out var kinds))
                        return false;

                    _models.Remove(fullPath);
                    foreach (var entry in kinds.Values)
                        Retire(entry, cleanup);
                }
            }

            return true;
        }

        // 仅在锁内移交所有权。原生释放在锁外执行，旧代归还不再按路径查找新代。
        private void Retire(Entry entry, HalconResourceBag cleanup)
        {
            entry.IsRetired = true;
            if (entry.IsBorrowed && !_closed)
                _retiredBorrows.Add(entry);
            else if (entry.LeaseCount == 0)
                cleanup.Own(entry.Guard);
        }

        private void Release(Entry entry)
        {
            lock (_models)
            {
                entry.LeaseCount--;
                if (entry.LeaseCount != 0 || !entry.IsRetired || (entry.IsBorrowed && !_closed))
                    return;
            }

            entry.Guard.Dispose();
        }

        public void Dispose()
        {
            using (var cleanup = new HalconResourceBag())
            {
                lock (_models)
                {
                    if (_closed)
                        return;

                    _closed = true;
                    foreach (var kinds in _models.Values)
                    {
                        foreach (var entry in kinds.Values)
                            Retire(entry, cleanup);
                    }

                    _models.Clear();
                    foreach (var entry in _retiredBorrows)
                        Retire(entry, cleanup);
                    _retiredBorrows.Clear();
                }
            }
        }
    }

    /// <summary>独立复制像素。显示域展开只作用于副本，保留算法输入掩膜。</summary>
    public sealed class VisionFrameSnapshot : IDisposable
    {
        public string SourceNodeName { get; private set; }

        public int WidthPx { get; private set; }

        public int ChannelCount { get; private set; }

        public int HeightPx { get; private set; }

        public double ScaleXPxToMm { get; private set; }

        public double ScaleYPxToMm { get; private set; }

        public bool HasReducedDomain { get; private set; }

        public IReadOnlyList<OverlayShapeDescriptor> Overlays { get; private set; }

        public IReadOnlyList<OverlayTextDescriptor> Texts { get; private set; }

        private VisionFrameSnapshot()
        {
        }

        public static OperationResult<VisionFrameSnapshot> CreateOwnedCopy(
            HImage source,
            string sourceNodeName,
            IReadOnlyList<OverlayShapeDescriptor> overlays = null,
            IReadOnlyList<OverlayTextDescriptor> texts = null,
            bool normalizeDisplayDomain = false,
            double scaleXPxToMm = 1,
            double scaleYPxToMm = 1) => Kernel.Run("复制帧", () =>
        {
            Kernel.Input(source, sourceNodeName);
            Kernel.Finite(scaleXPxToMm, scaleYPxToMm);
            Kernel.Require(scaleXPxToMm > 0 && scaleYPxToMm > 0, "像素当量必须为正数。");
            source.GetImageSize(out int width, out int height);
            using (var domain = source.GetDomain())
            {
                var frame = new VisionFrameSnapshot
                {
                    ChannelCount = source.CountChannels(),
                    WidthPx = width,
                    HeightPx = height,
                    SourceNodeName = sourceNodeName,
                    ScaleXPxToMm = scaleXPxToMm,
                    ScaleYPxToMm = scaleYPxToMm,
                    HasReducedDomain = !normalizeDisplayDomain && domain.Area != (long)width * height,
                    Overlays = Array.AsReadOnly((overlays ?? Array.Empty<OverlayShapeDescriptor>()).ToArray()),
                    Texts = Array.AsReadOnly((texts ?? Array.Empty<OverlayTextDescriptor>()).ToArray())
                };
                using (var full = normalizeDisplayDomain ? source.FullDomain() : null)
                    frame._image = (full ?? source).CopyImage();
                return frame;
            }
        });

        private HImage _image;

        public HImage Image => Volatile.Read(ref _image) ?? throw new ObjectDisposedException(nameof(VisionFrameSnapshot));

        public void Dispose() => Interlocked.Exchange(ref _image, null)?.Dispose();
    }
}
