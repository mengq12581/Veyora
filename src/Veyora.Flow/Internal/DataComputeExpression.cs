using System;
using System.Collections.Generic;
using System.Globalization;

namespace Veyora.Flow
{
    /// <summary>公式解析/求值失败；带结构化错误码，由处理器转为 Explicit AlgorithmFailed。</summary>
    internal sealed class DataComputeEvaluationException : Exception
    {
        public DataComputeEvaluationException(string errorCode, string message)
            : base(message)
        {
            ErrorCode = errorCode;
        }

        public string ErrorCode { get; }
    }

    /// <summary>
    /// 强类型双精度公式求值器：支持 + - * /、一元正负号、括号、科学计数法字面量、变量/链接标识符，
    /// 以及 Abs / Sqrt / Min / Max / Round 函数。所有结果均为原始 IEEE 754 double，不做文本舍入。
    /// </summary>
    internal sealed class DataComputeExpressionEvaluator
    {
        private const int MaxNestingDepth = 128;
        private const int MaxExpressionLength = 8192;

        private readonly string _text;
        private readonly TypedDataBus _bus;
        private int _position;
        private int _depth;

        public DataComputeExpressionEvaluator(string expression, TypedDataBus bus)
        {
            _text = expression ?? string.Empty;
            _bus = bus;
            _position = 0;
            _depth = 0;
        }

        /// <summary>求值公式并保证结果为有限数。</summary>
        public double Evaluate()
        {
            if (_text.Length > MaxExpressionLength)
            {
                throw new DataComputeEvaluationException("COMPUTE_EXPRESSION_TOO_LONG", "公式长度超过上限。");
            }

            SkipWhitespace();
            if (_position >= _text.Length)
            {
                throw new DataComputeEvaluationException("COMPUTE_EXPRESSION_MISSING", "公式为空。");
            }

            double value = ParseExpression();
            SkipWhitespace();
            if (_position < _text.Length)
            {
                throw new DataComputeEvaluationException("COMPUTE_UNEXPECTED_TOKEN",
                    "公式在第 " + (_position + 1) + " 个字符处存在无法识别的符号: " + _text[_position]);
            }

            return EnsureFinite(value, "公式结果");
        }

        private double ParseExpression()
        {
            double value = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (_position >= _text.Length)
                {
                    return value;
                }

                char op = _text[_position];
                if (op != '+' && op != '-')
                {
                    return value;
                }

                _position++;
                double right = ParseTerm();
                value = ApplyBinary(op == '+' ? DataComputeOperationKind.Add : DataComputeOperationKind.Subtract, value, right);
            }
        }

        private double ParseTerm()
        {
            double value = ParseFactor();
            while (true)
            {
                SkipWhitespace();
                if (_position >= _text.Length)
                {
                    return value;
                }

                char op = _text[_position];
                if (op != '*' && op != '/')
                {
                    return value;
                }

                _position++;
                double right = ParseFactor();
                value = ApplyBinary(op == '*' ? DataComputeOperationKind.Multiply : DataComputeOperationKind.Divide, value, right);
            }
        }

        private double ParseFactor()
        {
            SkipWhitespace();
            if (_position >= _text.Length)
            {
                throw new DataComputeEvaluationException("COMPUTE_UNEXPECTED_END", "公式在运算符后意外结束。");
            }

            char current = _text[_position];
            if (current == '+')
            {
                _position++;
                EnterNesting();
                try
                {
                    return ParseFactor();
                }
                finally
                {
                    LeaveNesting();
                }
            }

            if (current == '-')
            {
                _position++;
                EnterNesting();
                try
                {
                    double operand = ParseFactor();
                    return EnsureFinite(-operand, "取负结果");
                }
                finally
                {
                    LeaveNesting();
                }
            }

            return ParsePrimary();
        }

