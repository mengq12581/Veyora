using System;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;

namespace Veyora.Halcon
{
    /// <summary>按参考与当前位姿计算双向矩阵，可选生成等尺寸修正图。</summary>
    public sealed class PositionCorrectionService : IPositionCorrectionService
    {
        public OperationResult<PositionCorrectionResult> Correct(HImage image, PositionCorrectionRequest request) => Kernel.Run("位置修正", () =>
        {
            Kernel.Require(request != null, "未提供修正参数。");
            if (request.CorrectImage)
                Kernel.Input(image, request);
            var a = request.Reference;
            var b = request.Current;
            var dx = b.ColumnPx - a.ColumnPx;
            var dy = b.RowPx - a.RowPx;
            var angle = GeometryMath.NormalizeAngleDeg((b.AngleRad - a.AngleRad) * 180 / Math.PI);
            Check(dx, request.MaxOffsetXPx, "X");
            Check(dy, request.MaxOffsetYPx, "Y");
            Check(angle, request.MaxOffsetPhiDeg, "角度");
            // 图像矩阵以行为第一坐标，只有重采样时才修正像素中心。
            var forward = Between(a, b);
            var inverse = Between(b, a);
            var f = AffineTransformService.Matrix(forward);
            var c = AffineTransformService.Matrix(inverse);
            var imageMat = inverse.HomMat2dTranslate(0.5, 0.5).HomMat2dTranslateLocal(-0.5, -0.5);
            var corrected = request.CorrectImage ? new HalconObjectGuard<HImage>(image.AffineTransImage(imageMat, "bilinear", "false")) : null;
            return new PositionCorrectionResult(b, dx, dy, angle, f, c, corrected);
        });

        private static HHomMat2D Between(ImagePosePx a, ImagePosePx b) => AffineTransformService.Rigid(a.RowPx, a.ColumnPx, a.AngleRad, b.RowPx, b.ColumnPx, b.AngleRad);

        private static void Check(double offset, double limit, string axis)
        {
            Kernel.Finite(offset, limit);
            Kernel.Require(limit >= 0, "偏移上限不能为负。");
            if (limit > 0 && Math.Abs(offset) > limit)
                throw new InvalidOperationException(axis + " 偏移超限。");
        }
    }
}
