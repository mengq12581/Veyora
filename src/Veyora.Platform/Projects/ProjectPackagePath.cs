using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Veyora.Platform.Projects
{
    /// <summary>
    /// 工程包内相对路径、摘要与文件锁辅助：统一校验正斜杠相对路径、防路径越界、
    /// 计算 SHA-256 并识别文件被独占锁定的 IO 异常。
    /// </summary>
    internal static class ProjectPackagePath
    {
        private const int MaxRelativePathLength = 240;

        private static readonly string[] ReservedDeviceNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private static readonly char[] ForbiddenNameChars = { '<', '>', ':', '"', '|', '?', '*' };

        /// <summary>校验包内相对路径语法：仅允许正斜杠分段、拒绝越界/盘符/保留设备名/控制字符。</summary>
        internal static bool TryValidateRelativePath(string relativePath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                error = "相对路径不能为空。";
                return false;
            }

            if (relativePath.Length > MaxRelativePathLength)
            {
                error = "相对路径过长：" + relativePath;
                return false;
            }

            if (relativePath[0] == '/' || relativePath[0] == '\\')
            {
                error = "相对路径不得以根分隔符开头：" + relativePath;
                return false;
            }

            if (relativePath.IndexOf('\\') >= 0)
            {
                error = "相对路径必须统一使用 '/' 分隔：" + relativePath;
                return false;
            }

            if (relativePath.EndsWith("/", StringComparison.Ordinal))
            {
                error = "相对路径不得为目录或以分隔符结尾：" + relativePath;
                return false;
            }

            foreach (char ch in relativePath)
            {
                if (ch < 0x20 || ch == 0x7F)
                {
                    error = "相对路径包含控制字符：" + relativePath;
                    return false;
                }
            }

            if (relativePath.IndexOfAny(ForbiddenNameChars) >= 0)
            {
                error = "相对路径包含非法字符：" + relativePath;
                return false;
            }

            string[] segments = relativePath.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i];
                if (segment.Length == 0)
                {
                    error = "相对路径包含空分段：" + relativePath;
                    return false;
                }

                if (string.Equals(segment, ".", StringComparison.Ordinal) || string.Equals(segment, "..", StringComparison.Ordinal))
                {
                    error = "相对路径不得包含 . 或 .. 分段：" + relativePath;
                    return false;
                }

                if (!string.Equals(segment, segment.Trim(), StringComparison.Ordinal) || segment.EndsWith(".", StringComparison.Ordinal))
                {
                    error = "路径分段不得以空白或句点结尾：" + relativePath;
                    return false;
                }

                if (IsReservedDeviceName(segment))
                {
                    error = "相对路径包含 Windows 保留设备名：" + relativePath;
                    return false;
                }
            }

            return true;
        }

        /// <summary>校验资源路径语法与角色前缀是否匹配（模型必须在 models/ 下，标定必须在 calibrations/ 下）。</summary>
        internal static bool IsPathAllowedForRole(string relativePath, string role)
        {
            if (string.Equals(role, ProjectPackageFormat.RoleModel, StringComparison.Ordinal))
            {
                return relativePath != null
                    && relativePath.StartsWith("models/", StringComparison.Ordinal)
                    && relativePath.Length > "models/".Length;
            }

            if (string.Equals(role, ProjectPackageFormat.RoleCalibration, StringComparison.Ordinal))
            {
                return relativePath != null
                    && relativePath.StartsWith("calibrations/", StringComparison.Ordinal)
                    && relativePath.Length > "calibrations/".Length;
            }

            return false;
        }

        /// <summary>把已验证的相对路径安全合并到根目录下，结果必须位于根目录内部。</summary>
        internal static string CombineUnderRoot(string rootDirectory, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
            {
                throw new ArgumentException("根目录不能为空。", nameof(rootDirectory));
            }

            string rootFull = Path.GetFullPath(rootDirectory);
            string combined = Path.GetFullPath(Path.Combine(rootFull, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            string prefix = rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || combined.Length <= prefix.Length)
            {
                throw new ProjectPackageException(ProjectPackageErrorCodes.PathInvalid, "路径越界，拒绝访问资源根之外的位置：" + relativePath);
            }

            return combined;
        }

        /// <summary>计算字节内容的大写十六进制 SHA-256。</summary>
        internal static string ComputeSha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(data ?? Array.Empty<byte>()));
            }
        }

        /// <summary>计算下载摘要的大写十六进制文本。</summary>
        internal static string ToHex(byte[] hash)
        {
            var builder = new StringBuilder(hash.Length * 2);
            foreach (byte value in hash)
            {
                builder.Append(value.ToString("X2", CultureInfo.InvariantCulture));
            }

            return builder.ToString();
        }

        /// <summary>校验 64 位十六进制摘要文本并统一为大写。</summary>
        internal static bool TryNormalizeSha256(string value, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string trimmed = value.Trim();
            if (trimmed.Length != 64)
            {
                return false;
            }

            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
                if (!hex)
                {
                    return false;
                }
            }

            normalized = trimmed.ToUpperInvariant();
            return true;
        }

        /// <summary>判断 IO 异常是否为文件被其他进程独占锁定（共享冲突/锁冲突）。</summary>
        internal static bool IsLocked(IOException exception)
        {
            if (exception == null)
            {
                return false;
            }

            int code = exception.HResult & 0xFFFF;
            return code == 32 || code == 33;
        }

        private static bool IsReservedDeviceName(string segment)
        {
            int dot = segment.IndexOf('.');
            string stem = dot >= 0 ? segment.Substring(0, dot) : segment;
            for (int i = 0; i < ReservedDeviceNames.Length; i++)
            {
                if (string.Equals(stem, ReservedDeviceNames[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
