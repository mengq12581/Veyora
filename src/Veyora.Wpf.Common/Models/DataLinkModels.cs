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
    /// 上游节点输出对目标参数的引用可达性级别（纯视图枚举，零领域耦合）。
    /// 数值与 Veyora.Flow.ReferenceReachability 一一对齐，由 Studio 适配层做纯数值映射。
    /// </summary>
    public enum DataLinkReachability
    {
        /// <summary>必然可达：同一控制流前缀路径上且节点启用。</summary>
        Guaranteed = 0,

        /// <summary>条件可达：位于条件分支 / 循环体 / 前序节点被禁用 / 端口本身为条件输出。</summary>
        Conditional = 1,

        /// <summary>不可达：位于目标节点之后、互斥兄弟分支或节点不存在；界面灰显且禁止选中。</summary>
        Unreachable = 2,

        /// <summary>自身输出：仅展示叠加绑定（DisplayOverlay）阶段合法的自引用。</summary>
        SelfOutput = 3
    }

    /// <summary>参数值双态模式（TBD-03）：直接值 ↔ 引用链接。</summary>
    public enum ParameterValueMode
    {
        /// <summary>直接值：落盘为原始数值 / 字符串。</summary>
        Literal = 0,

        /// <summary>引用链接：落盘为标准 "@节点ID:端口" 或 "$变量名"。</summary>
        Link = 1
    }

    /// <summary>
    /// 数据链接候选项（纯视图 DTO，零领域耦合）。
    /// 表达式格式：
    /// 1. schemaVersion 3 标准节点引用 "@节点ID:端口"（<see cref="NodePortById"/>）；
    /// 2. 旧 v1/v2 名称引用 "节点名:端口名"（<see cref="NodePort"/>）；
    /// 3. 流程变量 "$变量名"（<see cref="Variable"/>）。
    /// </summary>
    public sealed class DataLinkCandidate
    {
        /// <summary>变量来源的固定节点名（对齐流程变量表约定）。</summary>
        public const string VariablesNodeName = "$Variables";

        private const int MaxNodeIdLength = 64;

        /// <summary>
        /// 创建旧格式（v1/v2）节点端口候选项，按约定生成标准表达式 "节点名:端口名"；变量生成 "$变量名"。
        /// 节点名与端口名不得包含 ':'，避免解析歧义。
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

            string nodeKey;
            if (isVariable)
            {
                if (trimmedPort.StartsWith("$", StringComparison.Ordinal))
                {
                    throw new ArgumentException("变量名不应包含前导 '$'，表达式会自动补齐。", nameof(portName));
                }

                nodeKey = VariablesNodeName;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(sourceNodeName))
                {
                    throw new ArgumentException("节点名不能为空。", nameof(sourceNodeName));
                }

                nodeKey = sourceNodeName.Trim();
                if (nodeKey.IndexOf(':') >= 0)
                {
                    throw new ArgumentException("节点名不得包含 ':'。", nameof(sourceNodeName));
                }
            }

            SourceNodeName = nodeKey;
            SourceNodeId = isVariable ? VariablesNodeName : string.Empty;
            PortName = trimmedPort;
            PortDisplayName = trimmedPort;
            DisplayLabel = isVariable ? "$" + trimmedPort : nodeKey + "." + trimmedPort;
            Expression = isVariable ? "$" + trimmedPort : nodeKey + ":" + trimmedPort;
            ValueKind = valueKind;
            TypeDisplayName = string.IsNullOrWhiteSpace(typeDisplayName) ? valueKind.ToString() : typeDisplayName.Trim();
            Unit = unit ?? string.Empty;
            CurrentPreviewValue = currentPreviewValue;
            IsVariable = isVariable;
            IsIdReference = false;
            GroupName = string.Empty;
            Reachability = DataLinkReachability.Guaranteed;
            IsConditionalOutput = false;
            ReachabilityNote = string.Empty;
        }

        private DataLinkCandidate(
            string sourceNodeName,
            string sourceNodeId,
            string portName,
            string portDisplayName,
            string displayLabel,
            string expression,
            DataLinkValueKind valueKind,
            string typeDisplayName,
            string unit,
            string currentPreviewValue,
            bool isVariable,
            bool isIdReference,
            string groupName,
            DataLinkReachability reachability,
            bool isConditionalOutput,
            string reachabilityNote)
        {
            SourceNodeName = sourceNodeName;
            SourceNodeId = sourceNodeId;
            PortName = portName;
            PortDisplayName = portDisplayName;
            DisplayLabel = displayLabel;
            Expression = expression;
            ValueKind = valueKind;
            TypeDisplayName = typeDisplayName;
            Unit = unit;
            CurrentPreviewValue = currentPreviewValue;
            IsVariable = isVariable;
            IsIdReference = isIdReference;
            GroupName = groupName;
            Reachability = reachability;
            IsConditionalOutput = isConditionalOutput;
            ReachabilityNote = reachabilityNote;
        }

        /// <summary>节点名（旧格式为节点名称；ID 引用为节点友好显示名；变量为 "$Variables"）。</summary>
        public string SourceNodeName { get; }

        /// <summary>节点永久 ID（ID 引用为 "@节点ID:端口" 中的节点 ID；变量为 "$Variables"；旧名称格式为空串）。</summary>
        public string SourceNodeId { get; }

        /// <summary>端口名或变量名（引用表达式冒号后的真实端口键）。</summary>
        public string PortName { get; }

        /// <summary>端口友好显示名；未单独提供时等于 <see cref="PortName"/>。</summary>
        public string PortDisplayName { get; }

        /// <summary>界面友好标签，如 "图像采集0.图像" / "Camera0.Image" / "$Threshold"。</summary>
        public string DisplayLabel { get; }

        /// <summary>标准表达式："@节点ID:端口"、"节点名:端口名" 或 "$变量名"。</summary>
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

        /// <summary>表达式是否为 schemaVersion 3 的 "@节点ID:端口" 形态。</summary>
        public bool IsIdReference { get; }

        /// <summary>可选端口分组名（如 "位姿"、"偏移"）；未分组为空串。</summary>
        public string GroupName { get; }

        /// <summary>上游节点输出对目标参数的可达性级别。</summary>
        public DataLinkReachability Reachability { get; }

        /// <summary>端口本身是否为条件输出（仅特定模式才产出，编辑期需提示）。</summary>
        public bool IsConditionalOutput { get; }

        /// <summary>可达性中文说明（条件可达 / 不可达 / 自身输出原因）；正常为空串。</summary>
        public string ReachabilityNote { get; }

        /// <summary>创建上游节点端口候选项（旧 v1/v2 名称引用格式）。</summary>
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

        /// <summary>
        /// 创建 schemaVersion 3 永久节点 ID 端口候选项，生成标准表达式 "@sourceNodeId:portName"，
        /// 同时保留节点友好显示名供界面展示（避免把永久 ID 暴露为主标签）。
        /// </summary>
        public static DataLinkCandidate NodePortById(
            string sourceNodeId,
            string sourceNodeDisplayName,
            string portName,
            DataLinkValueKind valueKind,
            string portDisplayName = null,
            string unit = null,
            string groupName = null,
            DataLinkReachability reachability = DataLinkReachability.Guaranteed,
            bool isConditionalOutput = false,
            string reachabilityNote = null)
        {
            if (string.IsNullOrWhiteSpace(sourceNodeId))
            {
                throw new ArgumentException("节点 ID 不能为空。", nameof(sourceNodeId));
            }

            string id = sourceNodeId.Trim();
            if (!IsValidNodeId(id))
            {
                throw new ArgumentException("节点 ID 无效：首字符须为 ASCII 字母，其余仅允许字母、数字与下划线，长度不超过 64。", nameof(sourceNodeId));
            }

            if (string.IsNullOrWhiteSpace(portName))
            {
                throw new ArgumentException("端口名不能为空。", nameof(portName));
            }

            string port = portName.Trim();
            if (port.IndexOf(':') >= 0)
            {
                throw new ArgumentException("端口名不得包含 ':'。", nameof(portName));
            }

            string displayName = string.IsNullOrWhiteSpace(sourceNodeDisplayName) ? id : sourceNodeDisplayName.Trim();
            string portDisplay = string.IsNullOrWhiteSpace(portDisplayName) ? port : portDisplayName.Trim();

            return new DataLinkCandidate(
                displayName,
                id,
                port,
                portDisplay,
                displayName + "." + portDisplay,
                "@" + id + ":" + port,
                valueKind,
                valueKind.ToString(),
                unit ?? string.Empty,
                null,
                false,
                true,
                string.IsNullOrWhiteSpace(groupName) ? string.Empty : groupName.Trim(),
                reachability,
                isConditionalOutput,
                reachabilityNote ?? string.Empty);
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

        /// <summary>
        /// 解析链接表达式，同时兼容 "@节点ID:端口"、旧格式 "节点名:端口名" 与 "$变量名"。
        /// 节点 ID 引用保留前导 '@' 原样返回（如 "@n_0001"）；变量引用把 sourceNodeName 归一化为 "$Variables"。
        /// </summary>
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

                if (node[0] == '@' && !IsValidNodeId(node.Substring(1)))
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

        /// <summary>解析严格的 "@节点ID:端口" 引用文本；非 ID 引用形态或 ID 非法时返回 false。</summary>
        public static bool TryParseIdReference(string expression, out string sourceNodeId, out string portName)
        {
            sourceNodeId = null;
            portName = null;
            string node;
            string port;
            bool isVariable;
            if (!TryParseExpression(expression, out node, out port, out isVariable))
            {
                return false;
            }

            if (isVariable || node.Length < 2 || node[0] != '@')
            {
                return false;
            }

            sourceNodeId = node.Substring(1);
            portName = port;
            return true;
        }

        /// <summary>判断表达式是否为合法的 "@节点ID:端口" 引用形态。</summary>
        public static bool IsIdReferenceExpression(string expression)
        {
            string id;
            string port;
            return TryParseIdReference(expression, out id, out port);
        }

        /// <summary>
        /// 在候选项集合中按表达式解析匹配候选项：优先精确匹配 <see cref="Expression"/>，
        /// 其次按解析出的节点身份（ID / 旧节点名 / 变量名）与端口名匹配；找不到返回 null。
        /// </summary>
        public static DataLinkCandidate ResolveByExpression(IEnumerable<DataLinkCandidate> candidates, string expression)
        {
            if (candidates == null || string.IsNullOrWhiteSpace(expression))
            {
                return null;
            }

            string trimmed = expression.Trim();
            string node;
            string port;
            bool isVariable;
            bool parsed = TryParseExpression(trimmed, out node, out port, out isVariable);
            bool idForm = parsed && !isVariable && node.Length > 1 && node[0] == '@';
            string id = idForm ? node.Substring(1) : null;
            DataLinkCandidate parsedMatch = null;
            foreach (DataLinkCandidate candidate in candidates)
            {
                if (candidate == null)
                {
                    continue;
                }

                if (string.Equals(candidate.Expression, trimmed, StringComparison.Ordinal))
                {
                    return candidate;
                }

                if (!parsed || parsedMatch != null)
                {
                    continue;
                }

                if (isVariable)
                {
                    if (candidate.IsVariable
                        && string.Equals(candidate.PortName, port, StringComparison.Ordinal))
                    {
                        parsedMatch = candidate;
                    }
                }
                else if (idForm)
                {
                    if (!candidate.IsVariable
                        && string.Equals(candidate.SourceNodeId, id, StringComparison.Ordinal)
                        && string.Equals(candidate.PortName, port, StringComparison.Ordinal))
                    {
                        parsedMatch = candidate;
                    }
                }
                else
                {
                    if (!candidate.IsVariable
                        && string.Equals(candidate.SourceNodeName, node, StringComparison.Ordinal)
                        && string.Equals(candidate.PortName, port, StringComparison.Ordinal))
                    {
                        parsedMatch = candidate;
                    }
                }
            }

            return parsedMatch;
        }

        /// <summary>
        /// 生成界面展示文本：匹配到 "@节点ID:端口" 候选时优先显示“友好名 (表达式)”（如 "图像采集0.图像 (@n_0001:Image)"），
        /// 其余形态（旧名称引用、变量、悬空表达式）保持表达式原文。
        /// </summary>
        public static string FormatDisplayText(string expression, DataLinkCandidate matchedCandidate)
        {
            if (matchedCandidate != null && matchedCandidate.IsIdReference)
            {
                return matchedCandidate.DisplayLabel + " (" + matchedCandidate.Expression + ")";
            }

            return string.IsNullOrWhiteSpace(expression) ? string.Empty : expression.Trim();
        }

        /// <summary>取可达性徽章文本：条件分支 / 自身输出 / 不可达；必然可达返回空串。</summary>
        public static string GetReachabilityBadgeText(DataLinkReachability reachability)
        {
            switch (reachability)
            {
                case DataLinkReachability.Conditional:
                    return "条件分支";
                case DataLinkReachability.SelfOutput:
                    return "自身输出";
                case DataLinkReachability.Unreachable:
                    return "不可达";
                default:
                    return string.Empty;
            }
        }

        private static bool IsValidNodeId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxNodeIdLength)
            {
                return false;
            }

            if (!IsAsciiLetter(id[0]))
            {
                return false;
            }

            for (int i = 1; i < id.Length; i++)
            {
                char ch = id[i];
                if (!IsAsciiLetter(ch) && !(ch >= '0' && ch <= '9') && ch != '_')
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsAsciiLetter(char ch)
        {
            return (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');
        }
    }
}
