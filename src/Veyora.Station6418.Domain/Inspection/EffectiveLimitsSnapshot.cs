using Veyora.Station6418.Domain.Archive;

namespace Veyora.Station6418.Domain.Inspection
{
    /// <summary>
    /// 单孔生效后的完整阈值快照（会写入追溯 result.json）。
    /// 所有阈值保持原始 IEEE 754 double 精度，严禁经格式化文本中转。
    /// </summary>
    public sealed class EffectiveLimitsSnapshot
    {
        /// <summary>
        /// 初始化单孔生效阈值快照。
        /// </summary>
        public EffectiveLimitsSnapshot(
            double preOffsetLimitPx,
            double postOffsetLimitPx,
            double blackMeanUpperLimit,
            double silverMeanLowerLimit,
            double glareMaxLowerLimit,
            double emptyHoleRadiusTolerancePx,
            ScrewColor targetColor)
        {
            PreOffsetLimitPx = preOffsetLimitPx;
            PostOffsetLimitPx = postOffsetLimitPx;
            BlackMeanUpperLimit = blackMeanUpperLimit;
            SilverMeanLowerLimit = silverMeanLowerLimit;
            GlareMaxLowerLimit = glareMaxLowerLimit;
            EmptyHoleRadiusTolerancePx = emptyHoleRadiusTolerancePx;
            TargetColor = targetColor;
        }

        /// <summary>锁前偏移上限（px，&lt;= 为 OK，&gt; 为 OFFSET）。</summary>
        public double PreOffsetLimitPx { get; }

        /// <summary>锁后偏移上限（px，&lt;= 为 OK，&gt; 为 OFFSET）。</summary>
        public double PostOffsetLimitPx { get; }

        /// <summary>黑钉均值上限（灰度，严格 &lt; 判定黑色）。</summary>
        public double BlackMeanUpperLimit { get; }

        /// <summary>银钉均值下限（灰度，严格 &gt; 判定银色）。</summary>
        public double SilverMeanLowerLimit { get; }

        /// <summary>过曝峰值下限（灰度，&gt;= 即判定过曝 INVALID）。</summary>
        public double GlareMaxLowerLimit { get; }

        /// <summary>空孔复核半径容差（px，严格 &lt; 判定漏锁 MISSING）。</summary>
        public double EmptyHoleRadiusTolerancePx { get; }

        /// <summary>本孔目标钉色。</summary>
        public ScrewColor TargetColor { get; }

        /// <summary>
        /// 转换为归档 result.json 持久化的阈值快照对象。
        /// </summary>
        public TraceAppliedLimits ToTraceAppliedLimits()
        {
            return new TraceAppliedLimits
            {
                PreOffsetLimitPx = PreOffsetLimitPx,
                PostOffsetLimitPx = PostOffsetLimitPx,
                BlackMeanUpperLimit = BlackMeanUpperLimit,
                SilverMeanLowerLimit = SilverMeanLowerLimit,
                GlareMaxLowerLimit = GlareMaxLowerLimit,
                EmptyHoleRadiusTolerancePx = EmptyHoleRadiusTolerancePx,
                TargetColor = TargetColor
            };
        }
    }
}
