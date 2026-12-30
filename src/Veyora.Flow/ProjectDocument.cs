using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;

namespace Veyora.Flow
{
    /// <summary>工站数据由调用方指定，流程层无需依赖具体工站。</summary>
    public sealed class ProjectDocument<T>
    {
        [JsonProperty("schemaVersion", Order = -1)]
        public int SchemaVersion => 1;

        [JsonProperty(Required = Required.Always)]
        public List<ProjectFlow<T>> Flows { get; set; } = new List<ProjectFlow<T>>();
    }

    /// <summary>单个流程拥有独立的变量表、顺序节点和工站配置。</summary>
    public sealed class ProjectFlow<T>
    {
        [JsonProperty(Required = Required.Always)]
        public string Name { get; set; }

        public VariableTable Variables { get; set; } = new VariableTable();

        [JsonProperty(Required = Required.Always)]
        public List<ProjectNode> Nodes { get; set; } = new List<ProjectNode>();

        public T Station { get; set; }
    }

    /// <summary>分类型保存初值，避免字符串、整数和浮点值之间的隐式转换。</summary>
    public sealed class VariableTable
    {
        public SortedDictionary<string, double> Numbers { get; } = new SortedDictionary<string, double>(StringComparer.Ordinal);

        public SortedDictionary<string, long> Integers { get; } = new SortedDictionary<string, long>(StringComparer.Ordinal);

        public SortedDictionary<string, bool> Flags { get; } = new SortedDictionary<string, bool>(StringComparer.Ordinal);

