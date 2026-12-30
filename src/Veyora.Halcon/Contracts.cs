using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;

namespace Veyora.Halcon
{
    public enum MatchingModelKind
    {
        Shape,
        Ncc
    }

    /// <summary>从文件或紧密排列的 Mono8 缓冲区创建独立图像，写出无损 PNG。</summary>
    public interface IHalconImageService
    {
        OperationResult<HalconObjectGuard<HImage>> ReadImageFromFile(string path);
        OperationResult<HalconObjectGuard<HImage>> CreateFromMono8Buffer(byte[] data, int width, int height);
        OperationResult WriteLosslessPng(HImage image, string path);
    }

    /// <summary>训练或只读加载形状与灰度模板，匹配时仅借用模型和图像。</summary>
    public interface IMatchingService
    {
        OperationResult<HalconHandleGuard<HHandle>> TrainModel(HImage image, MatchingTrainRequest request);
        OperationResult<HalconHandleGuard<HHandle>> LoadModel(string path, MatchingModelKind kind);
        OperationResult SaveModel(HHandle model, string path);
        OperationResult<MatchingResult> FindModel(HImage image, HHandle model, MatchingFindRequest request);
    }

    /// <summary>按参考与当前位姿计算双向矩阵，可选生成等尺寸修正图。</summary>
    public interface IPositionCorrectionService
    {
        OperationResult<PositionCorrectionResult> Correct(HImage image, PositionCorrectionRequest request);
    }

    /// <summary>返回测圆结果与采样点。拟合失败时检查失败载荷中的 IsNoFit。</summary>
    public interface ICircleMeasurementService
    {
        OperationResult<CircleMeasurementResult> MeasureCircle(HImage image, CircleMeasurementRequest request);
    }

    /// <summary>按工程几何裁剪至有效域包围框，结果图由调用者释放。</summary>
    public interface IRoiCreationService
    {
        OperationResult<CreateRoiResult> CreateRoi(HImage image, CreateRoiRequest request);
    }

    /// <summary>统计灰度定义域，单独返回阈值区间内的面积。</summary>
    public interface ILumaCheckService
    {
        OperationResult<LumaCheckResult> CheckLuma(HImage image, LumaCheckRequest request);
    }

    /// <summary>在自有灰度副本上执行可取消的圆孔阵列标定。</summary>
    public interface IMeasureCalibrationService
    {
        Task<OperationResult<MeasureCalibResult>> CalibrateGridAsync(HImage image, MeasureCalibRequest request, CancellationToken ct);
    }

    /// <summary>拟合列行到机械坐标的仿射映射，返回反投影像素均方根误差。</summary>
    public interface INinePointCalibrationService
    {
        OperationResult<NinePointCalibResult> Calibrate(NinePointCalibRequest request);
    }

    /// <summary>按通用坐标顺序执行刚体矩阵构造与点变换。</summary>
    public interface IAffineTransformService
    {
        OperationResult<AffineMatrix2D> BuildRigidMatrix(double fromX, double fromY, double fromPhiRad, double toX, double toY, double toPhiRad);
        OperationResult<(double OutX, double OutY)> TransformPoint(AffineMatrix2D matrix, double x, double y);
    }

    /// <summary>在离屏缓冲区合成图层并输出受尺寸限制的 JPEG。</summary>
    public interface IHeadlessOverlayRenderer
    {
        OperationResult<HeadlessRenderResult> RenderAnnotatedJpeg(VisionFrameSnapshot snapshot, HeadlessRenderOptions options = null);
    }

    public sealed class MatchingTrainRequest
    {
        public MatchingTrainRequest(
            RoiShape template,
            MatchingModelKind kind = MatchingModelKind.Shape,
            double startDeg = -12,
            double endDeg = 12,
            double minScale = 0.8,
            double maxScale = 1.1,
            int threshold = 30,
            string metric = "use_polarity")
        {
            Template = template;
            Kind = kind;
            StartDeg = startDeg;
            EndDeg = endDeg;
            MinScale = minScale;
            MaxScale = maxScale;
            Threshold = threshold;
            Metric = metric;
        }

        public RoiShape Template { get; }

        public MatchingModelKind Kind { get; }

        public double StartDeg { get; }

        public double EndDeg { get; }

        public double MinScale { get; }

        public double MaxScale { get; }

