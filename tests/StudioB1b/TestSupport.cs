using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Platform.Projects;
using Veyora.Studio.Wpf.Managers;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// StudioB1b 测试环境：全部临时文件、截图等过程产物限定在独立的 E 盘运行根下，
    /// 运行根按“工作根 / 分支+工作树标识 / 运行 ID”隔离，避免并行任务与同名输出互相覆盖；
    /// 禁止向 C 盘或只读老仓输出过程文件。运行根优先取脚本导出的 VEYORA_STUDIO_TEST_RUN_ROOT，
    /// 直接运行 dotnet test 时回退为工作根下 direct\&lt;时间-PID-随机&gt; 的进程级唯一目录。
    /// </summary>
    internal static class StudioTestEnv
    {
        public const string DefaultWorkRoot = @"E:\jst\6418-bot-work\studio-test-runs";
        public const string DefaultGoldenDemoLegacy = @"E:\jst\6418-bot-work\golden-baseline\migrated-rvproj\6418-demo.rvproj.json";
        public const string RunRootEnvironmentVariable = "VEYORA_STUDIO_TEST_RUN_ROOT";
        public const string WorkRootEnvironmentVariable = "VEYORA_STUDIO_TEST_WORK_ROOT";
        public const string GoldenDemoLegacyEnvironmentVariable = "VEYORA_STUDIO_GOLDEN_DEMO_LEGACY";

        private static readonly Lazy<string> RunRootLazy = new Lazy<string>(ResolveRunRoot);

        /// <summary>本次测试运行的独立根目录（E 盘绝对路径；优先取 VEYORA_STUDIO_TEST_RUN_ROOT）。</summary>
        public static string RunRoot
        {
            get { return RunRootLazy.Value; }
        }

        /// <summary>本次运行的临时测试目录根（位于 RunRoot\tmp\tests，不与其他树/运行共享）。</summary>
        public static string TestTempRoot
        {
            get { return Path.Combine(RunRoot, "tmp", "tests"); }
        }

        /// <summary>本次运行的截图目录（位于 RunRoot\shots，同名截图不会覆盖其他树/运行）。</summary>
        public static string ShotsDirectory
        {
            get { return Path.Combine(RunRoot, "shots"); }
        }

        /// <summary>只读黄金基线旧工程：默认取共享只读基线，可用 VEYORA_STUDIO_GOLDEN_DEMO_LEGACY 覆盖（仅读取，不写入）。</summary>
        public static string GoldenDemoLegacy
        {
            get
            {
                string overridePath = Environment.GetEnvironmentVariable(GoldenDemoLegacyEnvironmentVariable);
                if (string.IsNullOrWhiteSpace(overridePath))
                {
                    return NormalizeSafeEDrivePath(DefaultGoldenDemoLegacy, "DefaultGoldenDemoLegacy", true);
                }

                return NormalizeSafeEDrivePath(overridePath, GoldenDemoLegacyEnvironmentVariable, true);
            }
        }

        public static string CreateTempDirectory(string prefix)
        {
            string root = TestTempRoot;
            Directory.CreateDirectory(root);
            string safePrefix = SanitizeSegment(prefix, "temp");
            string path = Path.Combine(root, safePrefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 10));
            if (!IsStrictlyUnder(path, TestTempRoot))
            {
                throw new InvalidOperationException("StudioB1b 临时目录越出本次运行根：" + path);
            }

            Directory.CreateDirectory(path);
            return path;
        }

        public static void DeleteDirectoryQuietly(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                System.Diagnostics.Trace.TraceWarning("清理 StudioB1b 临时目录失败（路径非法：" + path + "）：" + ex.Message);
                return;
            }

            // 越界保护：只允许清理本次运行根 tmp\tests 下自建的临时目录，禁止触碰其他树、共享目录及运行根之外的任何路径。
            if (!IsStrictlyUnder(full, TestTempRoot))
            {
                System.Diagnostics.Trace.TraceWarning("拒绝清理本次 StudioB1b 运行根之外的目录：" + full);
                return;
            }

            try
            {
                if (Directory.Exists(full))
                {
                    Directory.Delete(full, true);
                }
            }
            catch (IOException ex)
            {
                // 进程句柄尚未释放时清理失败不掩盖测试断言结果，但记录诊断便于排查。
                System.Diagnostics.Trace.TraceWarning("清理 StudioB1b 临时目录失败（" + full + "）：" + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                System.Diagnostics.Trace.TraceWarning("清理 StudioB1b 临时目录无权限（" + full + "）：" + ex.Message);
            }
        }

        public static VyPackageOptions NewOptions(string workDirectory)
        {
            return new VyPackageOptions { WorkRootDirectory = Path.Combine(workDirectory, "vy-work") };
        }

        public static string Sha256File(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(stream));
            }
        }

        private static string ResolveRunRoot()
        {
            string configuredRunRoot = Environment.GetEnvironmentVariable(RunRootEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(configuredRunRoot))
            {
                return NormalizeSafeEDrivePath(configuredRunRoot, RunRootEnvironmentVariable, false);
            }

            string workRoot = Environment.GetEnvironmentVariable(WorkRootEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(workRoot))
            {
                workRoot = DefaultWorkRoot;
            }

            workRoot = NormalizeSafeEDrivePath(workRoot, WorkRootEnvironmentVariable, false);
            // 未经统一脚本直接 dotnet test 时，用进程级唯一目录隔离，避免多进程同名输出互相覆盖。
            string token = DateTime.Now.ToString("yyyyMMdd-HHmmss")
                + "-" + System.Diagnostics.Process.GetCurrentProcess().Id
                + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            return Path.Combine(workRoot, "direct", token);
        }

        private static string NormalizeSafeEDrivePath(string path, string sourceName, bool allowOldRepo)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidOperationException(sourceName + " 不能为空路径。");
            }

            string trimmed = path.Trim();
            bool isEDriveRooted = trimmed.Length >= 3
                && char.ToUpperInvariant(trimmed[0]) == 'E'
                && trimmed[1] == ':'
                && (trimmed[2] == '\\' || trimmed[2] == '/');
            if (!isEDriveRooted)
            {
                throw new InvalidOperationException(sourceName + " 必须是以 E:\\ 开头的 E 盘绝对路径（禁止 C 盘/其他盘、相对路径与 UNC）：" + path);
            }

            string full;
            try
            {
                full = Path.GetFullPath(trimmed);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new InvalidOperationException(sourceName + " 不是合法路径：" + path, ex);
            }

            if (full.Length < 3 || char.ToUpperInvariant(full[0]) != 'E' || full[1] != ':' || full[2] != '\\')
            {
                throw new InvalidOperationException(sourceName + " 规范化后不在 E 盘：" + full);
            }

            string body = full.Substring(2);
            foreach (char c in body)
            {
                bool illegal = c < 32 || c == ':' || c == '<' || c == '>' || c == '"' || c == '|' || c == '?' || c == '*';
                if (illegal)
                {
                    throw new InvalidOperationException(sourceName + " 含非法路径字符：" + full);
                }
            }

            if (!allowOldRepo && IsSameOrUnder(full, @"E:\jst\6418"))
            {
                throw new InvalidOperationException(sourceName + " 不得指向只读老仓 E:\\jst\\6418：" + full);
            }

            return TrimTrailingSeparators(full);
        }

        private static string SanitizeSegment(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }

            StringBuilder builder = new StringBuilder(value.Length);
            foreach (char c in value.Trim())
            {
                bool allowed = (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c == '-'
                    || c == '_';
                builder.Append(allowed ? c : '_');
            }

            string result = builder.ToString().Trim('_', '-');
            if (result.Length == 0)
            {
                return fallback;
            }

            return result.Length > 32 ? result.Substring(0, 32) : result;
        }

        private static bool IsStrictlyUnder(string candidate, string root)
        {
            string candidateFull = TrimTrailingSeparators(Path.GetFullPath(candidate));
            string rootFull = TrimTrailingSeparators(Path.GetFullPath(root));
            if (string.Equals(candidateFull, rootFull, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return candidateFull.StartsWith(rootFull + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSameOrUnder(string candidate, string root)
        {
            string candidateFull = TrimTrailingSeparators(Path.GetFullPath(candidate));
            string rootFull = TrimTrailingSeparators(Path.GetFullPath(root));
            if (string.Equals(candidateFull, rootFull, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return candidateFull.StartsWith(rootFull + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static string TrimTrailingSeparators(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            string trimmed = path.TrimEnd('\\', '/');
            // 根目录（如 E:\）去尾分隔符后会变成 "E:"，需还原，避免前缀比较误判。
            if (trimmed.Length == 2 && trimmed[1] == ':')
            {
                return trimmed + "\\";
            }

            return trimmed;
        }
    }

    /// <summary>脚本化对话框替身：按队列给出用户选择/文件路径并记录全部请求，验证取消与失败路径。</summary>
    internal sealed class FakeDialogService : IStudioDialogService
    {
        public Queue<StudioSaveChangesChoice> SaveChoices { get; } = new Queue<StudioSaveChangesChoice>();

        public Queue<string> OpenPaths { get; } = new Queue<string>();

        public Queue<string> ImportPaths { get; } = new Queue<string>();

        public Queue<string> SaveAsPaths { get; } = new Queue<string>();

        public Queue<string> ImageFilePaths { get; } = new Queue<string>();

        public Queue<string> FolderPaths { get; } = new Queue<string>();

        public List<string> ImageFileDialogRequests { get; } = new List<string>();

        public List<string> FolderDialogRequests { get; } = new List<string>();

        public List<string> SaveChangesRequests { get; } = new List<string>();

        public List<string> SaveAsRequests { get; } = new List<string>();

        public List<string> ErrorTitles { get; } = new List<string>();

        public List<string> ErrorMessages { get; } = new List<string>();

        public Queue<string> RenameAnswers { get; } = new Queue<string>();

        public List<string> RenameRequests { get; } = new List<string>();

        public Queue<bool> LinkOrderConfirmChoices { get; } = new Queue<bool>();

        public List<string> LinkOrderConfirmMessages { get; } = new List<string>();

        public Queue<bool> DeleteImpactConfirmChoices { get; } = new Queue<bool>();

        public List<string> DeleteImpactConfirmMessages { get; } = new List<string>();

        public Queue<string> FlowRenameAnswers { get; } = new Queue<string>();

        public List<string> FlowRenameRequests { get; } = new List<string>();

        public Queue<bool> FlowDeleteConfirmChoices { get; } = new Queue<bool>();

        public List<string> FlowDeleteConfirmRequests { get; } = new List<string>();

        public Queue<bool> DiscardEditorDraftChoices { get; } = new Queue<bool>();

        public List<string> DiscardEditorDraftRequests { get; } = new List<string>();

        public List<CameraManagerRequest> CameraManagerRequests { get; } = new List<CameraManagerRequest>();

        public Queue<IReadOnlyList<ProjectCameraConfig>> CameraManagerResults { get; } = new Queue<IReadOnlyList<ProjectCameraConfig>>();

        public Func<CameraManagerRequest, IReadOnlyList<ProjectCameraConfig>> CameraManagerHandler { get; set; }

        public List<CommsManagerRequest> CommsManagerRequests { get; } = new List<CommsManagerRequest>();

        public Queue<JObject> CommsManagerResults { get; } = new Queue<JObject>();

        public Func<CommsManagerRequest, JObject> CommsManagerHandler { get; set; }

        public List<VariableManagerRequest> VariableManagerRequests { get; } = new List<VariableManagerRequest>();

        public Queue<VariableTableSnapshot> VariableManagerResults { get; } = new Queue<VariableTableSnapshot>();

        public Func<VariableManagerRequest, VariableTableSnapshot> VariableManagerHandler { get; set; }

        public int OpenDialogRequests { get; private set; }

        public int ImportDialogRequests { get; private set; }

        public StudioSaveChangesChoice ConfirmSaveChanges(string projectDisplayName)
        {
            SaveChangesRequests.Add(projectDisplayName ?? string.Empty);
            return SaveChoices.Count > 0 ? SaveChoices.Dequeue() : StudioSaveChangesChoice.Cancel;
        }

        public string ShowOpenProjectDialog(string initialDirectory, string defaultExtension)
        {
            OpenDialogRequests++;
            return OpenPaths.Count > 0 ? OpenPaths.Dequeue() : null;
        }

        public string ShowImportLegacyDialog(string initialDirectory)
        {
            ImportDialogRequests++;
            return ImportPaths.Count > 0 ? ImportPaths.Dequeue() : null;
        }

        public string ShowSaveAsDialog(string suggestedFileName, string initialDirectory, string defaultExtension)
        {
            SaveAsRequests.Add(suggestedFileName ?? string.Empty);
            return SaveAsPaths.Count > 0 ? SaveAsPaths.Dequeue() : null;
        }

        public void ShowError(string title, string message)
        {
            ErrorTitles.Add(title ?? string.Empty);
            ErrorMessages.Add(message ?? string.Empty);
        }

        public string PromptNodeRename(string currentName)
        {
            RenameRequests.Add(currentName ?? string.Empty);
            return RenameAnswers.Count > 0 ? RenameAnswers.Dequeue() : null;
        }

        public bool ConfirmLinkOrderChange(string message)
        {
            LinkOrderConfirmMessages.Add(message ?? string.Empty);
            return LinkOrderConfirmChoices.Count > 0 && LinkOrderConfirmChoices.Dequeue();
        }

        public bool ConfirmNodeDeleteImpact(string message)
        {
            DeleteImpactConfirmMessages.Add(message ?? string.Empty);
            return DeleteImpactConfirmChoices.Count > 0 && DeleteImpactConfirmChoices.Dequeue();
        }

        public string PromptFlowRename(string currentName)
        {
            FlowRenameRequests.Add(currentName ?? string.Empty);
            return FlowRenameAnswers.Count > 0 ? FlowRenameAnswers.Dequeue() : null;
        }

        public bool ConfirmFlowDelete(string flowName, int nodeCount)
        {
            FlowDeleteConfirmRequests.Add((flowName ?? string.Empty) + ":" + nodeCount);
            return FlowDeleteConfirmChoices.Count > 0 && FlowDeleteConfirmChoices.Dequeue();
        }

        public bool ConfirmDiscardEditorDraft(string nodeDisplayName)
        {
            DiscardEditorDraftRequests.Add(nodeDisplayName ?? string.Empty);
            // 队列为空时按默认安全项处理：继续编辑并保留草稿（返回 false）。
            return DiscardEditorDraftChoices.Count > 0 && DiscardEditorDraftChoices.Dequeue();
        }

        public string ShowOpenImageFileDialog(string initialDirectory)
        {
            ImageFileDialogRequests.Add(initialDirectory ?? string.Empty);
            return ImageFilePaths.Count > 0 ? ImageFilePaths.Dequeue() : null;
        }

        public string ShowSelectFolderDialog(string initialDirectory)
        {
            FolderDialogRequests.Add(initialDirectory ?? string.Empty);
            return FolderPaths.Count > 0 ? FolderPaths.Dequeue() : null;
        }

        public bool ShowCameraManager(CameraManagerRequest request, out IReadOnlyList<ProjectCameraConfig> updatedCameras)
        {
            CameraManagerRequests.Add(request);
            if (CameraManagerHandler != null)
            {
                updatedCameras = CameraManagerHandler(request);
                return updatedCameras != null;
            }

            if (CameraManagerResults.Count > 0)
            {
                updatedCameras = CameraManagerResults.Dequeue();
                return updatedCameras != null;
            }

            updatedCameras = null;
            return false;
        }

        public bool ShowCommsManager(CommsManagerRequest request, out JObject updatedCommsExtension)
        {
            CommsManagerRequests.Add(request);
            if (CommsManagerHandler != null)
            {
                updatedCommsExtension = CommsManagerHandler(request);
                return updatedCommsExtension != null;
            }

            if (CommsManagerResults.Count > 0)
            {
                updatedCommsExtension = CommsManagerResults.Dequeue();
                return updatedCommsExtension != null;
            }

            updatedCommsExtension = null;
            return false;
        }

        public bool ShowVariableManager(VariableManagerRequest request, out VariableTableSnapshot updatedVariables)
        {
            VariableManagerRequests.Add(request);
            if (VariableManagerHandler != null)
            {
                updatedVariables = VariableManagerHandler(request);
                return updatedVariables != null;
            }

            if (VariableManagerResults.Count > 0)
            {
                updatedVariables = VariableManagerResults.Dequeue();
                return updatedVariables != null;
            }

            updatedVariables = null;
            return false;
        }
    }

    /// <summary>真实工程夹具：v1/v2 旧工程 JSON 与含未安装扩展数据的受保护工程。</summary>
    internal static class FixtureDocuments
    {
        public static ProjectDocument<JObject> BuildGenericV2(string flowName = "定位流程")
        {
            var document = new ProjectDocument<JObject>
            {
                Metadata = new ProjectMetadata { Name = "通用测试工程" }
            };
            var flow = new ProjectFlow<JObject> { Name = flowName };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypes.Camera,
                Name = "图像采集0",
                Parameters = new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = "images/01.png",
                    ["mForRead"] = true
                }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypes.Matching,
                Name = "模板匹配0",
                Parameters = new JObject
                {
                    ["mMinScore"] = 0.5,
                    ["mNumMatch"] = 1,
                    ["mAngleStart"] = -45
                }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypes.PositionCorrection,
                Name = "位置修正0",
                Parameters = new JObject
                {
                    ["mUsePosition"] = true
                }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypes.MeasureCircle,
                Name = "测圆0",
                Parameters = new JObject
                {
                    ["mEdgeThreshold"] = 15,
                    ["mEdgeType"] = "最强"
                }
            });
            document.Flows.Add(flow);
            return document;
        }

        public static string WriteV2File(string directory, string fileName, ProjectDocument<JObject> document)
        {
            string path = Path.Combine(directory, fileName);
            ProjectJson.WriteFile(path, document);
            return path;
        }

        public static string WriteV1GenericFile(string directory, string fileName)
        {
            const string json = "{\n"
                + "  \"schemaVersion\": 1,\n"
                + "  \"Flows\": [\n"
                + "    {\n"
                + "      \"Name\": \"旧流程\",\n"
                + "      \"Variables\": { \"Numbers\": {}, \"Integers\": {}, \"Flags\": {}, \"Text\": {} },\n"
                + "      \"Nodes\": [\n"
                + "        { \"Kind\": \"Camera\", \"Name\": \"图像采集0\", \"IsEnabled\": true, \"Parameters\": { \"mImageSource\": \"指定图像\" } },\n"
                + "        { \"Kind\": \"Matching\", \"Name\": \"模板匹配0\", \"IsEnabled\": true, \"Parameters\": { \"mImages\": \"图像采集0:Image\" } }\n"
                + "      ]\n"
                + "    }\n"
                + "  ]\n"
                + "}";
            string path = Path.Combine(directory, fileName);
            File.WriteAllText(path, json, new System.Text.UTF8Encoding(false));
            return path;
        }

        /// <summary>模拟未安装 6418 扩展时无法无损迁移的旧工程：未识别工具 ScrewResult + 非空工站数据。</summary>
        public static ProjectDocument<JObject> BuildDomainLegacyV2()
        {
            var document = new ProjectDocument<JObject>
            {
                Metadata = new ProjectMetadata { Name = "含6418数据工程" }
            };
            var flow = new ProjectFlow<JObject>
            {
                Name = "定位流程",
                Station = new JObject
                {
                    ["head"] = "图像采集0",
                    ["product"] = "测试产品"
                }
            };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypes.Camera,
                Name = "图像采集0",
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = "ScrewResult",
                Name = "锁付判定0",
                Parameters = new JObject
                {
                    ["datum"] = "图像采集0:Image",
                    ["note"] = "保留原始引用文本"
                }
            });
            document.Flows.Add(flow);
            return document;
        }

        public static string WriteDomainLegacyV2File(string directory, string fileName)
        {
            return WriteV2File(directory, fileName, BuildDomainLegacyV2());
        }

        /// <summary>在独立种子目录生成一个干净（已落盘未改动）的 .VY 工程，供切换/新建/关闭场景复用。</summary>
        public static string CreateCleanVyFile(string workDirectory, string fileName, string flowName)
        {
            string seedDirectory = Path.Combine(workDirectory, "seed-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(seedDirectory);
            using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(seedDirectory)))
            {
                string legacyPath = WriteV2File(seedDirectory, fileName + ".rvproj.json", BuildGenericV2(flowName));
                StudioProjectSessionData imported = gateway.ImportLegacyJson(legacyPath);
                string vyPath = Path.Combine(workDirectory, fileName);
                gateway.Save(imported, vyPath);
                return vyPath;
            }
        }
    }

    internal static class ToolTypes
    {
        public const string Camera = "Camera";
        public const string Matching = "Matching";
        public const string PositionCorrection = "PositionCorrection";
        public const string MeasureCircle = "MeasureCircle";
    }
}
