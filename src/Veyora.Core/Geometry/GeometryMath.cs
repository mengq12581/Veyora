using System;

namespace Veyora.Core.Geometry
{
    /// <summary>
    /// 角度与纯点点几何计算（零 HALCON 依赖，严格区分 Row/Col 与弧度/度）。
    /// </summary>
    public static class GeometryMath
    {
        private const double DegreesPerRadian = 180.0 / Math.PI;
        private const double RadiansPerDegree = Math.PI / 180.0;

        /// <summary>
        /// 角度转弧度。
        /// </summary>
        public static double DegToRad(double angleDeg)
        {
            return angleDeg * RadiansPerDegree;
        }

        /// <summary>
        /// 弧度转角度。
        /// </summary>
        public static double RadToDeg(double angleRad)
        {
            return angleRad * DegreesPerRadian;
        }

        /// <summary>
        /// 将角度归化至闭区间 [-180, 180]（单位：deg）；非有限输入返回 NaN 以保留错误信号。
        /// </summary>
        public static double NormalizeAngleDeg(double angleDeg)
        {
            if (double.IsNaN(angleDeg) || double.IsInfinity(angleDeg))
            {
                return double.NaN;
            }

            double normalized = angleDeg % 360.0;
            if (normalized > 180.0)
            {
                normalized -= 360.0;
            }
            else if (normalized < -180.0)
            {
                normalized += 360.0;
            }

            return normalized == 0.0 ? 0.0 : normalized;
        }

        /// <summary>
        /// 计算两点间中点、差值、距离与方向角。
        /// 角度严格对齐老仓 HMisc.AngleLx(y1, x1, y2, x2) 的符号约定：atan2(y1 - y2, x2 - x1)，
        /// 即图像 Row 向下为正时，向下线段得到 -π/2，向上线段得到 +π/2。
        /// 输入坐标必须为有限数，中点按 x1 + (x2 - x1) * 0.5 计算以避免大坐标求和溢出；
        /// 两点重合时角度固定为 +0.0（不保留 -0.0）。
        /// </summary>
        /// <param name="x1Px">点 1 的 X（列方向，单位：px）。</param>
        /// <param name="y1Px">点 1 的 Y（行方向，单位：px）。</param>
        /// <param name="x2Px">点 2 的 X（列方向，单位：px）。</param>
        /// <param name="y2Px">点 2 的 Y（行方向，单位：px）。</param>
        public static PointToPointMeasurement MeasurePointToPoint(
            double x1Px, double y1Px, double x2Px, double y2Px)
        {
            RequireFiniteInput(x1Px, nameof(x1Px));
            RequireFiniteInput(y1Px, nameof(y1Px));
            RequireFiniteInput(x2Px, nameof(x2Px));
            RequireFiniteInput(y2Px, nameof(y2Px));

            double deltaX = x2Px - x1Px;
            double deltaY = y2Px - y1Px;
            double distance = ComputeHypotenuse(deltaX, deltaY);
            double angleRad;
            if (deltaX == 0.0 && deltaY == 0.0)
            {
                angleRad = 0.0;
            }
            else
            {
                angleRad = Math.Atan2(y1Px - y2Px, deltaX);
                if (angleRad == 0.0)
                {
                    // 归化 IEEE 754 的 -0.0，保证方向角零值符号稳定。
                    angleRad = 0.0;
                }
            }

            return new PointToPointMeasurement(
                x1Px + deltaX * 0.5,
                y1Px + deltaY * 0.5,
                deltaX,
                deltaY,
                distance,
                angleRad);
        }

        private static void RequireFiniteInput(double value, string paramName)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(paramName, value, "点点测量输入坐标必须是有限数（单位：px）。");
            }
        }

        /// <summary>
        /// 按缩放方式求斜边长度，避免大坐标平方溢出。
        /// </summary>
        private static double ComputeHypotenuse(double deltaX, double deltaY)
        {
            double absX = Math.Abs(deltaX);
            double absY = Math.Abs(deltaY);
            double max = Math.Max(absX, absY);
            if (max == 0.0)
            {
                return 0.0;
            }

            if (double.IsInfinity(max))
            {
                return double.PositiveInfinity;
            }

            double min = Math.Min(absX, absY);
            double ratio = min / max;
            return max * Math.Sqrt(1.0 + ratio * ratio);
        }
    }

    /// <summary>
    /// 点点构建强类型输出（对齐 BuildPp 与黄金真值字段）。
    /// </summary>
    public sealed class PointToPointMeasurement
    {
        /// <summary>
        /// 初始化点点测量结果。
        /// </summary>
        public PointToPointMeasurement(
            double midXPx,
            double midYPx,
            double deltaXPx,
            double deltaYPx,
            double distancePx,
            double angleRad)
        {
            MidXPx = midXPx;
            MidYPx = midYPx;
            DeltaXPx = deltaXPx;
            DeltaYPx = deltaYPx;
            DistancePx = distancePx;
            AngleRad = angleRad;
        }

        /// <summary>
        /// 两点中点 X（单位：px）。
        /// </summary>
        public double MidXPx { get; }

        /// <summary>
        /// 两点中点 Y（单位：px）。
        /// </summary>
        public double MidYPx { get; }

        /// <summary>
        /// 点 2 减点 1 的 X 差值（单位：px）。
        /// </summary>
        public double DeltaXPx { get; }

        /// <summary>
        /// 点 2 减点 1 的 Y 差值（单位：px）。
        /// </summary>
        public double DeltaYPx { get; }

        /// <summary>
        /// 两点欧氏距离（单位：px）。
        /// </summary>
        public double DistancePx { get; }

        /// <summary>
        /// 方向角（单位：rad），采用 HALCON AngleLx 约定。
        /// </summary>
        public double AngleRad { get; }

        /// <summary>
        /// 方向角（单位：deg）。
        /// </summary>
        public double AngleDeg => GeometryMath.RadToDeg(AngleRad);
    }
}
