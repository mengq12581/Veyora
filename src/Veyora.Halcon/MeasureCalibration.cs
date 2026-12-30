using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;

namespace Veyora.Halcon
{
    /// <summary>在自有灰度副本上执行可取消的圆孔阵列标定。</summary>
    public sealed class MeasureCalibrationService : IMeasureCalibrationService
    {
        public Task<OperationResult<MeasureCalibResult>> CalibrateGridAsync(HImage image, MeasureCalibRequest request, CancellationToken ct)
        {
            var owned = Kernel.Run("标定图像", () =>
            {
                ct.ThrowIfCancellationRequested();
                Kernel.Input(image, request);
                Kernel.Finite(request.DistanceMm, request.Threshold);
                Kernel.Require(request.BoardType == 0 && request.DistanceMm > 0 && request.Threshold > 0 && request.Threshold < 255, "仅支持正间距圆孔板，阈值须在 0 和 255 之间。");
                int channels = image.CountChannels();
                Kernel.Require(channels == 1 || channels == 3, "仅支持灰度或 RGB。");
                return channels == 3 ? image.Rgb1ToGray() : image.CopyImage();
            });
            if (!owned.IsSuccess)
                return Task.FromResult(OperationResult<MeasureCalibResult>.Fail(owned.FailureKind, owned.ErrorCode, owned.Message));
            // 取消也要进入释放路径，不能由调度器直接丢弃带图像的工作项。
            return Task.Run(() =>
            {
                using (owned.Value)
                    return Kernel.Run("圆孔板标定", () => Detect(owned.Value, request, ct));
            });
        }

        private static MeasureCalibResult Detect(HImage gray, MeasureCalibRequest q, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using (var domain = gray.GetDomain())
            using (var roi = q.DetectRegion == null ? null : RoiCreationService.Region(q.DetectRegion))
            using (var mask = q.DisableRegion == null ? null : RoiCreationService.Region(q.DisableRegion))
            using (var search = roi == null ? null : domain.Intersection(roi))
            using (var effective = mask == null ? null : (search ?? domain).Difference(mask))
            {
                var area = effective ?? search ?? domain;
                Kernel.Require(area.Area > 0, "有效搜索区域为空。");
                using (var reduced = gray.ReduceDomain(area))
                using (var contours = reduced.ThresholdSubPix(q.Threshold))
                using (var circles = contours.SelectShapeXld("circularity", "and", 0.8, 1.01))
                {
                    ct.ThrowIfCancellationRequested();
                    int count = circles.CountObj();
                    if (count < 4 || count > 2000)
                        throw new InvalidOperationException("圆孔候选数超出 4 至 2000。");
                    using (var lengths = circles.LengthXld())
                    {
                        double median = lengths.DArr.OrderBy(x => x).ElementAt(count / 2);
                        using (var selected = circles.SelectShapeXld("contlength", "and", median * 0.7, median * 1.3))
                        {
                            selected.FitCircleContourXld("algebraic", -1, 0, 0, 3, 2, out HTuple rows, out HTuple cols, out HTuple radii, out HTuple start, out HTuple end, out HTuple order);
                            using (rows)
                            using (cols)
                            using (radii)
                            using (start)
                            using (end)
                            using (order)
                            {
                                if (rows.Length < 4)
                                    throw new InvalidOperationException("有效圆孔不足四个。");
                                return FitGrid(rows.DArr, cols.DArr, q.DistanceMm, ct);
                            }
                        }
                    }
                }
            }
        }

        private static MeasureCalibResult FitGrid(double[] rows, double[] cols, double pitch, CancellationToken ct)
        {
            int n = rows.Length;
            var nearest = Enumerable.Repeat(double.MaxValue, n).ToArray();
            for (int i = 0; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                for (int j = i + 1; j < n; j++)
                {
                    double distance = Math.Sqrt(Math.Pow(rows[i] - rows[j], 2) + Math.Pow(cols[i] - cols[j], 2));
                    nearest[i] = Math.Min(nearest[i], distance);
                    nearest[j] = Math.Min(nearest[j], distance);
                }
            }

            Array.Sort(nearest);
            double spacing = nearest[n / 2];
            if (!(spacing >= 1))
                throw new InvalidOperationException("标志点间距过小。");
            // 方阵的四个邻接方向等价，四倍角平均后再还原网格方向。
            double cosine = 0, sine = 0;
            for (int i = 0; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                for (int j = i + 1; j < n; j++)
                {
                    double dx = cols[j] - cols[i], dy = rows[j] - rows[i];
                    double length = Math.Sqrt(dx * dx + dy * dy);
                    if (length < spacing * 0.8 || length > spacing * 1.2)
                        continue;
                    double angle = 4 * Math.Atan2(dy, dx);
                    cosine += Math.Cos(angle);
                    sine += Math.Sin(angle);
                }
            }

            if (cosine * cosine + sine * sine < 0.01)
                throw new InvalidOperationException("无规则邻接方向。");
            double phi = Math.Atan2(sine, cosine) / 4, c = Math.Cos(phi), s = Math.Sin(phi);
            var x = new double[n];
            var y = new double[n];
            var cells = new HashSet<(double, double)>();
            for (int i = 0; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                double dx = cols[i] - cols[0], dy = rows[i] - rows[0];
                double u = (dx * c + dy * s) / spacing, v = (-dx * s + dy * c) / spacing;
                double a = Math.Round(u), b = Math.Round(v);
                if (Math.Abs(a - u) > 0.2 || Math.Abs(b - v) > 0.2 || !cells.Add((a, b)))
                    throw new InvalidOperationException("圆孔间距不规则。");
                x[i] = a * pitch;
                y[i] = b * pitch;
            }

            var hom = NinePointCalibrationService.FitMatrix(x, y, cols, rows);
            double sx = hom.HomMat2dToAffinePar(out double sy, out double angleOut, out double slant, out double tx, out double ty);
            if (!(sx > 0 && sy > 0) || Math.Abs(slant) > 0.05 || Math.Abs(sx - sy) > 0.05 * Math.Max(sx, sy))
                throw new InvalidOperationException("标定板倾斜或共线。");
            double scale = (1 / sx + 1 / sy) / 2, sum = 0;
            var points = new BoardPoint[n];
            for (int i = 0; i < n; i++)
            {
                double col = hom.AffineTransPoint2d(x[i], y[i], out double row);
                sum += Math.Pow(col - cols[i], 2) + Math.Pow(row - rows[i], 2);
                points[i] = new BoardPoint(new ImageCoordinate(rows[i], cols[i]), new Point2D(col * scale, row * scale));
            }

            double rms = Math.Sqrt(sum / n);
            Kernel.Finite(scale, rms);
            if (scale <= 0 || rms > spacing * 0.15)
                throw new InvalidOperationException("拟合误差过大。");
            ct.ThrowIfCancellationRequested();
            return new MeasureCalibResult(scale, scale, rms, points);
        }
    }
}
