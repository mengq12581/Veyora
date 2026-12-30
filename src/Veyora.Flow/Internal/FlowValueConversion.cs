using System;
using System.Globalization;

using Newtonsoft.Json.Linq;

namespace Veyora.Flow
{
    /// <summary>
    /// 流程层统一的标量转换工具：严格拒绝 NaN/Infinity，数值解析一律使用固定区域性与原始 double 精度。
    /// </summary>
    internal static class FlowValueConversion
    {
        /// <summary>
        /// 以 IEEE 754 double 精度解析文本；非有限结果一律拒绝。
        /// </summary>
        public static bool TryParseFiniteDouble(string text, out double value)
        {
            value = 0.0;
            if (text == null)
            {
                return false;
            }

            string trimmed = text.Trim();
            if (trimmed.Length == 0)
            {
                return false;
            }

            double parsed;
            if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
            {
                return false;
            }

            if (double.IsNaN(parsed) || double.IsInfinity(parsed))
            {
                return false;
            }

            value = parsed;
            return true;
        }

        /// <summary>
        /// 尝试把任意标量对象转换为有限 double。
        /// </summary>
        public static bool TryConvertNumber(object raw, out double value)
        {
            value = 0.0;
            if (raw == null)
            {
                return false;
            }

            JValue jValue = raw as JValue;
            if (jValue != null)
            {
                return TryConvertNumber(jValue.Value, out value);
            }

            if (raw is double)
            {
                double d = (double)raw;
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    return false;
                }

                value = d;
                return true;
            }

            if (raw is float)
            {
                return TryConvertNumber((double)(float)raw, out value);
            }

            if (raw is decimal)
            {
                return TryConvertNumber(Convert.ToDouble((decimal)raw, CultureInfo.InvariantCulture), out value);
            }

            if (raw is long || raw is int || raw is short || raw is byte || raw is sbyte || raw is uint || raw is ushort || raw is ulong)
            {
                return TryConvertNumber(Convert.ToDouble(raw, CultureInfo.InvariantCulture), out value);
            }

            string text = raw as string;
            if (text != null)
            {
                return TryParseFiniteDouble(text, out value);
            }

            return false;
        }

        /// <summary>
        /// 尝试把任意标量对象转换为布尔值。
        /// </summary>
        public static bool TryConvertBool(object raw, out bool value)
        {
            value = false;
            if (raw == null)
            {
                return false;
            }

            JValue jValue = raw as JValue;
            if (jValue != null)
            {
                return TryConvertBool(jValue.Value, out value);
            }

            if (raw is bool)
            {
                value = (bool)raw;
                return true;
            }

            string text = raw as string;
            if (text != null)
            {
                string trimmed = text.Trim();
                if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "1", StringComparison.Ordinal))
                {
                    value = true;
                    return true;
                }