        public SortedDictionary<string, string> Text { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>工程格式使用这些名称区分算子和结构化控制块，修改名称须兼容已有工程。</summary>
    public enum NodeType
    {
        Camera, Matching, PositionCorrection, MeasureCircle, BuildPp, CreateROI,
        LumaCheck, ScrewResult, MeasureCalib, CalibCoord, Condition, Loop, Assign,
        AffineTransform, DataCompute, Delay
    }

    /// <summary>顺序节点。参数键区分大小写，字符串链接与数值字面量原样保存。</summary>
    public class ProjectNode
    {
        [JsonProperty(Required = Required.Always, Order = -2)]
        public NodeType Kind { get; set; }

        [JsonProperty(Required = Required.Always, Order = -1)]
        public string Name { get; set; }

        public bool IsEnabled { get; set; } = true;

        public JObject Parameters { get; set; } = new JObject();

        /// <summary>相对工程目录的模型路径，仅允许 models 子目录。</summary>
        public string ModelPath { get; set; }

        /// <summary>标定配置的逻辑引用，不包含运行时句柄。</summary>
        public string CalibrationRef { get; set; }
    }

    /// <summary>保留旧否则分支的名称、启用状态和条件参数，供迁移后追溯。</summary>
    public sealed class BranchInfo
    {
        public string Name { get; set; }

        public bool IsEnabled { get; set; }

        public JObject Parameters { get; set; }
    }

    /// <summary>按条件选择一个分支，子节点按列表顺序执行，结束标记不单独存储。</summary>
    public sealed class ConditionBlockNode : ProjectNode
    {
        /// <summary>固定条件块的初始类型，两个空分支均合法。</summary>
        public ConditionBlockNode()
        {
            Kind = NodeType.Condition;
        }

        [JsonProperty(Required = Required.Always)]
        public List<ProjectNode> Then { get; set; } = new List<ProjectNode>();

        public BranchInfo ElseMarker { get; set; }

        [JsonProperty(Required = Required.Always)]
        public List<ProjectNode> Else { get; set; } = new List<ProjectNode>();
    }

    /// <summary>循环体独立保存，边界和步进参数沿用节点参数约定。</summary>
    public sealed class LoopBlockNode : ProjectNode
    {
        /// <summary>初始化循环节点，允许编辑器逐步填充循环体。</summary>
        public LoopBlockNode()
        {
            Kind = NodeType.Loop;
        }

        [JsonProperty(Required = Required.Always)]
        public List<ProjectNode> Body { get; set; } = new List<ProjectNode>();
    }

    /// <summary>仅按格式枚举分派节点，禁止由文档指定 CLR 类型。</summary>
    internal sealed class NodeReader : JsonConverter<ProjectNode>
    {
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override ProjectNode ReadJson(JsonReader reader, Type type, ProjectNode existing, bool hasValue, JsonSerializer serializer)
        {
            var data = JObject.Load(reader);
            string kind = (string)data["Kind"];
            if (kind == null || !Enum.IsDefined(typeof(NodeType), kind))
            {
                throw new InvalidDataException($"不支持的节点类型 {kind}");
            }
            ProjectNode node;
            switch (kind)
            {
                case "Condition":
                    node = new ConditionBlockNode();
                    break;
                case "Loop":
                    node = new LoopBlockNode();
                    break;
                default:
                    node = new ProjectNode();
                    break;
            }
            using (var input = data.CreateReader())
            {
                serializer.Populate(input, node);
            }
            return node;
        }

        /// <inheritdoc />
        public override void WriteJson(JsonWriter writer, ProjectNode value, JsonSerializer serializer)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>v1 工程文本边界。拒绝未知版本、重复字段及无法识别的节点。</summary>
    public static class ProjectJson
    {
        private static JsonSerializerSettings Settings()
        {
            return new JsonSerializerSettings
            {
                DateParseHandling = DateParseHandling.None,
                MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
                MissingMemberHandling = MissingMemberHandling.Error,
                Converters = { new NodeReader(), new StringEnumConverter { AllowIntegerValues = false } }
            };
        }

        /// <summary>检查节点和模型相对路径后生成缩进文本，文件编码由调用方指定为 UTF-8。</summary>
        public static string Write<T>(ProjectDocument<T> project)
        {
            Validate(project);
            return JsonConvert.SerializeObject(project, Formatting.Indented, Settings());
        }

        private static void Validate<T>(ProjectDocument<T> project)
        {
            if (project?.Flows == null || project.Flows.Count == 0)
            {
                throw new InvalidDataException("工程缺少流程");
            }
            foreach (var flow in project.Flows)
            {
                if (string.IsNullOrWhiteSpace(flow?.Name) || flow.Variables == null)
                {
                    throw new InvalidDataException("流程名称或变量表缺失");
                }
                ValidateNodes(flow.Nodes, 0);
            }
        }

        private static void ValidateNodes(List<ProjectNode> nodes, int depth)
        {
            if (nodes == null || depth > 64)
            {
                throw new InvalidDataException("流程节点列表缺失或嵌套过深");
            }
            foreach (var node in nodes)
            {
                if (string.IsNullOrWhiteSpace(node?.Name) || node.Parameters == null || !Enum.IsDefined(typeof(NodeType), node.Kind) ||
                    (node.Kind == NodeType.Condition) != (node is ConditionBlockNode) || (node.Kind == NodeType.Loop) != (node is LoopBlockNode))
                {
                    throw new InvalidDataException($"节点结构错误 {node?.Name}");
                }
                string path = node.ModelPath;
                if (path != null && (!path.StartsWith("models/", StringComparison.Ordinal) || path.Contains(":") ||
                    path.Contains("\\") || Array.Exists(path.Split('/'), part => part == "." || part == ".." || string.IsNullOrWhiteSpace(part))))
                {
                    throw new InvalidDataException($"模型必须位于 models/ 目录 {path}");
                }
                if (node is ConditionBlockNode condition)
                {
                    ValidateNodes(condition.Then, depth + 1);
                    ValidateNodes(condition.Else, depth + 1);
                }
                else if (node is LoopBlockNode loop)
                {
                    ValidateNodes(loop.Body, depth + 1);
                }
            }
        }

        /// <summary>按显式版本读取工程，拒绝未知类型和重复字段，不加载模型文件。</summary>
        public static ProjectDocument<T> Read<T>(string text)
        {
            using (var input = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, MaxDepth = 160 })
            {
                var root = JObject.Load(input, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                var version = root["schemaVersion"];
                if (version?.Type != JTokenType.Integer || version.ToString() != "1" || input.Read())
                {
                    throw new InvalidDataException($"schemaVersion 必须为整数 1，实际为 {version ?? "缺失"}，请核对工程及读取器版本。");
                }
                var project = root.ToObject<ProjectDocument<T>>(JsonSerializer.Create(Settings()));
                Validate(project);
                return project;
            }
        }
    }
}
