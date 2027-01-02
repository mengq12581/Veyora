using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Veyora.Studio.Wpf.Editors.Matching
{
    /// <summary>
    /// 一条待落盘的模板暂存映射：把隔离暂存目录中的临时训练模型文件
    /// 映射到工程资源根下的目标相对模型路径（TBD-07）。
    /// </summary>
    public sealed class StagedModelMapping
    {
        /// <summary>初始化暂存映射条目。</summary>
        public StagedModelMapping(string stagedFilePath, string targetRelativeModelPath)
        {
            StagedFilePath = stagedFilePath ?? string.Empty;
            TargetRelativeModelPath = targetRelativeModelPath ?? string.Empty;
        }

        /// <summary>隔离暂存 `.shm` / `.ncm` 文件的绝对路径（位于资源根 `.staging-models/` 下）。</summary>
        public string StagedFilePath { get; }

        /// <summary>工程资源根下的目标相对模型路径（使用正斜杠分隔，如 `models/match0.shm`）。</summary>
        public string TargetRelativeModelPath { get; }
    }

    /// <summary>
    /// 模板暂存仓库（TBD-07）：全部临时训练模型只落在注入资源根下的 `.staging-models/` 隔离目录，
    /// 绝不写入系统临时目录或 C 盘，也不在三级窗口确认时直接覆盖现网 `.shm`；
    /// 仅在工程保存阶段由上层调用 <see cref="CommitStagedModels"/> 原子替换目标文件并返回需失效的最终路径。
    /// 线程规则：本类型自身不做跨线程同步，调用方在 UI/保存流程中串行使用。
    /// </summary>
    public sealed class MatchingTemplateStagingStore
    {
        /// <summary>隔离暂存目录名（位于注入的资源根下）。</summary>
        public const string StagingDirectoryName = ".staging-models";

        /// <summary>初始化模板暂存仓库。</summary>
        public MatchingTemplateStagingStore(string resourceRootDirectory)
        {
            if (string.IsNullOrWhiteSpace(resourceRootDirectory))
            {
                throw new ArgumentException("资源根目录不能为空。", nameof(resourceRootDirectory));
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(resourceRootDirectory.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new ArgumentException("资源根目录不是合法路径：" + resourceRootDirectory, nameof(resourceRootDirectory), ex);
            }

            if (!Path.IsPathRooted(fullPath))
            {
                throw new ArgumentException("资源根目录必须为绝对路径：" + resourceRootDirectory, nameof(resourceRootDirectory));
            }

            ResourceRootDirectory = TrimTrailingSeparators(fullPath);
            StagingDirectory = Path.Combine(ResourceRootDirectory, StagingDirectoryName);
        }

        /// <summary>注入的资源根目录（工程目录或测试隔离工作目录的绝对路径）。</summary>
        public string ResourceRootDirectory { get; }

        /// <summary>隔离暂存目录：`{ResourceRootDirectory}\.staging-models`。</summary>
        public string StagingDirectory { get; }

        /// <summary>创建一个会话级暂存跟踪器，用于按会话清理未提交暂存文件。</summary>
        public MatchingTemplateStagingSession CreateSession()
        {
            return new MatchingTemplateStagingSession(this);
        }

        /// <summary>
        /// 把目标相对模型路径规范化为正斜杠相对路径，拒绝绝对路径、盘符、空段与 `..` 越界。
        /// </summary>
        public static string NormalizeTargetRelativePath(string targetRelativeModelPath)
        {
            if (string.IsNullOrWhiteSpace(targetRelativeModelPath))
            {
                throw new ArgumentException("目标模型相对路径不能为空。", nameof(targetRelativeModelPath));
            }

            string trimmed = targetRelativeModelPath.Trim();
            if (Path.IsPathRooted(trimmed) || trimmed.IndexOf(':') >= 0)
            {
                throw new ArgumentException("目标模型路径必须为相对工程资源根的路径：" + targetRelativeModelPath, nameof(targetRelativeModelPath));
            }

            string unified = trimmed.Replace('\\', '/');
            string[] rawSegments = unified.Split('/');
            var segments = new List<string>(rawSegments.Length);
            for (int i = 0; i < rawSegments.Length; i++)
            {
                string segment = rawSegments[i].Trim();
                if (segment.Length == 0 || segment == "." || segment == "..")
                {
                    throw new ArgumentException("目标模型相对路径包含非法路径段：" + targetRelativeModelPath, nameof(targetRelativeModelPath));
                }

                segments.Add(segment);
            }

            if (segments.Count == 0)
            {
                throw new ArgumentException("目标模型相对路径不能为空。", nameof(targetRelativeModelPath));
            }

            return string.Join("/", segments.ToArray());
        }

        /// <summary>把目标相对模型路径解析为资源根下的最终绝对路径，并验证不越出资源根。</summary>
        public string ResolveTargetFullPath(string targetRelativeModelPath)
        {
            string normalized = NormalizeTargetRelativePath(targetRelativeModelPath);
            string combined = ResourceRootDirectory;
            string[] segments = normalized.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                combined = Path.Combine(combined, segments[i]);
            }

            string fullPath = Path.GetFullPath(combined);
            if (!IsStrictlyUnder(fullPath, ResourceRootDirectory))
            {
                throw new InvalidOperationException("目标模型路径越出工程资源根，已拒绝：" + fullPath);
            }

            return fullPath;
        }

        /// <summary>
        /// 原子提交全部暂存模型：先复制到目标同目录临时 `.tmp`，再以 `File.Replace` / `File.Move` 原子覆盖目标；
        /// 返回去重后需失效的最终绝对路径列表（供上层刷新 HalconModelCache）。暂存文件本身保留，便于保存重试或上层自行清理。
        /// </summary>
        public IReadOnlyList<string> CommitStagedModels(IEnumerable<StagedModelMapping> mappings)
        {
            if (mappings == null)
            {
                throw new ArgumentNullException(nameof(mappings));
            }

            var committedPaths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (StagedModelMapping mapping in mappings)
            {
                if (mapping == null)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(mapping.StagedFilePath))
                {
                    throw new ArgumentException("暂存模型文件路径不能为空。", nameof(mappings));
                }

                string stagedFullPath = Path.GetFullPath(mapping.StagedFilePath.Trim());
                if (!File.Exists(stagedFullPath))
                {
                    throw new FileNotFoundException("暂存模板文件不存在，无法提交：" + stagedFullPath, stagedFullPath);
                }

                string targetFullPath = ResolveTargetFullPath(mapping.TargetRelativeModelPath);
                string targetDirectory = Path.GetDirectoryName(targetFullPath);
                if (!string.IsNullOrEmpty(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                string tempPath = targetFullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(stagedFullPath, tempPath, true);
                    if (File.Exists(targetFullPath))
                    {
                        File.Replace(tempPath, targetFullPath, null);
                    }
                    else
                    {
                        File.Move(tempPath, targetFullPath);
                    }
                }
                catch (Exception ex)
                {
                    TryDeleteFileQuietly(tempPath, "清理原子提交临时文件失败：" + tempPath);
                    Trace.TraceWarning("原子提交模板暂存文件失败（{0} -> {1}）：{2}", stagedFullPath, targetFullPath, ex.Message);
                    throw;
                }

                if (seen.Add(targetFullPath))
                {
                    committedPaths.Add(targetFullPath);
                }
            }

            return new ReadOnlyCollection<string>(committedPaths);
        }

        /// <summary>安全删除位于隔离暂存目录下的单个暂存文件；越出暂存目录的路径一律拒绝删除。</summary>
        public void DeleteStagedFile(string stagedFilePath)
        {
            if (string.IsNullOrWhiteSpace(stagedFilePath))
            {
                return;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(stagedFilePath.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                Trace.TraceWarning("忽略非法暂存文件路径（{0}）：{1}", stagedFilePath, ex.Message);
                return;
            }

            if (!IsUnderStagingDirectory(fullPath))
            {
                Trace.TraceWarning("拒绝删除隔离暂存目录之外的路径：{0}", fullPath);
                return;
            }

            TryDeleteFileQuietly(fullPath, "删除暂存模板文件失败：" + fullPath);
        }

        /// <summary>判断给定绝对路径是否位于当前仓库的隔离暂存目录下。</summary>
        public bool IsUnderStagingDirectory(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return false;
            }

            string normalized;
            try
            {
                normalized = Path.GetFullPath(fullPath.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                Trace.TraceWarning("解析暂存路径失败（{0}）：{1}", fullPath, ex.Message);
                return false;
            }

            return IsStrictlyUnder(normalized, StagingDirectory);
        }

        /// <summary>分配一个位于隔离暂存目录下的唯一暂存模型路径（不创建文件）。</summary>
        internal string AllocateStagedFilePath(string nodeId, string extension)
        {
            Directory.CreateDirectory(StagingDirectory);
            string safeNodeId = SanitizeFileNameSegment(nodeId, "matching");
            string normalizedExtension = NormalizeExtension(extension, ".shm");
            string fileName = safeNodeId + "_" + Guid.NewGuid().ToString("N") + normalizedExtension;
            return Path.Combine(StagingDirectory, fileName);
        }

        internal static string NormalizeExtension(string extension, string fallback)
        {
            string candidate = string.IsNullOrWhiteSpace(extension) ? fallback : extension.Trim();
            if (!candidate.StartsWith(".", StringComparison.Ordinal))
            {
                candidate = "." + candidate;
            }

            string body = candidate.Substring(1);
            if (body.Length == 0)
            {
                return fallback;
            }

            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                bool allowed = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
                if (!allowed)
                {
                    return fallback;
                }
            }

            return candidate.ToLowerInvariant();
        }

        internal static string SanitizeFileNameSegment(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }

            string trimmed = value.Trim();
            var builder = new StringBuilder(trimmed.Length);
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                bool allowed = (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c == '-'
                    || c == '_';
                builder.Append(allowed ? c : '_');
            }

            string result = builder.ToString().Trim('_', '-');
            if (result.Length == 0)
            {
                return fallback;
            }

            return result.Length > 40 ? result.Substring(0, 40) : result;
        }

        private static bool IsStrictlyUnder(string candidateFullPath, string rootFullPath)
        {
            string candidate = TrimTrailingSeparators(Path.GetFullPath(candidateFullPath));
            string root = TrimTrailingSeparators(Path.GetFullPath(rootFullPath));
            if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return candidate.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static string TrimTrailingSeparators(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            string trimmed = path.TrimEnd('\\', '/');
            if (trimmed.Length == 2 && trimmed[1] == ':')
            {
                return trimmed + "\\";
            }

            return trimmed;
        }

        private static void TryDeleteFileQuietly(string path, string warning)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException ex)
            {
                Trace.TraceWarning("{0}：{1}", warning, ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                Trace.TraceWarning("{0}：{1}", warning, ex.Message);
            }
        }
    }

    /// <summary>
    /// 会话级暂存跟踪器：登记本会话分配的未提交暂存 `.shm` 文件与已确认待落盘映射。
    /// 三级窗口取消调用 <see cref="DeleteUncommittedStagedFile"/> 立即删除本次新建的暂存文件；
    /// 二级编辑器释放时 <see cref="Dispose"/> 只清理仍未交接的暂存文件，
    /// 已通过 <see cref="RegisterMapping"/> 交接给调用方（工程待保存队列）的映射仍由调用方持有并在保存时原子提交。
    /// </summary>
    public sealed class MatchingTemplateStagingSession : IDisposable
    {
        private readonly MatchingTemplateStagingStore _store;
        private readonly List<string> _uncommittedFiles = new List<string>();
        private readonly List<StagedModelMapping> _pendingMappings = new List<StagedModelMapping>();

        internal MatchingTemplateStagingSession(MatchingTemplateStagingStore store)
        {
            if (store == null)
            {
                throw new ArgumentNullException(nameof(store));
            }

            _store = store;
        }

        /// <summary>所属模板暂存仓库。</summary>
        public MatchingTemplateStagingStore Store
        {
            get { return _store; }
        }

        /// <summary>本会话已分配但尚未交接的暂存文件路径（只读快照）。</summary>
        public IReadOnlyList<string> UncommittedStagedFiles
        {
            get { return new ReadOnlyCollection<string>(new List<string>(_uncommittedFiles)); }
        }

        /// <summary>本会话已确认并登记的待落盘暂存映射（按登记顺序，同一目标只保留最新一条）。</summary>
        public IReadOnlyList<StagedModelMapping> PendingMappings
        {
            get { return new ReadOnlyCollection<StagedModelMapping>(new List<StagedModelMapping>(_pendingMappings)); }
        }

        /// <summary>
        /// 在隔离暂存目录分配一个新的暂存模型路径并登记为本会话未提交文件（不创建文件）。
        /// </summary>
        public string AllocateStagedFilePath(string nodeId, string extension = ".shm")
        {
            string path = _store.AllocateStagedFilePath(nodeId, extension);
            _uncommittedFiles.Add(path);
            return path;
        }

        /// <summary>立即删除本次三级窗口新建的未提交暂存文件并从本会话移除跟踪（取消 / X 使用）。</summary>
        public void DeleteUncommittedStagedFile(string stagedFilePath)
        {
            if (string.IsNullOrWhiteSpace(stagedFilePath))
            {
                return;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(stagedFilePath.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                Trace.TraceWarning("忽略非法暂存文件路径（{0}）：{1}", stagedFilePath, ex.Message);
                return;
            }

            _store.DeleteStagedFile(fullPath);
            RemoveUncommitted(fullPath);
        }

        /// <summary>
        /// 登记一条待落盘映射：三级窗口点击「确定」后把暂存文件交给工程待保存队列（此时仍不覆盖现网 `.shm`）。
        /// 同一目标相对路径重复登记时以最新暂存文件为准，并清理被替代的旧暂存文件。
        /// </summary>
        public void RegisterMapping(string stagedFilePath, string targetRelativeModelPath)
        {
            if (string.IsNullOrWhiteSpace(stagedFilePath))
            {
                throw new ArgumentException("暂存模型文件路径不能为空。", nameof(stagedFilePath));
            }

            string stagedFullPath = Path.GetFullPath(stagedFilePath.Trim());
            if (!_store.IsUnderStagingDirectory(stagedFullPath))
            {
                throw new ArgumentException("暂存模型文件必须位于隔离暂存目录下：" + stagedFullPath, nameof(stagedFilePath));
            }

            string targetRelative = MatchingTemplateStagingStore.NormalizeTargetRelativePath(targetRelativeModelPath);
            for (int i = _pendingMappings.Count - 1; i >= 0; i--)
            {
                StagedModelMapping existing = _pendingMappings[i];
                if (!string.Equals(existing.TargetRelativeModelPath, targetRelative, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _pendingMappings.RemoveAt(i);
                if (!string.Equals(existing.StagedFilePath, stagedFullPath, StringComparison.OrdinalIgnoreCase))
                {
                    _store.DeleteStagedFile(existing.StagedFilePath);
                }
            }

            RemoveUncommitted(stagedFullPath);
            _pendingMappings.Add(new StagedModelMapping(stagedFullPath, targetRelative));
        }

        /// <summary>清理本会话全部尚未交接的暂存文件（二级编辑器取消 / 释放时使用）。</summary>
        public void DiscardUncommitted()
        {
            var snapshot = new List<string>(_uncommittedFiles);
            _uncommittedFiles.Clear();
            for (int i = 0; i < snapshot.Count; i++)
            {
                _store.DeleteStagedFile(snapshot[i]);
            }
        }

        /// <summary>清理本会话已登记但尚未落盘的暂存映射文件（工程放弃/关闭未保存草稿时由上层调用）。</summary>
        public void DiscardPendingMappings()
        {
            var snapshot = new List<StagedModelMapping>(_pendingMappings);
            _pendingMappings.Clear();
            for (int i = 0; i < snapshot.Count; i++)
            {
                _store.DeleteStagedFile(snapshot[i].StagedFilePath);
            }
        }

        /// <summary>显式丢弃本会话全部未提交与待落盘暂存文件（显式取消场景）。</summary>
        public void Discard()
        {
            DiscardUncommitted();
            DiscardPendingMappings();
        }

        /// <summary>释放会话：仅清理未交接的暂存文件；已交接的待落盘映射保留给工程保存队列。</summary>
        public void Dispose()
        {
            DiscardUncommitted();
        }

        private void RemoveUncommitted(string fullPath)
        {
            for (int i = _uncommittedFiles.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_uncommittedFiles[i], fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    _uncommittedFiles.RemoveAt(i);
                }
            }
        }
    }
}
