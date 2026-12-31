using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;

namespace Veyora.Flow
{
    /// <summary>
    /// 版本化工程文档（当前 schemaVersion=2）：工站数据由调用方泛型指定，流程层不依赖具体工站。
    /// v2 在 v1 基础上增加可选方案元数据、相机逻辑配置、标定引用表与面向长期演进的扩展/HMI 预留槽。
    /// </summary>
    public sealed class ProjectDocument<T>
    {
        [JsonProperty("schemaVersion", Order = -100)]
        public int SchemaVersion => ProjectJson.CurrentSchemaVersion;

        [JsonProperty("metadata", NullValueHandling = NullValueHandling.Ignore, Order = -90)]
        public ProjectMetadata Metadata { get; set; }

        [JsonProperty("cameras", NullValueHandling = NullValueHandling.Ignore, Order = -80)]
        public List<ProjectCameraConfig> Cameras { get; set; }

        [JsonProperty("calibrations", NullValueHandling = NullValueHandling.Ignore, Order = -70)]
        public List<ProjectCalibrationConfig> Calibrations { get; set; }

        /// <summary>扩展参数字典：未知扩展键按约定原样透传保留，不得在读写中丢弃；写出时按 Ordinal 键序确定性排序。</summary>
        [JsonProperty("extensions", NullValueHandling = NullValueHandling.Ignore, Order = -60)]
        [JsonConverter(typeof(OrderedExtensionDictionaryConverter))]
        public Dictionary<string, JToken> Extensions { get; set; }

        /// <summary>长期组态界面（C 阶段）预留的数据边界，B 阶段只做透传保存。</summary>
        [JsonProperty("hmi", NullValueHandling = NullValueHandling.Ignore, Order = -50)]
        public JToken Hmi { get; set; }

        [JsonProperty(Required = Required.Always, Order = -40)]
        public List<ProjectFlow<T>> Flows { get; set; } = new List<ProjectFlow<T>>();
    }

