using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

using Newtonsoft.Json.Linq;

namespace Veyora.Flow
{
    /// <summary>参数行校验严重级别：Warning 不阻断提交，Error 阻断提交。</summary>
    public enum ParameterValidationSeverity
    {
        Warning = 0,
        Error = 1
    }

    /// <summary>单条参数校验问题：携带 UI 定位键、严重级别、错误码与中文提示。</summary>
    public sealed class ParameterValidationIssue
    {
        /// <summary>初始化单条参数校验问题；空文本归一化为空串。</summary>
        public ParameterValidationIssue(
            string fieldKey,
            string tabKey,
            ParameterValidationSeverity severity,
            string errorCode,
            string message)
        {
            FieldKey = fieldKey ?? string.Empty;
            TabKey = tabKey ?? string.Empty;
            Severity = severity;
            ErrorCode = errorCode ?? string.Empty;
            Message = message ?? string.Empty;
        }

        /// <summary>对应 UI 字段定位键，如 "mMinScore" / "mImages"。</summary>
        public string FieldKey { get; }

        /// <summary>所在页签键，如 "basic" / "run" / "display"。</summary>
        public string TabKey { get; }

        /// <summary>严重级别。</summary>
        public ParameterValidationSeverity Severity { get; }

        /// <summary>稳定错误码，供自动化测试与日志识别。</summary>
        public string ErrorCode { get; }

        /// <summary>面向用户的中文提示。</summary>
        public string Message { get; }
    }

    /// <summary>参数全量校验结果：无 Error 即为通过（允许保留 Warning）。</summary>
    public sealed class ParameterValidationResult
    {
        private static readonly ParameterValidationResult ValidInstance =
            new ParameterValidationResult(null);

        private readonly IReadOnlyList<ParameterValidationIssue> _issues;
        private readonly ParameterValidationIssue _firstError;

