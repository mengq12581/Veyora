using System;
using System.Globalization;
using System.Windows.Media;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// HALCON 18.11 与 WPF 颜色及字体规范化工具。
    /// 既提供 HALCON 18.11 兼容的 7 位 <c>#RRGGBB</c> 规范化（剥离 <c>#AARRGGBB</c> Alpha 通道），
    /// 也提供纯 WPF 矢量渲染所需的冻结 <see cref="SolidColorBrush"/> 转换。
    /// </summary>
    public static class HalconColorNormalizer
    {
        /// <summary>
        /// 默认兜底高亮颜色（工业合格绿）。
        /// </summary>
        public const string DefaultFallbackHex = "#00FF7F";

        /// <summary>
        /// 将 <c>#RRGGBB</c> 或 <c>#AARRGGBB</c> 规范化为 HALCON 18.11 兼容的 7 位大写 <c>#RRGGBB</c>。
        /// 格式非法时抛出 <see cref="ArgumentException"/>。
        /// </summary>
        public static string Normalize(string colorHex)
        {
            string normalized;
            if (!TryNormalize(colorHex, out normalized))
            {
                throw new ArgumentException("颜色格式必须为 #RRGGBB 或 #AARRGGBB 十六进制文本。", nameof(colorHex));
            }

            return normalized;
        }

        /// <summary>
        /// 尝试将十六进制颜色文本规范化为 7 位 <c>#RRGGBB</c>。
        /// </summary>
        public static bool TryNormalize(string colorHex, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(colorHex))
            {
                return false;
            }

            string trimmed = colorHex.Trim();
            if (trimmed[0] != '#' || (trimmed.Length != 7 && trimmed.Length != 9))
            {
                return false;
            }

            for (int index = 1; index < trimmed.Length; index++)
            {
                char c = trimmed[index];
                bool isHex = (c >= '0' && c <= '9')
                    || (c >= 'a' && c <= 'f')
                    || (c >= 'A' && c <= 'F');
                if (!isHex)
                {
                    return false;
                }
            }

            if (trimmed.Length == 9)
            {
                normalized = "#" + trimmed.Substring(3, 6).ToUpperInvariant();
                return true;
            }

            normalized = trimmed.ToUpperInvariant();
            return true;
        }

        /// <summary>
        /// 规范化颜色并在无效时回落至指定合法默认色。
        /// </summary>
        public static string NormalizeOrDefault(string colorHex, string fallbackHex = DefaultFallbackHex)
        {
            string normalized;
            if (TryNormalize(colorHex, out normalized))
            {
                return normalized;
            }

            string safeFallback;
            return TryNormalize(fallbackHex, out safeFallback) ? safeFallback : DefaultFallbackHex;
        }

        /// <summary>
        /// 将 <c>#RRGGBB</c> 或 <c>#AARRGGBB</c> 解析为 WPF <see cref="Color"/>（保留 Alpha 通道）；非法时回落默认色。
        /// </summary>
        public static Color ParseWpfColorOrDefault(string colorHex, string fallbackHex = DefaultFallbackHex)
        {
            Color parsed;
            if (TryParseWpfColor(colorHex, out parsed))
            {
                return parsed;
            }

            if (TryParseWpfColor(fallbackHex, out parsed))
            {
                return parsed;
            }

            return Color.FromRgb(0x00, 0xFF, 0x7F);
        }

        /// <summary>
        /// 创建已冻结的纯 WPF <see cref="SolidColorBrush"/>，消除 Freezable 内存开销。
        /// </summary>
        public static SolidColorBrush CreateFrozenBrush(string colorHex, string fallbackHex = DefaultFallbackHex)
        {
            SolidColorBrush brush = new SolidColorBrush(ParseWpfColorOrDefault(colorHex, fallbackHex));
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// 按字号（pt）构造 HALCON 18.11 原生字体描述符（与无界面渲染保持一致）。
        /// </summary>
        public static string BuildHalconFont(double fontSizePt)
        {
            int size = 12;
            if (!double.IsNaN(fontSizePt) && !double.IsInfinity(fontSizePt))
            {
                size = Math.Max(6, Math.Min(96, (int)Math.Round(fontSizePt)));
            }

            return "-Arial-" + size.ToString(CultureInfo.InvariantCulture) + "-*-0-*-*-0-";
        }

        private static bool TryParseWpfColor(string colorHex, out Color color)
        {
            color = default(Color);
            string normalized;
            if (!TryNormalize(colorHex, out normalized))
            {
                return false;
            }

            string trimmed = colorHex.Trim();
            byte a = 255;
            int offset = 1;
            if (trimmed.Length == 9)
            {
                a = byte.Parse(trimmed.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                offset = 3;
            }

            byte r = byte.Parse(trimmed.Substring(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte g = byte.Parse(trimmed.Substring(offset + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte b = byte.Parse(trimmed.Substring(offset + 4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            color = Color.FromArgb(a, r, g, b);
            return true;
        }
    }
}
