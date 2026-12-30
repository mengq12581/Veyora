using System;
using System.IO;

using HalconDotNet;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Station6418.Domain.FlowAdapters
{
    /// <summary>
    /// 6418 工站流程数据总线标准端口名常量，与 5 份迁移 .rvproj.json 链接名严格对齐。
    /// </summary>
    public static class StationFlowPorts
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

        public const string Before = "Before";
        public const string After = "After";
        public const string Detail = "Detail";
        public const string Pass = "Pass";
        public const string HoleDistance = "HoleDistance";
        public const string HeadDistance = "HeadDistance";
        public const string HoleResult = "HoleResult";
    }

    /// <summary>
    /// 6418 流程节点适配器统一错误码常量，供下游判定服务通过 FlowRunReport 精准识别失败语义。
    /// </summary>
    public static class StationFlowErrorCodes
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

    /// <summary>
    /// FlowRunOverrides.AmbientValues 共享键常量。
    /// </summary>
    public static class StationAmbientKeys
    {
        public const string ProjectBaseDirectory = "ProjectBaseDirectory";
        public const string SkipInlineScrewResult = "SkipInlineScrewResult";
        public const string TargetColor = "TargetColor";
        public const string AppliedLimits = "AppliedLimits";
        public const string FlowDefinition = "FlowDefinition";
        public const string HoleKey = "HoleKey";
        public const string RequestId = "RequestId";
        public const string PreImagePath = "PreImagePath";
        public const string PostImagePath = "PostImagePath";
    }

    /// <summary>
    /// 流程适配器公共辅助：安全借用总线图像、解析相对路径与占位链接判断。
    /// </summary>
    internal static class FlowAdapterHelpers
    {
        internal const string LinkSentinel = "数据链接";

        internal static bool IsUnconfiguredLink(string link)
        {
            if (string.IsNullOrWhiteSpace(link))
            {
                return true;
            }

            string trimmed = link.Trim();
            return string.Equals(trimmed, LinkSentinel, StringComparison.Ordinal)
                || string.Equals(trimmed, "链接数据", StringComparison.Ordinal);
        }

        internal static bool TrySplitLink(string link, out string nodeName, out string portName)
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
        internal static bool TryBorrowImage(TypedDataBus bus, string link, out HImage image)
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

        internal static string ResolveBaseDirectory(FlowRunOverrides overrides, string defaultBaseDirectory)
        {
            string ambientBase;
            if (overrides != null && overrides.TryGetAmbientValue<string>(StationAmbientKeys.ProjectBaseDirectory, out ambientBase)
                && !string.IsNullOrWhiteSpace(ambientBase))
            {
                return ambientBase;
            }

            return defaultBaseDirectory;
        }

        internal static string ResolvePath(string rawPath, string baseDirectory)
        {
            string resolved;
            string error;
            if (TryResolvePath(rawPath, baseDirectory, out resolved, out error))
            {
                return resolved;
            }

            throw new ArgumentException(error, nameof(rawPath));
        }

        internal static bool TryResolvePath(string rawPath, string baseDirectory, out string resolvedPath, out string error)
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

        internal static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