        private double ParsePrimary()
        {
            SkipWhitespace();
            if (_position >= _text.Length)
            {
                throw new DataComputeEvaluationException("COMPUTE_UNEXPECTED_END", "公式意外结束。");
            }

            char current = _text[_position];
            if (current == '(')
            {
                _position++;
                EnterNesting();
                try
                {
                    double inner = ParseExpression();
                    SkipWhitespace();
                    Expect(')');
                    return inner;
                }
                finally
                {
                    LeaveNesting();
                }
            }

            if (current == '\'' || current == '"')
            {
                return ParseQuotedOperand();
            }

            if (IsDigit(current) || (current == '.' && _position + 1 < _text.Length && IsDigit(_text[_position + 1])))
            {
                return ParseNumber();
            }

            if (IsIdentifierStart(current))
            {
                return ParseIdentifierOrCall();
            }

            throw new DataComputeEvaluationException("COMPUTE_UNEXPECTED_TOKEN",
                "公式在第 " + (_position + 1) + " 个字符处存在非法字符: " + current);
        }

        private double ParseQuotedOperand()
        {
            char quote = _text[_position];
            _position++;
            var builder = new System.Text.StringBuilder();
            while (_position < _text.Length)
            {
                char current = _text[_position];
                if (current == '\\' && _position + 1 < _text.Length)
                {
                    builder.Append(_text[_position + 1]);
                    _position += 2;
                    continue;
                }

                if (current == quote)
                {
                    _position++;
                    string inner = builder.ToString();
                    double value;
                    if (!_bus.TryResolveNumber(inner, out value))
                    {
                        throw new DataComputeEvaluationException("COMPUTE_INVALID_OPERAND", "引用操作数无法解析为有限数值: " + inner);
                    }

                    return value;
                }

                builder.Append(current);
                _position++;
            }

            throw new DataComputeEvaluationException("COMPUTE_UNEXPECTED_END", "字符串操作数缺少结束引号。");
        }

        private double ParseNumber()
        {
            int start = _position;
            while (_position < _text.Length && (IsDigit(_text[_position]) || _text[_position] == '.'))
            {
                _position++;
            }

            if (_position < _text.Length && (_text[_position] == 'e' || _text[_position] == 'E'))
            {
                int exponentMark = _position;
                _position++;
                if (_position < _text.Length && (_text[_position] == '+' || _text[_position] == '-'))
                {
                    _position++;
                }

                int exponentDigits = _position;
                while (_position < _text.Length && IsDigit(_text[_position]))
                {
                    _position++;
                }

                if (_position == exponentDigits)
                {
                    _position = exponentMark;
                }
            }

            string token = _text.Substring(start, _position - start);
            double value;
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                throw new DataComputeEvaluationException("COMPUTE_INVALID_NUMBER", "无法解析数值字面量: " + token);
            }

