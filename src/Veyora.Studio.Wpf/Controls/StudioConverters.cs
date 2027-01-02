using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf.Controls
{
    /// <summary>工具分类键到分类强调色的映射转换器（颜色取自 B-1a 原型分类色板）。</summary>
    public sealed class StudioCategoryBrushConverter : IValueConverter
    {
        private static readonly Dictionary<string, Color> Colors = new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            ["collect"] = Color.FromRgb(0x4D, 0x7E, 0xA8),
            ["locate"] = Color.FromRgb(0xC2, 0x84, 0x2F),
            ["measure"] = Color.FromRgb(0x3F, 0x9A, 0xB8),
            ["data"] = Color.FromRgb(0x4A, 0x9E, 0x86),
            ["region"] = Color.FromRgb(0x8B, 0x81, 0x45),
            ["calib"] = Color.FromRgb(0x7D, 0x8F, 0xA8),
            ["control"] = Color.FromRgb(0x8D, 0x6F, 0xB8),
            ["unknown"] = Color.FromRgb(0xC2, 0x6B, 0x4A)
        };

        private static readonly Dictionary<string, Brush> FrozenBrushes = CreateBrushes();

        /// <inheritdoc />
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string key = value as string;
            Brush brush;
            if (key != null && FrozenBrushes.TryGetValue(key, out brush))
            {
                return brush;
            }

            return FrozenBrushes["unknown"];
        }

        /// <inheritdoc />
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }

        private static Dictionary<string, Brush> CreateBrushes()
        {
            var result = new Dictionary<string, Brush>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Color> pair in Colors)
            {
                var brush = new SolidColorBrush(pair.Value);
                brush.Freeze();
                result[pair.Key] = brush;
            }

            return result;
        }
    }

    /// <summary>节点启用状态 → 节点卡片/状态胶囊透明度的轻量转换（禁用置灰）。</summary>
    public sealed class StudioEnabledOpacityConverter : IValueConverter
    {
        /// <inheritdoc />
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool enabled = !(value is bool) || (bool)value;
            return enabled ? 1.0 : 0.55;
        }

        /// <inheritdoc />
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    /// <summary>
    /// 节点 7 态运行语义 → 状态色画刷（与 StudioTheme.xaml 的 Studio.Brush.State.* Token 同色板；
    /// 供不可变历史记录行直接按枚举绑定）。
    /// </summary>
    public sealed class StudioRunStateBrushConverter : IValueConverter
    {
        private static readonly Brush NotRunBrush = CreateFrozenBrush(0x8E, 0x99, 0xA6);
        private static readonly Brush DisabledBrush = CreateFrozenBrush(0x5F, 0x6B, 0x78);
        private static readonly Brush SkippedBrush = CreateFrozenBrush(0x7E, 0x93, 0xA8);
        private static readonly Brush OkBrush = CreateFrozenBrush(0x4D, 0xB0, 0x7A);
        private static readonly Brush BusinessNgBrush = CreateFrozenBrush(0xE3, 0xAA, 0x44);
        private static readonly Brush AlgorithmFailedBrush = CreateFrozenBrush(0xE0, 0x66, 0x5C);
        private static readonly Brush CanceledBrush = CreateFrozenBrush(0xB5, 0x7E, 0xDC);

        /// <inheritdoc />
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is StudioNodeRunState)
            {
                switch ((StudioNodeRunState)value)
                {
                    case StudioNodeRunState.Disabled:
                        return DisabledBrush;
                    case StudioNodeRunState.Skipped:
                        return SkippedBrush;
                    case StudioNodeRunState.Ok:
                        return OkBrush;
                    case StudioNodeRunState.BusinessNg:
                        return BusinessNgBrush;
                    case StudioNodeRunState.AlgorithmFailed:
                        return AlgorithmFailedBrush;
                    case StudioNodeRunState.Canceled:
                        return CanceledBrush;
                    default:
                        return NotRunBrush;
                }
            }

            return NotRunBrush;
        }

        /// <inheritdoc />
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }

        private static Brush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>节点 7 态运行语义 → 中文状态文案转换器。</summary>
    public sealed class StudioRunStateTextConverter : IValueConverter
    {
        /// <inheritdoc />
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is StudioNodeRunState
                ? StudioRunStateFormat.ToText((StudioNodeRunState)value)
                : StudioRunStateFormat.ToText(StudioNodeRunState.NotRun);
        }

        /// <inheritdoc />
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }
}
