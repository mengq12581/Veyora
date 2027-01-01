using System;
using System.Collections.Generic;

using Veyora.Flow;
using Veyora.Platform.Projects;

namespace Veyora.Station6418.Domain.FlowAdapters
{
    /// <summary>
    /// 6418 工站工程包扩展：在打包与打开时校验工站专用引用仍可解析（v3 为节点 ID，旧名称模式为节点显示名），
    /// 并约束配方清单路径为工程内安全相对路径。6418 运行清单与生产图片属于运行输入，不随 .vy 工程包携带。
    /// </summary>
    public sealed class Station6418ProjectPackageExtension : IProjectPackageExtension, IProjectPackageSourceAwareExtension
    {
        private const string ExtensionIdValue = "station6418.package";

        private static readonly string[] SettingFieldNames =
        {
            "Datum", "Bore", "Head", "Geometry", "Silver"
        };

        /// <summary>扩展唯一标识。</summary>
        public string ExtensionId
        {
            get { return ExtensionIdValue; }
        }

        /// <summary>按工程包严格规则校验工站设置节点引用与配方清单相对路径；任一项非法即抛出工程包异常。</summary>
        public void ValidateDocument<TStation>(ProjectDocument<TStation> document)
        {
            ValidateDocument(document, ProjectPackageDocumentSource.Package);
        }

        /// <summary>按文档来源校验：.VY 工程包严格要求配方清单为包内相对路径，旧 .rvproj.json 保留绝对/相对既有兼容。</summary>
        public void ValidateDocument<TStation>(ProjectDocument<TStation> document, ProjectPackageDocumentSource source)
        {
            if (document == null || document.Flows == null)
            {
                return;
            }

            foreach (ProjectFlow<TStation> flow in document.Flows)
            {
                if (flow == null)
                {
                    continue;
                }

                StationData station = (object)flow.Station as StationData;
                if (station == null)
                {
                    continue;
                }

                bool packageSource = source == ProjectPackageDocumentSource.Package;
                ValidateSettings(flow, document.SchemaVersion, station.Settings);
                ValidateRecipes(station.Recipe, packageSource);
                if (station.OtherRecipes != null)
                {
                    foreach (PartRecipe recipe in station.OtherRecipes)
                    {
                        ValidateRecipes(recipe, packageSource);
                    }
                }
            }
        }

        /// <summary>6418 不追加额外随包资源：模板走通用 ModelPath，标定走标定配置相对路径。</summary>
        public void CollectResources<TStation>(ProjectDocument<TStation> document, ProjectPackageResourceCollector collector)
        {
        }

        private static void ValidateSettings<TStation>(ProjectFlow<TStation> flow, int schemaVersion, ScrewSettings settings)
        {
            if (settings == null)
            {
                return;
            }

            IReadOnlyList<ProjectNode> nodes = FlowNodeIdentity.WalkNodes(flow.Nodes);
            bool idMode = schemaVersion == ProjectJson.NodeIdentitySchemaVersion;
            foreach (string field in SettingFieldNames)
            {
                string value = GetSetting(settings, field);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                bool resolved;
                if (idMode)
                {
                    string candidate = value.Trim();
                    if (candidate.Length > 0 && candidate[0] == NodeIds.ReferencePrefix)
                    {
                        candidate = candidate.Substring(1);
                    }

                    resolved = false;
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        if (string.Equals(nodes[i].Id, candidate, StringComparison.Ordinal))
                        {
                            resolved = true;
                            break;
                        }
                    }
                }
                else
                {
                    resolved = false;
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        if (string.Equals(nodes[i].Name, value, StringComparison.Ordinal)
                            || string.Equals(nodes[i].Name, value.Trim(), StringComparison.Ordinal))
                        {
                            resolved = true;
                            break;
                        }
                    }
                }

                if (!resolved)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.ExtensionInvalid,
                        "6418 工站设置 Station.Settings." + field + " 引用了不存在的节点：" + value);
                }
            }
        }

        private static void ValidateRecipes(PartRecipe recipe, bool packageSource)
        {
            if (recipe == null || !packageSource)
            {
                // 旧 .rvproj.json 保留既有绝对/项目目录相对清单路径兼容；严格相对路径仅约束 .VY 工程包。
                return;
            }

            ValidateRunInputRelativePath("Station.Recipe.Manifest", recipe.Manifest);
        }

        private static void ValidateRunInputRelativePath(string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (!string.Equals(value, value.Trim(), StringComparison.Ordinal)
                || value.IndexOf(':') >= 0
                || value[0] == '/'
                || value[0] == '\\'
                || value.IndexOfAny(new[] { '<', '>', '"', '|', '?', '*' }) >= 0)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid,
                    "6418 " + label + " 必须为工程内安全相对路径，不得为绝对路径或越界路径：" + value);
            }

            string[] segments = value.Replace('\\', '/').Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i];
                if (segment.Length == 0 || string.Equals(segment, ".", StringComparison.Ordinal)
                    || string.Equals(segment, "..", StringComparison.Ordinal)
                    || !string.Equals(segment, segment.Trim(), StringComparison.Ordinal))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid,
                        "6418 " + label + " 包含越界或非法路径分段：" + value);
                }

                foreach (char ch in segment)
                {
                    if (ch < 0x20)
                    {
                        throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid,
                            "6418 " + label + " 包含控制字符：" + value);
                    }
                }
            }
        }

        private static string GetSetting(ScrewSettings settings, string field)
        {
            switch (field)
            {
                case "Datum":
                    return settings.Datum;
                case "Bore":
                    return settings.Bore;
                case "Head":
                    return settings.Head;
                case "Geometry":
                    return settings.Geometry;
                case "Silver":
                    return settings.Silver;
                default:
                    return null;
            }
        }
    }
}
