using System;
using System.IO;

using HalconDotNet;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Platform.FlowAdapters
{
    /// <summary>
    /// 通用工具流程数据总线标准端口名常量，与既有迁移工程链接名严格对齐。
    /// 工站专属端口由各扩展包自行定义，不进入平台层。
    /// </summary>
    public static class PlatformFlowPorts
    {
        public const string Image = "Image";
        public const string FrameInfo = "FrameInfo";
        public const string SourcePath = "SourcePath";
        public const string Width = "Width";
        public const string Height = "Height";

        public const string Coord = "Coord";
        public const string X = "X";
        public const string Y = "Y";
        public const string Phi = "Phi";
        public const string Score = "Score";
        public const string Scale = "Scale";

        public const string OffsetX = "OffsetX";
        public const string OffsetY = "OffsetY";
        public const string OffsetPhi = "OffsetPhi";
        public const string HomMat2D = "HomMat2D";
        public const string CorrectionMat2D = "CorrectionMat2D";

        public const string CenterX = "CenterX";
        public const string CenterY = "CenterY";
        public const string Radius = "Radius";
        public const string Circle = "Circle";
        public const string IsNoFit = "IsNoFit";
        public const string EdgePointCount = "EdgePointCount";
        public const string Overlays = "Overlays";

        public const string Roi = "ROI";
        public const string RoiShape = "RoiShape";

        public const string Mean = "Mean";
        public const string Max = "Max";
        public const string Min = "Min";
        public const string ValidArea = "ValidArea";
        public const string Area = "Area";
        public const string GrayRange = "GrayRange";

        public const string Result = "Result";

        public const string ScaleX = "ScaleX";
        public const string ScaleY = "ScaleY";
        public const string Rms = "Rms";
        public const string ValidDotCount = "ValidDotCount";
        public const string BoardPoints = "BoardPoints";

        public const string PixelToRobotMat = "PixelToRobotMat";
        public const string RotationMat = "RotationMat";
        public const string RotationCenterX = "RotationCenterX";
        public const string RotationCenterY = "RotationCenterY";
        public const string RotationDeg = "RotationDeg";
        public const string TiltDeg = "TiltDeg";

        public const string Matrix = "Matrix";
        public const string OutX = "OutX";
        public const string OutY = "OutY";
    }

    /// <summary>通用工具适配器统一错误码常量，供上层编排与诊断识别失败语义。</summary>
    public static class PlatformFlowErrorCodes
    {
        public const string UpstreamImageMissing = "UPSTREAM_IMAGE_MISSING";
        public const string UpstreamLinkMissing = "UPSTREAM_LINK_MISSING";
        public const string CircleNoFit = "CIRCLE_NO_FIT";
        public const string CircleFitFailed = "CIRCLE_FIT_FAILED";
        public const string CircleImageSizeMismatch = "CIRCLE_IMAGE_SIZE_MISMATCH";
        public const string MatchingFailed = "MATCHING_FAILED";
        public const string MatchingRoiMissing = "MATCHING_ROI_MISSING";
        public const string MatchingModelMissing = "MATCHING_MODEL_MISSING";
        public const string PositionCorrectionFailed = "POSITION_CORRECTION_FAILED";
        public const string CreateRoiFailed = "CREATE_ROI_FAILED";
        public const string LumaCheckFailed = "LUMA_CHECK_FAILED";
        public const string CameraCaptureFailed = "CAMERA_CAPTURE_FAILED";
        public const string CameraImageReadFailed = "CAMERA_IMAGE_READ_FAILED";
        public const string CameraUnsupportedSource = "CAMERA_UNSUPPORTED_SOURCE";
        public const string MeasureCalibFailed = "MEASURE_CALIB_FAILED";
        public const string CalibCoordFailed = "CALIB_COORD_FAILED";
        public const string AffineTransformFailed = "AFFINE_TRANSFORM_FAILED";
    }

    /// <summary>通用运行环境覆盖键常量。</summary>
    public static class PlatformAmbientKeys
    {
        public const string ProjectBaseDirectory = "ProjectBaseDirectory";
    }

    /// <summary>
    /// 通用流程适配器公共辅助：安全借用总线图像、解析相对路径与占位链接判断。
    /// </summary>
    public static class PlatformFlowHelpers
    {
        /// <summary>旧工程中表示“尚未配置链接”的占位文本。</summary>
        public const string LinkSentinel = "数据链接";

        /// <summary>判断参数链接是否为空或旧工程占位文本（"数据链接"/"链接数据"）。</summary>
        public static bool IsUnconfiguredLink(string link)
        {
            if (string.IsNullOrWhiteSpace(link))
            {
                return true;
            }

            string trimmed = link.Trim();
            return string.Equals(trimmed, LinkSentinel, StringComparison.Ordinal)
                || string.Equals(trimmed, "链接数据", StringComparison.Ordinal);
        }

        /// <summary>
        /// 解析 "节点名:端口名" 形式的链接；占位文本、空值或缺少单冒号时返回 false。
        /// </summary>
        public static bool TrySplitLink(string link, out string nodeName, out string portName)
        {
            nodeName = null;
            portName = null;
            if (IsUnconfiguredLink(link))
            {
                return false;
            }

            string trimmed = link.Trim();
            int colon = trimmed.IndexOf(':');
            if (colon <= 0 || colon >= trimmed.Length - 1)
            {
                return false;
            }

            nodeName = trimmed.Substring(0, colon).Trim();
            portName = trimmed.Substring(colon + 1).Trim();
            return nodeName.Length > 0 && portName.Length > 0;
        }

        /// <summary>
        /// 从数据总线借用 HImage 只读引用；下游算子严禁释放借用的图像。
        /// </summary>
        public static bool TryBorrowImage(TypedDataBus bus, string link, out HImage image)
        {
            image = null;
            if (bus == null)
            {
                return false;
            }

            string nodeName;
            string portName;
            if (!TrySplitLink(link, out nodeName, out portName))
            {
                return false;
            }

            HalconObjectGuard<HImage> guard;
            if (!bus.TryGet<HalconObjectGuard<HImage>>(nodeName, portName, out guard) || guard == null || !guard.HasValue)
            {
                return false;
            }

            HImage borrowed = guard.Value;
            if (borrowed == null || !borrowed.IsInitialized())
            {
                return false;
            }

            image = borrowed;
            return true;
        }

        /// <summary>
        /// 读取运行期环境键 <see cref="PlatformAmbientKeys.ProjectBaseDirectory"/>，缺省时回退构造期基准目录。
        /// </summary>
        public static string ResolveBaseDirectory(FlowRunOverrides overrides, string defaultBaseDirectory)
        {
            string ambientBase;
            if (overrides != null && overrides.TryGetAmbientValue<string>(PlatformAmbientKeys.ProjectBaseDirectory, out ambientBase)
                && !string.IsNullOrWhiteSpace(ambientBase))
            {
                return ambientBase;
            }

            return defaultBaseDirectory;
        }

        /// <summary>
        /// 将相对或绝对路径解析为完整路径，空路径返回空串；非法路径抛出 <see cref="ArgumentException"/>。
        /// </summary>
        public static string ResolvePath(string rawPath, string baseDirectory)
        {
            string resolved;
            string error;
            if (TryResolvePath(rawPath, baseDirectory, out resolved, out error))
            {
                return resolved;
            }

            throw new ArgumentException(error, nameof(rawPath));
        }

        /// <summary>
        /// 尝试把相对路径按基准目录展开为完整路径；空路径视为合法并返回空串，格式异常返回 false 与诊断。
        /// </summary>
        public static bool TryResolvePath(string rawPath, string baseDirectory, out string resolvedPath, out string error)
        {
            resolvedPath = string.Empty;
            error = null;
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return true;
            }

            try
            {
                string normalized = rawPath.Trim().Replace('/', Path.DirectorySeparatorChar);
                if (Path.IsPathRooted(normalized))
                {
                    resolvedPath = Path.GetFullPath(normalized);
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(baseDirectory))
                {
                    resolvedPath = Path.GetFullPath(Path.Combine(baseDirectory, normalized));
                    return true;
                }

                resolvedPath = Path.GetFullPath(normalized);
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                error = "路径格式无效：" + ex.Message;
                return false;
            }
        }

        /// <summary>判断双精度值是否为有限数（拒绝 NaN 与 ±Infinity）。</summary>
        public static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
