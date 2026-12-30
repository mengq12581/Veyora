using System;

namespace Veyora.Core.Geometry
{
    /// <summary>
    /// 二维仿射变换矩阵（2x3 行主序：[M00 M01 M02; M10 M11 M12]，与 HALCON HHomMat2D 同构）。
    /// 点变换公式：x' = M00 * x + M01 * y + M02；y' = M10 * x + M11 * y + M12。
    /// </summary>
    public struct AffineMatrix2D : IEquatable<AffineMatrix2D>
    {
        private const double SingularDeterminantEpsilon = 1e-12;

        /// <summary>
        /// 初始化二维仿射变换矩阵。
        /// </summary>
        public AffineMatrix2D(double m00, double m01, double m02, double m10, double m11, double m12)
        {
            M00 = m00;
            M01 = m01;
            M02 = m02;
            M10 = m10;
            M11 = m11;
            M12 = m12;
        }

        /// <summary>
        /// 单位矩阵（无平移、无旋转、无缩放）。
        /// </summary>
        public static AffineMatrix2D Identity { get; } = new AffineMatrix2D(1.0, 0.0, 0.0, 0.0, 1.0, 0.0);

        /// <summary>
        /// 第 0 行第 0 列系数。
        /// </summary>
        public double M00 { get; }

        /// <summary>
        /// 第 0 行第 1 列系数。
        /// </summary>
        public double M01 { get; }

        /// <summary>
        /// 第 0 行第 2 列平移量（单位随输入坐标系）。
        /// </summary>
        public double M02 { get; }

        /// <summary>
        /// 第 1 行第 0 列系数。
        /// </summary>
        public double M10 { get; }

        /// <summary>
        /// 第 1 行第 1 列系数。
        /// </summary>
        public double M11 { get; }

        /// <summary>
        /// 第 1 行第 2 列平移量（单位随输入坐标系）。
        /// </summary>
        public double M12 { get; }

        /// <summary>
        /// 对通用二维向量 (x, y) 应用仿射变换。
        /// 轴向语义（Row/Col 或 Col/Row）由调用方按各自坐标系约定显式确定，本方法不写死单一轴向。
        /// </summary>
        public void Transform(double x, double y, out double outX, out double outY)
        {
            outX = M00 * x + M01 * y + M02;
            outY = M10 * x + M11 * y + M12;
        }

        /// <summary>
        /// 尝试求逆矩阵；任一输入分量非有限、行列式接近 0/非有限或计算出的逆分量溢出时，
        /// 返回 false 且 inverse 为零值。
        /// </summary>
        public bool TryInvert(out AffineMatrix2D inverse)
        {
            if (!IsFinite(M00) || !IsFinite(M01) || !IsFinite(M02)
                || !IsFinite(M10) || !IsFinite(M11) || !IsFinite(M12))
            {
                inverse = default(AffineMatrix2D);
                return false;
            }

            double determinant = M00 * M11 - M01 * M10;
            if (!IsFinite(determinant) || Math.Abs(determinant) <= SingularDeterminantEpsilon)
            {
                inverse = default(AffineMatrix2D);
                return false;
            }

            double inverseDeterminant = 1.0 / determinant;
            double inv00 = M11 * inverseDeterminant;
            double inv01 = -M01 * inverseDeterminant;
            double inv02 = (M01 * M12 - M02 * M11) * inverseDeterminant;
            double inv10 = -M10 * inverseDeterminant;
            double inv11 = M00 * inverseDeterminant;
            double inv12 = (M02 * M10 - M00 * M12) * inverseDeterminant;
            if (!IsFinite(inv00) || !IsFinite(inv01) || !IsFinite(inv02)
                || !IsFinite(inv10) || !IsFinite(inv11) || !IsFinite(inv12))
            {
                inverse = default(AffineMatrix2D);
                return false;
            }

            inverse = new AffineMatrix2D(inv00, inv01, inv02, inv10, inv11, inv12);
            return true;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        /// <summary>
        /// 按行主序返回 6 个系数副本：[M00, M01, M02, M10, M11, M12]。
        /// </summary>
        public double[] ToArray6()
        {
            return new[] { M00, M01, M02, M10, M11, M12 };
        }

        /// <inheritdoc />
        public bool Equals(AffineMatrix2D other)
        {
            return M00.Equals(other.M00)
                && M01.Equals(other.M01)
                && M02.Equals(other.M02)
                && M10.Equals(other.M10)
                && M11.Equals(other.M11)
                && M12.Equals(other.M12);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is AffineMatrix2D other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = M00.GetHashCode();
                hashCode = (hashCode * 397) ^ M01.GetHashCode();
                hashCode = (hashCode * 397) ^ M02.GetHashCode();
                hashCode = (hashCode * 397) ^ M10.GetHashCode();
                hashCode = (hashCode * 397) ^ M11.GetHashCode();
                hashCode = (hashCode * 397) ^ M12.GetHashCode();
                return hashCode;
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return $"[{M00:F6}, {M01:F6}, {M02:F6}; {M10:F6}, {M11:F6}, {M12:F6}]";
        }
    }
}