        public int Threshold { get; }

        public string Metric { get; }
    }

    public sealed class MatchingFindRequest
    {
        public MatchingFindRequest(
            Rectangle1RoiShape search,
            double modelOriginPhi = 0,
            double minScore = 0.6,
            int count = 1,
            double maxOverlap = 0.5,
            double greediness = 0.9,
            bool legacyFourDecimalRounding = true,
            bool useLegacyLoadedDefaults = true,
            double startDeg = -12,
            double endDeg = 12,
            double minScale = 0.8,
            double maxScale = 1.1,
            int levels = 0)
        {
            Search = search;
            ModelOriginPhi = modelOriginPhi;
            MinScore = minScore;
            Count = count;
            MaxOverlap = maxOverlap;
            Greediness = greediness;
            LegacyFourDecimalRounding = legacyFourDecimalRounding;
            UseLegacyLoadedDefaults = useLegacyLoadedDefaults;
            StartDeg = startDeg;
            EndDeg = endDeg;
            MinScale = minScale;
            MaxScale = maxScale;
            Levels = levels;
        }

        public Rectangle1RoiShape Search { get; }

        public double ModelOriginPhi { get; }

        public double MinScore { get; }

        public int Count { get; }

        public double MaxOverlap { get; }

        public double Greediness { get; }

        public bool LegacyFourDecimalRounding { get; }

        public bool UseLegacyLoadedDefaults { get; }

        public double StartDeg { get; }

        public double EndDeg { get; }

        public double MinScale { get; }

        public double MaxScale { get; }

        public int Levels { get; }
    }

    public sealed class MatchingResult
    {
        public MatchingResult(ImagePosePx matchedPosePx, double score, double scale, IReadOnlyList<OverlayShapeDescriptor> overlays)
        {
            MatchedPosePx = matchedPosePx;
            Score = score;
            Scale = scale;
            Overlays = Array.AsReadOnly((overlays ?? Array.Empty<OverlayShapeDescriptor>()).ToArray());
        }

        public ImagePosePx MatchedPosePx { get; }

        public double Score { get; }

        public double Scale { get; }

        public IReadOnlyList<OverlayShapeDescriptor> Overlays { get; }
    }

    public sealed class PositionCorrectionRequest
    {
        public PositionCorrectionRequest(
            ImagePosePx reference,
            ImagePosePx current,
            double maxOffsetXPx = 0,
            double maxOffsetYPx = 0,
            double maxOffsetPhiDeg = 0,
            bool correctImage = true)
        {
            Reference = reference;
            Current = current;
            MaxOffsetXPx = maxOffsetXPx;
            MaxOffsetYPx = maxOffsetYPx;
            MaxOffsetPhiDeg = maxOffsetPhiDeg;
            CorrectImage = correctImage;
        }

        /// <summary>独立坐标端口的角度单位由工程指定，位姿对象统一保存弧度。</summary>
        public static PositionCorrectionRequest FromCoordinates(
            ImagePosePx reference,
            double xPx,
            double yPx,
            double phi,
            bool angleInDegrees = true,
            double maxOffsetXPx = 0,
            double maxOffsetYPx = 0,
            double maxOffsetPhiDeg = 0,
            bool correctImage = true)
        {
            return new PositionCorrectionRequest(reference, new ImagePosePx(yPx, xPx, angleInDegrees ? phi * Math.PI / 180 : phi), maxOffsetXPx, maxOffsetYPx, maxOffsetPhiDeg, correctImage);
        }

        public ImagePosePx Reference { get; }

        public ImagePosePx Current { get; }

        public double MaxOffsetXPx { get; }

        public double MaxOffsetYPx { get; }

        public double MaxOffsetPhiDeg { get; }

        public bool CorrectImage { get; }
    }

    public sealed class PositionCorrectionResult
    {
        public PositionCorrectionResult(
            ImagePosePx currentPosePx,
            double offsetXPx,
            double offsetYPx,
            double offsetPhiDeg,
            AffineMatrix2D forwardMat,
            AffineMatrix2D correctionMat,
            HalconObjectGuard<HImage> correctedImage)
        {
            CurrentPosePx = currentPosePx;
            OffsetXPx = offsetXPx;
            OffsetYPx = offsetYPx;
            OffsetPhiDeg = offsetPhiDeg;
            ForwardMat = forwardMat;
            CorrectionMat = correctionMat;
            CorrectedImage = correctedImage;
        }

