using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Tests.Platform
{
    /// <summary>
    /// 平台与格式测试共享工具：统一 E 盘基线/临时根解析、目录清理与节点遍历，避免测试间重复实现。
    /// </summary>
    internal static class PlatformTestKit
    {
        internal const string DefaultBaselineRoot = @"E:\jst\6418-bot-work\golden-baseline";
        internal const string DefaultTempRoot = @"E:\jst\6418-bot-work\test-temp";

        /// <summary>解析旧工程基线根目录：支持 VEYORA_BASELINE，空值回退默认 E 盘基线并校验盘符。</summary>
        internal static string ResolveBaselineRoot()
        {
            string configured = Environment.GetEnvironmentVariable("VEYORA_BASELINE");
            string root = string.IsNullOrWhiteSpace(configured) ? DefaultBaselineRoot : configured.Trim();
            return EnsureOnEDrive(root, "VEYORA_BASELINE");
        }

        /// <summary>解析测试临时根目录：支持 VEYORA_TEST_TEMP_ROOT，空值回退默认 E 盘 test-temp 并校验盘符。</summary>
        internal static string ResolveTempRoot()
        {
            string configured = Environment.GetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT");
            string root = string.IsNullOrWhiteSpace(configured) ? DefaultTempRoot : configured.Trim();
            return EnsureOnEDrive(root, "VEYORA_TEST_TEMP_ROOT");
        }

        internal static string EnsureOnEDrive(string path, string source)
        {
            string fullPath = Path.GetFullPath(path);
            if (!fullPath.StartsWith(@"E:\", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(source + " 解析路径不在 E 盘：" + fullPath);
            }

            return fullPath;
        }

        internal static string CreateTempDirectory(string prefix)
        {
            string path = Path.Combine(ResolveTempRoot(), prefix + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        internal static void DeleteDirectoryIfExists(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }

        internal static IEnumerable<ProjectNode> Walk(IEnumerable<ProjectNode> nodes)
        {
            if (nodes == null)
            {
                yield break;
            }

            foreach (ProjectNode node in nodes)
            {
                yield return node;
                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    foreach (ProjectNode child in Walk(condition.Then).Concat(Walk(condition.Else)))
                    {
                        yield return child;
                    }

                    continue;
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null)
                {
                    foreach (ProjectNode child in Walk(loop.Body))
                    {
                        yield return child;
                    }
                }
            }
        }

        internal static string CreateSyntheticCircleImage(string directory, string fileName, int size, double radius)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, fileName);
            var images = new HalconImageService();
            byte[] data = new byte[size * size];
            double center = (size - 1) / 2.0;
            for (int row = 0; row < size; row++)
            {
                for (int column = 0; column < size; column++)
                {
                    double dx = column - center;
                    double dy = row - center;
                    data[row * size + column] = (byte)(Math.Sqrt(dx * dx + dy * dy) <= radius ? 180 : 30);
                }
            }

            OperationResult<HalconObjectGuard<HImage>> created = images.CreateFromMono8Buffer(data, size, size);
            Assert.IsTrue(created.IsSuccess, created.Message);
            using (HalconObjectGuard<HImage> guard = created.Value)
            {
                OperationResult written = images.WriteLosslessPng(guard.Value, path);
                Assert.IsTrue(written.IsSuccess, written.Message);
            }

            return path;
        }
    }
}