    /// <summary>方案级元数据。</summary>
    public sealed class ProjectMetadata
    {
        [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
        public string Name { get; set; }

        [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
        public string Description { get; set; }
    }

    /// <summary>方案级相机逻辑配置；运行期设备句柄不落入工程文档。</summary>
    public sealed class ProjectCameraConfig
    {
        [JsonProperty("id", Required = Required.Always)]
        public string Id { get; set; }

        [JsonProperty("kind", NullValueHandling = NullValueHandling.Ignore)]
        public string Kind { get; set; }

        [JsonProperty("settings", NullValueHandling = NullValueHandling.Ignore)]
        public JObject Settings { get; set; }
    }

    /// <summary>方案级标定逻辑引用；具体矩阵/点表由标定服务按引用管理。</summary>
    public sealed class ProjectCalibrationConfig
    {
        [JsonProperty("id", Required = Required.Always)]
        public string Id { get; set; }

        [JsonProperty("kind", NullValueHandling = NullValueHandling.Ignore)]
        public string Kind { get; set; }

        [JsonProperty("data", NullValueHandling = NullValueHandling.Ignore)]
        public JObject Data { get; set; }
    }

    /// <summary>
    /// 扩展字典转换器：读取保持键值内容，写出统一按 <c>StringComparer.Ordinal</c> 升序输出，
    /// 保证不同插入顺序的等价文档产生逐字节一致的 JSON。
    /// </summary>
    internal sealed class OrderedExtensionDictionaryConverter : JsonConverter<Dictionary<string, JToken>>
    {
        public override Dictionary<string, JToken> ReadJson(
            JsonReader reader,
            Type objectType,
            Dictionary<string, JToken> existingValue,
            bool hasExistingValue,
            JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null)
            {
                return null;
            }

            JObject source = JObject.Load(reader);
            var result = new Dictionary<string, JToken>(StringComparer.Ordinal);
            foreach (JProperty property in source.Properties())
            {
                result[property.Name] = property.Value;
            }

            return result;
        }

        public override void WriteJson(JsonWriter writer, Dictionary<string, JToken> value, JsonSerializer serializer)
        {
            writer.WriteStartObject();
            if (value != null)
            {
                foreach (KeyValuePair<string, JToken> pair in value.OrderBy(item => item.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(pair.Key);
                    (pair.Value ?? JValue.CreateNull()).WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }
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

    /// <summary>
    /// 顺序节点。工具类型标识为开放稳定字符串（<see cref="ToolTypeIds"/>），参数键区分大小写，
    /// 字符串链接与数值字面量原样保存；未知工具在读取与保存阶段不被丢弃或改写。
    /// </summary>
    public class ProjectNode
    {
        [JsonProperty(Required = Required.Always, Order = -2)]
        public string ToolTypeId { get; set; }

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
        /// <summary>固定条件块的初始工具标识，两个空分支均合法。</summary>
        public ConditionBlockNode()
        {
            ToolTypeId = ToolTypeIds.Condition;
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
            ToolTypeId = ToolTypeIds.Loop;
        }

        [JsonProperty(Required = Required.Always)]
        public List<ProjectNode> Body { get; set; } = new List<ProjectNode>();
    }

    /// <summary>仅按格式工具标识字符串分派节点，禁止由文档指定 CLR 类型。</summary>
    internal sealed class NodeReader : JsonConverter<ProjectNode>
    {
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override ProjectNode ReadJson(JsonReader reader, Type type, ProjectNode existing, bool hasValue, JsonSerializer serializer)
        {
            var data = JObject.Load(reader);
            JToken idToken = data["ToolTypeId"];
            string toolTypeId = idToken != null && idToken.Type == JTokenType.String ? idToken.Value<string>() : null;
            if (!ToolTypeIds.IsValid(toolTypeId))
            {
                throw new InvalidDataException($"节点工具类型无效或缺失：{idToken ?? "(缺失)"}");
            }

            ProjectNode node;
            switch (toolTypeId)
            {
                case ToolTypeIds.Condition:
                    node = new ConditionBlockNode();
                    break;
                case ToolTypeIds.Loop:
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

    /// <summary>工程原子写入所需的文件操作抽象，生产实现直接调用 System.IO，测试可注入故障。</summary>
    internal interface IProjectFileOperations
    {
        bool FileExists(string path);

        void WriteAllText(string path, string contents);

        void Replace(string sourcePath, string destinationPath);

        void Move(string sourcePath, string destinationPath);

        void Delete(string path);
    }

    /// <summary>默认工程文件操作实现：依次委托 System.IO 的同卷替换/移动与删除。</summary>
    internal sealed class DefaultProjectFileOperations : IProjectFileOperations
    {
        internal static DefaultProjectFileOperations Instance { get; } = new DefaultProjectFileOperations();

        public bool FileExists(string path)
        {
            return File.Exists(path);
        }

        public void WriteAllText(string path, string contents)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(contents);
                writer.Flush();
                stream.Flush(true);
            }
        }

        public void Replace(string sourcePath, string destinationPath)
        {
            File.Replace(sourcePath, destinationPath, null);
        }

        public void Move(string sourcePath, string destinationPath)
        {
            File.Move(sourcePath, destinationPath);
        }

        public void Delete(string path)
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// 版本化工程文本边界：读取严格校验 schemaVersion 1/2、字段白名单、重复字段与节点结构；
    /// v1 只读迁移到 v2 内存模型，写入统一输出 v2，拒绝未知版本与非法工具标识。
    /// </summary>
    public static class ProjectJson
    {
        /// <summary>当前写出版本号与内存模型版本号。</summary>
        public const int CurrentSchemaVersion = 2;

        private static readonly HashSet<string> LegacyNodeFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "Kind", "Name", "IsEnabled", "Parameters", "ModelPath", "CalibrationRef"
        };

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
            try
            {
                return JsonConvert.SerializeObject(project, Formatting.Indented, Settings());
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("工程文档序列化失败：" + ex.Message, ex);
            }
        }

        /// <summary>
        /// 原子保存工程文件：先完整校验并生成文本，再写同目录临时文件并替换目标；
        /// 任何校验或写入失败都不改动既有原件，也不遗留临时文件。
        /// </summary>
        public static void WriteFile<T>(string path, ProjectDocument<T> project)
        {
            WriteFile(path, project, DefaultProjectFileOperations.Instance);
        }

        /// <summary>可注入文件操作的内部重载，供离线测试覆盖替换失败与清理异常分支。</summary>
        internal static void WriteFile<T>(string path, ProjectDocument<T> project, IProjectFileOperations operations)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("工程文件路径不能为空。", nameof(path));
            }

            if (operations == null)
            {
                throw new ArgumentNullException(nameof(operations));
            }

            string json = Write(project);
            string fullPath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
            Exception primaryException = null;
            try
            {
                operations.WriteAllText(tempPath, json);
                if (operations.FileExists(fullPath))
                {
                    operations.Replace(tempPath, fullPath);
                }
                else
                {
                    operations.Move(tempPath, fullPath);
                }
            }
            catch (Exception ex)
            {
                primaryException = ex;
                throw;
            }
            finally
            {
                if (operations.FileExists(tempPath))
                {
                    try
                    {
                        operations.Delete(tempPath);
                    }
                    catch (Exception cleanupException)
                    {
                        if (primaryException == null)
                        {
                            throw;
                        }

                        // 主流程已失败时清理异常不得遮蔽原始根因，仅作为附加诊断保留。
                        primaryException.Data["TempFileCleanupException"] = cleanupException;
                    }
                }
            }
        }

        /// <summary>读取并严格校验工程文件（支持 v1 只读迁移与 v2）。</summary>
        public static ProjectDocument<T> ReadFile<T>(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("工程文件路径不能为空。", nameof(path));
            }

            return Read<T>(File.ReadAllText(path, Encoding.UTF8));
        }

        private static void Validate<T>(ProjectDocument<T> project)
        {
            if (project?.Flows == null || project.Flows.Count == 0)
            {
                throw new InvalidDataException("工程缺少流程");
            }

            if (project.Extensions != null)
            {
                foreach (KeyValuePair<string, JToken> pair in project.Extensions)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key))
                    {
                        throw new InvalidDataException("扩展段的键不能为空");
                    }

                    if (pair.Value == null)
                    {
                        throw new InvalidDataException("扩展段 " + pair.Key + " 的值不能为空");
                    }
                }
            }

