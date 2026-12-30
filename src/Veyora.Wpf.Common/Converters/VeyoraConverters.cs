using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Veyora.Wpf.Common.Converters
{
    /// <summary>布尔值到 Visibility 的转换器；ConverterParameter 传 "Invert" 或设置 Invert=true 取反。</summary>
    public sealed class BoolToVisibilityConverter : IValueConverter
    {
        /// <summary>是否取反。</summary>
        public bool Invert { get; set; }

        /// <inheritdoc />
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool flag = value is bool && (bool)value;
            bool invert = Invert ^ IsInvertParameter(parameter);
            if (invert)
            {
                flag = !flag;
            }

            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <inheritdoc />
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool visible = value is Visibility && (Visibility)value == Visibility.Visible;
            bool invert = Invert ^ IsInvertParameter(parameter);
            return invert ? !visible : visible;
        }

        private static bool IsInvertParameter(object parameter)
        {
            string text = parameter as string;
            return text != null && string.Equals(text, "Invert", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>空值 / 空字符串到 Visibility 的转换器（null 或 "" 折叠）。</summary>
    public sealed class NullToVisibilityConverter : IValueConverter
    {
        /// <summary>是否取反（Invert=true 时非空可见）。</summary>
        public bool Invert { get; set; }

        /// <inheritdoc />
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string text = value as string;
            bool hasContent = value != null && (text == null || text.Length > 0);
            if (Invert)
            {
                hasContent = !hasContent;
            }

            return hasContent ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <inheritdoc />
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }
}
