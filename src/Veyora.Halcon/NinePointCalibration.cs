using System;
using System.Linq;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;

namespace Veyora.Halcon
{
    /// <summary>拟合列行到机械坐标的仿射映射，返回反投影像素均方根误差。</summary>
    public sealed class NinePointCalibrationService : INinePointCalibrationService
    {
        public OperationResult<NinePointCalibResult> Calibrate(NinePointCalibRequest request) => Kernel.Run("九点标定", () =>
        {
            var q = request;
            Kernel.Require(q != null && q.Pixels.Count >= 3 && q.Pixels.Count == q.Robot.Count, "标定对应点数量无效。");
            // 机器人映射按列、行拟合，残差反投影回像素空间。
            var hom = FitMatrix(q.Pixels.Select(p => p.ColumnPx).ToArray(), q.Pixels.Select(p => p.RowPx).ToArray(), q.Robot.Select(p => p.XMm).ToArray(), q.Robot.Select(p => p.YMm).ToArray());
            var matrix = AffineTransformService.Matrix(hom);
            var inverse = hom.HomMat2dInvert();
            double sum = 0;
            for (int i = 0; i < q.Pixels.Count; i++)
            {
                var p = q.Pixels[i];
                var robot = q.Robot[i];
                double col = inverse.AffineTransPoint2d(robot.XMm, robot.YMm, out double row);
                sum += Math.Pow(col - p.ColumnPx, 2) + Math.Pow(row - p.RowPx, 2);
            }

            double sx = hom.HomMat2dToAffinePar(out double sy, out double angle, out double tilt, out double tx, out double ty);
            Kernel.Finite(sum, sx, sy, angle, tilt);
            double cx = 0, cy = 0;
            AffineMatrix2D? rotation = null;
            if (q.RotationPoints.Count != 0)
            {
                Kernel.Require(q.RotationPoints.Count >= 3, "旋转点不足。");
                var circle = CircleMeasurementService.Fit(q.RotationPoints);
                Kernel.Require(circle.IsValid, "旋转中心无效。");
                cx = Math.Round(circle.CenterColumnPx, 4);
                cy = Math.Round(circle.CenterRowPx, 4);
                var rotate = AffineTransformService.Rigid(cx, cy, 0, cx, cy, q.BaseAngleRad);
                double x = rotate.AffineTransPoint2d(q.BasePoint.ColumnPx, q.BasePoint.RowPx, out double y);
                rotation = AffineTransformService.Matrix(AffineTransformService.Rigid(x, y, 0, q.BasePoint.ColumnPx, q.BasePoint.RowPx, 0));
            }

            return new NinePointCalibResult(matrix, Math.Sqrt(sum / q.Pixels.Count), sx, sy, angle * 180 / Math.PI, tilt * 180 / Math.PI, rotation, cx, cy);
        });

        internal static HHomMat2D FitMatrix(double[] xs, double[] ys, double[] us, double[] vs)
        {
            Kernel.Finite(xs);
            Kernel.Finite(ys);
            Kernel.Finite(us);
            Kernel.Finite(vs);
            using (var x = new HTuple(xs))
            using (var y = new HTuple(ys))
            using (var u = new HTuple(us))
            using (var v = new HTuple(vs))
            {
                var hom = new HHomMat2D();
                hom.VectorToHomMat2d(x, y, u, v);
                return hom;
            }
        }
    }
}