                if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "0", StringComparison.Ordinal))
                {
                    value = false;
                    return true;
                }

                return false;
            }

            double number;
            if (TryConvertNumber(raw, out number))
            {
                if (number == 1.0)
                {
                    value = true;
                    return true;
                }

                if (number == 0.0)
                {
                    value = false;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 尝试把任意标量对象转换为整数。
        /// </summary>
        public static bool TryConvertInteger(object raw, out long value)
        {
            value = 0L;
            if (raw == null)
            {
                return false;
            }

            JValue jValue = raw as JValue;
            if (jValue != null)
            {
                return TryConvertInteger(jValue.Value, out value);
            }

            if (raw is long || raw is int || raw is short || raw is byte || raw is sbyte || raw is uint || raw is ushort)
            {
                value = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                return true;
            }

            if (raw is ulong)
            {
                ulong unsigned = (ulong)raw;
                if (unsigned > (ulong)long.MaxValue)
                {
                    return false;
                }

                value = (long)unsigned;
                return true;
            }

            string text = raw as string;
            if (text != null)
            {
                return long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            }

            double number;
            if (TryConvertNumber(raw, out number))
            {
                if (number >= long.MinValue && number <= long.MaxValue && Math.Truncate(number) == number)
                {
                    value = (long)number;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 尝试把任意标量对象转换为字符串；布尔值统一输出小写 true/false 以匹配旧工程文本语义。
        /// </summary>
        public static bool TryConvertString(object raw, out string value)
        {
            value = null;
            if (raw == null)
            {
                return false;
            }

            JValue jValue = raw as JValue;
            if (jValue != null)
            {
                return TryConvertString(jValue.Value, out value);
            }

            string text = raw as string;
            if (text != null)
            {
                value = text;
                return true;
            }

            if (raw is bool)
            {
                value = (bool)raw ? "true" : "false";
                return true;
            }

            if (raw is double)
            {
                // net48 默认 G15 会静默吞掉 1-ULP 差异，必须用 G17 保证 double 往返无损。
                value = ((double)raw).ToString("G17", CultureInfo.InvariantCulture);
                return true;
            }

            if (raw is float)
            {
                value = ((float)raw).ToString("G9", CultureInfo.InvariantCulture);
                return true;
            }

            if (raw is decimal ||
                raw is long || raw is int || raw is short || raw is byte || raw is sbyte ||
                raw is uint || raw is ushort || raw is ulong)
            {
                value = Convert.ToString(raw, CultureInfo.InvariantCulture);
                return true;
            }

            return false;
        }

        /// <summary>
        /// 判断原始值是否为非有限浮点（含 JValue 包装），用于统一拦截 NaN/Infinity。
        /// </summary>
        private static bool IsNonFiniteNumber(object raw)
        {
            if (raw == null)
            {
                return false;
            }

            JValue jValue = raw as JValue;
            if (jValue != null)
            {
                return IsNonFiniteNumber(jValue.Value);
            }

            if (raw is double)
            {
                double d = (double)raw;
                return double.IsNaN(d) || double.IsInfinity(d);
            }

            if (raw is float)
            {
                float f = (float)raw;
                return float.IsNaN(f) || float.IsInfinity(f);
            }

            return false;
        }

        /// <summary>
        /// 泛型强类型转换入口，供数据总线链接解析与运行期覆盖读取复用。
        /// </summary>
        public static bool TryConvert<T>(object raw, out T value)
        {
            value = default(T);
            if (raw == null)
            {
                return false;
            }

            // 在 raw is T 之前拦截非有限浮点，避免 TryResolveLink<double>/TryGetNodeOverride<double>
            // 把 NaN/Infinity 原样放行到上游比较与运算。
            if (IsNonFiniteNumber(raw))
            {
                return false;
            }

            if (raw is T)
            {
                value = (T)raw;
                return true;
            }

            Type target = typeof(T);
            if (target == typeof(double))
            {
                double number;
                if (TryConvertNumber(raw, out number))
                {
                    value = (T)(object)number;
                    return true;
                }

                return false;
            }

            if (target == typeof(string))
            {
                string text;
                if (TryConvertString(raw, out text))
                {
                    value = (T)(object)text;
                    return true;
                }

                return false;
            }

            if (target == typeof(bool))
            {
                bool flag;
                if (TryConvertBool(raw, out flag))
                {
                    value = (T)(object)flag;
                    return true;
                }

                return false;
            }

            if (target == typeof(long))
            {
                long integer;
                if (TryConvertInteger(raw, out integer))
                {
                    value = (T)(object)integer;
                    return true;
                }

                return false;
            }

            if (target == typeof(int))
            {
                long integer;
                if (TryConvertInteger(raw, out integer) && integer >= int.MinValue && integer <= int.MaxValue)
                {
                    value = (T)(object)(int)integer;
                    return true;
                }

                return false;
            }

            if (target == typeof(float))
            {
                double number;
                if (TryConvertNumber(raw, out number))
                {
                    float converted = (float)number;
                    if (float.IsNaN(converted) || float.IsInfinity(converted))
                    {
                        return false;
                    }

                    value = (T)(object)converted;
                    return true;
                }

                return false;
            }

            return false;
        }
    }
}
