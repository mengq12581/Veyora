using System;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;

namespace Veyora.Halcon
{
    /// <summary>按通用坐标顺序执行刚体矩阵构造与点变换。</summary>
    public sealed class AffineTransformService : IAffineTransformService
    {
        public OperationResult<AffineMatrix2D> BuildRigidMatrix(double fromX, double fromY, double fromPhiRad, double toX, double toY, double toPhiRad) => Kernel.Run("刚体矩阵", () => Matrix(Rigid(fromX, fromY, fromPhiRad, toX, toY, toPhiRad)));

        public OperationResult<(double OutX, double OutY)> TransformPoint(AffineMatrix2D matrix, double x, double y) => Kernel.Run("仿射变换", () =>
        {
            Kernel.Finite(x, y);
            matrix.Transform(x, y, out var u, out var v);
            Kernel.Finite(u, v);
            return (u, v);
        });

        internal static HHomMat2D Rigid(double x, double y, double phi, double u, double v, double angle)
        {
            Kernel.Finite(x, y, phi, u, v, angle);
            var hom = new HHomMat2D();
            hom.VectorAngleToRigid(x, y, phi, u, v, angle);
            return hom;
        }

        internal static AffineMatrix2D Matrix(HHomMat2D hom)
        {
            var m = hom.RawData.DArr;
            Kernel.Finite(m);
            return new AffineMatrix2D(m[0], m[1], m[2], m[3], m[4], m[5]);
        }
    }
}
