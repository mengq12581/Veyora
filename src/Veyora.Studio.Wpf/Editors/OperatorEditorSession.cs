using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors
{
    /// <summary>
    /// 节点深拷贝工具：把节点连同 Parameters、ModelPath、CalibrationRef、IsEnabled、Name、Id
    /// 以及条件/循环子结构完整复制为彼此隔离的实例，供草稿、基线与试算流程克隆共用。
    /// </summary>
    internal static class OperatorNodeClone
    {
        /// <summary>深拷贝节点及其子树；source 为 null 时返回 null。</summary>
        public static ProjectNode CloneNode(ProjectNode source)
        {
            if (source == null)
            {
                return null;
            }

            var condition = source as ConditionBlockNode;
            if (condition != null)
            {
                var clonedCondition = new ConditionBlockNode
                {
                    Id = condition.Id,
                    ToolTypeId = condition.ToolTypeId,
                    Name = condition.Name,
                    IsEnabled = condition.IsEnabled,
                    Parameters = CloneParameters(condition.Parameters),
                    ModelPath = condition.ModelPath,
                    CalibrationRef = condition.CalibrationRef,
                    ElseMarker = CloneBranch(condition.ElseMarker)
                };
                CopyChildren(condition.Then, clonedCondition.Then);
                CopyChildren(condition.Else, clonedCondition.Else);
                return clonedCondition;
            }

            var loop = source as LoopBlockNode;
            if (loop != null)
            {
                var clonedLoop = new LoopBlockNode
                {
                    Id = loop.Id,
                    ToolTypeId = loop.ToolTypeId,
                    Name = loop.Name,
                    IsEnabled = loop.IsEnabled,
                    Parameters = CloneParameters(loop.Parameters),
                    ModelPath = loop.ModelPath,
                    CalibrationRef = loop.CalibrationRef
                };
                CopyChildren(loop.Body, clonedLoop.Body);
                return clonedLoop;
            }

            return new ProjectNode
            {
                Id = source.Id,
                ToolTypeId = source.ToolTypeId,
                Name = source.Name,
                IsEnabled = source.IsEnabled,
                Parameters = CloneParameters(source.Parameters),
                ModelPath = source.ModelPath,
                CalibrationRef = source.CalibrationRef
            };
        }

        /// <summary>
        /// 将 source 的字段值原位写入 target（保持 target 实例引用不变，供草稿重置与基线刷新使用）。
        /// </summary>
        public static void CopyNodeValues(ProjectNode source, ProjectNode target)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (target == null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            target.Id = source.Id;
            target.ToolTypeId = source.ToolTypeId;
            target.Name = source.Name;
            target.IsEnabled = source.IsEnabled;
            target.ModelPath = source.ModelPath;
            target.CalibrationRef = source.CalibrationRef;
            target.Parameters = CloneParameters(source.Parameters);

            var sourceCondition = source as ConditionBlockNode;
            var targetCondition = target as ConditionBlockNode;
            if (sourceCondition != null && targetCondition != null)
            {
                CopyChildrenInPlace(sourceCondition.Then, targetCondition.Then);
                CopyChildrenInPlace(sourceCondition.Else, targetCondition.Else);
                targetCondition.ElseMarker = CloneBranch(sourceCondition.ElseMarker);
            }

            var sourceLoop = source as LoopBlockNode;
            var targetLoop = target as LoopBlockNode;
            if (sourceLoop != null && targetLoop != null)
            {
                CopyChildrenInPlace(sourceLoop.Body, targetLoop.Body);
            }
        }

        /// <summary>
        /// 精确比较节点核心字段与子树内容：Parameters 使用 JToken.DeepEquals，
        /// ModelPath / CalibrationRef / IsEnabled / Name / Id / ToolTypeId 使用 Ordinal 比对。
        /// </summary>
        public static bool NodeContentsEqual(ProjectNode left, ProjectNode right)
        {
            if (ReferenceEquals(left, right))
            {
                return true;
            }

            if (left == null || right == null)
            {
                return false;
            }

            if (!string.Equals(left.Id, right.Id, StringComparison.Ordinal)
                || !string.Equals(left.ToolTypeId, right.ToolTypeId, StringComparison.Ordinal)
                || !string.Equals(left.Name, right.Name, StringComparison.Ordinal)
                || left.IsEnabled != right.IsEnabled
                || !string.Equals(left.ModelPath, right.ModelPath, StringComparison.Ordinal)
                || !string.Equals(left.CalibrationRef, right.CalibrationRef, StringComparison.Ordinal))
            {
                return false;
            }

            if (!JToken.DeepEquals(left.Parameters, right.Parameters))
            {
                return false;
            }

            var leftCondition = left as ConditionBlockNode;
            var rightCondition = right as ConditionBlockNode;
            if ((leftCondition == null) != (rightCondition == null))
            {
                return false;
            }

            if (leftCondition != null)
            {
                if (!BranchEqual(leftCondition.ElseMarker, rightCondition.ElseMarker)
                    || !NodeListEqual(leftCondition.Then, rightCondition.Then)
                    || !NodeListEqual(leftCondition.Else, rightCondition.Else))
                {
                    return false;
                }
            }

            var leftLoop = left as LoopBlockNode;
            var rightLoop = right as LoopBlockNode;
            if ((leftLoop == null) != (rightLoop == null))
            {
                return false;
            }

            if (leftLoop != null && !NodeListEqual(leftLoop.Body, rightLoop.Body))
            {
                return false;
            }

            return true;
        }

        private static JObject CloneParameters(JObject parameters)
        {
            return parameters == null ? null : (JObject)parameters.DeepClone();
        }

        private static BranchInfo CloneBranch(BranchInfo branch)
        {
            if (branch == null)
            {
                return null;
            }

            return new BranchInfo
            {
                Name = branch.Name,
                IsEnabled = branch.IsEnabled,
                Parameters = CloneParameters(branch.Parameters)
            };
        }

        private static bool BranchEqual(BranchInfo left, BranchInfo right)
        {
            if (ReferenceEquals(left, right))
            {
                return true;
            }

            if (left == null || right == null)
            {
                return false;
            }

            return string.Equals(left.Name, right.Name, StringComparison.Ordinal)
                && left.IsEnabled == right.IsEnabled
                && JToken.DeepEquals(left.Parameters, right.Parameters);
        }

        private static bool NodeListEqual(IList<ProjectNode> left, IList<ProjectNode> right)
        {
            int leftCount = left == null ? 0 : left.Count;
            int rightCount = right == null ? 0 : right.Count;
            if (leftCount != rightCount)
            {
                return false;
            }

            for (int i = 0; i < leftCount; i++)
            {
                if (!NodeContentsEqual(left[i], right[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static void CopyChildren(IList<ProjectNode> source, List<ProjectNode> target)
        {
            target.Clear();
            if (source == null)
            {
                return;
            }

            for (int i = 0; i < source.Count; i++)
            {
                ProjectNode child = source[i];
                if (child != null)
                {
                    target.Add(CloneNode(child));
                }
            }
        }

        private static void CopyChildrenInPlace(IList<ProjectNode> source, List<ProjectNode> target)
        {
            target.Clear();
            if (source == null)
            {
                return;
            }

            for (int i = 0; i < source.Count; i++)
            {
                ProjectNode child = source[i];
                if (child != null)
                {
                    target.Add(CloneNode(child));
                }
            }
        }
    }

    /// <summary>
    /// 单个算子编辑器事务会话：持有与原节点完全隔离的深拷贝草稿、基线快照与编辑器实例，
    /// 负责脏状态检测、三级子草稿提交（TBD-07）、全量校验后原子写回（TBD-29 确定）与幂等丢弃。
    /// 线程规则：会话与编辑器仅在 UI/STA 线程操作，本类型自身不做跨线程同步。
    /// </summary>
    public sealed class OperatorEditorSession : IDisposable
    {
        private readonly ProjectNode _baseline;
        private readonly ProjectNode _draft;
        private OperatorEditorContext _context;
        private readonly List<string> _pendingModelPaths = new List<string>();

        private IStudioOperatorEditor _editor;
        private OperatorEditorValidationSummary _lastValidation = OperatorEditorValidationSummary.Valid;
        private bool _isDirty;
        private bool _isReadOnly;
        private string _readOnlyReason;
        private bool _disposed;

        /// <summary>
        /// 打开一次事务会话：从目标节点深拷贝出基线快照与独立草稿节点，并构建编辑器初始化上下文。
        /// 编辑器实例由 <see cref="AttachEditor"/> 挂载（无工厂降级或工厂异常时由协调器挂载只读兜底）。
        /// </summary>
        public OperatorEditorSession(
            string flowName,
            ProjectNode targetNode,
            bool isReadOnly = false,
            string readOnlyReason = null,
            VisionToolDescriptor descriptor = null,
            Func<string, int, IReadOnlyList<object>> resolveLinkCandidates = null)
        {
            if (targetNode == null)
            {
                throw new ArgumentNullException(nameof(targetNode));
            }

            FlowName = flowName ?? string.Empty;
            ToolTypeId = targetNode.ToolTypeId ?? string.Empty;
            NodeId = FlowNodeIdentity.GetRuntimeKey(targetNode);
            _isReadOnly = isReadOnly;
            _readOnlyReason = isReadOnly ? (readOnlyReason ?? string.Empty) : string.Empty;
            _baseline = OperatorNodeClone.CloneNode(targetNode);
            _draft = OperatorNodeClone.CloneNode(targetNode);
            _context = new OperatorEditorContext(
                FlowName,
                NodeId,
                targetNode.Name ?? string.Empty,
                ToolTypeId,
                descriptor != null ? descriptor.DisplayName : ToolTypeId,
                _isReadOnly,
                _readOnlyReason,
                _draft,
                descriptor,
                OnDraftMutated,
                resolveLinkCandidates,
                ApplySubDraft);
            _isDirty = RefreshDirtyStateCore();
        }

        /// <summary>所属流程名。</summary>
        public string FlowName { get; }

        /// <summary>节点运行时标识（v3 为持久 ID，legacy 回退显示名）。</summary>
        public string NodeId { get; }

        /// <summary>稳定工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>是否只读（只读保护工程或无工厂降级时为 true，禁止子草稿写入、试算与提交）。</summary>
        public bool IsReadOnly
        {
            get { return _isReadOnly; }
        }

        /// <summary>只读原因说明；非只读时为空字符串。</summary>
        public string ReadOnlyReason
        {
            get { return _readOnlyReason; }
        }

        /// <summary>与原节点完全隔离的深拷贝草稿节点（编辑器直接编辑该实例）。</summary>
        public ProjectNode DraftNode
        {
            get { return _draft; }
        }

        /// <summary>编辑器初始化上下文（DraftNode 与本会话草稿为同一实例）。</summary>
        public OperatorEditorContext Context
        {
            get { return _context; }
        }

        /// <summary>已挂载的编辑器实例（未调用 <see cref="AttachEditor"/> 前为 null）。</summary>
        public IStudioOperatorEditor Editor
        {
            get { return _editor; }
        }

        /// <summary>
        /// 草稿相对基线快照是否存在未提交改动：Parameters 用 JToken.DeepEquals 比对，
        /// ModelPath / CalibrationRef / IsEnabled / Name / Id 精确比对。
        /// </summary>
        public bool IsDirty
        {
            get { return _isDirty; }
        }

        /// <summary>最近一次校验汇总（初始为 Valid）。</summary>
        public OperatorEditorValidationSummary LastValidation
        {
            get { return _lastValidation; }
        }

        /// <summary>
        /// 待失效模型路径清单（TBD-07 三级子草稿登记）：仅在工程保存成功后由上层消费以刷新模型缓存，
        /// 本会话不改写磁盘、不直接调用缓存。
        /// </summary>
        public IReadOnlyList<string> PendingModelInvalidationPaths
        {
            get { return new ReadOnlyCollection<string>(new List<string>(_pendingModelPaths)); }
        }

        /// <summary>
        /// 挂载由工厂创建或只读兜底的编辑器实例；仅允许挂载一次且必须在编辑器打开阶段完成。
        /// </summary>
        public void AttachEditor(IStudioOperatorEditor editor)
        {
            ThrowIfDisposed();
            if (editor == null)
            {
                throw new ArgumentNullException(nameof(editor));
            }

            if (_editor != null)
            {
                throw new InvalidOperationException("当前编辑器会话已挂载编辑器实例，禁止重复挂载。");
            }

            _editor = editor;
        }

        /// <summary>刷新脏状态（重算基线快照与当前草稿的差异）并返回结果。</summary>
        public bool RefreshDirtyState()
        {
            ThrowIfDisposed();
            return RefreshDirtyStateCore();
        }

        /// <summary>
        /// TBD-07：三级子编辑器点击「确定」后仅把改动提交到本二级草稿（更新草稿、登记待失效模型路径并标脏），
        /// 绝不修改原节点、绝不覆盖磁盘模型文件。只读会话拒绝写入。
        /// </summary>
        public void ApplySubDraft(Action<ProjectNode> applyToDraft, string pendingModelPathToInvalidate = null)
        {
            ThrowIfDisposed();
            if (applyToDraft == null)
            {
                throw new ArgumentNullException(nameof(applyToDraft));
            }

            if (_isReadOnly)
            {
                throw new InvalidOperationException("当前编辑器处于只读模式，禁止提交子草稿：" + _readOnlyReason);
            }

            try
            {
                applyToDraft(_draft);
            }
            finally
            {
                RefreshDirtyStateCore();
            }

            if (!string.IsNullOrWhiteSpace(pendingModelPathToInvalidate))
            {
                string normalizedPath = pendingModelPathToInvalidate.Trim();
                if (!ContainsOrdinal(_pendingModelPaths, normalizedPath))
                {
                    _pendingModelPaths.Add(normalizedPath);
                }
            }

            ReloadEditorFromDraft();
        }

        /// <summary>重置二级草稿到打开时的基线快照（原位还原草稿字段，清空待失效登记与校验结果并刷新编辑器）。</summary>
        public void ResetDraft()
        {
            ThrowIfDisposed();
            OperatorNodeClone.CopyNodeValues(_baseline, _draft);
            _pendingModelPaths.Clear();
            _lastValidation = OperatorEditorValidationSummary.Valid;
            RefreshDirtyStateCore();
            ReloadEditorFromDraft();
        }

        /// <summary>
        /// TBD-29「确定」：先执行全量校验并把编辑器界面状态同步到草稿；
        /// 只读模式、校验存在错误或目标不匹配时返回 false 且原节点零改动；
        /// 校验全部通过后才把草稿字段原子写回原节点并清除脏状态。
        /// </summary>
        public bool TryCommitToTarget(ProjectNode liveTargetNode, out OperatorEditorValidationSummary validation)
        {
            ThrowIfDisposed();
            if (liveTargetNode == null)
            {
                throw new ArgumentNullException(nameof(liveTargetNode));
            }

            if (_isReadOnly)
            {
                validation = CreateFailure("OPERATOR_EDITOR_READ_ONLY", "当前编辑器处于只读模式，禁止提交修改：" + _readOnlyReason);
                _lastValidation = validation;
                return false;
            }

            if (_editor == null)
            {
                throw new InvalidOperationException("编辑器实例尚未挂载，无法执行校验提交。");
            }

            if (!TargetMatches(liveTargetNode))
            {
                validation = CreateFailure("OPERATOR_EDITOR_TARGET_MISMATCH", "目标节点与编辑器会话的节点身份不一致，已拒绝提交。");
                _lastValidation = validation;
                return false;
            }

            OperatorEditorValidationSummary result = _editor.ValidateAndSyncToDraft(_draft);
            RefreshDirtyStateCore();
            if (result == null)
            {
                validation = CreateFailure("OPERATOR_EDITOR_VALIDATION_NULL", "编辑器校验未返回结果，已按校验失败处理并拒绝提交。");
                _lastValidation = validation;
                return false;
            }

            _lastValidation = result;
            if (!result.IsValid)
            {
                validation = result;
                return false;
            }

            // 原子写回：先完成可能失败的对象深拷贝，再统一赋值，避免半写入状态。
            JObject parametersCopy = _draft.Parameters == null ? new JObject() : (JObject)_draft.Parameters.DeepClone();
            liveTargetNode.Id = _draft.Id;
            liveTargetNode.Name = _draft.Name;
            liveTargetNode.IsEnabled = _draft.IsEnabled;
            liveTargetNode.ModelPath = _draft.ModelPath;
            liveTargetNode.CalibrationRef = _draft.CalibrationRef;
            liveTargetNode.Parameters = parametersCopy;

            // 提交成功后基线对齐到已提交草稿，脏状态随之清零（供协调器无询问直接关闭）。
            OperatorNodeClone.CopyNodeValues(_draft, _baseline);
            RefreshDirtyStateCore();
            validation = result;
            return true;
        }

        /// <summary>
        /// 内部使用：编辑器和工厂全部失败降级为只读兜底时，把尚未挂载编辑器的会话切换为只读。
        /// 已挂载编辑器后禁止切换，避免出现可写编辑器与只读标记不一致的中间态。
        /// </summary>
        internal void MarkReadOnlyFallback(string reason)
        {
            ThrowIfDisposed();
            if (_editor != null)
            {
                throw new InvalidOperationException("编辑器已挂载，不能再切换为只读兜底状态。");
            }

            if (_isReadOnly)
            {
                return;
            }

            _isReadOnly = true;
            _readOnlyReason = reason ?? string.Empty;
            // 上下文只读标记同步更新（共享同一草稿实例与委托），保证编辑器看到的能力视图与会话状态一致。
            _context = _context.WithReadOnly(true, _readOnlyReason);
        }

        /// <summary>显式丢弃草稿并幂等释放编辑器资源；原节点零改动，重复调用安全。</summary>
        public void Discard()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            IStudioOperatorEditor editor = _editor;
            _editor = null;
            try
            {
                if (editor != null)
                {
                    editor.Dispose();
                }
            }
            finally
            {
                _pendingModelPaths.Clear();
                OperatorNodeClone.CopyNodeValues(_baseline, _draft);
                _lastValidation = OperatorEditorValidationSummary.Valid;
                _isDirty = false;
            }
        }

        /// <summary>释放会话（等价于 <see cref="Discard"/>），重复调用幂等安全。</summary>
        public void Dispose()
        {
            Discard();
        }

        private void OnDraftMutated()
        {
            if (_disposed)
            {
                return;
            }

            RefreshDirtyStateCore();
        }

        private bool RefreshDirtyStateCore()
        {
            _isDirty = !OperatorNodeClone.NodeContentsEqual(_baseline, _draft);
            return _isDirty;
        }

        private void ReloadEditorFromDraft()
        {
            if (_editor != null)
            {
                _editor.ReloadFromDraft(_draft);
            }
        }

        private bool TargetMatches(ProjectNode liveTargetNode)
        {
            if (!string.Equals(liveTargetNode.ToolTypeId ?? string.Empty, ToolTypeId, StringComparison.Ordinal))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(liveTargetNode.Id) && !string.IsNullOrEmpty(_baseline.Id)
                && !string.Equals(liveTargetNode.Id, _baseline.Id, StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }

        private static bool ContainsOrdinal(List<string> values, string candidate)
        {
            for (int i = 0; i < values.Count; i++)
            {
                if (string.Equals(values[i], candidate, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static OperatorEditorValidationSummary CreateFailure(string errorCode, string message)
        {
            return new OperatorEditorValidationSummary(new[]
            {
                OperatorEditorValidationIssue.Error(string.Empty, string.Empty, errorCode, message)
            });
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(OperatorEditorSession));
            }
        }
    }
}
