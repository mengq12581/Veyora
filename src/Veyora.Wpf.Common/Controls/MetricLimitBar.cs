using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>实测-限值对照条的判定状态。</summary>
    public enum MetricLimitState
    {
        /// <summary>实测值缺失（显示 "—"），不伪造 0.00。</summary>
        Unknown = 0,

        /// <summary>正常范围内。</summary>
        Normal = 1,

        /// <summary>达到限值预警比例，尚未超限。</summary>
        Warning = 2,

        /// <summary>超出限值。</summary>
        Exceeded = 3
    }

    /// <summary>
    /// 实测-限值对照条：直观呈现锁前/锁后偏距与限值，或灰度均值与区间。
    /// 缺失值显示 "—"；显示舍入仅影响文本，不改写 <see cref="ActualValue"/> 原始值。
    /// </summary>
    public class MetricLimitBar : Control
    {
        /// <summary>进度条满量程 = 限值 × 该系数，用于在条上绘制阈值刻度线。</summary>
        public const double ProgressSpanFactor = 1.25;

        /// <summary>缺失值统一显示文本。</summary>
        public const string MissingDisplayText = "—";

        private static readonly DependencyPropertyKey ActualTextPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(ActualText),
            typeof(string),
            typeof(MetricLimitBar),
            new PropertyMetadata(MissingDisplayText));

        private static readonly DependencyPropertyKey LimitTextPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(LimitText),
            typeof(string),
            typeof(MetricLimitBar),
            new PropertyMetadata(MissingDisplayText));

        private static readonly DependencyPropertyKey StatePropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(State),
            typeof(MetricLimitState),
            typeof(MetricLimitBar),
            new PropertyMetadata(MetricLimitState.Unknown));

        private static readonly DependencyPropertyKey RatioPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(Ratio),
            typeof(double),
            typeof(MetricLimitBar),
            new PropertyMetadata(0.0));

        private static readonly DependencyPropertyKey HasLimitPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(HasLimit),
            typeof(bool),
            typeof(MetricLimitBar),
            new PropertyMetadata(false));

        private static readonly DependencyPropertyKey BadgeTextPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(BadgeText),
            typeof(string),
            typeof(MetricLimitBar),
            new PropertyMetadata(string.Empty));

        /// <summary>实测值文本（只读计算属性）。</summary>
        public static readonly DependencyProperty ActualTextProperty = ActualTextPropertyKey.DependencyProperty;

        /// <summary>限值文本（只读计算属性）。</summary>
        public static readonly DependencyProperty LimitTextProperty = LimitTextPropertyKey.DependencyProperty;

        /// <summary>判定状态（只读计算属性）。</summary>
        public static readonly DependencyProperty StateProperty = StatePropertyKey.DependencyProperty;

        /// <summary>进度条映射比例 [0,1]（只读计算属性）。</summary>
        public static readonly DependencyProperty RatioProperty = RatioPropertyKey.DependencyProperty;

        /// <summary>是否存在有效限值（只读计算属性）。</summary>
        public static readonly DependencyProperty HasLimitProperty = HasLimitPropertyKey.DependencyProperty;

        /// <summary>超差 / 预警徽标文本（只读计算属性）。</summary>
        public static readonly DependencyProperty BadgeTextProperty = BadgeTextPropertyKey.DependencyProperty;

        /// <summary>标签依赖属性。</summary>
        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
            nameof(Label),
            typeof(string),
            typeof(MetricLimitBar),
            new PropertyMetadata(string.Empty));

        /// <summary>实测值依赖属性；缺失时为 null。</summary>
        public static readonly DependencyProperty ActualValueProperty = DependencyProperty.Register(
            nameof(ActualValue),
            typeof(double?),
            typeof(MetricLimitBar),
            new PropertyMetadata(null, OnInputChanged));

        /// <summary>限值依赖属性；缺失时为 null。</summary>
        public static readonly DependencyProperty LimitValueProperty = DependencyProperty.Register(
            nameof(LimitValue),
            typeof(double?),
            typeof(MetricLimitBar),
            new PropertyMetadata(null, OnInputChanged));

        /// <summary>预警比例（默认 0.8，达到限值 80% 显琥珀预警）。</summary>
        public static readonly DependencyProperty WarningRatioProperty = DependencyProperty.Register(
            nameof(WarningRatio),
            typeof(double),
            typeof(MetricLimitBar),
            new PropertyMetadata(0.8, OnInputChanged));

        /// <summary>工程单位，如 "px" / "mm"。</summary>
        public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
            nameof(Unit),
            typeof(string),
            typeof(MetricLimitBar),
            new PropertyMetadata(string.Empty));

        /// <summary>数值显示格式（默认 "F2"），仅影响显示舍入。</summary>
        public static readonly DependencyProperty ValueFormatProperty = DependencyProperty.Register(
            nameof(ValueFormat),
            typeof(string),
            typeof(MetricLimitBar),
            new PropertyMetadata("F2", OnInputChanged));

        /// <summary>是否反向限值（默认 false 表示 Actual &lt;= Limit 合格；true 表示 Actual &gt;= Limit 合格）。</summary>
        public static readonly DependencyProperty IsInvertedLimitProperty = DependencyProperty.Register(
            nameof(IsInvertedLimit),
            typeof(bool),
            typeof(MetricLimitBar),
            new PropertyMetadata(false, OnInputChanged));

        static MetricLimitBar()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(MetricLimitBar),
                new FrameworkPropertyMetadata(typeof(MetricLimitBar)));
        }

        /// <summary>标签，如 "锁后偏距"。</summary>
        public string Label
        {
            get { return (string)GetValue(LabelProperty); }
            set { SetValue(LabelProperty, value); }
        }

        /// <summary>实测值；缺失时为 null。</summary>
        public double? ActualValue
        {
            get { return (double?)GetValue(ActualValueProperty); }
            set { SetValue(ActualValueProperty, value); }
        }

        /// <summary>限值；缺失时为 null。</summary>
        public double? LimitValue
        {
            get { return (double?)GetValue(LimitValueProperty); }
            set { SetValue(LimitValueProperty, value); }
        }

        /// <summary>预警比例（0~1）。</summary>
        public double WarningRatio
        {
            get { return (double)GetValue(WarningRatioProperty); }
            set { SetValue(WarningRatioProperty, value); }
        }

        /// <summary>工程单位。</summary>
        public string Unit
        {
            get { return (string)GetValue(UnitProperty); }
            set { SetValue(UnitProperty, value); }
        }

        /// <summary>数值显示格式。</summary>
        public string ValueFormat
        {
            get { return (string)GetValue(ValueFormatProperty); }
            set { SetValue(ValueFormatProperty, value); }
        }

        /// <summary>是否反向限值（下限约束）。</summary>
        public bool IsInvertedLimit
        {
            get { return (bool)GetValue(IsInvertedLimitProperty); }
            set { SetValue(IsInvertedLimitProperty, value); }
        }

        /// <summary>实测值显示文本；缺失时为 "—"。</summary>
        public string ActualText
        {
            get { return (string)GetValue(ActualTextProperty); }
        }

        /// <summary>限值显示文本；缺失时为 "—"。</summary>
        public string LimitText
        {
            get { return (string)GetValue(LimitTextProperty); }
        }

        /// <summary>当前判定状态。</summary>
        public MetricLimitState State
        {
            get { return (MetricLimitState)GetValue(StateProperty); }
        }

        /// <summary>进度条映射比例 [0,1]：Clamp(Actual / (Limit * 1.25), 0, 1)。</summary>
        public double Ratio
        {
            get { return (double)GetValue(RatioProperty); }
        }

        /// <summary>是否存在有效限值。</summary>
        public bool HasLimit
        {
            get { return (bool)GetValue(HasLimitProperty); }
        }

        /// <summary>超差 / 预警徽标文本；正常或缺失时为空串。</summary>
        public string BadgeText
        {
            get { return (string)GetValue(BadgeTextProperty); }
        }

        /// <summary>纯函数：计算进度条比例映射。</summary>
        public static double ComputeRatio(double? actualValue, double? limitValue)
        {
            if (!IsFinite(actualValue) || !IsFinite(limitValue) || limitValue.Value <= 0.0)
            {
                return 0.0;
            }

            double ratio = actualValue.Value / (limitValue.Value * ProgressSpanFactor);
            if (double.IsNaN(ratio) || double.IsInfinity(ratio))
            {
                return 0.0;
            }

            return Clamp01(ratio);
        }

        /// <summary>纯函数：按限值与方向判定 Normal / Warning / Exceeded / Unknown。</summary>
        public static MetricLimitState EvaluateState(
            double? actualValue,
            double? limitValue,
            double warningRatio,
            bool isInvertedLimit)
        {
            if (!IsFinite(actualValue))
            {
                return MetricLimitState.Unknown;
            }

            if (!IsFinite(limitValue))
            {
                return MetricLimitState.Normal;
            }

            double actual = actualValue.Value;
            double limit = limitValue.Value;
            double ratio = double.IsNaN(warningRatio) ? 0.8 : Clamp01(warningRatio);

            if (limit <= 0.0)
            {
                // 非正限值不存在比例预警区间，仅按直接比较给出超限结论。
                bool exceededZero = isInvertedLimit ? actual < limit : actual > limit;
                return exceededZero ? MetricLimitState.Exceeded : MetricLimitState.Normal;
            }

            if (isInvertedLimit)
            {
                // 下限约束（如银钉下限）：低于限值即超差；高于限值但在 (2 - ratio) 倍以内为预警区。
                if (actual < limit)
                {
                    return MetricLimitState.Exceeded;
                }

                return actual <= limit * (2.0 - ratio) + 1e-9 ? MetricLimitState.Warning : MetricLimitState.Normal;
            }

            if (actual > limit)
            {
                return MetricLimitState.Exceeded;
            }

            // 浮点阈值比较保留 1e-9 容差，避免 3.5 * 0.8 = 2.8000000000000003 之类误差导致边界漏判。
            return actual + 1e-9 >= limit * ratio ? MetricLimitState.Warning : MetricLimitState.Normal;
        }

        private static void OnInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((MetricLimitBar)d).UpdateComputed();
        }

        private static bool IsFinite(double? value)
        {
            return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);
        }

        private static double Clamp01(double value)
        {
            if (value < 0.0)
            {
                return 0.0;
            }

            if (value > 1.0)
            {
                return 1.0;
            }

            return value;
        }

        private void UpdateComputed()
        {
            double? actual = ActualValue;
            double? limit = LimitValue;
            string format = string.IsNullOrWhiteSpace(ValueFormat) ? "F2" : ValueFormat;

            bool actualPresent = IsFinite(actual);
            bool limitPresent = IsFinite(limit);

            string actualText = actualPresent
                ? actual.Value.ToString(format, CultureInfo.InvariantCulture)
                : MissingDisplayText;
            string limitText = limitPresent
                ? limit.Value.ToString(format, CultureInfo.InvariantCulture)
                : MissingDisplayText;

            double ratio = ComputeRatio(actual, limit);
            MetricLimitState state = EvaluateState(actual, limit, WarningRatio, IsInvertedLimit);
            string badge = state == MetricLimitState.Exceeded
                ? "超差"
                : (state == MetricLimitState.Warning ? "预警" : string.Empty);

            SetValue(ActualTextPropertyKey, actualText);
            SetValue(LimitTextPropertyKey, limitText);
            SetValue(RatioPropertyKey, ratio);
            SetValue(StatePropertyKey, state);
            SetValue(HasLimitPropertyKey, limitPresent);
            SetValue(BadgeTextPropertyKey, badge);
        }
    }
}
