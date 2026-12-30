using System;

namespace Veyora.Station6418.Domain.Statistics
{
    /// <summary>
    /// 单遍 Welford 数值稳定统计器（均值、样本标准差、双侧 Cpk）。
    /// 样本筛选（状态与有限/非负约束）由调用方在 <see cref="Add"/> 之前完成。
    /// </summary>
    public sealed class WelfordAccumulator
    {
        private int _count;
        private double _mean;
        private double _sumSquaredDelta;

        /// <summary>已纳入的样本数。</summary>
        public int Count => _count;

        /// <summary>样本均值；无样本时为 0。</summary>
        public double Mean => _mean;

        /// <summary>样本标准差（n-1）；样本数小于 2 时为 0。</summary>
        public double SampleStandardDeviation
        {
            get
            {
                if (_count < 2)
                {
                    return 0.0;
                }

                return Math.Sqrt(_sumSquaredDelta / (_count - 1));
            }
        }

        /// <summary>
        /// 纳入一个有限数值样本；非有限值会破坏 Welford 累积量，显式拒绝。
        /// </summary>
        public void Add(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Welford 统计只接受有限数值。");
            }

            _count++;
            double delta = value - _mean;
            _mean += delta / _count;
            _sumSquaredDelta += delta * (value - _mean);
        }

        /// <summary>
        /// 计算双侧 Cpk：<c>min(USL - Mean, Mean - LSL) / (3 * 样本标准差)</c>；
        /// 规格限非有限、规格上下限倒置、标准差小于等于 0（零方差或样本不足）时返回 null。
        /// </summary>
        public double? ComputeCpk(double lowerSpecLimit, double upperSpecLimit)
        {
            if (!IsFinite(lowerSpecLimit) || !IsFinite(upperSpecLimit) || !IsFinite(_mean)
                || upperSpecLimit <= lowerSpecLimit)
            {
                return null;
            }

            double deviation = SampleStandardDeviation;
            if (!IsFinite(deviation) || deviation <= 0.0)
            {
                return null;
            }

            double distance = Math.Min(upperSpecLimit - _mean, _mean - lowerSpecLimit);
            double cpk = distance / (3.0 * deviation);
            return IsFinite(cpk) ? (double?)cpk : null;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
