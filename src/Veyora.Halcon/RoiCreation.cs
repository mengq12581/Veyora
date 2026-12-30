using System;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Roi;

namespace Veyora.Halcon
{
    /// <summary>按工程几何裁剪至有效域包围框，结果图由调用者释放。</summary>
    public sealed class RoiCreationService : IRoiCreationService
    {
        public OperationResult<CreateRoiResult> CreateRoi(HImage image, CreateRoiRequest request) => Kernel.Run("裁剪区域", () =>
        {
            Kernel.Input(image, request);
            using (var region = Region(request.Shape))
            using (var reduced = image.ReduceDomain(region))
            using (var domain = reduced.GetDomain())
            {
                Kernel.Require(domain.Area > 0, "裁剪区域为空。");
                var crop = reduced.CropDomain();
                try
                {
                    crop.GetImageSize(out int width, out int height);
                    return new CreateRoiResult(new HalconObjectGuard<HImage>(crop), request.Shape, width, height);
                }
                catch
                {
                    crop.Dispose();
                    throw;
                }
            }
        });

        internal static HRegion Region(RoiShape shape)
        {
            if (shape is AnnulusRoiShape ring)
            {
                if (ring.InnerRadiusPx == 0)
                    return Kernel.Publish(new HRegion(), r => r.GenCircle(ring.CenterRowPx, ring.CenterColumnPx, ring.OuterRadiusPx));
                using (var outer = Kernel.Publish(new HRegion(), r => r.GenCircle(ring.CenterRowPx, ring.CenterColumnPx, ring.OuterRadiusPx)))
                using (var inner = Kernel.Publish(new HRegion(), r => r.GenCircle(ring.CenterRowPx, ring.CenterColumnPx, ring.InnerRadiusPx)))
                    return outer.Difference(inner);
            }

            return Kernel.Publish(new HRegion(), r =>
            {
                if (shape is CircleRoiShape c)
                    r.GenCircle(c.CenterRowPx, c.CenterColumnPx, c.RadiusPx);
                else if (shape is Rectangle1RoiShape a)
                    r.GenRectangle1(a.Row1Px, a.Column1Px, a.Row2Px, a.Column2Px);
                // 工程旋转矩形的角度正方向与区域算子相反。
                else if (shape is Rectangle2RoiShape b)
                    r.GenRectangle2(b.CenterRowPx, b.CenterColumnPx, -b.PhiRad, b.HalfLength1Px, b.HalfLength2Px);
                else if (shape is PointRoiShape p)
                    r.GenRegionPoints((int)Math.Round(p.RowPx), (int)Math.Round(p.ColumnPx));
                else if (shape is LineRoiShape l)
                    r.GenRegionLine((int)Math.Round(l.StartRowPx), (int)Math.Round(l.StartColumnPx), (int)Math.Round(l.EndRowPx), (int)Math.Round(l.EndColumnPx));
                else
                    throw new ArgumentException("不支持的区域。");
            });
        }
    }
}