        /// <summary>由问题序列构建结果；空项被忽略，首个 Error 作为首错。</summary>
        public ParameterValidationResult(IEnumerable<ParameterValidationIssue> issues)
        {
            var list = new List<ParameterValidationIssue>();
            if (issues != null)
            {
                foreach (ParameterValidationIssue issue in issues)
                {
                    if (issue != null)
                    {
                        list.Add(issue);
                    }
                }
            }

            _issues = new ReadOnlyCollection<ParameterValidationIssue>(list);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Severity == ParameterValidationSeverity.Error)
                {
                    _firstError = list[i];
                    break;
                }
            }
        }

        /// <summary>无任何问题的通过结果（不可变共享实例）。</summary>
        public static ParameterValidationResult Valid
        {
            get { return ValidInstance; }
        }

        /// <summary>是否通过校验：无 Error 即 true（允许 Warning）。</summary>
        public bool IsValid
        {
            get { return _firstError == null; }
        }

        /// <summary>全部问题（按输入顺序，只读）。</summary>
        public IReadOnlyList<ParameterValidationIssue> Issues
        {
            get { return _issues; }
        }

        /// <summary>首个 Error 级问题；无 Error 时为 null。</summary>
        public ParameterValidationIssue FirstError
        {
            get { return _firstError; }
        }

        /// <summary>由若干问题快速构建校验结果；无问题返回 <see cref="Valid"/>。</summary>
        public static ParameterValidationResult FromIssues(params ParameterValidationIssue[] issues)
        {
            if (issues == null || issues.Length == 0)
            {
                return ValidInstance;
            }

            return new ParameterValidationResult(issues);
        }
    }

    /// <summary>单行参数校验器契约：返回 null 表示通过，否则返回一条校验问题。</summary>
    public interface IParameterRowValidator
    {
        /// <summary>校验单行原始值并返回问题；通过时返回 null。</summary>
        ParameterValidationIssue Validate(string fieldKey, string tabKey, object rawValue);
    }

    /// <summary>内置非空数值校验器：拒绝空值、空串、非数值、NaN 与无穷大。</summary>
    public sealed class RequiredNumberValidator : IParameterRowValidator
    {
        private readonly string _errorCode;
        private readonly string _message;

        /// <summary>初始化非空数值校验器；可选自定义错误码与提示文案。</summary>
        public RequiredNumberValidator(string errorCode = "PARAM_REQUIRED_NUMBER", string message = null)
        {
            _errorCode = string.IsNullOrWhiteSpace(errorCode) ? "PARAM_REQUIRED_NUMBER" : errorCode.Trim();
            _message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        }

        /// <inheritdoc />
        public ParameterValidationIssue Validate(string fieldKey, string tabKey, object rawValue)
        {
            string failure = NumericValue.TryReadFinite(rawValue, out double _);
            if (failure == null)
            {
                return null;
            }

            string message = _message ?? NumericValue.BuildMessage(fieldKey, failure);
            return new ParameterValidationIssue(
                fieldKey,
                tabKey,
                ParameterValidationSeverity.Error,
                _errorCode,
                message);
        }
    }

    /// <summary>内置数值区间校验器：可配置上下界包含性、是否必填、错误码与提示文案。</summary>
    public sealed class NumberRangeValidator : IParameterRowValidator
    {
        private readonly double _min;
        private readonly double _max;
        private readonly bool _minInclusive;
        private readonly bool _maxInclusive;
        private readonly bool _required;
        private readonly string _rangeErrorCode;
        private readonly string _numberErrorCode;
        private readonly string _message;

        /// <summary>初始化数值区间校验器；默认上下界均为闭区间且必填。</summary>
        public NumberRangeValidator(
            double min,
            double max,
            bool minInclusive = true,
            bool maxInclusive = true,
            bool required = true,
            string rangeErrorCode = "PARAM_OUT_OF_RANGE",
            string numberErrorCode = "PARAM_REQUIRED_NUMBER",
            string message = null)
        {
            if (double.IsNaN(min) || double.IsInfinity(min) || double.IsNaN(max) || double.IsInfinity(max))
            {
                throw new ArgumentOutOfRangeException(nameof(min), "数值区间上下界必须为有限数。");
            }

            if (min > max)
            {
                throw new ArgumentOutOfRangeException(nameof(min), "数值区间下界不得大于上界。");
            }

            _min = min;
            _max = max;
            _minInclusive = minInclusive;
            _maxInclusive = maxInclusive;
            _required = required;
            _rangeErrorCode = string.IsNullOrWhiteSpace(rangeErrorCode) ? "PARAM_OUT_OF_RANGE" : rangeErrorCode.Trim();
            _numberErrorCode = string.IsNullOrWhiteSpace(numberErrorCode) ? "PARAM_REQUIRED_NUMBER" : numberErrorCode.Trim();
            _message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        }

        /// <inheritdoc />
        public ParameterValidationIssue Validate(string fieldKey, string tabKey, object rawValue)
        {
            if (NumericValue.IsEmpty(rawValue))
            {
                if (!_required)
                {
                    return null;
                }

                string requiredMessage = _message ?? NumericValue.BuildMessage(fieldKey, "不能为空");
                return new ParameterValidationIssue(
                    fieldKey,
                    tabKey,
                    ParameterValidationSeverity.Error,
                    _numberErrorCode,
                    requiredMessage);
            }

            string failure = NumericValue.TryReadFinite(rawValue, out double value);
            if (failure != null)
            {
                string numberMessage = _message ?? NumericValue.BuildMessage(fieldKey, failure);
                return new ParameterValidationIssue(
                    fieldKey,
                    tabKey,
                    ParameterValidationSeverity.Error,
                    _numberErrorCode,
                    numberMessage);
            }

            bool belowMin = _minInclusive ? value < _min : value <= _min;
            bool aboveMax = _maxInclusive ? value > _max : value >= _max;
            if (!belowMin && !aboveMax)
            {
                return null;
            }

            string rangeMessage = _message ?? NumericValue.BuildRangeMessage(fieldKey, _min, _max, _minInclusive, _maxInclusive);
            return new ParameterValidationIssue(
                fieldKey,
                tabKey,
                ParameterValidationSeverity.Error,
                _rangeErrorCode,
                rangeMessage);
        }
    }

    /// <summary>数值读取辅助：统一处理 null、空串、JValue、字符串与有限性校验。</summary>
    internal static class NumericValue
    {
        internal static bool IsEmpty(object rawValue)
        {
            if (rawValue == null)
            {
                return true;
            }

            string text = rawValue as string;
            if (text != null)
            {
                return string.IsNullOrWhiteSpace(text);
            }

            JValue jValue = rawValue as JValue;
            if (jValue != null)
            {
                if (jValue.Type == JTokenType.Null || jValue.Type == JTokenType.Undefined)
                {
                    return true;
                }

                string innerText = jValue.Value as string;
                if (innerText != null)
                {
                    return string.IsNullOrWhiteSpace(innerText);
                }
            }

            return false;
        }

        internal static string TryReadFinite(object rawValue, out double value)
        {
            value = 0.0;
            if (IsEmpty(rawValue))
            {
                return "不能为空";
            }

            object candidate = rawValue;
            JValue jValue = rawValue as JValue;
            if (jValue != null)
            {
                candidate = jValue.Value;
            }

            string text = candidate as string;
            if (text != null)
            {
                string trimmed = text.Trim();
                if (trimmed.Length == 0)
                {
                    return "不能为空";
                }

                if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    || !IsFinite(value))
                {
                    return "必须为有效数值";
                }

                return null;
            }

            if (candidate is bool || candidate is char)
            {
                return "必须为有效数值";
            }

            IConvertible convertible = candidate as IConvertible;
            if (convertible == null)
            {
                return "必须为有效数值";
            }

            try
            {
                value = convertible.ToDouble(CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException)
            {
                return "必须为有效数值";
            }

            if (!IsFinite(value))
            {
                return "必须为有限数";
            }

            return null;
        }

        internal static string BuildMessage(string fieldKey, string failure)
        {
            string field = string.IsNullOrWhiteSpace(fieldKey) ? "字段" : fieldKey.Trim();
            return field + " " + failure + "。";
        }

        internal static string BuildRangeMessage(
            string fieldKey,
            double min,
            double max,
            bool minInclusive,
            bool maxInclusive)
        {
            string field = string.IsNullOrWhiteSpace(fieldKey) ? "字段" : fieldKey.Trim();
            string left = minInclusive ? "[" : "(";
            string right = maxInclusive ? "]" : ")";
            return field + " 超出允许范围 " + left + Format(min) + ", " + Format(max) + right + "。";
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static string Format(double value)
        {
            return value.ToString("G", CultureInfo.InvariantCulture);
        }
    }
}