        public ImagePosePx CurrentPosePx { get; }

        public double OffsetXPx { get; }

        public double OffsetYPx { get; }

        public double OffsetPhiDeg { get; }

        public AffineMatrix2D ForwardMat { get; }

        public AffineMatrix2D CorrectionMat { get; }

        public HalconObjectGuard<HImage> CorrectedImage { get; }
    }

    public sealed class CircleMeasurementRequest
    {
        public CircleMeasurementRequest(
            ImageCirclePx initial,
            double length1 = 6,
            double length2 = 3,
            double threshold = 18,
            int pointsOrder = 0,
            bool legacyFourDecimalRounding = true,
            RoiShape disableRegion = null)
        {
            Initial = initial;
            Length1 = length1;
            Length2 = length2;
            Threshold = threshold;
            PointsOrder = pointsOrder;
            LegacyFourDecimalRounding = legacyFourDecimalRounding;
            DisableRegion = disableRegion;
        }

        public ImageCirclePx Initial { get; }

        public double Length1 { get; }

        public double Length2 { get; }

        public double Threshold { get; }

        public int PointsOrder { get; }

        public bool LegacyFourDecimalRounding { get; }

        public RoiShape DisableRegion { get; }
    }

    public sealed class CircleMeasurementResult
    {
        public CircleMeasurementResult(
            ImageCirclePx circlePx,
            bool isNoFit,
            IReadOnlyList<ImageCoordinate> edgePointsPx,
            IReadOnlyList<OverlayShapeDescriptor> overlays)
        {
            CirclePx = circlePx;
            IsNoFit = isNoFit;
            EdgePointsPx = Array.AsReadOnly((edgePointsPx ?? Array.Empty<ImageCoordinate>()).ToArray());
            Overlays = Array.AsReadOnly((overlays ?? Array.Empty<OverlayShapeDescriptor>()).ToArray());
        }

        public ImageCirclePx CirclePx { get; }

        public int EdgePointCount => EdgePointsPx.Count;

        public bool IsNoFit { get; }

        public IReadOnlyList<ImageCoordinate> EdgePointsPx { get; }

        public IReadOnlyList<OverlayShapeDescriptor> Overlays { get; }
    }

    public sealed class CreateRoiRequest
    {
        public CreateRoiRequest(RoiShape shape)
        {
            Shape = shape;
        }

        public RoiShape Shape { get; }
    }

    public sealed class CreateRoiResult
    {
        public CreateRoiResult(HalconObjectGuard<HImage> croppedImage, RoiShape effectiveShape, int croppedWidthPx, int croppedHeightPx)
        {
            CroppedImage = croppedImage;
            EffectiveShape = effectiveShape;
            CroppedWidthPx = croppedWidthPx;
            CroppedHeightPx = croppedHeightPx;
        }

        public HalconObjectGuard<HImage> CroppedImage { get; }

        public RoiShape EffectiveShape { get; }

        public int CroppedWidthPx { get; }

        public int CroppedHeightPx { get; }
    }

    public sealed class LumaCheckRequest
    {
        public LumaCheckRequest(double minThresh = 0, double maxThresh = 255)
        {
            MinThresh = minThresh;
            MaxThresh = maxThresh;
        }

        public double MinThresh { get; }

        public double MaxThresh { get; }
    }

    public sealed class LumaCheckResult
    {
        public LumaCheckResult(double validAreaPx, double meanGray, double minGray, double maxGray, double grayRange)
        {
            ValidAreaPx = validAreaPx;
            MeanGray = meanGray;
            MinGray = minGray;
            MaxGray = maxGray;
            GrayRange = grayRange;
        }

        public double ValidAreaPx { get; }

        public double MeanGray { get; }

        public double MinGray { get; }

        public double MaxGray { get; }

        public double GrayRange { get; }
    }

    public sealed class MeasureCalibRequest
    {
        public MeasureCalibRequest(double distanceMm, double threshold = 60, RoiShape detectRegion = null, RoiShape disableRegion = null, int boardType = 0)
        {
            DistanceMm = distanceMm;
            Threshold = threshold;
            DetectRegion = detectRegion;
            DisableRegion = disableRegion;
            BoardType = boardType;
        }

