using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Halcon;

namespace Veyora.Station6418.Wpf.ViewModels.History
{
    /// <summary>历史追溯页快捷日期选项。</summary>
    public enum HistoryDatePreset
    {
        /// <summary>今日（00:00 起至明日 00:00 前）。</summary>
        Today = 0,

        /// <summary>近 7 天（默认，今日往前 6 天至今日结束）。</summary>
        Last7Days = 1,

        /// <summary>近 30 天（今日往前 29 天至今日结束）。</summary>
        Last30Days = 2,

        /// <summary>自定义起止日期。</summary>
        Custom = 3
    }

    /// <summary>
    /// 历史追溯页外壳适配契约：由宿主决定如何安全打开归档目录（探测存在性后调用 Shell）。
    /// 抽象后可单测，不弹任何错误对话框。
    /// </summary>
    public interface IHistoryShellAdapter
    {
        /// <summary>尝试打开归档根目录；目录缺失返回显式失败而非异常。</summary>
        OperationResult OpenArchiveDirectory(string archiveRoot);
    }

    /// <summary>
    /// 历史追溯页归档图像加载契约：按需从归档轮次目录读取 PNG/JPG 并返回独立持有的帧快照。
    /// 调用方负责在代次过期或替换时释放返回的快照。
    /// </summary>
    public interface IHistoryImageLoader
    {
        /// <summary>加载指定路径图像为独立帧快照。</summary>
        Task<OperationResult<VisionFrameSnapshot>> LoadAsync(string imagePath, CancellationToken ct);
    }

    /// <summary>
    /// 默认归档图像加载器：在后台线程调用 HALCON 18.11 读取图像并复制为 <see cref="VisionFrameSnapshot"/>。
    /// 加载前检查取消令牌，取消后立刻释放临时 HALCON 句柄，零非托管句柄滞留。
    /// </summary>
    public sealed class HalconHistoryImageLoader : IHistoryImageLoader
    {
        private readonly IHalconImageService _imageService;

        /// <summary>使用默认 HALCON 图像服务构造加载器。</summary>
        public HalconHistoryImageLoader()
            : this(new HalconImageService())
        {
        }

        /// <summary>注入自定义 HALCON 图像服务（用于单测替代）。</summary>
        public HalconHistoryImageLoader(IHalconImageService imageService)
        {
            _imageService = imageService ?? new HalconImageService();
        }

        /// <inheritdoc />
        public Task<OperationResult<VisionFrameSnapshot>> LoadAsync(string imagePath, CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult<VisionFrameSnapshot>.Canceled("已取消加载归档图像"));
            }

            return Task.Run(() => LoadCore(imagePath, ct), ct);
        }

        private OperationResult<VisionFrameSnapshot> LoadCore(string imagePath, CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return OperationResult<VisionFrameSnapshot>.Canceled("已取消加载归档图像");
            }

            if (string.IsNullOrWhiteSpace(imagePath))
            {
                return OperationResult<VisionFrameSnapshot>.Fail(
                    OperationFailureKind.ValidationError,
                    "HISTORY_IMAGE_PATH_EMPTY",
                    "归档图像路径为空");
            }

            if (!File.Exists(imagePath))
            {
                return OperationResult<VisionFrameSnapshot>.Fail(
                    OperationFailureKind.ValidationError,
                    "HISTORY_IMAGE_NOT_FOUND",
                    "归档图像不存在：" + imagePath);
            }

            OperationResult<HalconObjectGuard<HImage>> read = _imageService.ReadImageFromFile(imagePath);
            if (!read.IsSuccess)
            {
                return OperationResult<VisionFrameSnapshot>.Fail(read.FailureKind, read.ErrorCode, read.Message);
            }

            using (HalconObjectGuard<HImage> guard = read.Value)
            {
                if (ct.IsCancellationRequested)
                {
                    return OperationResult<VisionFrameSnapshot>.Canceled("已取消加载归档图像");
                }

                OperationResult<VisionFrameSnapshot> snapshot = VisionFrameSnapshot.CreateOwnedCopy(
                    guard.Value,
                    "HistoryArchive");
                if (!snapshot.IsSuccess)
                {
                    return OperationResult<VisionFrameSnapshot>.Fail(
                        snapshot.FailureKind,
                        snapshot.ErrorCode,
                        snapshot.Message);
                }

                return snapshot;
            }
        }
    }

    /// <summary>
    /// 默认归档目录 Shell 适配器：先校验目录真实存在，再以资源管理器打开；任何异常都映射为显式失败结果。
    /// </summary>
    public sealed class SystemHistoryShellAdapter : IHistoryShellAdapter
    {
        /// <inheritdoc />
        public OperationResult OpenArchiveDirectory(string archiveRoot)
        {
            if (string.IsNullOrWhiteSpace(archiveRoot))
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "HISTORY_ROOT_EMPTY",
                    "归档根目录未配置，无法打开归档目录");
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(archiveRoot);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "HISTORY_ROOT_INVALID",
                    "归档根目录非法：" + ex.Message);
            }

            if (!Directory.Exists(fullPath))
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "HISTORY_ROOT_NOT_FOUND",
                    "归档目录不存在：" + fullPath);
            }

            try
            {
                var info = new ProcessStartInfo("explorer.exe", "\"" + fullPath + "\"")
                {
                    UseShellExecute = true
                };
                Process process = Process.Start(info);
                if (process != null)
                {
                    process.Dispose();
                }

                return OperationResult.Ok();
            }
            catch (Exception ex)
            {
                return OperationResult.FromException(ex, "打开归档目录", OperationFailureKind.DeviceFault);
            }
        }
    }
}
