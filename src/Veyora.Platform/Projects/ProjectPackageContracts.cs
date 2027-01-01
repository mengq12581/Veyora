using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Platform.Projects
{
    /// <summary>单文件工程包（.vy）固定格式约定：ZIP 容器、版本清单与资源角色。</summary>
    public static class ProjectPackageFormat
    {
        /// <summary>单文件工程包默认扩展名（保存默认大写；识别大小写不敏感）。</summary>
        public const string FileExtension = ".VY";

        /// <summary>ZIP 根目录固定版本清单条目名。</summary>
        public const string ManifestEntryName = "vy-manifest.json";

        /// <summary>ZIP 根目录固定工程正文条目名；工程内相对路径以解出后的资源根为基准。</summary>
        public const string ProjectEntryName = "project.rvproj.json";

        /// <summary>当前支持的清单格式版本。</summary>
        public const int CurrentFormatVersion = 1;

        /// <summary>清单 kind 固定标识。</summary>
        public const string ManifestKind = "veyora-vy";

        /// <summary>模板/模型资源角色，路径必须位于 models/ 下。</summary>
        public const string RoleModel = "model";

        /// <summary>标定资源角色，路径必须位于 calibrations/ 下。</summary>
        public const string RoleCalibration = "calibration";

        /// <summary>判断路径是否以 .vy 结尾（大小写不敏感）。</summary>
        public static bool IsPackageExtension(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>判断路径是否以 .rvproj.json 结尾（大小写不敏感）。</summary>
        public static bool IsLegacyJsonExtension(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && path.EndsWith(".rvproj.json", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>工程包与会话入口的结构化错误码。</summary>
    public static class ProjectPackageErrorCodes
    {
        /// <summary>工程包文件不存在。</summary>
        public const string NotFound = "PROJECT_PACKAGE_NOT_FOUND";

        /// <summary>ZIP 容器损坏、缺少清单或工程正文结构无效。</summary>
        public const string Corrupt = "PROJECT_PACKAGE_CORRUPT";

        /// <summary>清单格式版本高于或低于当前读取器支持范围。</summary>
        public const string UnsupportedVersion = "PROJECT_PACKAGE_UNSUPPORTED_VERSION";

        /// <summary>工程正文的 schemaVersion 不受支持。</summary>
        public const string UnsupportedProject = "PROJECT_PACKAGE_UNSUPPORTED_PROJECT";

        /// <summary>清单结构、必填字段、角色前缀或版本号不一致。</summary>
        public const string InvalidManifest = "PROJECT_PACKAGE_INVALID_MANIFEST";

        /// <summary>相对路径非法、越界或角色不匹配。</summary>
        public const string PathInvalid = "PROJECT_PACKAGE_PATH_INVALID";

        /// <summary>包内或清单内出现重复条目名（含仅大小写不同）。</summary>
        public const string DuplicateEntry = "PROJECT_PACKAGE_DUPLICATE_ENTRY";

        /// <summary>ZIP 内出现未列入清单的多余文件。</summary>
        public const string UnexpectedEntry = "PROJECT_PACKAGE_UNEXPECTED_ENTRY";

        /// <summary>工程引用的资源缺失、清单声明资源不在包内或源资源文件不存在。</summary>
        public const string MissingResource = "PROJECT_PACKAGE_MISSING_RESOURCE";

        /// <summary>条目大小或 SHA-256 与清单不一致。</summary>
        public const string HashMismatch = "PROJECT_PACKAGE_HASH_MISMATCH";

        /// <summary>工程包文件体积超过上限。</summary>
        public const string TooLarge = "PROJECT_PACKAGE_TOO_LARGE";

        /// <summary>ZIP 条目数量超过上限。</summary>
        public const string TooManyEntries = "PROJECT_PACKAGE_TOO_MANY_ENTRIES";

        /// <summary>单个条目解压后体积超过上限。</summary>
        public const string EntryTooLarge = "PROJECT_PACKAGE_ENTRY_TOO_LARGE";

        /// <summary>累计解压量超过上限（防压缩炸弹）。</summary>
        public const string UncompressedTooLarge = "PROJECT_PACKAGE_UNCOMPRESSED_TOO_LARGE";

        /// <summary>扩展层校验或资源收集失败。</summary>
        public const string ExtensionInvalid = "PROJECT_PACKAGE_EXTENSION_INVALID";
    }

    /// <summary>
    /// 工程包读写与校验失败时抛出，携带稳定错误码供上层显式处理。
    /// 注意：.NET Framework 4.8 的 InvalidDataException 为密封类，故本异常直接继承 Exception，
    /// 上层须按 <see cref="ProjectPackageException"/> 或错误码显式识别，不能以 InvalidDataException 捕获。
    /// </summary>
    public sealed class ProjectPackageException : Exception
    {
        /// <summary>以错误码与诊断文本初始化异常。</summary>
        public ProjectPackageException(string errorCode, string message)
            : base(string.IsNullOrWhiteSpace(errorCode) ? message : errorCode + ": " + message)
        {
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "PROJECT_PACKAGE_ERROR" : errorCode;
            DetailMessage = message ?? string.Empty;
        }

        /// <summary>以错误码、诊断文本与内部异常初始化异常。</summary>
        public ProjectPackageException(string errorCode, string message, Exception innerException)
            : base(string.IsNullOrWhiteSpace(errorCode) ? message : errorCode + ": " + message, innerException)
        {
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "PROJECT_PACKAGE_ERROR" : errorCode;
            DetailMessage = message ?? string.Empty;
        }

        /// <summary>稳定错误码（见 <see cref="ProjectPackageErrorCodes"/>）。</summary>
        public string ErrorCode { get; }

        /// <summary>不含错误码前缀的原始诊断文本。</summary>
        public string DetailMessage { get; }
    }

    /// <summary>工程包文件 IO 错误识别辅助，供宿主（含隔离检测子进程）统一映射锁定错误码。</summary>
    public static class ProjectPackageFileErrors
    {
        /// <summary>判断 IO 异常是否为文件被其他进程独占锁定（共享冲突/锁冲突）。</summary>
        public static bool IsLocked(IOException exception)
        {
            return ProjectPackagePath.IsLocked(exception);
        }
    }

    /// <summary>
    /// 工程包读写与会话解压选项：所有体积上限均可在测试或宿主中收紧；
    /// 资源根默认使用系统临时目录下独立子目录，由会话或读取结果负责释放。
    /// </summary>
    public sealed class VyPackageOptions
    {
        /// <summary>默认最大工程包文件体积（256 MiB）。</summary>
        public const long DefaultMaxPackageBytes = 256L * 1024 * 1024;

        /// <summary>默认单条目最大解压体积（128 MiB）。</summary>
        public const long DefaultMaxEntryUncompressedBytes = 128L * 1024 * 1024;

        /// <summary>默认累计最大解压体积（512 MiB）。</summary>
        public const long DefaultMaxTotalUncompressedBytes = 512L * 1024 * 1024;

        /// <summary>默认最大清单体积（1 MiB）。</summary>
        public const long DefaultMaxManifestBytes = 1024L * 1024;

        /// <summary>默认最大 ZIP 条目数。</summary>
        public const int DefaultMaxEntries = 4096;

        /// <summary>最大工程包文件体积（字节）。</summary>
        public long MaxPackageBytes { get; set; } = DefaultMaxPackageBytes;

        /// <summary>单个条目最大解压体积（字节）。</summary>
        public long MaxEntryUncompressedBytes { get; set; } = DefaultMaxEntryUncompressedBytes;

        /// <summary>单次打开/打包累计最大解压体积（字节）。</summary>
        public long MaxTotalUncompressedBytes { get; set; } = DefaultMaxTotalUncompressedBytes;

        /// <summary>版本清单最大体积（字节）。</summary>
        public long MaxManifestBytes { get; set; } = DefaultMaxManifestBytes;

        /// <summary>ZIP 条目数量上限。</summary>
        public int MaxEntries { get; set; } = DefaultMaxEntries;

        /// <summary>解压资源根的上级目录；为空时使用系统临时目录下的 Veyora/packages。</summary>
        public string WorkRootDirectory { get; set; }

        internal string ResolveWorkRootDirectory()
        {
            if (!string.IsNullOrWhiteSpace(WorkRootDirectory))
            {
                return Path.GetFullPath(WorkRootDirectory);
            }

            return Path.Combine(Path.GetTempPath(), "Veyora", "packages");
        }

        internal void Validate()
        {
            if (MaxPackageBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxPackageBytes), "工程包体积上限必须大于 0。");
            }

            if (MaxEntryUncompressedBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxEntryUncompressedBytes), "单条目解压上限必须大于 0。");
            }

            if (MaxTotalUncompressedBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxTotalUncompressedBytes), "累计解压上限必须大于 0。");
            }

            if (MaxManifestBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxManifestBytes), "清单体积上限必须大于 0。");
            }

            if (MaxEntries <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxEntries), "条目数量上限必须大于 0。");
            }
        }
    }

    /// <summary>
    /// 工程包扩展点：领域层可据此在打包前后校验专用字段并补充随包资源，
    /// 平台本体不感知任何具体领域类型。
    /// </summary>
    public interface IProjectPackageExtension
    {
        /// <summary>扩展唯一标识。</summary>
        string ExtensionId { get; }

        /// <summary>打包与打开后校验文档；失败应抛出 <see cref="ProjectPackageException"/> 或 <see cref="InvalidDataException"/>。</summary>
        void ValidateDocument<TStation>(ProjectDocument<TStation> document);

        /// <summary>收集工程文档引用的额外资源（路径必须为 models/ 或 calibrations/ 下的安全相对路径）。</summary>
        void CollectResources<TStation>(ProjectDocument<TStation> document, ProjectPackageResourceCollector collector);
    }

    /// <summary>工程文档来源：区分 .VY 工程包（严格包规则）与旧 .rvproj.json（保留既有兼容行为）。</summary>
    public enum ProjectPackageDocumentSource
    {
        /// <summary>旧 .rvproj.json 工程：保留旧版允许的清单路径（含绝对路径与项目目录相对路径）。</summary>
        LegacyJson,

        /// <summary>.VY 单文件工程包：配方清单等运行输入引用必须为包内安全相对路径。</summary>
        Package
    }

    /// <summary>
    /// 可按文档来源区分校验规则的工程包扩展：.VY 工程包读写使用严格包规则，
    /// 打开旧 .rvproj.json 时保留既有兼容行为；未实现此接口的扩展统一按严格包规则校验。
    /// </summary>
    public interface IProjectPackageSourceAwareExtension
    {
        /// <summary>按文档来源校验工程文档。</summary>
        void ValidateDocument<TStation>(ProjectDocument<TStation> document, ProjectPackageDocumentSource source);
    }

    /// <summary>
    /// 工程包扩展校验统一分派：按文档来源选择严格包规则或旧工程兼容规则，
    /// 并把扩展抛出的异常统一包装为工程包扩展错误码。
    /// </summary>
    internal static class ProjectPackageExtensionValidator
    {
        internal static void Validate<TStation>(
            IEnumerable<IProjectPackageExtension> extensions,
            ProjectDocument<TStation> document,
            ProjectPackageDocumentSource source)
        {
            if (extensions == null)
            {
                return;
            }

            foreach (IProjectPackageExtension extension in extensions)
            {
                if (extension == null)
                {
                    continue;
                }

                try
                {
                    IProjectPackageSourceAwareExtension sourceAware = extension as IProjectPackageSourceAwareExtension;
                    if (sourceAware != null)
                    {
                        sourceAware.ValidateDocument(document, source);
                    }
                    else
                    {
                        extension.ValidateDocument(document);
                    }
                }
                catch (ProjectPackageException)
                {
                    throw;
                }
                catch (InvalidDataException ex)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.ExtensionInvalid,
                        "扩展 " + extension.ExtensionId + " 校验工程失败：" + ex.Message, ex);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.ExtensionInvalid,
                        "扩展 " + extension.ExtensionId + " 校验工程异常：" + ex.Message, ex);
                }
            }
        }
    }

    /// <summary>随包资源引用：规范化相对路径与角色。</summary>
    public sealed class ProjectPackageResourceReference
    {
        internal ProjectPackageResourceReference(string path, string role)
        {
            Path = path;
            Role = role;
        }

        /// <summary>相对资源根的路径（正斜杠）。</summary>
        public string Path { get; }

        /// <summary>资源角色（model 或 calibration）。</summary>
        public string Role { get; }
    }

    /// <summary>资源收集器：只接受 models/ 与 calibrations/ 下的安全相对路径，重复引用去重。</summary>
    public sealed class ProjectPackageResourceCollector
    {
        private readonly List<ProjectPackageResourceReference> _references = new List<ProjectPackageResourceReference>();

        /// <summary>已登记的引用（按加入顺序）。</summary>
        public IReadOnlyList<ProjectPackageResourceReference> References
        {
            get { return new ReadOnlyCollection<ProjectPackageResourceReference>(_references); }
        }

        /// <summary>登记一个模型/模板资源（必须位于 models/ 下）。</summary>
        public void AddModel(string relativePath)
        {
            Add(relativePath, ProjectPackageFormat.RoleModel);
        }

        /// <summary>登记一个标定资源（必须位于 calibrations/ 下）。</summary>
        public void AddCalibration(string relativePath)
        {
            Add(relativePath, ProjectPackageFormat.RoleCalibration);
        }

        private void Add(string relativePath, string role)
        {
            string error;
            if (!ProjectPackagePath.TryValidateRelativePath(relativePath, out error))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid, error);
            }

            if (!ProjectPackagePath.IsPathAllowedForRole(relativePath, role))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid,
                    "资源路径必须位于 " + (role == ProjectPackageFormat.RoleModel ? "models/" : "calibrations/") + " 目录：" + relativePath);
            }

            for (int i = 0; i < _references.Count; i++)
            {
                if (string.Equals(_references[i].Path, relativePath, StringComparison.Ordinal) && string.Equals(_references[i].Role, role, StringComparison.Ordinal))
                {
                    return;
                }
            }

            _references.Add(new ProjectPackageResourceReference(relativePath, role));
        }
    }

    /// <summary>
    /// 工程文档资源引用扫描：从节点 ModelPath、标定配置的 resource/resources 相对路径与扩展层
    /// 收集随包资源；只按引用收集，绝不遍历目录扫描无关文件。
    /// </summary>
    internal static class ProjectPackageResourceScanner
    {
        internal static List<ProjectPackageResourceReference> Collect<TStation>(
            ProjectDocument<TStation> document,
            IEnumerable<IProjectPackageExtension> extensions)
        {
            var collector = new ProjectPackageResourceCollector();
            if (document != null)
            {
                if (document.Flows != null)
                {
                    foreach (ProjectFlow<TStation> flow in document.Flows)
                    {
                        if (flow == null)
                        {
                            continue;
                        }

                        CollectNodes(flow.Nodes, collector);
                    }
                }

                CollectCalibrations(document.Calibrations, collector);
            }

            if (extensions != null)
            {
                foreach (IProjectPackageExtension extension in extensions)
                {
                    if (extension != null)
                    {
                        extension.CollectResources(document, collector);
                    }
                }
            }

            return Normalize(collector.References);
        }

        private static void CollectNodes(IEnumerable<ProjectNode> nodes, ProjectPackageResourceCollector collector)
        {
            if (nodes == null)
            {
                return;
            }

            foreach (ProjectNode node in nodes)
            {
                if (node == null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(node.ModelPath))
                {
                    collector.AddModel(node.ModelPath);
                }

                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    CollectNodes(condition.Then, collector);
                    CollectNodes(condition.Else, collector);
                    continue;
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null)
                {
                    CollectNodes(loop.Body, collector);
                }
            }
        }

        private static void CollectCalibrations(IEnumerable<ProjectCalibrationConfig> calibrations, ProjectPackageResourceCollector collector)
        {
            if (calibrations == null)
            {
                return;
            }

            foreach (ProjectCalibrationConfig calibration in calibrations)
            {
                JObject data = calibration?.Data;
                if (data == null)
                {
                    continue;
                }

                JToken single = data["resource"];
                if (single != null && single.Type != JTokenType.Null)
                {
                    if (single.Type != JTokenType.String)
                    {
                        throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid,
                            "标定 " + calibration.Id + " 的 resource 必须为相对路径字符串。");
                    }

                    collector.AddCalibration(single.Value<string>());
                }

                JToken multiple = data["resources"];
                if (multiple != null && multiple.Type != JTokenType.Null)
                {
                    JArray array = multiple as JArray;
                    if (array == null)
                    {
                        throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid,
                            "标定 " + calibration.Id + " 的 resources 必须为相对路径数组。");
                    }

                    foreach (JToken item in array)
                    {
                        if (item == null || item.Type != JTokenType.String)
                        {
                            throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid,
                                "标定 " + calibration.Id + " 的 resources 只能包含相对路径字符串。");
                        }

                        collector.AddCalibration(item.Value<string>());
                    }
                }
            }
        }

        private static List<ProjectPackageResourceReference> Normalize(IReadOnlyList<ProjectPackageResourceReference> references)
        {
            var byPath = new Dictionary<string, ProjectPackageResourceReference>(StringComparer.OrdinalIgnoreCase);
            foreach (ProjectPackageResourceReference reference in references)
            {
                ProjectPackageResourceReference existing;
                if (byPath.TryGetValue(reference.Path, out existing))
                {
                    if (string.Equals(existing.Path, reference.Path, StringComparison.Ordinal)
                        && string.Equals(existing.Role, reference.Role, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    throw new ProjectPackageException(ProjectPackageErrorCodes.DuplicateEntry,
                        "资源路径重名（含仅大小写不同或角色冲突）：" + existing.Path + " 与 " + reference.Path);
                }

                byPath.Add(reference.Path, reference);
            }

            return byPath.Values.OrderBy(item => item.Path, StringComparer.Ordinal).ToList();
        }
    }
}
