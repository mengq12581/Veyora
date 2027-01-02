using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Veyora.Flow
{
    /// <summary>条件比较类型，数值与旧工程枚举值 0..7 保持一一对应。</summary>
    public enum ConditionComparison
    {
        Equals = 0,
        NotEquals = 1,
        GreaterThan = 2,
        GreaterThanOrEqual = 3,
        LessThan = 4,
        LessThanOrEqual = 5,
        Contains = 6,
        NotContains = 7
    }

    /// <summary>循环模式，与旧工程 ForMode 数值 0..2 保持一致。</summary>
    public enum LoopMode
    {
        Increment = 0,
        Decrement = 1,
        Infinite = 2
    }

    /// <summary>数据计算/变量运算支持的四则运算种类。</summary>
    public enum DataComputeOperationKind
    {
        Add = 0,
        Subtract = 1,
        Multiply = 2,
        Divide = 3
    }

    /// <summary>变量赋值的目标类型；Auto 表示按字面量类型推断。</summary>
    public enum AssignValueKind
    {
        Auto = 0,
        Number = 1,
        Integer = 2,
        Flag = 3,
        Text = 4
    }

    /// <summary>相位/坐标引用配置（对齐旧 mModeCoord / mReference）。</summary>
    public sealed class CoordValueParams
    {
        internal CoordValueParams(double x, double y, double phi, bool status)
        {
            X = x;
            Y = y;
            Phi = phi;
            Status = status;
        }

        /// <summary>X 坐标（单位随上游约定，模板匹配为 px）。</summary>
        public double X { get; }

        /// <summary>Y 坐标（单位随上游约定，模板匹配为 px）。</summary>
        public double Y { get; }

        /// <summary>角度（单位由所在节点 mAngleInDegrees 决定）。</summary>
        public double Phi { get; }

        /// <summary>旧工程保存的有效标志。</summary>
        public bool Status { get; }
    }

    /// <summary>模板匹配 ROI 条目（对齐旧 mRoiList 字典值）。</summary>
    public sealed class MatchingRoiParams
    {
        internal MatchingRoiParams(string name, string roiType, double row1, double column1, double row2, double column2,
            double centerRow, double centerColumn, string color)
        {
            Name = name ?? string.Empty;
            RoiType = roiType ?? string.Empty;
            Row1 = row1;
            Column1 = column1;
            Row2 = row2;
            Column2 = column2;
            CenterRow = centerRow;
            CenterColumn = centerColumn;
            Color = color ?? string.Empty;
        }

        /// <summary>ROI 名称（旧工程为 mRoiList 的键名）。</summary>
        public string Name { get; }

        /// <summary>ROI 类型原始值（保持旧格式兼容，不做强制枚举转换）。</summary>
        public string RoiType { get; }

        public double Row1 { get; }

        public double Column1 { get; }

        public double Row2 { get; }

        public double Column2 { get; }

        public double CenterRow { get; }

        public double CenterColumn { get; }

        public string Color { get; }
    }

    /// <summary>相机节点参数。</summary>
    public sealed class CameraNodeParams
    {
        internal CameraNodeParams(string source, string imagePath, string directory, string cameraNo, bool forRead,
            int index, int screen, bool showText, string distCalLink, string measCalLink)
        {
            Source = source ?? string.Empty;
            ImagePath = imagePath ?? string.Empty;
            Directory = directory ?? string.Empty;
            CameraNo = cameraNo ?? string.Empty;
            ForRead = forRead;
            Index = index;
            Screen = screen;
            ShowText = showText;
            DistCalLink = distCalLink ?? string.Empty;
            MeasCalLink = measCalLink ?? string.Empty;
        }

        public string Source { get; }

        public string ImagePath { get; }

        public string Directory { get; }

        public string CameraNo { get; }

        public bool ForRead { get; }

        public int Index { get; }

        public int Screen { get; }

        public bool ShowText { get; }

        public string DistCalLink { get; }

        public string MeasCalLink { get; }
    }

    /// <summary>模板匹配节点参数。</summary>
    public sealed class MatchingNodeParams
    {
        internal MatchingNodeParams(string imageLink, string modelType, CoordValueParams originCoord,
            double minScore, double maxOverlap, double minScale, double maxScale, double greedDeg, double minLength,
            int matchCount, int threshold, string subPixel, double startPhiDeg, double endPhiDeg,
            int startLevels, int endLevels, string sortType, string compType, string editType,
            string startX, string startY, string endX, string endY, string linkRoi, string linkType,
            IReadOnlyList<MatchingRoiParams> rois)
        {
            ImageLink = imageLink ?? string.Empty;
            ModelType = modelType ?? string.Empty;
            OriginCoord = originCoord;
            MinScore = minScore;
            MaxOverlap = maxOverlap;
            MinScale = minScale;
            MaxScale = maxScale;
            GreedDeg = greedDeg;
            MinLength = minLength;
            MatchCount = matchCount;
            Threshold = threshold;
            SubPixel = subPixel ?? string.Empty;
            StartPhiDeg = startPhiDeg;
            EndPhiDeg = endPhiDeg;
            StartLevels = startLevels;
            EndLevels = endLevels;
            SortType = sortType ?? string.Empty;
            CompType = compType ?? string.Empty;
            EditType = editType ?? string.Empty;
            StartX = startX ?? string.Empty;
            StartY = startY ?? string.Empty;
            EndX = endX ?? string.Empty;
            EndY = endY ?? string.Empty;
            LinkRoi = linkRoi ?? string.Empty;
            LinkType = linkType ?? string.Empty;
            Rois = rois ?? new ReadOnlyCollection<MatchingRoiParams>(new List<MatchingRoiParams>());
        }

        public string ImageLink { get; }

        public string ModelType { get; }

        public CoordValueParams OriginCoord { get; }

        public double MinScore { get; }

        public double MaxOverlap { get; }

        public double MinScale { get; }

        public double MaxScale { get; }

        public double GreedDeg { get; }

        public double MinLength { get; }

        public int MatchCount { get; }

        public int Threshold { get; }

        public string SubPixel { get; }

        public double StartPhiDeg { get; }

        public double EndPhiDeg { get; }

        public int StartLevels { get; }

        public int EndLevels { get; }

        public string SortType { get; }

        public string CompType { get; }

        public string EditType { get; }

        public string StartX { get; }

        public string StartY { get; }

        public string EndX { get; }

        public string EndY { get; }

        public string LinkRoi { get; }

        public string LinkType { get; }

        public IReadOnlyList<MatchingRoiParams> Rois { get; }
    }

    /// <summary>位置修正节点参数。</summary>
    public sealed class PositionCorrectionNodeParams
    {
        internal PositionCorrectionNodeParams(string imageLink, string coordLink, CoordValueParams referenceCoord,
            bool angleInDegrees, bool correctImage, bool useCoord,
            double maxOffsetX, double maxOffsetY, double maxOffsetPhi,
            string positionXLink, string positionYLink, string positionPhiLink)
        {
            ImageLink = imageLink ?? string.Empty;
            CoordLink = coordLink ?? string.Empty;
            ReferenceCoord = referenceCoord;
            AngleInDegrees = angleInDegrees;
            CorrectImage = correctImage;
            UseCoord = useCoord;
            MaxOffsetX = maxOffsetX;
            MaxOffsetY = maxOffsetY;
            MaxOffsetPhi = maxOffsetPhi;
            PositionXLink = positionXLink ?? string.Empty;
            PositionYLink = positionYLink ?? string.Empty;
            PositionPhiLink = positionPhiLink ?? string.Empty;
        }

        public string ImageLink { get; }

        public string CoordLink { get; }

        public CoordValueParams ReferenceCoord { get; }

        public bool AngleInDegrees { get; }

        public bool CorrectImage { get; }

        public bool UseCoord { get; }

        public double MaxOffsetX { get; }

        public double MaxOffsetY { get; }

        public double MaxOffsetPhi { get; }

        public string PositionXLink { get; }

        public string PositionYLink { get; }

        public string PositionPhiLink { get; }
    }

    /// <summary>圆形搜索区域参数（对齐旧 Circle_Info）。</summary>
    public sealed class CircleSearchParams
    {
        internal CircleSearchParams(double centerX, double centerY, double radius, double startPhi, double endPhi,
            string pointOrder, bool status, string roiType, string color)
        {
            CenterX = centerX;
            CenterY = centerY;
            Radius = radius;
            StartPhi = startPhi;
            EndPhi = endPhi;
            PointOrder = pointOrder ?? string.Empty;
            Status = status;
            RoiType = roiType ?? string.Empty;
            Color = color ?? string.Empty;
        }

        public double CenterX { get; }

        public double CenterY { get; }

        public double Radius { get; }

        public double StartPhi { get; }

        public double EndPhi { get; }

        public string PointOrder { get; }

        public bool Status { get; }

        public string RoiType { get; }

        public string Color { get; }
    }

    /// <summary>圆形测量锐度/阈值参数（对齐旧 Meas_Info）。</summary>
    public sealed class CircleMeasureInfoParams
    {
        internal CircleMeasureInfoParams(double length1, double length2, double measDis, int pointsOrder, double threshold)
        {
            Length1 = length1;
            Length2 = length2;
            MeasDis = measDis;
            PointsOrder = pointsOrder;
            Threshold = threshold;
        }

        public double Length1 { get; }

        public double Length2 { get; }

        public double MeasDis { get; }

        public int PointsOrder { get; }

        public double Threshold { get; }
    }

    /// <summary>测圆节点参数。</summary>
    public sealed class MeasureCircleNodeParams
    {
        internal MeasureCircleNodeParams(string imageLink, string coordLink, CircleSearchParams circle,
            CircleMeasureInfoParams measureInfo, bool isCorrect)
        {
            ImageLink = imageLink ?? string.Empty;
            CoordLink = coordLink ?? string.Empty;
            Circle = circle;
            MeasureInfo = measureInfo;
            IsCorrect = isCorrect;
        }

        public string ImageLink { get; }

        public string CoordLink { get; }

        public CircleSearchParams Circle { get; }

        public CircleMeasureInfoParams MeasureInfo { get; }

        public bool IsCorrect { get; }
    }

    /// <summary>点点构建节点参数；四个点的坐标均为链接/字面量表达式字符串。</summary>
    public sealed class BuildPpNodeParams
    {
        internal BuildPpNodeParams(string imageLink, string pointX1, string pointY1, string pointX2, string pointY2)
        {
            ImageLink = imageLink ?? string.Empty;
            PointX1 = pointX1 ?? string.Empty;
            PointY1 = pointY1 ?? string.Empty;
            PointX2 = pointX2 ?? string.Empty;
            PointY2 = pointY2 ?? string.Empty;
        }

        public string ImageLink { get; }

        public string PointX1 { get; }

        public string PointY1 { get; }

        public string PointX2 { get; }

        public string PointY2 { get; }
    }

    /// <summary>旋转矩形参数（对齐旧 Rect2_Info）。</summary>
    public sealed class RotatedRectParams
    {
        internal RotatedRectParams(double centerX, double centerY, double phi, double length1, double length2, bool status)
        {
            CenterX = centerX;
            CenterY = centerY;
            Phi = phi;
            Length1 = length1;
            Length2 = length2;
            Status = status;
        }

        public double CenterX { get; }

        public double CenterY { get; }

        public double Phi { get; }

        public double Length1 { get; }

        public double Length2 { get; }

        public bool Status { get; }
    }

    /// <summary>轴对齐矩形参数（对齐旧 mIntRect1：Row1/Col1/Row2/Col2）。</summary>
    public sealed class AxisAlignedRectParams
    {
        internal AxisAlignedRectParams(double row1, double column1, double row2, double column2)
        {
            Row1 = row1;
            Column1 = column1;
            Row2 = row2;
            Column2 = column2;
        }

        public double Row1 { get; }

        public double Column1 { get; }

        public double Row2 { get; }

        public double Column2 { get; }
    }

    /// <summary>圆环参数（对齐旧 mIntAnnulus：CenterX/CenterY/InnerRadius/OuterRadius）。</summary>
    public sealed class AnnulusRoiParams
    {
        internal AnnulusRoiParams(double centerX, double centerY, double innerRadius, double outerRadius)
        {
            CenterX = centerX;
            CenterY = centerY;
            InnerRadius = innerRadius;
            OuterRadius = outerRadius;
        }

        public double CenterX { get; }

        public double CenterY { get; }

        public double InnerRadius { get; }

        public double OuterRadius { get; }
    }

    /// <summary>线段参数（对齐旧 mIntLine：StartRow/StartCol/EndRow/EndCol）。</summary>
    public sealed class LineRoiParams
    {
        internal LineRoiParams(double startRow, double startColumn, double endRow, double endColumn)
        {
            StartRow = startRow;
            StartColumn = startColumn;
            EndRow = endRow;
            EndColumn = endColumn;
        }

        public double StartRow { get; }

        public double StartColumn { get; }

        public double EndRow { get; }

        public double EndColumn { get; }
    }

    /// <summary>点参数（对齐旧 mIntPoint：Row/Col）。</summary>
    public sealed class PointRoiParams
    {
        internal PointRoiParams(double row, double column)
        {
            Row = row;
            Column = column;
        }

        public double Row { get; }

        public double Column { get; }
    }

    /// <summary>创建区域节点参数；mROIType：0=Rectangle2、1=Circle、2=Rectangle1、3=Annulus、4=Line、5=Point。</summary>
    public sealed class CreateRoiNodeParams
    {
        internal CreateRoiNodeParams(string imageLink, string coordLink, CircleSearchParams circle,
            RotatedRectParams rectangle2, int roiType, bool cropImage, string centerXLink, string centerYLink,
            AxisAlignedRectParams rectangle1 = null, AnnulusRoiParams annulus = null,
            LineRoiParams line = null, PointRoiParams point = null)
        {
            ImageLink = imageLink ?? string.Empty;
            CoordLink = coordLink ?? string.Empty;
            Circle = circle;
            Rectangle2 = rectangle2;
            RoiType = roiType;
            CropImage = cropImage;
            CenterXLink = centerXLink ?? string.Empty;
            CenterYLink = centerYLink ?? string.Empty;
            Rectangle1 = rectangle1;
            Annulus = annulus;
            Line = line;
            Point = point;
        }

        public string ImageLink { get; }

        public string CoordLink { get; }

        public CircleSearchParams Circle { get; }

        public RotatedRectParams Rectangle2 { get; }

        public int RoiType { get; }

        public bool CropImage { get; }

        public string CenterXLink { get; }

        public string CenterYLink { get; }

        /// <summary>mROIType = 2 时的轴对齐矩形参数；其余类型为 null。</summary>
        public AxisAlignedRectParams Rectangle1 { get; }

        /// <summary>mROIType = 3 时的圆环参数；其余类型为 null。</summary>
        public AnnulusRoiParams Annulus { get; }

        /// <summary>mROIType = 4 时的线段参数；其余类型为 null。</summary>
        public LineRoiParams Line { get; }

        /// <summary>mROIType = 5 时的点参数；其余类型为 null。</summary>
        public PointRoiParams Point { get; }
    }

    /// <summary>亮度检查节点参数。</summary>
    public sealed class LumaCheckNodeParams
    {
        internal LumaCheckNodeParams(string imageLink, string roiLink, double minThreshold, double maxThreshold)
        {
            ImageLink = imageLink ?? string.Empty;
            RoiLink = roiLink ?? string.Empty;
            MinThreshold = minThreshold;
            MaxThreshold = maxThreshold;
        }

        public string ImageLink { get; }

        public string RoiLink { get; }

        public double MinThreshold { get; }

        public double MaxThreshold { get; }
    }

    /// <summary>单个条件子句：左表达式、比较符与右表达式。</summary>
    public sealed class ConditionClauseParams
    {
        internal ConditionClauseParams(
            string leftExpression,
            ConditionComparison comparison,
            string rightExpression,
            double? leftLiteral,
            double? rightLiteral)
        {
            LeftExpression = leftExpression ?? string.Empty;
            Comparison = comparison;
            RightExpression = rightExpression ?? string.Empty;
            LeftLiteral = leftLiteral;
            RightLiteral = rightLiteral;
        }

        public string LeftExpression { get; }

        public ConditionComparison Comparison { get; }

        public string RightExpression { get; }

        /// <summary>左操作数原始数值字面量（绑定期直接保留 IEEE 754 double，避免文本往返损失 1-ULP）。</summary>
        public double? LeftLiteral { get; }

        /// <summary>右操作数原始数值字面量（绑定期直接保留 IEEE 754 double，避免文本往返损失 1-ULP）。</summary>
        public double? RightLiteral { get; }
    }

    /// <summary>条件块参数：支持单条件或双条件 AND。</summary>
    public sealed class ConditionNodeParams
    {
        internal ConditionNodeParams(ConditionClauseParams first, ConditionClauseParams second)
        {
            First = first;
            Second = second;
        }

        public ConditionClauseParams First { get; }

        public ConditionClauseParams Second { get; }

        public bool HasSecondClause
        {
            get { return Second != null; }
        }
    }

    /// <summary>循环块参数。</summary>
    public sealed class LoopNodeParams
    {
        internal LoopNodeParams(LoopMode mode, string startExpression, string endExpression, int maxIterations)
        {
            Mode = mode;
            StartExpression = startExpression ?? string.Empty;
            EndExpression = endExpression ?? string.Empty;
            MaxIterations = maxIterations;
        }

        public LoopMode Mode { get; }

        public string StartExpression { get; }

        public string EndExpression { get; }

        /// <summary>可选的迭代次数安全上限；0 表示不设上限。</summary>
        public int MaxIterations { get; }
    }

    /// <summary>旧工程 mChar_Info 行：两个输入链接与一种四则运算。</summary>
    public sealed class DataComputeLegacyOperation
    {
        internal DataComputeLegacyOperation(string link1, string link2, DataComputeOperationKind operation)
        {
            Link1 = link1 ?? string.Empty;
            Link2 = link2 ?? string.Empty;
            Operation = operation;
        }

        public string Link1 { get; }

        public string Link2 { get; }

        public DataComputeOperationKind Operation { get; }
    }

    /// <summary>数据计算节点参数：支持新公式表达式与旧 mChar_Info 运算列表。</summary>
    public sealed class DataComputeNodeParams
    {
        internal DataComputeNodeParams(string expression, string outputVariable,
            IReadOnlyList<DataComputeLegacyOperation> legacyOperations)
        {
            Expression = expression ?? string.Empty;
            OutputVariable = outputVariable ?? string.Empty;
            LegacyOperations = legacyOperations
                ?? new ReadOnlyCollection<DataComputeLegacyOperation>(new List<DataComputeLegacyOperation>());
        }

        public string Expression { get; }

        public string OutputVariable { get; }

        public IReadOnlyList<DataComputeLegacyOperation> LegacyOperations { get; }

        public bool HasExpression
        {
            get { return !string.IsNullOrWhiteSpace(Expression); }
        }
    }

    /// <summary>延时节点参数。</summary>
    public sealed class DelayNodeParams
    {
        internal DelayNodeParams(int durationMs)
        {
            DurationMs = durationMs;
        }

        public int DurationMs { get; }
    }

    /// <summary>变量赋值节点参数。</summary>
    public sealed class AssignNodeParams
    {
        internal AssignNodeParams(string target, string valueExpression, bool hasValue,
            AssignValueKind declaredKind, AssignValueKind literalKind, object literalValue,
            IReadOnlyList<DataComputeLegacyOperation> legacyOperations)
        {
            Target = target ?? string.Empty;
            ValueExpression = valueExpression ?? string.Empty;
            HasValue = hasValue;
            DeclaredKind = declaredKind;
            LiteralKind = literalKind;
            LiteralValue = literalValue;
            LegacyOperations = legacyOperations
                ?? new ReadOnlyCollection<DataComputeLegacyOperation>(new List<DataComputeLegacyOperation>());
        }

        public string Target { get; }

        public string ValueExpression { get; }

        public bool HasValue { get; }

        public AssignValueKind DeclaredKind { get; }

        public AssignValueKind LiteralKind { get; }

        /// <summary>参数原始标量值（double/long/bool/string），避免数值经文本往返损失精度。</summary>
        public object LiteralValue { get; }

        public IReadOnlyList<DataComputeLegacyOperation> LegacyOperations { get; }
    }

    /// <summary>测量标定节点参数。</summary>
    public sealed class MeasureCalibNodeParams
    {
        internal MeasureCalibNodeParams(string imageLink, int boardType, double threshold, double distance)
        {
            ImageLink = imageLink ?? string.Empty;
            BoardType = boardType;
            Threshold = threshold;
            Distance = distance;
        }

        public string ImageLink { get; }

        public int BoardType { get; }

        public double Threshold { get; }

        public double Distance { get; }
    }

    /// <summary>九点标定节点参数（对齐旧 NPointCalObj 字段）。</summary>
    public sealed class CalibCoordNodeParams
    {
        internal CalibCoordNodeParams(string pointType, string calType, string cameraType, string angleType,
            string inputXLink, string inputYLink, string deviceId, string likeQueue,
            double spaceX, double spaceY, double baseX, double baseY, double baseAngle,
            bool angleNot, bool rotateCentre, double markX, double markY, double rotateAngle,
            bool autoClear, bool checkCalResult, double rotateCenterX, double rotateCenterY, double phiSingle)
        {
            PointType = pointType ?? string.Empty;
            CalType = calType ?? string.Empty;
            CameraType = cameraType ?? string.Empty;
            AngleType = angleType ?? string.Empty;
            InputXLink = inputXLink ?? string.Empty;
            InputYLink = inputYLink ?? string.Empty;
            DeviceId = deviceId ?? string.Empty;
            LikeQueue = likeQueue ?? string.Empty;
            SpaceX = spaceX;
            SpaceY = spaceY;
            BaseX = baseX;
            BaseY = baseY;
            BaseAngle = baseAngle;
            AngleNot = angleNot;
            RotateCentre = rotateCentre;
            MarkX = markX;
            MarkY = markY;
            RotateAngle = rotateAngle;
            AutoClear = autoClear;
            CheckCalResult = checkCalResult;
            RotateCenterX = rotateCenterX;
            RotateCenterY = rotateCenterY;
            PhiSingle = phiSingle;
        }

        public string PointType { get; }

        public string CalType { get; }

        public string CameraType { get; }

        public string AngleType { get; }

        public string InputXLink { get; }

        public string InputYLink { get; }

        public string DeviceId { get; }

        public string LikeQueue { get; }

        public double SpaceX { get; }

        public double SpaceY { get; }

        public double BaseX { get; }

        public double BaseY { get; }

        public double BaseAngle { get; }

        public bool AngleNot { get; }

        public bool RotateCentre { get; }

        public double MarkX { get; }

        public double MarkY { get; }

        public double RotateAngle { get; }

        public bool AutoClear { get; }

        public bool CheckCalResult { get; }

        public double RotateCenterX { get; }

        public double RotateCenterY { get; }

        public double PhiSingle { get; }
    }

    /// <summary>仿射变换节点参数。</summary>
    public sealed class AffineTransformNodeParams
    {
        internal AffineTransformNodeParams(string imageLink, double[] matrix,
            string fromX, string fromY, string fromR, string toX, string toY, string toR,
            string mapPointX, string mapPointY)
        {
            ImageLink = imageLink ?? string.Empty;
            Matrix = matrix;
            FromX = fromX ?? string.Empty;
            FromY = fromY ?? string.Empty;
            FromR = fromR ?? string.Empty;
            ToX = toX ?? string.Empty;
            ToY = toY ?? string.Empty;
            ToR = toR ?? string.Empty;
            MapPointX = mapPointX ?? string.Empty;
            MapPointY = mapPointY ?? string.Empty;
        }

        public string ImageLink { get; }

        /// <summary>2x3 仿射矩阵（6 元素）；未配置时为 null。</summary>
        public double[] Matrix { get; }

        public bool HasMatrix
        {
            get { return Matrix != null && Matrix.Length == 6; }
        }

        public string FromX { get; }

        public string FromY { get; }

        public string FromR { get; }

        public string ToX { get; }

        public string ToY { get; }

        public string ToR { get; }

        public string MapPointX { get; }

        public string MapPointY { get; }
    }
}