            return EnsureFinite(value, "数值字面量");
        }

        private double ParseIdentifierOrCall()
        {
            int start = _position;
            _position++;
            while (_position < _text.Length && IsIdentifierPart(_text[_position]))
            {
                _position++;
            }

            string identifier = _text.Substring(start, _position - start);
            SkipWhitespace();
            if (_position < _text.Length && _text[_position] == '(')
            {
                _position++;
                EnterNesting();
                try
                {
                    List<double> arguments = ParseArguments();
                    Expect(')');
                    return ApplyFunction(identifier, arguments);
                }
                finally
                {
                    LeaveNesting();
                }
            }

            double value;
            if (!_bus.TryResolveNumber(identifier, out value))
            {
                throw new DataComputeEvaluationException("COMPUTE_UNKNOWN_IDENTIFIER", "无法解析变量或链接: " + identifier);
            }

            return EnsureFinite(value, "标识符 " + identifier);
        }

        private List<double> ParseArguments()
        {
            var arguments = new List<double>();
            SkipWhitespace();
            if (_position < _text.Length && _text[_position] == ')')
            {
                return arguments;
            }

            while (true)
            {
                arguments.Add(ParseExpression());
                SkipWhitespace();
                if (_position < _text.Length && _text[_position] == ',')
                {
                    _position++;
                    continue;
                }

                return arguments;
            }
        }

        private double ApplyFunction(string identifier, List<double> arguments)
        {
            string name = identifier.ToLowerInvariant();
            switch (name)
            {
                case "abs":
                    RequireArgumentCount(name, arguments, 1);
                    return EnsureFinite(Math.Abs(arguments[0]), "Abs");
                case "sqrt":
                    RequireArgumentCount(name, arguments, 1);
                    return EnsureFinite(Math.Sqrt(arguments[0]), "Sqrt");
                case "min":
                    RequireMinimumArgumentCount(name, arguments, 2);
                    {
                        double min = arguments[0];
                        for (int i = 1; i < arguments.Count; i++)
                        {
                            min = Math.Min(min, arguments[i]);
                        }

                        return EnsureFinite(min, "Min");
                    }
                case "max":
                    RequireMinimumArgumentCount(name, arguments, 2);
                    {
                        double max = arguments[0];
                        for (int i = 1; i < arguments.Count; i++)
                        {
                            max = Math.Max(max, arguments[i]);
                        }

                        return EnsureFinite(max, "Max");
                    }
                case "round":
                    if (arguments.Count == 1)
                    {
                        return EnsureFinite(Math.Round(arguments[0], MidpointRounding.ToEven), "Round");
                    }

                    if (arguments.Count == 2)
                    {
                        double digitsValue = arguments[1];
                        if (Math.Truncate(digitsValue) != digitsValue || digitsValue < 0.0 || digitsValue > 15.0)
                        {
                            throw new DataComputeEvaluationException("COMPUTE_INVALID_FUNCTION", "Round 的小数位参数必须为 0..15 的整数。");
                        }

                        return EnsureFinite(Math.Round(arguments[0], (int)digitsValue, MidpointRounding.ToEven), "Round");
                    }

                    throw new DataComputeEvaluationException("COMPUTE_INVALID_FUNCTION", "函数 Round 需要 1 或 2 个参数。");
                default:
                    throw new DataComputeEvaluationException("COMPUTE_UNKNOWN_FUNCTION", "不支持的函数: " + identifier);
            }
        }

        private double ApplyBinary(DataComputeOperationKind kind, double left, double right)
        {
            double result;
            string error;
            if (!FlowArithmetic.TryApply(kind, left, right, out result, out error))
            {
                string code = kind == DataComputeOperationKind.Divide && right == 0.0
                    ? "COMPUTE_DIVIDE_BY_ZERO"
                    : "COMPUTE_NON_FINITE";
                throw new DataComputeEvaluationException(code, error);
            }

            return result;
        }

        private static double EnsureFinite(double value, string context)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new DataComputeEvaluationException("COMPUTE_NON_FINITE", context + " 为非有限数。");
            }

            return value;
        }

        private static void RequireArgumentCount(string name, List<double> arguments, int expected)
        {
            if (arguments.Count != expected)
            {
                throw new DataComputeEvaluationException("COMPUTE_INVALID_FUNCTION",
                    "函数 " + name + " 需要 " + expected + " 个参数，实际为 " + arguments.Count + " 个。");
            }
        }

        private static void RequireMinimumArgumentCount(string name, List<double> arguments, int minimum)
        {
            if (arguments.Count < minimum)
            {
                throw new DataComputeEvaluationException("COMPUTE_INVALID_FUNCTION",
                    "函数 " + name + " 至少需要 " + minimum + " 个参数，实际为 " + arguments.Count + " 个。");
            }
        }

        private void Expect(char expected)
        {
            if (_position >= _text.Length || _text[_position] != expected)
            {
                throw new DataComputeEvaluationException("COMPUTE_UNEXPECTED_TOKEN", "公式缺少预期符号 '" + expected + "'。");
            }

            _position++;
        }

        private void SkipWhitespace()
        {
            while (_position < _text.Length && char.IsWhiteSpace(_text[_position]))
            {
                _position++;
            }
        }

        private void EnterNesting()
        {
            _depth++;
            if (_depth > MaxNestingDepth)
            {
                throw new DataComputeEvaluationException("COMPUTE_NESTING_TOO_DEEP", "公式嵌套层级超过上限。");
            }
        }

        private void LeaveNesting()
        {
            _depth--;
        }

        private static bool IsDigit(char c)
        {
            return c >= '0' && c <= '9';
        }

        private static bool IsIdentifierStart(char c)
        {
            return char.IsLetter(c) || c == '_' || c == '$' || c == NodeIds.ReferencePrefix;
        }

        private static bool IsIdentifierPart(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == ':' || c == '.';
        }
    }
}
