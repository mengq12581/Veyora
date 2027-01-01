using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;

using Veyora.Flow;

namespace Veyora.Platform.Projects
{
    /// <summary>工程包原子写入所需的文件操作抽象，生产实现直接调用 System.IO，测试可注入故障。</summary>
    internal interface IPackageFileOperations
    {
        bool FileExists(string path);

        void WriteAllBytes(string path, byte[] content);

        void Replace(string sourcePath, string destinationPath);

        void Move(string sourcePath, string destinationPath);

        void Delete(string path);
    }

    /// <summary>默认工程包文件操作实现：直接委托 System.IO。</summary>
    internal sealed class DefaultPackageFileOperations : IPackageFileOperations
    {
        internal static DefaultPackageFileOperations Instance { get; } = new DefaultPackageFileOperations();

        public bool FileExists(string path)
        {
            return File.Exists(path);
        }

        public void WriteAllBytes(string path, byte[] content)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content, 0, content.Length);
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
    /// .vy 单文件工程包写入器：标准 ZIP 容器 + 版本清单 + 当前版本化 JSON 工程正文 +
    /// 仅按引用收集的模型与标定资源；输出确定性字节，落盘采用同目录临时文件刷新后原子替换。
    /// </summary>
    public static class VyPackageWriter
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        // 固定 ZIP 条目时间戳，保证相同输入生成逐字节一致的包体。
        private static readonly DateTimeOffset FixedEntryTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

        /// <summary>在内存中构建完整工程包字节；任何校验或资源读取错误均抛出而不产生半成品。</summary>
        public static byte[] Build<TStation>(
            ProjectDocument<TStation> document,
            string baseDirectory,
            VyPackageOptions options = null,
            IEnumerable<IProjectPackageExtension> extensions = null)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            VyPackageOptions effectiveOptions = options ?? new VyPackageOptions();
            effectiveOptions.Validate();
            List<IProjectPackageExtension> participants = SnapshotExtensions(extensions);
            ProjectPackageExtensionValidator.Validate(participants, document, ProjectPackageDocumentSource.Package);

            byte[] projectBytes;
            try
            {
                projectBytes = Utf8NoBom.GetBytes(ProjectJson.Write(document));
            }
            catch (InvalidDataException)
            {
                throw;
            }

