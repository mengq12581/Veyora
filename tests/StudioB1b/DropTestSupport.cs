using System;
using System.Collections.Generic;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Studio.B1b.Tests;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.B1c.DropTests
{
    /// <summary>B-1c 工具卡拖入纯逻辑测试环境：临时目录复用 StudioTestEnv 的 E 盘本次运行根，禁止写入 C 盘或固定轮次目录。</summary>
    internal static class DropTestEnv
    {
        /// <summary>本次 Studio 测试运行的临时目录根（复用 StudioTestEnv 统一隔离根，位于当前运行根 tmp\tests 下）。</summary>
        public static string TempRoot
        {
            get { return StudioTestEnv.TestTempRoot; }
        }

        public static string CreateTempDirectory(string prefix)
        {
            // 复用 StudioTestEnv 统一创建：前缀白名单化并校验结果严格位于本次运行根 tmp\tests 之下。
            string safePrefix = string.IsNullOrWhiteSpace(prefix) ? "drop" : prefix.Trim();
            return StudioTestEnv.CreateTempDirectory(safePrefix);
        }

        public static void DeleteDirectoryQuietly(string path)
        {
            // 复用 StudioTestEnv 统一清理：仅允许删除本次运行根 tmp\tests 之下的自建目录，越界只告警不删除。
            StudioTestEnv.DeleteDirectoryQuietly(path);
        }

        /// <summary>加载真实平台内置工具目录（与 Studio 运行时同一来自 PlatformToolRegistry 的来源）。</summary>
        public static IReadOnlyList<VisionToolDescriptor> LoadRealCatalog()
        {
            using (var cache = new HalconModelCache())
            {
                return PlatformToolRegistry.Create(null, cache, null).Descriptors;
            }
        }

        /// <summary>创建 schemaVersion 3 空工程文档（含指定流程名），不落盘。</summary>
        public static ProjectDocument<JObject> CreateV3Document(string flowName = "流程1")
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Flows.Add(new ProjectFlow<JObject> { Name = flowName, Nodes = new List<ProjectNode>() });
            return document;
        }

        /// <summary>把文档包装成可编辑会话（v3 新建来源，非只读保护）。</summary>
        public static StudioProjectSessionData WrapEditable(ProjectDocument<JObject> document)
        {
            return new StudioProjectSessionData(document, StudioProjectOrigin.New, null, null, 0);
        }

        /// <summary>把文档包装成只读保护会话（模拟 Studio 未装扩展时打开含 6418 数据的工程）。</summary>
        public static StudioProjectSessionData WrapProtected(ProjectDocument<JObject> document, string reason, int sourceSchemaVersion = 0)
        {
            return new StudioProjectSessionData(
                document,
                StudioProjectOrigin.LegacyJsonImport,
                null,
                null,
                sourceSchemaVersion,
                true,
                reason);
        }

        /// <summary>构造画布宿主 800×600、默认无平移无缩放的落点几何。</summary>
        public static DropSurface SurfaceAt(double hostX, double hostY)
        {
            return new DropSurface(hostX, hostY, 800.0, 600.0, 0.0, 0.0, 1.0);
        }

        /// <summary>构造自定义视口参数的落点几何（默认宿主 800×600）。</summary>
        public static DropSurface SurfaceWithViewport(
            double hostX,
            double hostY,
            double offsetX,
            double offsetY,
            double zoom,
            double hostWidth = 800.0,
            double hostHeight = 600.0)
        {
            return new DropSurface(hostX, hostY, hostWidth, hostHeight, offsetX, offsetY, zoom);
        }

        /// <summary>为服务注入一个测试工具描述（默认参数工厂可按需定制）。</summary>
        public static VisionToolDescriptor CustomDescriptor(
            string toolTypeId,
            string displayName,
            Func<JObject> defaultParametersFactory)
        {
            return new VisionToolDescriptor(
                toolTypeId,
                "测试分类",
                displayName,
                null,
                null,
                null,
                defaultParametersFactory);
        }
    }
}
