using System;
using System.Collections.Generic;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;

namespace Veyora.Halcon
{
    /// <summary>返回测圆结果与采样点。拟合失败时检查失败载荷中的 IsNoFit。</summary>
    public sealed class CircleMeasurementService : ICircleMeasurementService
    {
        public OperationResult<CircleMeasurementResult> MeasureCircle(HImage image, CircleMeasurementRequest request)
        {
            var result = Kernel.Run("测圆", () => Measure(image, request));
            if (result.IsSuccess && !result.Value.CirclePx.IsValid)
                return OperationResult<CircleMeasurementResult>.FailWithValue(result.Value, OperationFailureKind.AlgorithmFailed, "CIRCLE_FIT", result.Value.IsNoFit ? "边缘点不足。" : "拟合圆无效。");
            return result;
        }

        private static CircleMeasurementResult Measure(HImage image, CircleMeasurementRequest q)
        {
            Kernel.Input(image, q);
            var c = q.Initial;
            Kernel.Finite(q.Length1, q.Length2, q.Threshold);
            Kernel.Require(c.IsValid && q.Length1 > 0 && q.Length2 > 0 && q.Threshold >= 0 && q.PointsOrder >= 0, "测圆参数无效。");
            using (var model = new HMetrologyModel())
            using (var initial = new HTuple(new[] { c.CenterRowPx, c.CenterColumnPx, c.RadiusPx }))
            using (var names = new HTuple())
            using (var values = new HTuple())
            using (var all = new HTuple("all"))
            using (var type = new HTuple("result_type"))
            using (var parameters = new HTuple("all_param"))
            using (var mask = q.DisableRegion == null ? null : RoiCreationService.Region(q.DisableRegion))
            {
                // 保留默认卡尺间距与极性，历史点序只控制平滑系数。
                model.AddMetrologyObjectGeneric("circle", initial, q.Length1, q.Length2, q.PointsOrder + 1.0, q.Threshold, names, values);
                model.ApplyMetrologyModel(image);
                using (var contours = model.GetMetrologyObjectMeasures("all", "all", out var rows, out var cols))
                using (rows)
                using (cols)
                {
                    if (rows.Length != cols.Length)
                        throw new InvalidOperationException("边缘行列数量不一致。");
                    var points = new List<ImageCoordinate>();
                    bool filtered = mask != null && mask.Area > 0;
                    // 旧屏蔽路径省略末端采样点，必须保持相同的代数拟合输入。
                    int count = filtered ? rows.Length - 1 : rows.Length;
                    for (int i = 0; i < count; i++)
                    {
                        double r = rows[i].D, x = cols[i].D;
                        if (!filtered || mask.TestRegionPoint(r, x) == 0)
                            points.Add(new ImageCoordinate(r, x));
                    }

                    var overlays = new List<OverlayShapeDescriptor>
                    {
                        new OverlayShapeDescriptor(OverlayLayer.Caliper, "#FFFF00", 1, new CircleRoiShape("search", c.CenterRowPx, c.CenterColumnPx, c.RadiusPx))
                    };
                    if (points.Count < 3)
                        return new CircleMeasurementResult(default, true, points, overlays);
                    using (var fit = filtered ? null : model.GetMetrologyObjectResult(all, all, type, parameters))
                    {
                        var raw = fit != null && fit.Length >= 3 ? new ImageCirclePx(fit[0].D, fit[1].D, fit[2].D) : Fit(points);
                        bool round = q.LegacyFourDecimalRounding;
                        var circle = new ImageCirclePx(Kernel.Round(raw.CenterRowPx, round), Kernel.Round(raw.CenterColumnPx, round), Kernel.Round(raw.RadiusPx, round));
                        if (circle.IsValid)
                            overlays.Add(new OverlayShapeDescriptor(OverlayLayer.ResultContour, "#00FF7F", 2, new CircleRoiShape("circle", circle.CenterRowPx, circle.CenterColumnPx, circle.RadiusPx)));
                        return new CircleMeasurementResult(circle, false, points, overlays);
                    }
                }
            }
        }

        /// <summary>代数最小二乘回退，累加顺序与历史行列定义一致。</summary>
        internal static ImageCirclePx Fit(IReadOnlyList<ImageCoordinate> points)
        {
            double x = 0, y = 0, xx = 0, yy = 0, xy = 0, xxx = 0, yyy = 0, xxy = 0, xyy = 0;
            foreach (var point in points)
            {
                double r = point.RowPx, c = point.ColumnPx, r2 = r * r, c2 = c * c;
                x += r;
                y += c;
                xx += r2;
                yy += c2;
                xy += r * c;
                xxx += r2 * r;
                yyy += c2 * c;
                xxy += r2 * c;
                xyy += r * c2;
            }

            int n = points.Count;
            double u = n * xx - x * x, v = n * xy - x * y, w = n * yy - y * y;
            double p = n * xxx + n * xyy - (xx + yy) * x, q = n * xxy + n * yyy - (xx + yy) * y;
            double det = u * w - v * v;
            if (det == 0)
                return default;
            double a = (q * v - p * w) / det, b = (q * u - p * v) / -det;
            double constant = -(a * x + b * y + xx + yy) / n;
            return new ImageCirclePx(-a / 2, -b / 2, Math.Sqrt(a * a + b * b - 4 * constant) / 2);
        }
    }
}