            ValidateNamedConfigurations(project.Cameras, config => config.Id, "相机");
            ValidateNamedConfigurations(project.Calibrations, config => config.Id, "标定");

            foreach (var flow in project.Flows)
            {
                if (string.IsNullOrWhiteSpace(flow?.Name) || flow.Variables == null)
                {
                    throw new InvalidDataException("流程名称或变量表缺失");
                }
                ValidateNodes(flow.Nodes, 0);
            }
        }

        private static void ValidateNamedConfigurations<TConfig>(List<TConfig> configurations, Func<TConfig, string> getId, string sectionName)
            where TConfig : class
        {
            if (configurations == null)
            {
                return;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (TConfig configuration in configurations)
            {
                if (configuration == null)
                {
                    throw new InvalidDataException(sectionName + "配置不能包含空项");
                }

                string id = getId(configuration);
                if (string.IsNullOrWhiteSpace(id))
                {
                    throw new InvalidDataException(sectionName + "配置缺少有效 Id");
                }

                if (!ids.Add(id))
                {
                    throw new InvalidDataException(sectionName + "配置 Id 重复：" + id);
                }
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
                if (string.IsNullOrWhiteSpace(node?.Name) || node.Parameters == null || !ToolTypeIds.IsValid(node.ToolTypeId) ||
                    (string.Equals(node.ToolTypeId, ToolTypeIds.Condition, StringComparison.Ordinal) != (node is ConditionBlockNode)) ||
                    (string.Equals(node.ToolTypeId, ToolTypeIds.Loop, StringComparison.Ordinal) != (node is LoopBlockNode)))
                {
                    throw new InvalidDataException($"节点结构错误 {node?.Name}（工具类型 {node?.ToolTypeId ?? "(缺失)"}）");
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

        /// <summary>
        /// 按显式版本读取工程：v1 严格校验后迁移为 v2 内存模型，v2 严格校验开放工具标识；
        /// 拒绝未知类型、非法字段与重复字段，不加载模型文件。
        /// </summary>
        public static ProjectDocument<T> Read<T>(string text)
        {
            if (text == null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            using (var input = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, MaxDepth = 160 })
            {
                JObject root;
                bool hasTrailing;
                try
                {
                    root = JObject.Load(input, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    hasTrailing = input.Read();
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException("工程 JSON 格式无效：" + ex.Message, ex);
                }

                JToken version = root["schemaVersion"];
                if (version == null || version.Type != JTokenType.Integer
                    || (version.ToString() != "1" && version.ToString() != "2") || hasTrailing)
                {
                    throw new InvalidDataException($"schemaVersion 必须为整数 1 或 2，实际为 {version ?? "缺失"}，请核对工程及读取器版本。");
                }

                if (version.ToString() == "1")
                {
                    MigrateV1ToV2(root);
                }

                ProjectDocument<T> project;
                try
                {
                    project = root.ToObject<ProjectDocument<T>>(JsonSerializer.Create(Settings()));
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException("工程文档结构无效：" + ex.Message, ex);
                }

                Validate(project);
                return project;
            }
        }

        /// <summary>仅允许 v1 顶层字段 Flows；节点 Kind 逐层校验并改名为 ToolTypeId，未知或非法字段一律拒绝。</summary>
        private static void MigrateV1ToV2(JObject root)
        {
            foreach (JProperty property in root.Properties().ToList())
            {
                if (!string.Equals(property.Name, "schemaVersion", StringComparison.Ordinal)
                    && !string.Equals(property.Name, "Flows", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("schemaVersion 1 工程包含不支持的顶层字段 " + property.Name);
                }
            }

            root["schemaVersion"] = CurrentSchemaVersion;
            JToken flowsToken = root["Flows"];
            JArray flows = flowsToken as JArray;
            if (flows == null)
            {
                return;
            }

            foreach (JToken flowToken in flows)
            {
                JObject flow = flowToken as JObject;
                if (flow == null)
                {
                    continue;
                }

                JArray nodes = flow["Nodes"] as JArray;
                if (nodes != null)
                {
                    MigrateV1Nodes(nodes);
                }
            }
        }

        private static void MigrateV1Nodes(JArray nodes)
        {
            foreach (JToken item in nodes)
            {
                JObject node = item as JObject;
                if (node == null)
                {
                    throw new InvalidDataException("v1 流程节点必须为对象");
                }

                JProperty kindProperty = node.Property("Kind");
                JToken kindToken = kindProperty == null ? null : kindProperty.Value;
                string kind = kindToken != null && kindToken.Type == JTokenType.String ? kindToken.Value<string>() : null;
                if (!ToolTypeIds.IsLegacySchemaV1Kind(kind))
                {
                    throw new InvalidDataException($"不支持的节点类型 {kindToken ?? "(缺失)"}");
                }

                bool isCondition = string.Equals(kind, ToolTypeIds.Condition, StringComparison.Ordinal);
                bool isLoop = string.Equals(kind, ToolTypeIds.Loop, StringComparison.Ordinal);
                foreach (JProperty property in node.Properties().ToList())
                {
                    bool allowed = LegacyNodeFields.Contains(property.Name)
                        || (isCondition && (property.Name == "Then" || property.Name == "ElseMarker" || property.Name == "Else"))
                        || (isLoop && property.Name == "Body");
                    if (!allowed)
                    {
                        throw new InvalidDataException($"schemaVersion 1 节点 {node["Name"] ?? ""} 包含不支持的字段 {property.Name}");
                    }
                }

                kindProperty.Replace(new JProperty("ToolTypeId", kindToken));
                if (isCondition)
                {
                    MigrateOptionalNodeArray(node["Then"] as JArray);
                    MigrateOptionalNodeArray(node["Else"] as JArray);
                }
                else if (isLoop)
                {
                    MigrateOptionalNodeArray(node["Body"] as JArray);
                }
            }
        }

        private static void MigrateOptionalNodeArray(JArray nodes)
        {
            if (nodes != null)
            {
                MigrateV1Nodes(nodes);
            }
        }
    }
}