            if ((long)projectBytes.Length > effectiveOptions.MaxEntryUncompressedBytes)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.EntryTooLarge,
                    "工程正文解压体积超过上限：" + projectBytes.Length + " > " + effectiveOptions.MaxEntryUncompressedBytes);
            }

            long totalBytes = projectBytes.Length;
            if (totalBytes > effectiveOptions.MaxTotalUncompressedBytes)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.UncompressedTooLarge,
                    "工程包解压总量超过上限：" + totalBytes + " > " + effectiveOptions.MaxTotalUncompressedBytes);
            }

            List<ProjectPackageResourceReference> references = ProjectPackageResourceScanner.Collect(document, participants);
            if (2 + references.Count > effectiveOptions.MaxEntries)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.TooManyEntries,
                    "工程包条目数量超过上限：" + (2 + references.Count) + " > " + effectiveOptions.MaxEntries);
            }

            var manifestResources = new List<VyPackageResourceEntry>();
            var resourcePayloads = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (ProjectPackageResourceReference reference in references)
            {
                string fullPath = ResolveSourceResource(baseDirectory, reference.Path);
                if (!File.Exists(fullPath))
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.MissingResource,
                        "工程引用的资源文件不存在：" + reference.Path + "（" + fullPath + "）");
                }

                long fileLength = new FileInfo(fullPath).Length;
                if (fileLength > effectiveOptions.MaxEntryUncompressedBytes)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.EntryTooLarge,
                        "资源文件体积超过上限：" + reference.Path + "（" + fileLength + " 字节）");
                }

                if (totalBytes + fileLength > effectiveOptions.MaxTotalUncompressedBytes)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.UncompressedTooLarge,
                        "工程包解压总量超过上限：加入 " + reference.Path + " 后将超过 " + effectiveOptions.MaxTotalUncompressedBytes + " 字节");
                }

                byte[] content = File.ReadAllBytes(fullPath);
                if ((long)content.Length > effectiveOptions.MaxEntryUncompressedBytes)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.EntryTooLarge,
                        "资源文件体积超过上限：" + reference.Path + "（" + content.Length + " 字节）");
                }

                totalBytes += content.Length;
                if (totalBytes > effectiveOptions.MaxTotalUncompressedBytes)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.UncompressedTooLarge,
                        "工程包解压总量超过上限：" + totalBytes + " > " + effectiveOptions.MaxTotalUncompressedBytes);
                }

                resourcePayloads.Add(reference.Path, content);
                manifestResources.Add(new VyPackageResourceEntry
                {
                    Path = reference.Path,
                    Role = reference.Role,
                    Size = content.Length,
                    Sha256 = ProjectPackagePath.ComputeSha256Hex(content)
                });
            }

            var manifest = new VyPackageManifest
            {
                FormatVersion = ProjectPackageFormat.CurrentFormatVersion,
                Kind = ProjectPackageFormat.ManifestKind,
                Project = new VyPackageProjectEntry
                {
                    Entry = ProjectPackageFormat.ProjectEntryName,
                    SchemaVersion = document.SchemaVersion,
                    Size = projectBytes.Length,
                    Sha256 = ProjectPackagePath.ComputeSha256Hex(projectBytes)
                },
                Resources = manifestResources
            };

            byte[] manifestBytes = Utf8NoBom.GetBytes(VyPackageManifestSerializer.Serialize(manifest));
            if ((long)manifestBytes.Length > effectiveOptions.MaxManifestBytes)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.EntryTooLarge,
                    "版本清单体积超过上限：" + manifestBytes.Length + " > " + effectiveOptions.MaxManifestBytes);
            }

            // 读取侧把清单条目也计入累计解压量；写入侧同样计入，保证同一限额下“可写即可重新打开”。
            long totalWithManifest = totalBytes + manifestBytes.Length;
            if (totalWithManifest > effectiveOptions.MaxTotalUncompressedBytes)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.UncompressedTooLarge,
                    "工程包累计解压量超过上限：" + totalWithManifest + " > " + effectiveOptions.MaxTotalUncompressedBytes);
            }

            byte[] packageBytes;
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    WriteEntry(archive, ProjectPackageFormat.ManifestEntryName, manifestBytes);
                    WriteEntry(archive, ProjectPackageFormat.ProjectEntryName, projectBytes);
                    foreach (VyPackageResourceEntry resource in manifestResources)
                    {
                        WriteEntry(archive, resource.Path, resourcePayloads[resource.Path]);
                    }
                }

                packageBytes = stream.ToArray();
            }

            if ((long)packageBytes.Length > effectiveOptions.MaxPackageBytes)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.TooLarge,
                    "工程包体积超过上限：" + packageBytes.Length + " > " + effectiveOptions.MaxPackageBytes);
            }

            return packageBytes;
        }

        /// <summary>
        /// 原子写出 .vy 工程包：先完整构建并校验，再写同目录临时文件并 Flush(true) 后替换目标；
        /// 任何失败保持既有目标字节不变、不遗留临时文件，清理失败不遮蔽原始失败。
        /// </summary>
        public static void WriteFile<TStation>(
            string packagePath,
            ProjectDocument<TStation> document,
            string baseDirectory,
            VyPackageOptions options = null,
            IEnumerable<IProjectPackageExtension> extensions = null)
        {
            if (string.IsNullOrWhiteSpace(packagePath))
            {
                throw new ArgumentException("工程包路径不能为空。", nameof(packagePath));
            }

            string fullPath = Path.GetFullPath(packagePath);
            byte[] packageBytes = Build(document, baseDirectory, options, extensions);
            WriteBytes(fullPath, packageBytes);
        }

        /// <summary>
        /// 把已构建并校验的工程包字节原子写入目标路径：同目录临时文件刷新后原子替换；
        /// 任何失败保持既有目标字节不变、不遗留临时文件，清理失败不遮蔽原始失败并保留诊断。
        /// </summary>
        public static void WriteBytes(string packagePath, byte[] packageBytes)
        {
            WriteBytes(packagePath, packageBytes, DefaultPackageFileOperations.Instance);
        }

        /// <summary>可注入文件操作的内部重载，供离线测试覆盖替换失败与清理异常诊断。</summary>
        internal static void WriteBytes(string packagePath, byte[] packageBytes, IPackageFileOperations operations)
        {
            if (string.IsNullOrWhiteSpace(packagePath))
            {
                throw new ArgumentException("工程包路径不能为空。", nameof(packagePath));
            }

            if (packageBytes == null)
            {
                throw new ArgumentNullException(nameof(packageBytes));
            }

            if (operations == null)
            {
                throw new ArgumentNullException(nameof(operations));
            }

            string fullPath = Path.GetFullPath(packagePath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
            Exception primaryException = null;
            try
            {
                operations.WriteAllBytes(tempPath, packageBytes);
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

                        // 主流程已失败时清理异常不得遮蔽原始根因，仅附加诊断信息并记录跟踪日志。
                        primaryException.Data["TempFileCleanupException"] = cleanupException;
                        Trace.TraceWarning("工程包临时文件清理失败（{0}）：{1}", tempPath, cleanupException);
                    }
                }
            }
        }

        private static void WriteEntry(ZipArchive archive, string entryName, byte[] content)
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            entry.LastWriteTime = FixedEntryTime;
            using (Stream output = entry.Open())
            {
                output.Write(content, 0, content.Length);
            }
        }

        private static string ResolveSourceResource(string baseDirectory, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.MissingResource,
                    "未提供工程资源基准目录，无法解析资源：" + relativePath);
            }

            return ProjectPackagePath.CombineUnderRoot(baseDirectory, relativePath);
        }

        private static List<IProjectPackageExtension> SnapshotExtensions(IEnumerable<IProjectPackageExtension> extensions)
        {
            var result = new List<IProjectPackageExtension>();
            if (extensions != null)
            {
                foreach (IProjectPackageExtension extension in extensions)
                {
                    if (extension != null)
                    {
                        result.Add(extension);
                    }
                }
            }

            return result;
        }
    }
}
