using System;
using System.Collections.Generic;

namespace Veyora.Wpf.Common.Models
{
    /// <summary>数据链接的强类型值种类（纯视图枚举，零领域耦合）。</summary>
    public enum DataLinkValueKind
    {
        Any = 0,
        Number = 1,
        Integer = 2,
        Boolean = 3,
        Text = 4,
        Image = 5,
        Pose = 6,
        Circle = 7,
        Point = 8,
        Line = 9,
        Region = 10,
        AffineMatrix = 11
    }

    /// <summary>
    /// 数据链接候选项（纯视图 DTO，零领域耦合）。
    /// 表达式格式强对齐 Veyora.Flow.TypedDataBus.TryResolveLink：
    /// 节点端口为 "节点名:端口名"，流程变量为 "$变量名"。
    /// </summary>
    public sealed class DataLinkCandidate
    {
        /// <summary>变量来源的固定节点名（对齐流程变量表约定）。</summary>
        public const string VariablesNodeName = "$Variables";

        /// <summary>
        /// 创建候选项并按约定生成标准表达式；节点名与端口名不得包含 ':'，避免解析歧义。
        /// </summary>
        public DataLinkCandidate(
            string sourceNodeName,
            string portName,
            DataLinkValueKind valueKind,
            string typeDisplayName = null,
            string unit = null,
            string currentPreviewValue = null,
            bool isVariable = false)
        {
            if (string.IsNullOrWhiteSpace(portName))
            {
                throw new ArgumentException("端口名或变量名不能为空。", nameof(portName));
            }

            string trimmedPort = portName.Trim();
            if (trimmedPort.IndexOf(':') >= 0)
            {
                throw new ArgumentException("端口名或变量名不得包含 ':'。", nameof(portName));
            }

            if (isVariable)
            {
                if (trimmedPort.StartsWith("$", StringComparison.Ordinal))
                {
                    throw new ArgumentException("变量名不应包含前导 '$'，表达式会自动补齐。", nameof(portName));
                }

                SourceNodeName = VariablesNodeName;
                PortName = trimmedPort;
                Expression = "$" + trimmedPort;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(sourceNodeName))
                {
                    throw new ArgumentException("节点名不能为空。", nameof(sourceNodeName));
                }

                string trimmedNode = sourceNodeName.Trim();
                if (trimmedNode.IndexOf(':') >= 0)
                {
                    throw new ArgumentException("节点名不得包含 ':'。", nameof(sourceNodeName));
                }

                SourceNodeName = trimmedNode;
                PortName = trimmedPort;
                Expression = trimmedNode + ":" + trimmedPort;
            }

            ValueKind = valueKind;
            TypeDisplayName = string.IsNullOrWhiteSpace(typeDisplayName) ? valueKind.ToString() : typeDisplayName.Trim();
            Unit = unit ?? string.Empty;
            CurrentPreviewValue = currentPreviewValue;
            IsVariable = isVariable;
        }

        /// <summary>节点名；变量时为 "$Variables"。</summary>
        public string SourceNodeName { get; }

        /// <summary>端口名或变量名。</summary>
        public string PortName { get; }

        /// <summary>标准表达式："节点名:端口名" 或 "$变量名"。</summary>
        public string Expression { get; }

        /// <summary>强类型值种类。</summary>
        public DataLinkValueKind ValueKind { get; }

        /// <summary>类型显示名，如 "Double (px)" / "HImage" / "ImageCirclePx"。</summary>
        public string TypeDisplayName { get; }

        /// <summary>工程单位，如 "px" / "mm" / "deg"；无单位为空串。</summary>
        public string Unit { get; }

        /// <summary>最近一次运行的只读预览值，可空。</summary>
        public string CurrentPreviewValue { get; }

        /// <summary>是否来自流程变量表。</summary>
        public bool IsVariable { get; }

        /// <summary>创建上游节点端口候选项。</summary>
        public static DataLinkCandidate NodePort(
            string sourceNodeName,
            string portName,
            DataLinkValueKind valueKind,
            string typeDisplayName = null,
            string unit = null,
            string currentPreviewValue = null)
        {
            return new DataLinkCandidate(sourceNodeName, portName, valueKind, typeDisplayName, unit, currentPreviewValue, false);
        }

        /// <summary>创建流程变量候选项。</summary>
        public static DataLinkCandidate Variable(
            string variableName,
            DataLinkValueKind valueKind,
            string typeDisplayName = null,
            string unit = null,
            string currentPreviewValue = null)
        {
            return new DataLinkCandidate(VariablesNodeName, variableName, valueKind, typeDisplayName, unit, currentPreviewValue, true);
        }

        /// <summary>判断候选项类型是否满足期望类型集合；空集合或包含 Any 视为全部兼容。</summary>
        public static bool IsKindCompatible(IReadOnlyCollection<DataLinkValueKind> expectedKinds, DataLinkValueKind candidateKind)
        {
            if (candidateKind == DataLinkValueKind.Any)
            {
                return true;
            }

            if (expectedKinds == null || expectedKinds.Count == 0)
            {
                return true;
            }

            foreach (DataLinkValueKind expected in expectedKinds)
            {
                if (expected == DataLinkValueKind.Any || expected == candidateKind)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>按 TypedDataBus.TryResolveLink 的解析规则拆分表达式。</summary>
        public static bool TryParseExpression(
            string expression,
            out string sourceNodeName,
            out string portName,
            out bool isVariable)
        {
            sourceNodeName = null;
            portName = null;
            isVariable = false;
            if (string.IsNullOrWhiteSpace(expression))
            {
                return false;
            }

            string trimmed = expression.Trim();
            int colon = trimmed.IndexOf(':');
            if (colon > 0)
            {
                string node = trimmed.Substring(0, colon).Trim();
                string port = trimmed.Substring(colon + 1).Trim();
                if (node.Length == 0 || port.Length == 0)
                {
                    return false;
                }

                sourceNodeName = node;
                portName = port;
                return true;
            }

            if (trimmed.StartsWith("$", StringComparison.Ordinal))
            {
                string variable = trimmed.Substring(1).Trim();
                if (variable.Length == 0)
                {
                    return false;
                }

                sourceNodeName = VariablesNodeName;
                portName = variable;
                isVariable = true;
                return true;
            }

            return false;
        }
    }
}
