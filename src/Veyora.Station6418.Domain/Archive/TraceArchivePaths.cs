using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Veyora.Station6418.Domain.Archive
{
    /// <summary>
    /// 归档路径与时间口径的集中实现：目录分段一律加下划线前缀、替换非法字符并截断 35 字符，
    /// 解析索引中的相对目录时严格校验不得逃逸出归档根目录。
    /// </summary>
    internal static class TraceArchivePaths
    {
        /// <summary>单个路径分段允许保留的最大原始字符数（不计前缀下划线）。</summary>
        internal const int MaxSegmentLength = 35;

        private const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff";

        /// <summary>
        /// 按旧版口径生成安全目录分段：<c>"_" + 前 35 字符（非法字符替换为 '_'）</c>，并去除末尾点与空格。
        /// 前缀下划线保证结果既不会是 "." 也不会是 ".."，无法形成路径穿越。
        /// </summary>
        internal static string Segment(string value)
        {
            string text = value ?? string.Empty;
            char[] illegal = Path.GetInvalidFileNameChars();
            int length = Math.Min(text.Length, MaxSegmentLength);
            StringBuilder builder = new StringBuilder(length + 1);
            builder.Append('_');
            for (int i = 0; i < length; i++)
            {
                char c = text[i];
                builder.Append(Array.IndexOf(illegal, c) >= 0 ? '_' : c);
            }

            return builder.ToString().TrimEnd('.', ' ');
        }

        /// <summary>生成轮次相对目录：<c>yyyyMMdd/_Product/_Serial/HHmmssfff_RunId</c>。</summary>
        internal static string BuildRunFolder(DateTime startedLocal, string product, string serial, string runId)
        {
            return Path.Combine(
                startedLocal.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                Segment(product),
                Segment(serial),
                startedLocal.ToString("HHmmssfff", CultureInfo.InvariantCulture) + "_" + runId);
        }

        /// <summary>
        /// 将相对路径解析到归档根目录下；拒绝绝对路径与任何逃逸根目录的组合。
        /// </summary>
        internal static string ResolveUnderRoot(string root, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                throw new InvalidDataException("归档根目录为空");
            }

            if (string.IsNullOrWhiteSpace(relativePath))
            {
                throw new InvalidDataException("归档路径为空");
            }

            try
            {
                if (Path.IsPathRooted(relativePath))
                {
                    throw new InvalidDataException("归档路径异常");
                }

                // 盘符根 "E:\\" 直接 TrimEnd 会退化为 "E:"，必须先带分隔符拼出 prefix 再与相对路径组合，
                // 否则 Path.Combine("E:", relative) 会变成盘符相对路径而受当前目录影响。
                string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string prefix = fullRoot + Path.DirectorySeparatorChar;
                string fullPath = Path.GetFullPath(Path.Combine(prefix, relativePath));
                if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("归档路径异常");
                }

                return fullPath;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("归档路径异常", ex);
            }
            catch (NotSupportedException ex)
            {
                throw new InvalidDataException("归档路径异常", ex);
            }
            catch (PathTooLongException ex)
            {
                throw new InvalidDataException("归档路径异常", ex);
            }
        }

        /// <summary>校验轮次标识仅含字母、数字、下划线与连字符，避免影响目录名。</summary>
        internal static bool IsSafeRunId(string runId)
        {
            if (string.IsNullOrWhiteSpace(runId) || runId.Length > 64)
            {
                return false;
            }

            for (int i = 0; i < runId.Length; i++)
            {
                char c = runId[i];
                bool isDigit = c >= '0' && c <= '9';
                bool isLetter = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
                if (!isDigit && !isLetter && c != '_' && c != '-')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>索引与 result.json 统一时间格式（本地时间，毫秒精度，可按字符串比较范围）。</summary>
        internal static string FormatTime(DateTime localTime)
        {
            return localTime.ToString(TimeFormat, CultureInfo.InvariantCulture);
        }
    }
}
