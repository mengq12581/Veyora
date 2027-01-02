using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

using Newtonsoft.Json.Linq;

using Veyora.Core;

namespace Veyora.Flow
{
    /// <summary>
    /// 稳定工具类型标识常量与校验：节点以开放字符串标识工具，内置通用工具保持 1:1 文本兼容。
    /// </summary>
    public static class ToolTypeIds
    {
        public const string Camera = "Camera";
        public const string Matching = "Matching";
        public const string PositionCorrection = "PositionCorrection";
        public const string MeasureCircle = "MeasureCircle";
        public const string BuildPp = "BuildPp";
        public const string CreateROI = "CreateROI";
        public const string LumaCheck = "LumaCheck";
        public const string MeasureCalib = "MeasureCalib";
        public const string CalibCoord = "CalibCoord";
        public const string Condition = "Condition";
        public const string Loop = "Loop";
        public const string Assign = "Assign";
        public const string AffineTransform = "AffineTransform";
        public const string DataCompute = "DataCompute";
        public const string Delay = "Delay";

        private const int MaxToolTypeIdLength = 128;

        private static readonly string[] BuiltInIds =
        {
            Camera, Matching, PositionCorrection, MeasureCircle, BuildPp, CreateROI,
            LumaCheck, MeasureCalib, CalibCoord, Condition, Loop, Assign,
            AffineTransform, DataCompute, Delay
        };

        private static readonly string[] LegacyV1Kinds =
        {
            Camera, Matching, PositionCorrection, MeasureCircle, BuildPp, CreateROI,
            LumaCheck, "ScrewResult", MeasureCalib, CalibCoord, Condition, Loop, Assign,
            AffineTransform, DataCompute, Delay
        };

        /// <summary>平台内置的 15 个通用工具标识（不含 6418 专用判定等外部扩展）。</summary>
        public static IReadOnlyList<string> BuiltInToolIds { get; } =
            new ReadOnlyCollection<string>(BuiltInIds);

