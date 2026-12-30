using System;
using System.Collections.Generic;

namespace Veyora.Flow
{
    /// <summary>
    /// 流程内置数值运算公共逻辑：统一除零、非有限结果校验与旧 mChar_Info 运算列表求值。
    /// </summary>
    internal static class FlowArithmetic
    {
        /// <summary>
        /// 执行一次双精度四则运算；除零或结果非有限数显式失败，绝不伪造成功。
        /// </summary>
        public static bool TryApply(DataComputeOperationKind kind, double left, double right, out double result, out string error)
        {
            result = 0.0;
            error = null;

            if (double.IsNaN(left) || double.IsInfinity(left) || double.IsNaN(right) || double.IsInfinity(right))
            {
                error = "运算输入包含非有限数。";
                return false;
            }

            double computed;
            switch (kind)
            {
                case DataComputeOperationKind.Add:
                    computed = left + right;
                    break;
                case DataComputeOperationKind.Subtract:
                    computed = left - right;
                    break;
                case DataComputeOperationKind.Multiply:
                    computed = left * right;
                    break;
                case DataComputeOperationKind.Divide:
                    if (right == 0.0)
                    {
                        error = "除数不能为零。";
                        return false;
                    }

                    computed = left / right;
                    break;
                default:
                    error = "不支持的运算类型 " + kind + "。";
                    return false;
            }

            if (double.IsNaN(computed) || double.IsInfinity(computed))
            {
                error = "运算结果为非有限数。";
                return false;
            }

            result = computed;
            return true;
        }

        /// <summary>
        /// 依次求值旧工程 mChar_Info 运算列表，返回最后一次运算结果。
        /// </summary>
        public static bool TryEvaluateLegacyOperations(
            IReadOnlyList<DataComputeLegacyOperation> operations,
            TypedDataBus bus,
            out double lastResult,
            out string error)
        {
            lastResult = 0.0;
            error = null;
            if (operations == null || operations.Count == 0)
            {
                error = "旧运算列表为空。";
                return false;
            }

            double current = 0.0;
            for (int i = 0; i < operations.Count; i++)
            {
                DataComputeLegacyOperation operation = operations[i];
                double left;
                if (!bus.TryResolveNumber(operation.Link1, out left))
                {
                    error = "第 " + (i + 1) + " 项左侧链接无法解析: " + operation.Link1;
                    return false;
                }

                double right;
                if (!bus.TryResolveNumber(operation.Link2, out right))
                {
                    error = "第 " + (i + 1) + " 项右侧链接无法解析: " + operation.Link2;
                    return false;
                }

                string applyError;
                if (!TryApply(operation.Operation, left, right, out current, out applyError))
                {
                    error = "第 " + (i + 1) + " 项运算失败: " + applyError;
                    return false;
                }
            }

            lastResult = current;
            return true;
        }
    }
}