        public double DistanceMm { get; }

        public double Threshold { get; }

        public RoiShape DetectRegion { get; }

        public RoiShape DisableRegion { get; }

        public int BoardType { get; }
    }

    public sealed class BoardPoint
    {
        public BoardPoint(ImageCoordinate pixel, Point2D physical)
        {
            Pixel = pixel;
            Physical = physical;
        }

        public ImageCoordinate Pixel { get; }

        public Point2D Physical { get; }
    }

    public sealed class MeasureCalibResult
    {
        public MeasureCalibResult(double scaleXMmPerPx, double scaleYMmPerPx, double rmsPx, IReadOnlyList<BoardPoint> boardPoints)
        {
            ScaleXMmPerPx = scaleXMmPerPx;
            ScaleYMmPerPx = scaleYMmPerPx;
            RmsPx = rmsPx;
            BoardPoints = Array.AsReadOnly((boardPoints ?? Array.Empty<BoardPoint>()).ToArray());
        }

        public double ScaleXMmPerPx { get; }

        public double ScaleYMmPerPx { get; }

        public int ValidDotCount => BoardPoints.Count;

        public double RmsPx { get; }

        public IReadOnlyList<BoardPoint> BoardPoints { get; }
    }

    public sealed class NinePointCalibRequest
    {
        public NinePointCalibRequest(
            IReadOnlyList<ImageCoordinate> pixels,
            IReadOnlyList<Point2D> robot,
            IReadOnlyList<ImageCoordinate> rotationPoints = null,
            double baseAngleRad = 0,
            ImageCoordinate basePoint = default)
        {
            Pixels = Array.AsReadOnly((pixels ?? Array.Empty<ImageCoordinate>()).ToArray());
            Robot = Array.AsReadOnly((robot ?? Array.Empty<Point2D>()).ToArray());
            RotationPoints = Array.AsReadOnly((rotationPoints ?? Array.Empty<ImageCoordinate>()).ToArray());
            BaseAngleRad = baseAngleRad;
            BasePoint = basePoint;
        }

        public IReadOnlyList<ImageCoordinate> Pixels { get; }

        public IReadOnlyList<Point2D> Robot { get; }

        public IReadOnlyList<ImageCoordinate> RotationPoints { get; }

        public double BaseAngleRad { get; }

        /// <summary>旋转补偿基点与圆心共用图像像素坐标。</summary>
        public ImageCoordinate BasePoint { get; }
    }

    public sealed class NinePointCalibResult
    {
        public NinePointCalibResult(
            AffineMatrix2D pixelToRobotMat,
            double rms,
            double scaleX,
            double scaleY,
            double rotationDeg,
            double tiltDeg,
            AffineMatrix2D? rotationMat,
            double rotationCenterX,
            double rotationCenterY)
        {
            PixelToRobotMat = pixelToRobotMat;
            Rms = rms;
            ScaleX = scaleX;
            ScaleY = scaleY;
            RotationDeg = rotationDeg;
            TiltDeg = tiltDeg;
            RotationMat = rotationMat;
            RotationCenterX = rotationCenterX;
            RotationCenterY = rotationCenterY;
        }

        public AffineMatrix2D PixelToRobotMat { get; }

        public double Rms { get; }

        public double ScaleX { get; }

        public double ScaleY { get; }

        public double RotationDeg { get; }

        public double TiltDeg { get; }

        public AffineMatrix2D? RotationMat { get; }

        public double RotationCenterX { get; }

        public double RotationCenterY { get; }
    }

    public sealed class HeadlessRenderOptions
    {
        public HeadlessRenderOptions(bool? isPass = null, int maxWidthPx = 960, int maxHeightPx = 720)
        {
            IsPass = isPass;
            MaxWidthPx = maxWidthPx;
            MaxHeightPx = maxHeightPx;
        }

        public bool? IsPass { get; }

        public int MaxWidthPx { get; }

        public int MaxHeightPx { get; }
    }

    public sealed class HeadlessRenderResult
    {
        public HeadlessRenderResult(byte[] jpegBytes)
        {
            _jpegBytes = (byte[])jpegBytes.Clone();
        }

        private readonly byte[] _jpegBytes;

        public byte[] JpegBytes => (byte[])_jpegBytes.Clone();
    }
}