        /// <summary>
        /// 校验工具类型标识：首字符为 ASCII 字母，后续仅允许字母、数字、'_'、'-'、'.'，长度不超过 128。
        /// 该规则保证标识可安全落盘、作为字典键与跨程序集扩展使用。
        /// </summary>
        public static bool IsValid(string toolTypeId)
        {
            if (string.IsNullOrEmpty(toolTypeId) || toolTypeId.Length > MaxToolTypeIdLength)
            {
                return false;
            }

            char first = toolTypeId[0];
            if (!IsAsciiLetter(first))
            {
                return false;
            }

            for (int i = 1; i < toolTypeId.Length; i++)
            {
                char ch = toolTypeId[i];
                if (!IsAsciiLetter(ch) && !(ch >= '0' && ch <= '9') && ch != '_' && ch != '-' && ch != '.')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 判断字符串是否为 schemaVersion=1 旧工程允许的节点类型文本（含 6418 专用 ScrewResult）。
        /// </summary>
        public static bool IsLegacySchemaV1Kind(string kind)
        {
            if (string.IsNullOrEmpty(kind))
            {
                return false;
            }

            for (int i = 0; i < LegacyV1Kinds.Length; i++)
            {
                if (string.Equals(LegacyV1Kinds[i], kind, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsAsciiLetter(char ch)
        {
            return (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');
        }
    }

    /// <summary>
    /// 工具端口强类型值种类（纯内核枚举，与界面层 ViewModel 映射解耦，避免界面依赖进入内核）。
    /// </summary>
    public enum ToolPortValueKind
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

    /// <summary>工具输入/输出端口元数据，供工具箱与连线界面按类型、单位与分组过滤。</summary>
    public sealed class PortDescriptor
    {
        /// <summary>初始化端口描述（兼容既有调用方：无单位、非条件输出、无分组）。</summary>
        public PortDescriptor(string name, string displayName, ToolPortValueKind valueKind)
            : this(name, displayName, valueKind, null, false, null)
        {
        }

        /// <summary>初始化带有完整元数据（单位、条件输出标志与分组名）的端口描述。</summary>
        public PortDescriptor(
            string name,
            string displayName,
            ToolPortValueKind valueKind,
            string unit,
            bool isConditional = false,
            string groupName = null)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("端口名不能为空。", nameof(name));
            }

            if (name.IndexOf(':') >= 0)
            {
                throw new ArgumentException("端口名不得包含 ':'。", nameof(name));
            }

            Name = name.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Name : displayName.Trim();
            ValueKind = valueKind;
            Unit = string.IsNullOrWhiteSpace(unit) ? string.Empty : unit.Trim();
            IsConditional = isConditional;
            GroupName = string.IsNullOrWhiteSpace(groupName) ? string.Empty : groupName.Trim();
        }

        /// <summary>端口名（与数据总线端口键一致）。</summary>
        public string Name { get; }

        /// <summary>界面显示名。</summary>
        public string DisplayName { get; }

        /// <summary>强类型值种类。</summary>
        public ToolPortValueKind ValueKind { get; }

        /// <summary>工程单位（如 "px"、"deg"、"rad"、"mm"、"ms"）；无量纲为空串。</summary>
        public string Unit { get; }

        /// <summary>是否为条件输出端口（例如某配置模式下才产出，编辑期需提示）。</summary>
        public bool IsConditional { get; }

        /// <summary>可选端口分组名（供树形或分组选源展示，如 "位姿"、"偏移"）；无分组为空串。</summary>
        public string GroupName { get; }
    }

    /// <summary>
    /// 工具描述元数据：工具箱分类、显示名、搜索别名、端口清单与默认参数工厂。
    /// 仅描述能力与参数模板，不引用任何界面类型。
    /// </summary>
    public sealed class VisionToolDescriptor
    {
        private readonly IReadOnlyList<string> _aliases;
        private readonly IReadOnlyList<PortDescriptor> _inputs;
        private readonly IReadOnlyList<PortDescriptor> _outputs;
        private readonly Func<JObject> _defaultParametersFactory;

        /// <summary>初始化工具描述并复制集合，防止调用方后续修改影响目录。</summary>
        public VisionToolDescriptor(
            string toolTypeId,
            string category,
            string displayName,
            IEnumerable<string> aliases = null,
            IEnumerable<PortDescriptor> inputs = null,
            IEnumerable<PortDescriptor> outputs = null,
            Func<JObject> defaultParametersFactory = null)
        {
            if (!ToolTypeIds.IsValid(toolTypeId))
            {
                throw new ArgumentException("工具类型标识无效：" + (toolTypeId ?? "(空)"), nameof(toolTypeId));
            }

            if (string.IsNullOrWhiteSpace(displayName))
            {
                throw new ArgumentException("工具显示名不能为空。", nameof(displayName));
            }

            ToolTypeId = toolTypeId;
            Category = category ?? string.Empty;
            DisplayName = displayName.Trim();
            _aliases = CopyStrings(aliases);
            _inputs = CopyPorts(inputs);
            _outputs = CopyPorts(outputs);
            _defaultParametersFactory = defaultParametersFactory;
        }

        /// <summary>稳定工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>工具箱分类。</summary>
        public string Category { get; }

        /// <summary>界面显示名。</summary>
        public string DisplayName { get; }

        /// <summary>搜索别名（拼音、英文或同义词）。</summary>
        public IReadOnlyList<string> Aliases
        {
            get { return _aliases; }
        }

        /// <summary>输入端口清单。</summary>
        public IReadOnlyList<PortDescriptor> Inputs
        {
            get { return _inputs; }
        }

        /// <summary>输出端口清单。</summary>
        public IReadOnlyList<PortDescriptor> Outputs
        {
            get { return _outputs; }
        }

        /// <summary>生成默认参数模板的新副本；未提供工厂时返回空 JObject。</summary>
        public JObject CreateDefaultParameters()
        {
            return _defaultParametersFactory == null ? new JObject() : (_defaultParametersFactory() ?? new JObject());
        }

        private static IReadOnlyList<string> CopyStrings(IEnumerable<string> values)
        {
            var list = new List<string>();
            if (values != null)
            {
                foreach (string value in values)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        list.Add(value.Trim());
                    }
                }
            }

            return new ReadOnlyCollection<string>(list);
        }

        private static IReadOnlyList<PortDescriptor> CopyPorts(IEnumerable<PortDescriptor> values)
        {
            var list = new List<PortDescriptor>();
            if (values != null)
            {
                foreach (PortDescriptor value in values)
                {
                    if (value == null)
                    {
                        throw new ArgumentException("端口描述集合不得包含空项。", nameof(values));
                    }

                    list.Add(value);
                }
            }

            return new ReadOnlyCollection<PortDescriptor>(list);
        }
    }

    /// <summary>
    /// 参数绑定扩展契约：外部工具实现本接口并通过注册表按稳定 ToolTypeId 绑定与校验参数。
    /// </summary>
    public interface IToolParameterBinder
    {
        /// <summary>绑定的稳定工具类型标识。</summary>
        string ToolTypeId { get; }

        /// <summary>只读绑定并校验节点参数，不修改节点原始参数对象。</summary>
        OperationResult Bind(ProjectNode node, FlowRunOverrides overrides);
    }

    /// <summary>
    /// 参数编辑器注册契约：界面宿主按 ToolTypeId 提供编辑器工厂。
    /// 内核只保存和检索工厂，编辑器实例以 object 传递，不引入任何 WPF/WinForms 类型。
    /// </summary>
    public interface IOperatorEditorFactory
    {
        /// <summary>对应的稳定工具类型标识。</summary>
        string ToolTypeId { get; }

        /// <summary>由界面宿主实现并返回其自有编辑器对象。</summary>
        object CreateEditor(ProjectNode node);
    }

    /// <summary>
    /// 外部工具扩展模块：一次性向平台注册工具描述、执行处理器、参数绑定与可选编辑器工厂。
    /// </summary>
    public interface IVisionToolModule
    {
        /// <summary>模块唯一标识。</summary>
        string ModuleId { get; }

        /// <summary>模块提供的工具描述。</summary>
        IEnumerable<VisionToolDescriptor> Tools { get; }

        /// <summary>模块提供的执行处理器。</summary>
        IEnumerable<IFlowNodeHandler> Handlers { get; }

        /// <summary>模块提供的参数绑定器。</summary>
        IEnumerable<IToolParameterBinder> ParameterBinders { get; }

        /// <summary>模块提供的参数编辑器工厂（宿主层可选提供）。</summary>
        IEnumerable<IOperatorEditorFactory> EditorFactories { get; }
    }

    /// <summary>
    /// 实例级工具参数绑定注册表：零静态可变状态，注册完成后可并发只读绑定。
    /// </summary>
    public sealed class ToolParameterBinderRegistry
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, IToolParameterBinder> _binders =
            new Dictionary<string, IToolParameterBinder>(StringComparer.Ordinal);

        /// <summary>注册参数绑定器；工具标识无效或重复注册时抛出异常。</summary>
        public void Register(IToolParameterBinder binder)
        {
            if (binder == null)
            {
                throw new ArgumentNullException(nameof(binder));
            }

            if (!ToolTypeIds.IsValid(binder.ToolTypeId))
            {
                throw new ArgumentOutOfRangeException(nameof(binder), "参数绑定器声明了无效的工具类型标识：" + (binder.ToolTypeId ?? "(空)"));
            }

            lock (_sync)
            {
                if (_binders.ContainsKey(binder.ToolTypeId))
                {
                    throw new InvalidOperationException("工具类型 " + binder.ToolTypeId + " 已注册参数绑定器。");
                }

                _binders[binder.ToolTypeId] = binder;
            }
        }

        /// <summary>按工具类型标识查找绑定器。</summary>
        public bool TryGetBinder(string toolTypeId, out IToolParameterBinder binder)
        {
            binder = null;
            if (string.IsNullOrEmpty(toolTypeId))
            {
                return false;
            }

            lock (_sync)
            {
                return _binders.TryGetValue(toolTypeId, out binder);
            }
        }

        /// <summary>
        /// 按节点工具类型绑定参数；未注册工具返回明确的 PARAM_UNKNOWN_TOOL 诊断。
        /// </summary>
        public OperationResult Bind(ProjectNode node, FlowRunOverrides overrides = null)
        {
            if (node == null)
            {
                return OperationResult.Fail(OperationFailureKind.ValidationError, "PARAM_NODE_NULL", "待绑定节点不能为空。");
            }

            IToolParameterBinder binder;
            if (!TryGetBinder(node.ToolTypeId, out binder))
            {
                return OperationResult.Fail(OperationFailureKind.ValidationError, "PARAM_UNKNOWN_TOOL",
                    "节点 " + node.Name + " 的工具类型 " + (node.ToolTypeId ?? "(空)") + " 未注册参数绑定器（需要加载对应工具扩展包）。");
            }

            OperationResult result = binder.Bind(node, overrides ?? FlowRunOverrides.Empty);
            return result ?? OperationResult.Fail(OperationFailureKind.ValidationError, "PARAM_BINDER_NULL_RESULT",
                "节点 " + node.Name + " 的参数绑定器返回空结果。");
        }

        /// <summary>创建注册了 15 个通用内置工具参数绑定器的注册表。</summary>
        public static ToolParameterBinderRegistry CreateBuiltIn()
        {
            var registry = new ToolParameterBinderRegistry();
            foreach (string toolTypeId in ToolTypeIds.BuiltInToolIds)
            {
                registry.Register(new BuiltInToolParameterBinder(toolTypeId));
            }

            return registry;
        }

        private sealed class BuiltInToolParameterBinder : IToolParameterBinder
        {
            public BuiltInToolParameterBinder(string toolTypeId)
            {
                ToolTypeId = toolTypeId;
            }

            public string ToolTypeId { get; }

            public OperationResult Bind(ProjectNode node, FlowRunOverrides overrides)
            {
                return NodeParameterBinder.Bind(node, overrides);
            }
        }
    }

    /// <summary>
    /// 实例级参数编辑器工厂注册表：仅存工厂引用，不含任何界面框架依赖。
    /// </summary>
    public sealed class OperatorEditorFactoryRegistry
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, IOperatorEditorFactory> _factories =
            new Dictionary<string, IOperatorEditorFactory>(StringComparer.Ordinal);

        /// <summary>注册编辑器工厂；工具标识无效或重复注册时抛出异常。</summary>
        public void Register(IOperatorEditorFactory factory)
        {
            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }

            if (!ToolTypeIds.IsValid(factory.ToolTypeId))
            {
                throw new ArgumentOutOfRangeException(nameof(factory), "编辑器工厂声明了无效的工具类型标识：" + (factory.ToolTypeId ?? "(空)"));
            }

            lock (_sync)
            {
                if (_factories.ContainsKey(factory.ToolTypeId))
                {
                    throw new InvalidOperationException("工具类型 " + factory.ToolTypeId + " 已注册编辑器工厂。");
                }

                _factories[factory.ToolTypeId] = factory;
            }
        }

        /// <summary>按工具类型标识查找编辑器工厂。</summary>
        public bool TryGetFactory(string toolTypeId, out IOperatorEditorFactory factory)
        {
            factory = null;
            if (string.IsNullOrEmpty(toolTypeId))
            {
                return false;
            }

            lock (_sync)
            {
                return _factories.TryGetValue(toolTypeId, out factory);
            }
        }
    }
}
