using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors
{
    /// <summary>
    /// 算子参数编辑器页签描述：页签键、标题与内容载体（WPF FrameworkElement 或 ViewModel）。
    /// 二级编辑器实例按工具类型返回各自页签，宿主只负责按顺序呈现。
    /// </summary>
    public sealed class OperatorEditorTabDescriptor
    {
        /// <summary>初始化页签描述。</summary>
        public OperatorEditorTabDescriptor(string tabKey, string title, object content)
        {
            if (string.IsNullOrWhiteSpace(tabKey))
            {
                throw new ArgumentException("页签键不能为空。", nameof(tabKey));
            }

            TabKey = tabKey.Trim();
            Title = string.IsNullOrWhiteSpace(title) ? TabKey : title.Trim();
            Content = content;
        }

        /// <summary>稳定页签键（如 "basic" / "template" / "run" / "display"）。</summary>
        public string TabKey { get; }

        /// <summary>界面显示标题（如 "基本参数" / "特征模板"）。</summary>
        public string Title { get; }

        /// <summary>页签内容（WPF 元素或 ViewModel，由具体算子视图或只读兜底提供）。</summary>
        public object Content { get; }
    }

    /// <summary>
    /// 单条参数校验问题：携带字段定位键与页签键，供宿主汇总展示并聚焦首个出错字段。
    /// </summary>
    public sealed class OperatorEditorValidationIssue
    {
        /// <summary>初始化校验问题。</summary>
        public OperatorEditorValidationIssue(string fieldKey, string tabKey, bool isWarning, string errorCode, string message)
        {
            FieldKey = fieldKey ?? string.Empty;
            TabKey = tabKey ?? string.Empty;
            IsWarning = isWarning;
            ErrorCode = errorCode ?? string.Empty;
            Message = message ?? string.Empty;
        }

        /// <summary>对应界面字段定位键（如 "mMinScore"）。</summary>
        public string FieldKey { get; }

        /// <summary>所在页签键（如 "run"）。</summary>
        public string TabKey { get; }

        /// <summary>是否为警告（警告不阻止提交，错误阻止提交）。</summary>
        public bool IsWarning { get; }

        /// <summary>稳定错误码。</summary>
        public string ErrorCode { get; }

        /// <summary>面向用户的中文提示。</summary>
        public string Message { get; }

        /// <summary>创建一条阻断性错误问题。</summary>
        public static OperatorEditorValidationIssue Error(string fieldKey, string tabKey, string errorCode, string message)
        {
            return new OperatorEditorValidationIssue(fieldKey, tabKey, false, errorCode, message);
        }

        /// <summary>创建一条不阻断提交的警告问题。</summary>
        public static OperatorEditorValidationIssue Warning(string fieldKey, string tabKey, string errorCode, string message)
        {
            return new OperatorEditorValidationIssue(fieldKey, tabKey, true, errorCode, message);
        }
    }

    /// <summary>
    /// 全量参数校验汇总：无错误问题即有效（允许存在警告），并保留首个阻断错误的定位信息。
    /// </summary>
    public sealed class OperatorEditorValidationSummary
    {
        /// <summary>空问题集合的单例有效结果。</summary>
        public static OperatorEditorValidationSummary Valid { get; } = new OperatorEditorValidationSummary(null);

        private readonly ReadOnlyCollection<OperatorEditorValidationIssue> _issues;

        /// <summary>按给定问题集合构造汇总；空项自动忽略。</summary>
        public OperatorEditorValidationSummary(IEnumerable<OperatorEditorValidationIssue> issues)
        {
            var list = new List<OperatorEditorValidationIssue>();
            if (issues != null)
            {
                foreach (OperatorEditorValidationIssue issue in issues)
                {
                    if (issue != null)
                    {
                        list.Add(issue);
                    }
                }
            }

            _issues = new ReadOnlyCollection<OperatorEditorValidationIssue>(list);
            OperatorEditorValidationIssue firstError = null;
            for (int i = 0; i < list.Count; i++)
            {
                if (!list[i].IsWarning)
                {
                    firstError = list[i];
                    break;
                }
            }

            FirstError = firstError;
            IsValid = firstError == null;
        }

        /// <summary>无阻断错误时为 true（允许存在警告）。</summary>
        public bool IsValid { get; }

        /// <summary>全部问题（错误与警告，保持输入顺序）。</summary>
        public IReadOnlyList<OperatorEditorValidationIssue> Issues
        {
            get { return _issues; }
        }

        /// <summary>首个阻断性错误；全部通过或仅有警告时为 null。</summary>
        public OperatorEditorValidationIssue FirstError { get; }
    }

    /// <summary>
    /// 二级编辑器初始化上下文（只读能力视图，只暴露深拷贝草稿节点，绝不暴露可变主文档）。
    /// </summary>
    public sealed class OperatorEditorContext
    {
        private static readonly Action NoOpNotify = () => { };

        /// <summary>初始化编辑器上下文。</summary>
        public OperatorEditorContext(
            string flowName,
            string nodeId,
            string nodeName,
            string toolTypeId,
            string toolDisplayName,
            bool isReadOnly,
            string readOnlyReason,
            ProjectNode draftNode,
            VisionToolDescriptor descriptor,
            Action notifyDraftMutated,
            Func<string, int, IReadOnlyList<object>> resolveLinkCandidates,
            Action<Action<ProjectNode>, string> applySubDraft = null)
        {
            if (draftNode == null)
            {
                throw new ArgumentNullException(nameof(draftNode));
            }

            FlowName = flowName ?? string.Empty;
            NodeId = nodeId ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
            ToolTypeId = toolTypeId ?? string.Empty;
            ToolDisplayName = string.IsNullOrWhiteSpace(toolDisplayName) ? ToolTypeId : toolDisplayName;
            IsReadOnly = isReadOnly;
            ReadOnlyReason = isReadOnly ? (readOnlyReason ?? string.Empty) : string.Empty;
            DraftNode = draftNode;
            Descriptor = descriptor;
            NotifyDraftMutated = notifyDraftMutated ?? NoOpNotify;
            ResolveLinkCandidates = resolveLinkCandidates;
            ApplySubDraft = applySubDraft;
        }

        /// <summary>所属流程名。</summary>
        public string FlowName { get; }

        /// <summary>节点运行时标识（v3 为持久 ID，legacy 回退显示名）。</summary>
        public string NodeId { get; }

        /// <summary>节点显示名。</summary>
        public string NodeName { get; }

        /// <summary>稳定工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>工具显示名（缺失描述时回退工具类型标识）。</summary>
        public string ToolDisplayName { get; }

        /// <summary>是否只读（工程只读保护或无可视化编辑器降级时为 true）。</summary>
        public bool IsReadOnly { get; }

        /// <summary>只读原因说明；非只读时为空字符串。</summary>
        public string ReadOnlyReason { get; }

        /// <summary>深拷贝的独立草稿节点（与本会话草稿为同一实例，编辑器直接改此对象后调用通知委托）。</summary>
        public ProjectNode DraftNode { get; }

        /// <summary>工具描述元数据（未注册描述时为 null）。</summary>
        public VisionToolDescriptor Descriptor { get; }

        /// <summary>编辑器修改草稿后触发宿主刷新脏状态（恒不为 null）。</summary>
        public Action NotifyDraftMutated { get; }

        /// <summary>
        /// 选源候选解析委托：(portKey, bindingPhaseInt) =&gt; 候选集合。
        /// 总装步通过 StudioFlowReferenceAdapter 注入；未接入时为 null，编辑器需自行判空降级。
        /// </summary>
        public Func<string, int, IReadOnlyList<object>> ResolveLinkCandidates { get; }

        /// <summary>
        /// TBD-07 三级子草稿提交委托：(applyToDraft, pendingModelPathToInvalidate) =&gt;
        /// 由 <c>OperatorEditorSession</c> 自动绑定到会话自身的 <c>ApplySubDraft</c>（登记待失效模型路径并刷新脏状态）；
        /// 未通过会话构造时为 null，编辑器需自行判空降级。
        /// </summary>
        public Action<Action<ProjectNode>, string> ApplySubDraft { get; }

        /// <summary>
        /// 构造仅替换只读标记的上下文副本（共享同一草稿实例与委托），供无工厂降级时生成一致的只读上下文。
        /// </summary>
        public OperatorEditorContext WithReadOnly(bool isReadOnly, string readOnlyReason)
        {
            string normalizedReason = isReadOnly ? (readOnlyReason ?? string.Empty) : string.Empty;
            if (IsReadOnly == isReadOnly && string.Equals(ReadOnlyReason, normalizedReason, StringComparison.Ordinal))
            {
                return this;
            }

            return new OperatorEditorContext(
                FlowName,
                NodeId,
                NodeName,
                ToolTypeId,
                ToolDisplayName,
                isReadOnly,
                normalizedReason,
                DraftNode,
                Descriptor,
                NotifyDraftMutated,
                ResolveLinkCandidates,
                ApplySubDraft);
        }
    }

    /// <summary>
    /// 单个算子参数编辑器实例契约（由具体算子视图或只读兜底实现）：
    /// 编辑器只读写宿主提供的草稿节点，严禁直接接触工程文档或磁盘资源。
    /// </summary>
    public interface IStudioOperatorEditor : IDisposable
    {
        /// <summary>对应的稳定工具类型标识。</summary>
        string ToolTypeId { get; }

        /// <summary>是否为无工厂/异常时的只读兜底展示器。</summary>
        bool IsReadOnlyFallback { get; }

        /// <summary>该编辑器提供的页签描述清单。</summary>
        IReadOnlyList<OperatorEditorTabDescriptor> Tabs { get; }

        /// <summary>将界面状态同步到 DraftNode 并返回全量校验结果（不得抛异常替代校验失败）。</summary>
        OperatorEditorValidationSummary ValidateAndSyncToDraft(ProjectNode draftNode);

        /// <summary>重新从草稿加载界面状态（用于重置草稿或三级子草稿提交后刷新）。</summary>
        void ReloadFromDraft(ProjectNode draftNode);

        /// <summary>响应试算结果更新（仅由宿主在 UI 线程且代际号匹配时调用；不得写入工程历史）。</summary>
        void OnTrialResultApplied(OperatorEditorTrialSnapshot trialSnapshot);

        /// <summary>聚焦并滚动到指定出错字段；该字段无法聚焦时返回 false。</summary>
        bool TryFocusField(string tabKey, string fieldKey);
    }

    /// <summary>
    /// WPF 宿主强类型编辑器工厂：继承纯 C# <see cref="IOperatorEditorFactory"/>，
    /// 可无缝注册到 <see cref="OperatorEditorFactoryRegistry"/>（Veyora.Flow / Veyora.Platform 不引入任何 WPF 类型）。
    /// </summary>
    public interface IStudioOperatorEditorFactory : IOperatorEditorFactory
    {
        /// <summary>按上下文创建受控算子参数编辑器（返回 null 或抛错时宿主降级为只读兜底）。</summary>
        IStudioOperatorEditor CreateStudioEditor(OperatorEditorContext context);
    }
}
