using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Platform.Projects
{
    /// <summary>
    /// .vy 版本清单根对象：记录清单格式版本、工程正文条目与 schemaVersion，
    /// 以及随包资源（相对路径、角色、大小与 SHA-256）的确定性列表。
    /// </summary>
    public sealed class VyPackageManifest
    {
        /// <summary>清单格式版本，当前必须为 <see cref="ProjectPackageFormat.CurrentFormatVersion"/>。</summary>
        [JsonProperty("formatVersion", Required = Required.Always, Order = 1)]
        public int FormatVersion { get; set; }

        /// <summary>包类型固定标识，必须为 <see cref="ProjectPackageFormat.ManifestKind"/>。</summary>
        [JsonProperty("kind", Required = Required.Always, Order = 2)]
        public string Kind { get; set; }

        /// <summary>工程正文条目信息。</summary>
        [JsonProperty("project", Required = Required.Always, Order = 3)]
        public VyPackageProjectEntry Project { get; set; }

        /// <summary>随包资源列表；写出时按路径 Ordinal 升序稳定排序。</summary>
        [JsonProperty("resources", Required = Required.Always, Order = 4)]
        public List<VyPackageResourceEntry> Resources { get; set; } = new List<VyPackageResourceEntry>();
    }

    /// <summary>版本清单中的工程正文条目描述。</summary>
    public sealed class VyPackageProjectEntry
    {
        /// <summary>工程正文在 ZIP 内的固定条目名。</summary>
        [JsonProperty("entry", Required = Required.Always, Order = 1)]
        public string Entry { get; set; }

        /// <summary>工程正文使用的 schemaVersion（1/2/3）。</summary>
        [JsonProperty("schemaVersion", Required = Required.Always, Order = 2)]
        public int SchemaVersion { get; set; }

        /// <summary>工程正文未压缩字节数。</summary>
        [JsonProperty("size", Required = Required.Always, Order = 3)]
        public long Size { get; set; }

        /// <summary>工程正文 SHA-256（大写十六进制）。</summary>
        [JsonProperty("sha256", Required = Required.Always, Order = 4)]
        public string Sha256 { get; set; }
    }

    /// <summary>版本清单中的单个随包资源条目。</summary>
    public sealed class VyPackageResourceEntry
    {
        /// <summary>相对资源根的路径（正斜杠）。</summary>
        [JsonProperty("path", Required = Required.Always, Order = 1)]
        public string Path { get; set; }

        /// <summary>资源角色（model 或 calibration）。</summary>
        [JsonProperty("role", Required = Required.Always, Order = 2)]
        public string Role { get; set; }

        /// <summary>资源未压缩字节数。</summary>
        [JsonProperty("size", Required = Required.Always, Order = 3)]
        public long Size { get; set; }

        /// <summary>资源 SHA-256（大写十六进制）。</summary>
        [JsonProperty("sha256", Required = Required.Always, Order = 4)]
        public string Sha256 { get; set; }
    }

    /// <summary>版本清单的严格确定性序列化与校验。</summary>
    internal static class VyPackageManifestSerializer
    {
        internal static string Serialize(VyPackageManifest manifest)
        {
            if (manifest == null)
            {
                throw new ArgumentNullException(nameof(manifest));
            }

            var normalized = new VyPackageManifest
            {
                FormatVersion = manifest.FormatVersion,
                Kind = manifest.Kind,
                Project = manifest.Project == null ? null : new VyPackageProjectEntry
                {
                    Entry = manifest.Project.Entry,
                    SchemaVersion = manifest.Project.SchemaVersion,
                    Size = manifest.Project.Size,
                    Sha256 = manifest.Project.Sha256
                },
                Resources = (manifest.Resources ?? new List<VyPackageResourceEntry>())
                    .Where(item => item != null)
                    .OrderBy(item => item.Path ?? string.Empty, StringComparer.Ordinal)
                    .Select(item => new VyPackageResourceEntry
                    {
                        Path = item.Path,
                        Role = item.Role,
                        Size = item.Size,
                        Sha256 = item.Sha256
                    })
                    .ToList()
            };
            return JsonConvert.SerializeObject(normalized, Formatting.Indented, CreateSettings());
        }

        internal static VyPackageManifest Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单为空。");
            }

            JObject root;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 })
                {
                    root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    if (reader.Read())
                    {
                        throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单包含多余内容。");
                    }
                }
            }
            catch (ProjectPackageException)
            {
                throw;
            }
            catch (JsonException ex)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单 JSON 无效：" + ex.Message, ex);
            }

            JToken formatToken = root["formatVersion"];
            if (formatToken == null || formatToken.Type != JTokenType.Integer)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单缺少整数 formatVersion。");
            }

            int formatVersion;
            try
            {
                formatVersion = formatToken.Value<int>();
            }
            catch (Exception ex) when (ex is OverflowException || ex is FormatException || ex is InvalidCastException)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单 formatVersion 超出整数范围。");
            }

            if (formatVersion != ProjectPackageFormat.CurrentFormatVersion)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.UnsupportedVersion,
                    "不支持的工程包清单版本 formatVersion=" + formatVersion + "，当前读取器仅支持 " + ProjectPackageFormat.CurrentFormatVersion + "。");
            }

            JToken kindToken = root["kind"];
            if (kindToken == null || kindToken.Type != JTokenType.String
                || !string.Equals(kindToken.Value<string>(), ProjectPackageFormat.ManifestKind, StringComparison.Ordinal))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest,
                    "版本清单 kind 必须为 " + ProjectPackageFormat.ManifestKind + "。");
            }

            VyPackageManifest manifest;
            try
            {
                manifest = root.ToObject<VyPackageManifest>(JsonSerializer.Create(CreateSettings()));
            }
            catch (Exception ex) when (ex is JsonException || ex is OverflowException || ex is FormatException || ex is InvalidCastException)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单结构无效：" + ex.Message, ex);
            }

            if (manifest == null || manifest.Project == null)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单缺少工程正文条目信息。");
            }

            Validate(manifest);
            return manifest;
        }

        internal static void Validate(VyPackageManifest manifest)
        {
            if (manifest.FormatVersion != ProjectPackageFormat.CurrentFormatVersion)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.UnsupportedVersion,
                    "不支持的工程包清单版本 formatVersion=" + manifest.FormatVersion + "。");
            }

            if (!string.Equals(manifest.Kind, ProjectPackageFormat.ManifestKind, StringComparison.Ordinal))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单 kind 无效。");
            }

            VyPackageProjectEntry project = manifest.Project;
            if (project == null)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单缺少工程正文条目信息。");
            }

            if (!string.Equals(project.Entry, ProjectPackageFormat.ProjectEntryName, StringComparison.Ordinal))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest,
                    "工程正文条目名必须为 " + ProjectPackageFormat.ProjectEntryName + "：" + (project.Entry ?? "(空)"));
            }

            if (project.SchemaVersion < 1 || project.SchemaVersion > ProjectJson.NodeIdentitySchemaVersion)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.UnsupportedProject,
                    "不支持的工程 schemaVersion：" + project.SchemaVersion + "，当前仅支持 1、" + ProjectJson.CurrentSchemaVersion + " 与 " + ProjectJson.NodeIdentitySchemaVersion + "。");
            }

            if (project.Size < 0)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "工程正文大小不能为负数。");
            }

            string normalizedProjectHash;
            if (!ProjectPackagePath.TryNormalizeSha256(project.Sha256, out normalizedProjectHash))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "工程正文 sha256 必须为 64 位十六进制。");
            }

            project.Sha256 = normalizedProjectHash;

            if (manifest.Resources == null)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单缺少 resources 数组。");
            }

            var byPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (VyPackageResourceEntry resource in manifest.Resources)
            {
                if (resource == null)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "版本清单 resources 不能包含空项。");
                }

                string pathError;
                if (!ProjectPackagePath.TryValidateRelativePath(resource.Path, out pathError))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid, "资源路径非法：" + pathError);
                }

                bool knownRole = string.Equals(resource.Role, ProjectPackageFormat.RoleModel, StringComparison.Ordinal)
                    || string.Equals(resource.Role, ProjectPackageFormat.RoleCalibration, StringComparison.Ordinal);
                if (!knownRole)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "未知资源角色：" + (resource.Role ?? "(空)"));
                }

                if (!ProjectPackagePath.IsPathAllowedForRole(resource.Path, resource.Role))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest,
                        "资源角色与路径目录不匹配：" + resource.Role + " -> " + resource.Path);
                }

                if (resource.Size < 0)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "资源大小不能为负数：" + resource.Path);
                }

                string normalizedHash;
                if (!ProjectPackagePath.TryNormalizeSha256(resource.Sha256, out normalizedHash))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, "资源 sha256 无效：" + resource.Path);
                }

                resource.Sha256 = normalizedHash;
                string existing;
                if (byPath.TryGetValue(resource.Path, out existing))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.DuplicateEntry,
                        "版本清单资源路径重复（含仅大小写不同）：" + existing + " 与 " + resource.Path);
                }

                byPath.Add(resource.Path, resource.Path);
            }
        }

        private static JsonSerializerSettings CreateSettings()
        {
            return new JsonSerializerSettings
            {
                DateParseHandling = DateParseHandling.None,
                MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
                MissingMemberHandling = MissingMemberHandling.Error
            };
        }
    }
}
