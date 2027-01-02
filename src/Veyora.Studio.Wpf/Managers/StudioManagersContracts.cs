using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Managers
{
    /// <summary>
    /// 相机管理弹窗请求：只携带当前工程相机配置的只读视图与只读保护标记。
    /// 弹窗在独立深拷贝草稿上编辑，绝不直接改写请求携带的配置对象或工程文档。
    /// </summary>
    public sealed class CameraManagerRequest
    {
        private static readonly IReadOnlyList<ProjectCameraConfig> EmptyCameras =
            new ReadOnlyCollection<ProjectCameraConfig>(new List<ProjectCameraConfig>());

        /// <summary>创建相机管理请求。</summary>
        public CameraManagerRequest(IReadOnlyList<ProjectCameraConfig> cameras, bool isReadOnly = false)
        {
            var copy = new List<ProjectCameraConfig>();
            if (cameras != null)
            {
                foreach (ProjectCameraConfig config in cameras)
                {
                    if (config != null)
                    {
                        copy.Add(config);
                    }
                }
            }

            Cameras = copy.Count == 0 ? EmptyCameras : new ReadOnlyCollection<ProjectCameraConfig>(copy);
            IsReadOnly = isReadOnly;
        }

        /// <summary>当前工程相机配置（只读视图；弹窗仅读取，不修改）。</summary>
        public IReadOnlyList<ProjectCameraConfig> Cameras { get; }

        /// <summary>当前工程是否处于只读保护状态（只读时仅允许查看与关闭）。</summary>
        public bool IsReadOnly { get; }
    }

    /// <summary>
    /// 通信配置弹窗请求：携带工程扩展段 <c>extensions["studio.comms"]</c> 的只读视图与只读标记。
    /// 离线配置模式，绝不连接真实设备或打开网络/串口端口。
    /// </summary>
    public sealed class CommsManagerRequest
    {
        /// <summary>创建通信配置管理请求。</summary>
        public CommsManagerRequest(JObject currentExtension, bool isReadOnly = false)
        {
            CurrentExtension = currentExtension;
            IsReadOnly = isReadOnly;
        }

        /// <summary>当前工程扩展段 studio.comms 的原始对象；未配置时为 null（弹窗只读不改写）。</summary>
        public JObject CurrentExtension { get; }

        /// <summary>当前工程是否处于只读保护状态（只读时仅允许查看与关闭）。</summary>
        public bool IsReadOnly { get; }
    }

    /// <summary>
    /// 变量管理弹窗请求：携带当前选中流程名称、变量表原始视图与流程节点树（供引用影响扫描）。
    /// 弹窗在独立草稿上编辑，取消时不改写任何原始对象。
    /// </summary>
    public sealed class VariableManagerRequest
    {
        private static readonly IReadOnlyList<ProjectNode> EmptyNodes =
            new ReadOnlyCollection<ProjectNode>(new List<ProjectNode>());

        /// <summary>创建变量管理请求。</summary>
        public VariableManagerRequest(
            string flowName,
            VariableTable variables,
            IReadOnlyList<ProjectNode> nodes,
            bool isReadOnly = false)
        {
            FlowName = flowName ?? string.Empty;
            Variables = variables;
            var copy = new List<ProjectNode>();
            if (nodes != null)
            {
                foreach (ProjectNode node in nodes)
                {
                    if (node != null)
                    {
                        copy.Add(node);
                    }
                }
            }

            Nodes = copy.Count == 0 ? EmptyNodes : new ReadOnlyCollection<ProjectNode>(copy);
            IsReadOnly = isReadOnly;
        }

        /// <summary>当前选中的流程名称（仅用于界面提示）。</summary>
        public string FlowName { get; }

        /// <summary>当前流程变量表原始对象；只读不改写。</summary>
        public VariableTable Variables { get; }

        /// <summary>当前流程顶层节点列表（引用影响扫描会递归进入 Condition.Then/Else 与 Loop.Body）。</summary>
        public IReadOnlyList<ProjectNode> Nodes { get; }

        /// <summary>当前工程是否处于只读保护状态（只读时仅允许查看与关闭）。</summary>
        public bool IsReadOnly { get; }
    }

    /// <summary>变量表支持的 4 种值类型。</summary>
    public enum VariableValueKind
    {
        /// <summary>浮点数（double）。</summary>
        Number = 0,

        /// <summary>64 位整数（long）。</summary>
        Integer = 1,

        /// <summary>布尔值（bool）。</summary>
        Flag = 2,

        /// <summary>文本（string）。</summary>
        Text = 3
    }

    /// <summary>
    /// 变量表纯数据快照：与 <see cref="VariableTable"/> 同构的 4 个有序字典拷贝，
    /// 作为变量管理弹窗的独立提交结果，绝不共享或修改宿主变量表。
    /// </summary>
    public sealed class VariableTableSnapshot
    {
        /// <summary>浮点变量表（按 Ordinal 排序）。</summary>
        public SortedDictionary<string, double> Numbers { get; } =
            new SortedDictionary<string, double>(StringComparer.Ordinal);

        /// <summary>整数变量表（按 Ordinal 排序）。</summary>
        public SortedDictionary<string, long> Integers { get; } =
            new SortedDictionary<string, long>(StringComparer.Ordinal);

        /// <summary>布尔变量表（按 Ordinal 排序）。</summary>
        public SortedDictionary<string, bool> Flags { get; } =
            new SortedDictionary<string, bool>(StringComparer.Ordinal);

        /// <summary>文本变量表（按 Ordinal 排序）。</summary>
        public SortedDictionary<string, string> Text { get; } =
            new SortedDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>4 种类型变量总数。</summary>
        public int Count
        {
            get { return Numbers.Count + Integers.Count + Flags.Count + Text.Count; }
        }

        /// <summary>创建空快照。</summary>
        public static VariableTableSnapshot Empty()
        {
            return new VariableTableSnapshot();
        }

        /// <summary>从变量表深拷贝生成快照；<paramref name="table"/> 为 null 时返回空快照。</summary>
        public static VariableTableSnapshot FromTable(VariableTable table)
        {
            var snapshot = new VariableTableSnapshot();
            if (table == null)
            {
                return snapshot;
            }

            if (table.Numbers != null)
            {
                foreach (KeyValuePair<string, double> pair in table.Numbers)
                {
                    snapshot.Numbers[pair.Key] = pair.Value;
                }
            }

            if (table.Integers != null)
            {
                foreach (KeyValuePair<string, long> pair in table.Integers)
                {
                    snapshot.Integers[pair.Key] = pair.Value;
                }
            }

            if (table.Flags != null)
            {
                foreach (KeyValuePair<string, bool> pair in table.Flags)
                {
                    snapshot.Flags[pair.Key] = pair.Value;
                }
            }

            if (table.Text != null)
            {
                foreach (KeyValuePair<string, string> pair in table.Text)
                {
                    snapshot.Text[pair.Key] = pair.Value ?? string.Empty;
                }
            }

            return snapshot;
        }

        /// <summary>深拷贝生成全新的 <see cref="VariableTable"/>（不共享字典实例）。</summary>
        public VariableTable ToVariableTable()
        {
            var table = new VariableTable();
            foreach (KeyValuePair<string, double> pair in Numbers)
            {
                table.Numbers[pair.Key] = pair.Value;
            }

            foreach (KeyValuePair<string, long> pair in Integers)
            {
                table.Integers[pair.Key] = pair.Value;
            }

            foreach (KeyValuePair<string, bool> pair in Flags)
            {
                table.Flags[pair.Key] = pair.Value;
            }

            foreach (KeyValuePair<string, string> pair in Text)
            {
                table.Text[pair.Key] = pair.Value ?? string.Empty;
            }

            return table;
        }
    }

    /// <summary>变量引用出现方式。</summary>
    public enum VariableReferenceKind
    {
        /// <summary>链接字段或表达式中的 <c>$变量名</c> 引用。</summary>
        VariableToken = 0,

        /// <summary>Assign 节点的赋值目标变量（<c>Parameters.target</c>）。</summary>
        AssignTarget = 1,

        /// <summary>DataCompute 节点的输出变量（<c>Parameters.output</c>）。</summary>
        DataComputeOutput = 2
    }

    /// <summary>单条变量引用使用记录：定位到受影响节点、分支路径、字段路径与原始文本。</summary>
    public sealed class VariableReferenceUsage
    {
        /// <summary>创建单条变量引用使用记录；空文本归一化为空串。</summary>
        public VariableReferenceUsage(
            string variableName,
            string nodeName,
            string nodeId,
            string toolTypeId,
            string branchPath,
            string fieldPath,
            string rawText,
            VariableReferenceKind kind)
        {
            VariableName = variableName ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
            NodeId = nodeId ?? string.Empty;
            ToolTypeId = toolTypeId ?? string.Empty;
            BranchPath = branchPath ?? string.Empty;
            FieldPath = fieldPath ?? string.Empty;
            RawText = rawText ?? string.Empty;
            Kind = kind;
        }

        /// <summary>被引用的变量名（不含 <c>$</c> 前缀）。</summary>
        public string VariableName { get; }

        /// <summary>引用所在节点的显示名。</summary>
        public string NodeName { get; }

        /// <summary>引用所在节点的 ID（legacy 流程为空串）。</summary>
        public string NodeId { get; }

        /// <summary>引用所在节点的工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>引用所在节点的嵌套分支路径（如 <c>条件0.Then[0]</c>，顶层节点为空串）。</summary>
        public string BranchPath { get; }

        /// <summary>字段路径（如 <c>Parameters.expression</c>）。</summary>
        public string FieldPath { get; }

        /// <summary>原始引用文本（如 <c>$count</c> 或目标变量名）。</summary>
        public string RawText { get; }

        /// <summary>引用出现方式。</summary>
        public VariableReferenceKind Kind { get; }

        /// <summary>引用方式中文名。</summary>
        public string KindText
        {
            get
            {
                switch (Kind)
                {
                    case VariableReferenceKind.AssignTarget:
                        return "赋值目标";
                    case VariableReferenceKind.DataComputeOutput:
                        return "计算输出";
                    default:
                        return "变量链接";
                }
            }
        }

        /// <summary>受影响节点与字段路径的中文定位描述。</summary>
        public string LocationText
        {
            get
            {
                string location = "节点「" + NodeName + "」";
                if (BranchPath.Length > 0)
                {
                    location += "（" + BranchPath + "）";
                }

                return location + " · " + FieldPath;
            }
        }

        /// <summary>用于确认清单展示的单行描述（节点 · 字段路径 · 原始引用）。</summary>
        public string DisplayText
        {
            get { return LocationText + " · " + RawText; }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return DisplayText;
        }
    }

    /// <summary>
    /// 流程变量名规则（与运行时 <c>$变量名</c> 词法一致）：
    /// 非空、不含空白，首字符为字母/下划线/中文，其余仅含字母/数字/下划线/中文；
    /// 禁止 <c>$</c>、<c>:</c>、<c>@</c> 与运算符。
    /// </summary>
    public static class StudioVariableNameRules
    {
        /// <summary>是否可作为变量名首字符（字母、中文或下划线）。</summary>
        public static bool IsValidStartChar(char ch)
        {
            return char.IsLetter(ch) || ch == '_';
        }

        /// <summary>是否可作为变量名后续字符（字母、中文、数字或下划线）。</summary>
        public static bool IsValidPartChar(char ch)
        {
            return char.IsLetterOrDigit(ch) || ch == '_';
        }

        /// <summary>校验变量名是否合法。</summary>
        public static bool IsValid(string name)
        {
            string message;
            return TryValidate(name, out message);
        }

        /// <summary>校验变量名并返回中文错误说明；合法时返回 true 且 message 为空串。</summary>
        public static bool TryValidate(string name, out string message)
        {
            if (string.IsNullOrEmpty(name))
            {
                message = "变量名不能为空。";
                return false;
            }

            for (int i = 0; i < name.Length; i++)
            {
                if (char.IsWhiteSpace(name[i]))
                {
                    message = "变量名不能包含空白字符。";
                    return false;
                }
            }

            if (!IsValidStartChar(name[0]))
            {
                message = "变量名首字符必须为字母、下划线或中文，不能以数字或符号开头。";
                return false;
            }

            for (int i = 1; i < name.Length; i++)
            {
                if (!IsValidPartChar(name[i]))
                {
                    message = "变量名只能包含字母、数字、下划线和中文，禁止 $、:、@ 与运算符。";
                    return false;
                }
            }

            message = string.Empty;
            return true;
        }
    }

    /// <summary>变量类型下拉选项（不可变值对象）：同时提供枚举值、界面名称与标准类型名。</summary>
    public sealed class VariableTypeOption
    {
        private static readonly VariableTypeOption NumberOption =
            new VariableTypeOption(VariableValueKind.Number, "数值 (Number)", "Number");

        private static readonly VariableTypeOption IntegerOption =
            new VariableTypeOption(VariableValueKind.Integer, "整数 (Integer)", "Integer");

        private static readonly VariableTypeOption FlagOption =
            new VariableTypeOption(VariableValueKind.Flag, "布尔 (Flag)", "Flag");

        private static readonly VariableTypeOption TextOption =
            new VariableTypeOption(VariableValueKind.Text, "文本 (Text)", "Text");

        private static readonly IReadOnlyList<VariableTypeOption> AllOptions =
            new ReadOnlyCollection<VariableTypeOption>(new[] { NumberOption, IntegerOption, FlagOption, TextOption });

        /// <summary>初始化变量类型选项。</summary>
        public VariableTypeOption(VariableValueKind kind, string displayName, string typeName)
        {
            Kind = kind;
            DisplayName = displayName ?? string.Empty;
            TypeName = typeName ?? string.Empty;
        }

        /// <summary>全部 4 种类型选项（固定顺序：Number / Integer / Flag / Text）。</summary>
        public static IReadOnlyList<VariableTypeOption> All
        {
            get { return AllOptions; }
        }

        /// <summary>类型枚举值。</summary>
        public VariableValueKind Kind { get; }

        /// <summary>界面下拉展示名称。</summary>
        public string DisplayName { get; }

        /// <summary>标准类型名（Number / Integer / Flag / Text）。</summary>
        public string TypeName { get; }

        /// <summary>按枚举值取得对应选项。</summary>
        public static VariableTypeOption FromKind(VariableValueKind kind)
        {
            switch (kind)
            {
                case VariableValueKind.Integer:
                    return IntegerOption;
                case VariableValueKind.Flag:
                    return FlagOption;
                case VariableValueKind.Text:
                    return TextOption;
                default:
                    return NumberOption;
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return DisplayName;
        }

        /// <summary>按类型返回默认值输入提示。</summary>
        public string DefaultValueHint
        {
            get
            {
                switch (Kind)
                {
                    case VariableValueKind.Integer:
                        return "64 位整数，例如 100";
                    case VariableValueKind.Flag:
                        return "true 或 false（不区分大小写）";
                    case VariableValueKind.Text:
                        return "任意文本字符串";
                    default:
                        return "有限浮点数，例如 " + 1.5.ToString(CultureInfo.InvariantCulture);
                }
            }
        }
    }
}
