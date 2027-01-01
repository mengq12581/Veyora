using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Devices;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Platform.FlowAdapters
{
    /// <summary>
    /// 相机节点适配器：将 <see cref="IFrameCameraDevice"/>（离线文件或外置相机）与
    /// <see cref="IHalconImageService"/> 装配入 <see cref="FlowExecutor"/>。
    /// 缺图、不可读或采集硬件故障严格返回 <see cref="OperationFailureKind.DeviceFault"/>，
    /// 图像句柄交由 <see cref="TypedDataBus"/> 以 <c>takeOwnership: true</c> 统一托管释放。
    /// </summary>
    public sealed class CameraNodeHandler : IFlowNodeHandler
    {
        private const int DefaultCaptureTimeoutMs = 5000;

        private readonly IHalconImageService _imageService;
        private readonly string _projectBaseDirectory;
        private readonly Func<string, CameraNodeParams, IFrameCameraDevice> _cameraResolver;
        private readonly int _captureTimeoutMs;

        /// <summary>
        /// 初始化相机节点适配器。
        /// </summary>
        public CameraNodeHandler(
            IHalconImageService imageService,
            string projectBaseDirectory = null,
            Func<string, CameraNodeParams, IFrameCameraDevice> cameraResolver = null,
            int captureTimeoutMs = DefaultCaptureTimeoutMs)
        {
            _imageService = imageService ?? throw new ArgumentNullException(nameof(imageService));
            _projectBaseDirectory = projectBaseDirectory;
            _cameraResolver = cameraResolver;
            _captureTimeoutMs = captureTimeoutMs > 0 ? captureTimeoutMs : DefaultCaptureTimeoutMs;
        }

        /// <inheritdoc />
        public string ToolTypeId => ToolTypeIds.Camera;

        /// <inheritdoc />
        public async Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("图像采集已取消。");
            }

            OperationResult<CameraNodeParams> bound = NodeParameterBinder.BindCamera(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message);
            }

            CameraNodeParams parameters = bound.Value;
            string baseDir = PlatformFlowHelpers.ResolveBaseDirectory(request.Overrides, _projectBaseDirectory);

            OperationResult<CapturedFrame> captureResult;
            if (IsOfflineSource(parameters.Source))
            {
                captureResult = await CaptureOfflineAsync(request, parameters, baseDir, ct).ConfigureAwait(false);
            }
            else if (_cameraResolver != null)
            {
                IFrameCameraDevice device = _cameraResolver(request.NodeName, parameters);
                if (device == null)
                {
                    return OperationResult.Fail(
                        OperationFailureKind.DeviceFault,
                        PlatformFlowErrorCodes.CameraCaptureFailed,
                        "节点 " + request.NodeName + " 未找到对应相机设备：" + parameters.CameraNo);
                }

                captureResult = await device.CaptureFrameAsync(_captureTimeoutMs, ct).ConfigureAwait(false);
            }
            else
            {
                return OperationResult.Fail(
                    OperationFailureKind.DeviceFault,
                    PlatformFlowErrorCodes.CameraUnsupportedSource,
                    "节点 " + request.NodeName + " 不支持的图像源：" + parameters.Source);
            }

            if (!captureResult.IsSuccess)
            {
                if (captureResult.FailureKind == OperationFailureKind.UserCanceled)
                {
                    return OperationResult.Canceled(captureResult.Message);
                }

                // 缺图、不可读、超时或相机故障在采图节点一律归为 DeviceFault，触发立即止损。
                return OperationResult.Fail(
                    OperationFailureKind.DeviceFault,
                    string.IsNullOrWhiteSpace(captureResult.ErrorCode) ? PlatformFlowErrorCodes.CameraCaptureFailed : captureResult.ErrorCode,
                    captureResult.Message);
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult.Canceled("图像采集已取消。");
            }

            CapturedFrame frame = captureResult.Value;
            OperationResult<HalconObjectGuard<HImage>> imageResult = CreateHalconImage(frame);
            if (!imageResult.IsSuccess)
            {
                return OperationResult.Fail(
                    OperationFailureKind.DeviceFault,
                    PlatformFlowErrorCodes.CameraImageReadFailed,
                    "节点 " + request.NodeName + " 构建 HALCON 图像失败：" + imageResult.Message);
            }

            HalconObjectGuard<HImage> guard = imageResult.Value;
            try
            {
                guard.Value.GetImageSize(out int width, out int height);
                string nodeName = request.RuntimeNodeKey;
                request.DataBus.Set<HalconObjectGuard<HImage>>(nodeName, PlatformFlowPorts.Image, guard, takeOwnership: true);
                request.DataBus.Set<CapturedFrameInfo>(nodeName, PlatformFlowPorts.FrameInfo, frame.Metadata);
                request.DataBus.Set<string>(nodeName, PlatformFlowPorts.SourcePath, frame.SourceFilePath ?? string.Empty);
                request.DataBus.Set<int>(nodeName, PlatformFlowPorts.Width, width);
                request.DataBus.Set<int>(nodeName, PlatformFlowPorts.Height, height);
                return OperationResult.Ok();
            }
            catch (Exception ex)
            {
                guard.Dispose();
                return OperationResult.FromException(ex, "发布采图结果 " + request.NodeName, OperationFailureKind.DeviceFault);
            }
        }

        private async Task<OperationResult<CapturedFrame>> CaptureOfflineAsync(
            FlowNodeExecutionRequest request,
            CameraNodeParams parameters,
            string baseDir,
            CancellationToken ct)
        {
            bool isDirectoryMode = string.Equals(parameters.Source, "文件目录", StringComparison.Ordinal)
                || string.Equals(parameters.Source, "Directory", StringComparison.OrdinalIgnoreCase);

            string rawPath = isDirectoryMode ? parameters.Directory : parameters.ImagePath;
            string resolvedPath = PlatformFlowHelpers.ResolvePath(rawPath, baseDir);
            if (string.IsNullOrWhiteSpace(resolvedPath))
            {
                return OperationResult<CapturedFrame>.Fail(
                    OperationFailureKind.DeviceFault,
                    CameraErrorCodes.FileNotFound,
                    "节点 " + request.NodeName + " 未配置离线图像路径。");
            }

            if (isDirectoryMode && _cameraResolver != null)
            {
                IFrameCameraDevice persistent = _cameraResolver(request.NodeName, parameters);
                if (persistent != null)
                {
                    return await persistent.CaptureFrameAsync(_captureTimeoutMs, ct).ConfigureAwait(false);
                }
            }

            using (var camera = new OfflineFileCameraDevice(request.NodeName, resolvedPath, null, request.Logger, request.Clock))
            {
                OperationResult opened = await camera.OpenAsync(ct).ConfigureAwait(false);
                if (!opened.IsSuccess)
                {
                    return OperationResult<CapturedFrame>.Fail(opened.FailureKind, opened.ErrorCode, opened.Message);
                }

                return await camera.CaptureFrameAsync(_captureTimeoutMs, ct).ConfigureAwait(false);
            }
        }

        private OperationResult<HalconObjectGuard<HImage>> CreateHalconImage(CapturedFrame frame)
        {
            if (frame == null)
            {
                return OperationResult<HalconObjectGuard<HImage>>.Fail(
                    OperationFailureKind.DeviceFault,
                    PlatformFlowErrorCodes.CameraImageReadFailed,
                    "采集帧为空。");
            }

            if (frame.PixelFormat == PixelFormatKind.FileReference)
            {
                if (string.IsNullOrWhiteSpace(frame.SourceFilePath) || !File.Exists(frame.SourceFilePath))
                {
                    return OperationResult<HalconObjectGuard<HImage>>.Fail(
                        OperationFailureKind.DeviceFault,
                        CameraErrorCodes.FileNotFound,
                        "离线图像文件不存在：" + frame.SourceFilePath);
                }

                return _imageService.ReadImageFromFile(frame.SourceFilePath);
            }

            if (frame.PixelFormat == PixelFormatKind.Mono8)
            {
                return _imageService.CreateFromMono8Buffer(
                    frame.PixelBuffer,
                    frame.Metadata.WidthPx,
                    frame.Metadata.HeightPx);
            }

            return OperationResult<HalconObjectGuard<HImage>>.Fail(
                OperationFailureKind.DeviceFault,
                CameraErrorCodes.UnsupportedPixelFormat,
                "暂不支持的像素格式：" + frame.PixelFormat);
        }

        private static bool IsOfflineSource(string source)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                return true;
            }

            return string.Equals(source, "指定图像", StringComparison.Ordinal)
                || string.Equals(source, "文件目录", StringComparison.Ordinal)
                || string.Equals(source, "File", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "Directory", StringComparison.OrdinalIgnoreCase);
        }
    }
}
