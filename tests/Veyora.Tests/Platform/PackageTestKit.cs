using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

using Newtonsoft.Json.Linq;

namespace Veyora.Tests.Platform
{
    /// <summary>
    /// 单文件工程包测试夹具：构造标准 ZIP、可控清单与篡改用例，所有临时文件统一走 E 盘临时根。
    /// </summary>
    internal static class PackageTestKit
    {
        internal static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        internal static byte[] Bytes(string text)
        {
            return Utf8NoBom.GetBytes(text ?? string.Empty);
        }

        internal static string Sha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data ?? Array.Empty<byte>());
                var builder = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                {
                    builder.Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
                }

                return builder.ToString();
            }
        }

        internal static byte[] BuildZip(IEnumerable<TestZipItem> items)
        {
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (TestZipItem item in items)
                    {
                        ZipArchiveEntry entry = archive.CreateEntry(item.Name, CompressionLevel.Optimal);
                        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                        using (Stream output = entry.Open())
                        {
                            output.Write(item.Content, 0, item.Content.Length);
                        }
                    }
                }

                return stream.ToArray();
            }
        }

        internal static void WriteZip(string path, IEnumerable<TestZipItem> items)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(path, BuildZip(items));
        }

        internal static string BuildManifestJson(
            int formatVersion,
            string kind,
            string projectEntry,
            int projectSchemaVersion,
            string projectSha256,
            long projectSize,
            IEnumerable<TestManifestResource> resources)
        {
            var root = new JObject
            {
                ["formatVersion"] = formatVersion,
                ["kind"] = kind,
                ["project"] = new JObject
                {
                    ["entry"] = projectEntry,
                    ["schemaVersion"] = projectSchemaVersion,
                    ["size"] = projectSize,
                    ["sha256"] = projectSha256
                }
            };
            var array = new JArray();
            if (resources != null)
            {
                foreach (TestManifestResource resource in resources)
                {
                    string sha = resource.Sha256 ?? Sha256Hex(resource.Content ?? Array.Empty<byte>());
                    long size = resource.Size ?? (resource.Content == null ? 0 : resource.Content.Length);
                    array.Add(new JObject
                    {
                        ["path"] = resource.Path,
                        ["role"] = resource.Role,
                        ["size"] = size,
                        ["sha256"] = sha
                    });
                }
            }

            root["resources"] = array;
            return root.ToString(Newtonsoft.Json.Formatting.Indented);
        }

        /// <summary>写出一个默认合规的工程包，返回使用的项目 JSON 文本。</summary>
        internal static void WriteConformingPackage(
            string packagePath,
            byte[] projectBytes,
            int projectSchemaVersion,
            IEnumerable<TestManifestResource> resources,
            IEnumerable<TestZipItem> extraItems = null,
            string manifestOverride = null)
        {
            var list = new List<TestManifestResource>(resources ?? Array.Empty<TestManifestResource>());
            string manifest = manifestOverride ?? BuildManifestJson(
                Veyora.Platform.Projects.ProjectPackageFormat.CurrentFormatVersion,
                Veyora.Platform.Projects.ProjectPackageFormat.ManifestKind,
                Veyora.Platform.Projects.ProjectPackageFormat.ProjectEntryName,
                projectSchemaVersion,
                Sha256Hex(projectBytes),
                projectBytes.Length,
                list);

            var items = new List<TestZipItem>
            {
                new TestZipItem(Veyora.Platform.Projects.ProjectPackageFormat.ManifestEntryName, Bytes(manifest)),
                new TestZipItem(Veyora.Platform.Projects.ProjectPackageFormat.ProjectEntryName, projectBytes)
            };
            foreach (TestManifestResource resource in list)
            {
                items.Add(new TestZipItem(resource.Path, resource.Content ?? Array.Empty<byte>()));
            }

            if (extraItems != null)
            {
                items.AddRange(extraItems);
            }

            WriteZip(packagePath, items);
        }
    }

    internal sealed class TestZipItem
    {
        internal TestZipItem(string name, byte[] content)
        {
            Name = name;
            Content = content ?? Array.Empty<byte>();
        }

        internal string Name { get; }

        internal byte[] Content { get; }
    }

    internal sealed class TestManifestResource
    {
        internal TestManifestResource(string path, string role, byte[] content)
        {
            Path = path;
            Role = role;
            Content = content ?? Array.Empty<byte>();
        }

        internal string Path { get; }

        internal string Role { get; }

        internal byte[] Content { get; }

        internal string Sha256 { get; set; }

        internal long? Size { get; set; }
    }
}
