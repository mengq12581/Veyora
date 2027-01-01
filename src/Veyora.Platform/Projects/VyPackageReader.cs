using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Platform.Projects
{
    /// <summary>
    /// 已打开并解出资源的 .vy 工程包：资源根由本对象持有，释放时递归删除；
    /// 工程正文文本与版本清单保持只读供上层按泛型工站类型解析。
    /// </summary>
    public sealed class LoadedVyPackage : IDisposable
    {
        private bool _disposed;

        internal LoadedVyPackage(string packagePath, string resourceRoot, string projectFilePath, VyPackageManifest manifest, string projectJson)
        {
            PackagePath = packagePath;
            ResourceRoot = resourceRoot;
            ProjectFilePath = projectFilePath;
            Manifest = manifest;
            ProjectJson = projectJson;
        }

        /// <summary>工程包源文件的完整路径。</summary>
        public string PackagePath { get; }

        /// <summary>解压出的资源根目录；工程内相对路径均以它为基准，释放后删除。</summary>
        public string ResourceRoot { get; }

        /// <summary>解压出的工程正文文件路径（位于资源根下）。</summary>
        public string ProjectFilePath { get; }

        /// <summary>通过校验的版本清单。</summary>
        public VyPackageManifest Manifest { get; }

        /// <summary>工程正文 JSON 文本。</summary>
        public string ProjectJson { get; }

        /// <summary>释放解压资源根；重复调用安全。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DeleteDirectoryQuietly(ResourceRoot);
        }

        internal static void DeleteDirectoryQuietly(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                return;
            }

            try
            {
                Directory.Delete(path, true);
            }
            catch (IOException ex)
            {
                // 释放阶段尽力清理，不影响调用方对主流程结果的判定，但必须留下可观察诊断。
                Trace.TraceWarning("资源根清理失败（{0}）：{1}", path, ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                // 同上：资源根清理失败不覆盖调用方主结果，同时保留诊断。
                Trace.TraceWarning("资源根清理失败（{0}）：{1}", path, ex);
            }
        }
    }

    /// <summary>
    /// .vy 工程包读取与安全校验：严格限制路径越界、重名、包体大小与解压总量，
    /// 拒绝损坏、缺件、摘要不符与不支持版本，校验通过后才在独立资源根解压。
    /// </summary>
    public static class VyPackageReader
    {
        private const int BufferSize = 81920;

        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>打开并校验工程包，解压到独立资源根后返回 <see cref="LoadedVyPackage"/>。</summary>
        public static LoadedVyPackage Open(string packagePath, VyPackageOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(packagePath))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid, "工程包路径不能为空。");
            }

            VyPackageOptions effectiveOptions = options ?? new VyPackageOptions();
            effectiveOptions.Validate();
            string fullPath = Path.GetFullPath(packagePath);
            if (!File.Exists(fullPath))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.NotFound, "工程包不存在：" + fullPath);
            }

            long fileLength = new FileInfo(fullPath).Length;
            if (fileLength > effectiveOptions.MaxPackageBytes)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.TooLarge,
                    "工程包体积超过上限：" + fileLength + " > " + effectiveOptions.MaxPackageBytes);
            }

            using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > effectiveOptions.MaxPackageBytes)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.TooLarge,
                        "工程包体积超过上限：" + stream.Length + " > " + effectiveOptions.MaxPackageBytes);
                }

                return ReadAndExtract(stream, fullPath, effectiveOptions);
            }
        }

        /// <summary>
        /// 从内存中的完整工程包字节执行同样的严格校验并解压到独立资源根；
        /// 供会话另存 .VY 后重建会话自持资源根，避免继续依赖旧源目录。
        /// </summary>
        internal static LoadedVyPackage OpenBytes(byte[] packageBytes, VyPackageOptions options, string packagePath)
        {
            if (packageBytes == null)
            {
                throw new ArgumentNullException(nameof(packageBytes));
            }

            VyPackageOptions effectiveOptions = options ?? new VyPackageOptions();
            effectiveOptions.Validate();
            if (packageBytes.LongLength > effectiveOptions.MaxPackageBytes)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.TooLarge,
                    "工程包体积超过上限：" + packageBytes.LongLength + " > " + effectiveOptions.MaxPackageBytes);
            }

            using (var stream = new MemoryStream(packageBytes, false))
            {
                return ReadAndExtract(stream, packagePath, effectiveOptions);
            }
        }

        private static LoadedVyPackage ReadAndExtract(Stream stream, string packagePath, VyPackageOptions options)
        {
            string resourceRoot = null;
            try
            {
                using (ZipArchive archive = OpenArchive(stream))
                {
                    byte[] manifestBytes;
                    VyPackageManifest manifest;
                    byte[] projectBytes;
                    string projectJson;
                    string projectHash;
                    long totalUncompressed = 0;
                    Dictionary<string, ZipArchiveEntry> entries = ValidateEntryNames(archive, options);

                    ZipArchiveEntry manifestEntry;
                    if (!entries.TryGetValue(ProjectPackageFormat.ManifestEntryName, out manifestEntry))
                    {
                        throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "工程包缺少版本清单 " + ProjectPackageFormat.ManifestEntryName + "。");
                    }

                    manifestBytes = ReadEntryBytes(manifestEntry, options.MaxManifestBytes, options, ref totalUncompressed, "版本清单");
                    manifest = VyPackageManifestSerializer.Parse(DecodeUtf8(manifestBytes, "版本清单"));

                    ZipArchiveEntry projectEntry;
                    if (!entries.TryGetValue(manifest.Project.Entry, out projectEntry))
                    {
                        throw new ProjectPackageException(ProjectPackageErrorCodes.MissingResource,
                            "工程包缺少清单声明的工程正文：" + manifest.Project.Entry);
                    }

                    ValidateManifestEntriesAgainstZip(manifest, entries);

                    projectBytes = ReadEntryBytes(projectEntry, options.MaxEntryUncompressedBytes, options, ref totalUncompressed, "工程正文");
                    projectHash = ProjectPackagePath.ComputeSha256Hex(projectBytes);
                    VerifySizeAndHash("工程正文", projectBytes.LongLength, projectHash, manifest.Project.Size, manifest.Project.Sha256);
                    projectJson = DecodeUtf8(projectBytes, "工程正文");
                    ValidateProjectJson(projectJson, manifest);

                    var resourceEntries = new List<KeyValuePair<VyPackageResourceEntry, ZipArchiveEntry>>();
                    foreach (VyPackageResourceEntry resource in manifest.Resources.OrderBy(item => item.Path, StringComparer.Ordinal))
                    {
                        ZipArchiveEntry entry;
                        if (!entries.TryGetValue(resource.Path, out entry))
                        {
                            throw new ProjectPackageException(ProjectPackageErrorCodes.MissingResource, "工程包缺少清单声明的资源：" + resource.Path);
                        }

                        resourceEntries.Add(new KeyValuePair<VyPackageResourceEntry, ZipArchiveEntry>(resource, entry));
                    }

                    resourceRoot = CreateResourceRoot(options);
                    string projectDest = ProjectPackagePath.CombineUnderRoot(resourceRoot, manifest.Project.Entry);
                    WriteNewFile(projectDest, projectBytes);
                    foreach (KeyValuePair<VyPackageResourceEntry, ZipArchiveEntry> pair in resourceEntries)
                    {
                        string dest = ProjectPackagePath.CombineUnderRoot(resourceRoot, pair.Key.Path);
                        ExtractResourceEntry(pair.Value, pair.Key, dest, options, ref totalUncompressed);
                    }

                    return new LoadedVyPackage(packagePath, resourceRoot, projectDest, manifest, projectJson);
                }
            }
            catch
            {
                if (resourceRoot != null)
                {
                    LoadedVyPackage.DeleteDirectoryQuietly(resourceRoot);
                }

                throw;
            }
        }

        private static ZipArchive OpenArchive(Stream stream)
        {
            try
            {
                return new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            }
            catch (InvalidDataException ex)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "工程包不是有效的 ZIP 容器：" + ex.Message, ex);
            }
        }

        private static Dictionary<string, ZipArchiveEntry> ValidateEntryNames(ZipArchive archive, VyPackageOptions options)
        {
            IReadOnlyCollection<ZipArchiveEntry> allEntries = archive.Entries;
            if (allEntries.Count > options.MaxEntries)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.TooManyEntries,
                    "工程包条目数量超过上限：" + allEntries.Count + " > " + options.MaxEntries);
            }

            var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (ZipArchiveEntry entry in allEntries)
            {
                string name = entry.FullName;
                string error = null;
                if (string.IsNullOrEmpty(name) || name.EndsWith("/", StringComparison.Ordinal) || !ProjectPackagePath.TryValidateRelativePath(name, out error))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid,
                        "工程包条目路径非法：" + (string.IsNullOrEmpty(name) ? "(空)" : name) + (error == null ? string.Empty : "（" + error + "）"));
                }

                if (map.ContainsKey(name))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.DuplicateEntry, "工程包条目重名（含仅大小写不同）：" + name);
                }

                map.Add(name, entry);
            }

            return map;
        }

        private static void ValidateManifestEntriesAgainstZip(VyPackageManifest manifest, Dictionary<string, ZipArchiveEntry> entries)
        {
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ProjectPackageFormat.ManifestEntryName,
                manifest.Project.Entry
            };
            foreach (VyPackageResourceEntry resource in manifest.Resources)
            {
                if (!entries.ContainsKey(resource.Path))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.MissingResource, "工程包缺少清单声明的资源：" + resource.Path);
                }

                expected.Add(resource.Path);
            }

            foreach (string name in entries.Keys)
            {
                if (!expected.Contains(name))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.UnexpectedEntry, "工程包包含清单之外的文件：" + name);
                }
            }
        }

        private static void ValidateProjectJson(string projectJson, VyPackageManifest manifest)
        {
            int actualVersion;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(projectJson)) { DateParseHandling = DateParseHandling.None, MaxDepth = 160 })
                {
                    JObject root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    JToken versionToken = root["schemaVersion"];
                    if (versionToken == null || versionToken.Type != JTokenType.Integer)
                    {
                        throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "工程正文缺少整数 schemaVersion。");
                    }

                    try
                    {
                        actualVersion = versionToken.Value<int>();
                    }
                    catch (Exception ex) when (ex is OverflowException || ex is FormatException || ex is InvalidCastException)
                    {
                        throw new ProjectPackageException(ProjectPackageErrorCodes.UnsupportedProject, "工程正文 schemaVersion 超出整数范围。");
                    }
                }
            }
            catch (ProjectPackageException)
            {
                throw;
            }
            catch (JsonException ex)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "工程正文 JSON 无效：" + ex.Message, ex);
            }

            if (actualVersion < 1 || actualVersion > ProjectJson.NodeIdentitySchemaVersion)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.UnsupportedProject,
                    "不支持的工程 schemaVersion：" + actualVersion + "，当前仅支持 1、" + ProjectJson.CurrentSchemaVersion + " 与 " + ProjectJson.NodeIdentitySchemaVersion + "。");
            }

            if (actualVersion != manifest.Project.SchemaVersion)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest,
                    "版本清单 schemaVersion=" + manifest.Project.SchemaVersion + " 与工程正文实际版本 " + actualVersion + " 不一致。");
            }

            ProjectDocument<JObject> document;
            try
            {
                document = ProjectJson.Read<JObject>(projectJson);
            }
            catch (InvalidDataException ex)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "工程正文结构无效：" + ex.Message, ex);
            }
            catch (JsonException ex)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "工程正文 JSON 无效：" + ex.Message, ex);
            }

            if (document == null)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "工程正文为空。");
            }

            List<ProjectPackageResourceReference> references = ProjectPackageResourceScanner.Collect(document, null);
            var manifestResources = new Dictionary<string, VyPackageResourceEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (VyPackageResourceEntry resource in manifest.Resources)
            {
                manifestResources[resource.Path] = resource;
            }

            foreach (ProjectPackageResourceReference reference in references)
            {
                VyPackageResourceEntry declared;
                if (!manifestResources.TryGetValue(reference.Path, out declared))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.MissingResource,
                        "工程引用的资源未随包提供：" + reference.Path + "（角色 " + reference.Role + "）");
                }

                if (!string.Equals(declared.Role, reference.Role, StringComparison.Ordinal)
                    || !string.Equals(declared.Path, reference.Path, StringComparison.Ordinal))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.MissingResource,
                        "工程引用的资源与清单声明不一致：" + reference.Path + "（期望角色 " + reference.Role + "，清单 " + declared.Role + "）");
                }
            }
        }

        private static byte[] ReadEntryBytes(ZipArchiveEntry entry, long maxBytes, VyPackageOptions options, ref long totalUncompressed, string label)
        {
            if (entry.Length > maxBytes)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.EntryTooLarge,
                    label + "体积超过上限：" + entry.Length + " > " + maxBytes);
            }

            try
            {
                using (Stream input = entry.Open())
                using (var output = new MemoryStream())
                {
                    byte[] buffer = new byte[BufferSize];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        long nextTotal = totalUncompressed + output.Length + read;
                        if (nextTotal > options.MaxTotalUncompressedBytes)
                        {
                            throw new ProjectPackageException(ProjectPackageErrorCodes.UncompressedTooLarge,
                                "工程包累计解压量超过上限：" + nextTotal + " > " + options.MaxTotalUncompressedBytes);
                        }

                        if (output.Length + read > maxBytes)
                        {
                            throw new ProjectPackageException(ProjectPackageErrorCodes.EntryTooLarge, label + "解压体积超过上限：" + maxBytes);
                        }

                        output.Write(buffer, 0, read);
                    }

                    totalUncompressed += output.Length;
                    return output.ToArray();
                }
            }
            catch (ProjectPackageException)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, label + "数据损坏：" + ex.Message, ex);
            }
        }

        private static void ExtractResourceEntry(ZipArchiveEntry entry, VyPackageResourceEntry resource, string destinationPath, VyPackageOptions options, ref long totalUncompressed)
        {
            if (entry.Length > options.MaxEntryUncompressedBytes)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.EntryTooLarge,
                    "资源解压体积超过上限：" + resource.Path + "（" + entry.Length + " 字节）");
            }

            string directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            try
            {
                using (Stream input = entry.Open())
                using (var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] buffer = new byte[BufferSize];
                    byte[] digestBuffer = new byte[BufferSize];
                    long written = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        written += read;
                        if (written > options.MaxEntryUncompressedBytes)
                        {
                            throw new ProjectPackageException(ProjectPackageErrorCodes.EntryTooLarge,
                                "资源解压体积超过上限：" + resource.Path);
                        }

                        if (totalUncompressed + written > options.MaxTotalUncompressedBytes)
                        {
                            throw new ProjectPackageException(ProjectPackageErrorCodes.UncompressedTooLarge,
                                "工程包累计解压量超过上限：" + (totalUncompressed + written) + " > " + options.MaxTotalUncompressedBytes);
                        }

                        sha.TransformBlock(buffer, 0, read, digestBuffer, 0);
                        output.Write(buffer, 0, read);
                    }

                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    output.Flush(true);
                    totalUncompressed += written;
                    VerifySizeAndHash(resource.Path, written, ProjectPackagePath.ToHex(sha.Hash), resource.Size, resource.Sha256);
                }
            }
            catch (ProjectPackageException)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "资源数据损坏：" + resource.Path + "（" + ex.Message + "）", ex);
            }
        }

        private static void VerifySizeAndHash(string label, long actualSize, string actualHash, long expectedSize, string expectedSha256)
        {
            string normalizedExpected;
            if (!ProjectPackagePath.TryNormalizeSha256(expectedSha256, out normalizedExpected))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.InvalidManifest, label + " 清单摘要格式无效。");
            }

            if (actualSize != expectedSize || !string.Equals(actualHash, normalizedExpected, StringComparison.OrdinalIgnoreCase))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.HashMismatch,
                    label + " 大小或 SHA-256 与版本清单不符：实际 " + actualSize + " 字节 / " + actualHash + "，清单 " + expectedSize + " 字节 / " + normalizedExpected);
            }
        }

        private static string DecodeUtf8(byte[] data, string label)
        {
            try
            {
                return StrictUtf8.GetString(data);
            }
            catch (DecoderFallbackException ex)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, label + " 不是有效的 UTF-8 文本：" + ex.Message, ex);
            }
        }

        private static string CreateResourceRoot(VyPackageOptions options)
        {
            string workRoot = options.ResolveWorkRootDirectory();
            Directory.CreateDirectory(workRoot);
            string root = Path.Combine(workRoot, "vy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static void WriteNewFile(string path, byte[] content)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content, 0, content.Length);
                stream.Flush(true);
            }
        }
    }
}
