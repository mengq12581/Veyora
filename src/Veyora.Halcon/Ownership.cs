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

    /// <summary>项目会话拥有模型，所有借用结束后由会话释放。</summary>
    public sealed class HalconModelCache : IDisposable
    {
        private readonly Dictionary<string, HalconHandleGuard<HHandle>> _models = new Dictionary<string, HalconHandleGuard<HHandle>>(StringComparer.OrdinalIgnoreCase);

        private readonly HalconResourceBag _owners = new HalconResourceBag();

        private bool _closed;

        public OperationResult<HHandle> Borrow(string path, MatchingModelKind kind)
        {
            if (string.IsNullOrWhiteSpace(path))
                return OperationResult<HHandle>.Fail(OperationFailureKind.ValidationError, "MODEL_PATH_EMPTY", "模板路径为空。");

            try
            {
                lock (_models)
                {
                    if (_closed)
                        throw new ObjectDisposedException(nameof(HalconModelCache));
                    var key = kind + "|" + Path.GetFullPath(path);
                    if (!_models.TryGetValue(key, out var guard))
                    {
                        var loaded = new MatchingService().LoadModel(path, kind);
                        if (!loaded.IsSuccess)
                            return OperationResult<HHandle>.Fail(loaded.FailureKind, loaded.ErrorCode, loaded.Message);
                        guard = _owners.Own(loaded.Value);
                        _models.Add(key, guard);
                    }

                    return OperationResult<HHandle>.Ok(guard.Value);
                }
            }
            catch (ArgumentException ex)
            {
                return OperationResult<HHandle>.FromException(ex, "借用模板", OperationFailureKind.ValidationError);
            }
            catch (Exception ex)
            {
                return OperationResult<HHandle>.FromException(ex, "借用模板");
            }
        }

        public void Dispose()
        {
            lock (_models)
            {
                _closed = true;
                _models.Clear();
                _owners.Dispose();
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
