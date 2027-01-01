using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Flow
{
    /// <summary>
    /// 内置变量赋值处理器：把字面量、链接或变量引用写入会话变量表，
    /// 同时兼容旧 mChar_Info 运算列表（结果写入 (NodeName, "Result")）。
    /// </summary>
    public sealed class AssignNodeHandler : IFlowNodeHandler
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Assign; }
        }

        /// <inheritdoc />
        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            OperationResult<AssignNodeParams> bound = NodeParameterBinder.BindAssign(request.Node, request.Overrides);
            if (!bound.IsSuccess)
            {
                return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
            }

            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Canceled("变量赋值已取消。"));
            }

            AssignNodeParams parameters = bound.Value;
            if (parameters.LegacyOperations.Count > 0 && (!parameters.HasValue || string.IsNullOrWhiteSpace(parameters.Target)))
            {
                double legacyResult;
                string legacyError;
                if (!FlowArithmetic.TryEvaluateLegacyOperations(parameters.LegacyOperations, request.DataBus, out legacyResult, out legacyError))
                {
                    return Task.FromResult(OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "ASSIGN_INVALID_LINK", legacyError));
                }

                if (!string.IsNullOrWhiteSpace(parameters.Target))
                {
                    request.Variables.SetNumber(parameters.Target.Trim(), legacyResult);
                }

                request.DataBus.Set<double>(request.RuntimeNodeKey, "Result", legacyResult);
                return Task.FromResult(OperationResult.Ok());
            }

            if (string.IsNullOrWhiteSpace(parameters.Target))
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.ValidationError, "ASSIGN_TARGET_MISSING",
                    "赋值节点 " + request.NodeName + " 缺少目标变量名。"));
            }

            if (!parameters.HasValue)
            {
                return Task.FromResult(OperationResult.Fail(OperationFailureKind.ValidationError, "ASSIGN_VALUE_MISSING",
                    "赋值节点 " + request.NodeName + " 缺少 value 参数。"));
            }

            AssignValueKind kind = ResolveValueKind(parameters, request);
            switch (kind)
            {
                case AssignValueKind.Number:
                    return Task.FromResult(AssignNumber(request, parameters));
                case AssignValueKind.Integer:
                    return Task.FromResult(AssignInteger(request, parameters));
                case AssignValueKind.Flag:
                    return Task.FromResult(AssignFlag(request, parameters));
                case AssignValueKind.Text:
                    return Task.FromResult(AssignText(request, parameters));
                default:
                    return Task.FromResult(OperationResult.Fail(OperationFailureKind.ValidationError, "ASSIGN_KIND_INVALID",
                        "赋值节点 " + request.NodeName + " 的目标类型无法确定。"));
            }
        }

        private static AssignValueKind ResolveValueKind(AssignNodeParams parameters, FlowNodeExecutionRequest request)
        {
            if (parameters.DeclaredKind != AssignValueKind.Auto)
            {
                return parameters.DeclaredKind;
            }

            if (parameters.LiteralKind != AssignValueKind.Auto && parameters.LiteralKind != AssignValueKind.Text)
            {
                return parameters.LiteralKind;
            }

            string target = parameters.Target.Trim();
            if (IsReferenceExpression(parameters.ValueExpression, request))
            {
                // 已有目标变量按原类型写回；数值目标优先判定，避免 0.0/1.0 被误当布尔并删掉数值变量。
                if (request.Variables.TryGetNumber(target, out double _))
                {
                    return AssignValueKind.Number;
                }

                if (request.Variables.TryGetInteger(target, out long _))
                {
                    return AssignValueKind.Integer;
                }

                if (request.Variables.TryGetFlag(target, out bool _))
                {
                    return AssignValueKind.Flag;
                }

                if (request.Variables.TryGetText(target, out string _))
                {
                    return AssignValueKind.Text;
                }

                // 目标尚未定义时按链接值的实际运行时类型判定，禁止经 TryResolveLink<bool> 把数值强转成布尔。
                object linkedValue;
                if (request.DataBus.TryResolveLink<object>(parameters.ValueExpression, out linkedValue) && linkedValue != null)
                {
                    if (linkedValue is bool)
                    {
                        return AssignValueKind.Flag;
                    }

                    if (linkedValue is string)
                    {
                        return AssignValueKind.Text;
                    }

                    if (linkedValue is long || linkedValue is int || linkedValue is short || linkedValue is byte ||
                        linkedValue is sbyte || linkedValue is uint || linkedValue is ushort || linkedValue is ulong)
                    {
                        return AssignValueKind.Integer;
                    }

                    if (linkedValue is double || linkedValue is float || linkedValue is decimal)
                    {
                        return AssignValueKind.Number;
                    }
                }

                return AssignValueKind.Number;
            }

            string trimmed = parameters.ValueExpression == null ? string.Empty : parameters.ValueExpression.Trim();
            if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            {
                return AssignValueKind.Flag;
            }

            return AssignValueKind.Text;
        }

        private static OperationResult AssignNumber(FlowNodeExecutionRequest request, AssignNodeParams parameters)
        {
            double value = 0.0;
            // 原始数值字面量（含显式 valueType=number 的覆盖值）优先使用已解析 double，避免文本往返损失 1-ULP。
            bool hasLiteralValue = parameters.LiteralKind == AssignValueKind.Number &&
                FlowValueConversion.TryConvertNumber(parameters.LiteralValue, out value);
            if (!hasLiteralValue && !request.DataBus.TryResolveNumber(parameters.ValueExpression, out value))
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "ASSIGN_INVALID_NUMBER",
                    "赋值节点 " + request.NodeName + " 无法解析数值: " + parameters.ValueExpression);
            }

            request.Variables.SetNumber(parameters.Target.Trim(), value);
            request.DataBus.Set<double>(request.RuntimeNodeKey, "Result", value);
            return OperationResult.Ok();
        }

        private static OperationResult AssignInteger(FlowNodeExecutionRequest request, AssignNodeParams parameters)
        {
            long value = 0L;
            bool resolved = false;
            if (parameters.DeclaredKind == AssignValueKind.Auto &&
                parameters.LiteralKind == AssignValueKind.Integer &&
                FlowValueConversion.TryConvertInteger(parameters.LiteralValue, out value))
            {
                resolved = true;
            }

            if (!resolved)
            {
                string expression = parameters.ValueExpression == null ? string.Empty : parameters.ValueExpression.Trim();
                if (long.TryParse(expression, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    resolved = true;
                }
                else
                {
                    double number;
                    if (request.DataBus.TryResolveNumber(expression, out number) &&
                        Math.Truncate(number) == number &&
                        number >= long.MinValue && number <= long.MaxValue)
                    {
                        value = (long)number;
                        resolved = true;
                    }
                }
            }

            if (!resolved)
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "ASSIGN_INVALID_INTEGER",
                    "赋值节点 " + request.NodeName + " 无法解析整数: " + parameters.ValueExpression);
            }

            request.Variables.SetInteger(parameters.Target.Trim(), value);
            request.DataBus.Set<long>(request.RuntimeNodeKey, "Result", value);
            return OperationResult.Ok();
        }

        private static OperationResult AssignFlag(FlowNodeExecutionRequest request, AssignNodeParams parameters)
        {
            bool value = false;
            bool resolved = false;
            if (parameters.DeclaredKind == AssignValueKind.Auto &&
                parameters.LiteralKind == AssignValueKind.Flag &&
                parameters.LiteralValue is bool)
            {
                value = (bool)parameters.LiteralValue;
                resolved = true;
            }

            if (!resolved)
            {
                if (IsReferenceExpression(parameters.ValueExpression, request))
                {
                    resolved = request.DataBus.TryResolveLink<bool>(parameters.ValueExpression, out value);
                }
                else
                {
                    resolved = FlowValueConversion.TryConvertBool(parameters.ValueExpression, out value);
                }
            }

            if (!resolved)
            {
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "ASSIGN_INVALID_FLAG",
                    "赋值节点 " + request.NodeName + " 无法解析布尔值: " + parameters.ValueExpression);
            }

            request.Variables.SetFlag(parameters.Target.Trim(), value);
            request.DataBus.Set<bool>(request.RuntimeNodeKey, "Result", value);
            return OperationResult.Ok();
        }

        private static OperationResult AssignText(FlowNodeExecutionRequest request, AssignNodeParams parameters)
        {
            string value = null;
            bool resolved = false;
            if (parameters.LiteralKind == AssignValueKind.Text &&
                parameters.LiteralValue is string &&
                !IsReferenceExpression(parameters.ValueExpression, request))
            {
                value = (string)parameters.LiteralValue;
                resolved = true;
            }
            else if (IsReferenceExpression(parameters.ValueExpression, request))
            {
                resolved = request.DataBus.TryResolveLink<string>(parameters.ValueExpression, out value);
                value = value ?? string.Empty;
            }

            if (!resolved)
            {
                if (parameters.LiteralValue != null && FlowValueConversion.TryConvertString(parameters.LiteralValue, out value))
                {
                    resolved = true;
                }
                else
                {
                    value = parameters.ValueExpression ?? string.Empty;
                    resolved = true;
                }
            }

            request.Variables.SetText(parameters.Target.Trim(), value ?? string.Empty);
            request.DataBus.Set<string>(request.RuntimeNodeKey, "Result", value ?? string.Empty);
            return OperationResult.Ok();
        }

        private static bool IsReferenceExpression(string expression, FlowNodeExecutionRequest request)
        {
            if (string.IsNullOrWhiteSpace(expression))
            {
                return false;
            }

            string trimmed = expression.Trim();
            if (trimmed.IndexOf(':') >= 0 || trimmed.StartsWith("$", StringComparison.Ordinal))
            {
                return true;
            }

            RuntimeVariableTable variables = request.Variables;
            if (variables == null)
            {
                return false;
            }

            if (variables.TryGetNumber(trimmed, out double _) ||
                variables.TryGetInteger(trimmed, out long _) ||
                variables.TryGetFlag(trimmed, out bool _) ||
                variables.TryGetText(trimmed, out string _))
            {
                return true;
            }

            return false;
        }
    }
}
