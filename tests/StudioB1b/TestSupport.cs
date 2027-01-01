using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Platform.Projects;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>StudioB1b 测试环境：全部临时文件限定在 E 盘过程目录，禁止向 C 盘输出过程文件。</summary>
    internal static class StudioTestEnv
    {
        public const string TestTempRoot = @"E:\jst\6418-bot-work\B-1b\studio-fix\tmp\tests";
        public const string ShotsDirectory = @"E:\jst\6418-bot-work\B-1b\studio-fix\shots";
        public const string GoldenDemoLegacy = @"E:\jst\6418-bot-work\golden-baseline\migrated-rvproj\6418-demo.rvproj.json";

        public static string CreateTempDirectory(string prefix)
        {
            Directory.CreateDirectory(TestTempRoot);
            string path = Path.Combine(TestTempRoot, prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 10));
            Directory.CreateDirectory(path);
            return path;
        }

        public static void DeleteDirectoryQuietly(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch (IOException ex)
            {
                // 进程句柄尚未释放时清理失败不掩盖测试断言结果，但记录诊断便于排查。
                System.Diagnostics.Trace.TraceWarning("清理 StudioB1b 临时目录失败（" + path + "）：" + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                System.Diagnostics.Trace.TraceWarning("清理 StudioB1b 临时目录无权限（" + path + "）：" + ex.Message);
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
    }

    /// <summary>脚本化对话框替身：按队列给出用户选择/文件路径并记录全部请求，验证取消与失败路径。</summary>
    internal sealed class FakeDialogService : IStudioDialogService
    {
        public Queue<StudioSaveChangesChoice> SaveChoices { get; } = new Queue<StudioSaveChangesChoice>();

        public Queue<string> OpenPaths { get; } = new Queue<string>();

        public Queue<string> ImportPaths { get; } = new Queue<string>();

        public Queue<string> SaveAsPaths { get; } = new Queue<string>();

        public List<string> SaveChangesRequests { get; } = new List<string>();

        public List<string> SaveAsRequests { get; } = new List<string>();

        public List<string> ErrorTitles { get; } = new List<string>();

        public List<string> ErrorMessages { get; } = new List<string>();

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
