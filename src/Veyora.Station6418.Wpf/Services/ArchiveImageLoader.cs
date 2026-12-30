using System;
using System.Threading;
using System.Threading.Tasks;
using Veyora.Core;
using Veyora.Halcon;

namespace Veyora.Station6418.Wpf.Services
{
    /// <summary>同一代次可并行加载锁前、锁后两图。成功返回时快照所有权转给调用者。</summary>
    public sealed class ArchiveImageLoader : IDisposable
    {
        private readonly IHalconImageService _images;
        private long _version;
        private volatile bool _disposed;

        public ArchiveImageLoader(IHalconImageService images = null)
        {
            _images = images ?? new HalconImageService();
        }

        public long BeginSelection() => Interlocked.Increment(ref _version);

        public bool IsCurrent(long selectionVersion)
            => !_disposed && selectionVersion == Interlocked.Read(ref _version);

        public Task<OperationResult<VisionFrameSnapshot>> LoadAsync(string path, long selectionVersion,
            CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                if (ct.IsCancellationRequested || !IsCurrent(selectionVersion))
                    return OperationResult<VisionFrameSnapshot>.Canceled();
                var read = _images.ReadImageFromFile(path);
                if (!read.IsSuccess)
                    return OperationResult<VisionFrameSnapshot>.Fail(read.FailureKind, read.ErrorCode, read.Message);
                using (var image = read.Value)
                {
                    var copy = VisionFrameSnapshot.CreateOwnedCopy(image.Value, path);
                    if (!ct.IsCancellationRequested && IsCurrent(selectionVersion))
                        return copy;
                    copy.Value?.Dispose();
                    return OperationResult<VisionFrameSnapshot>.Canceled();
                }
            });
        }

        public void Dispose()
        {
            _disposed = true;
            BeginSelection();
        }
    }
}
