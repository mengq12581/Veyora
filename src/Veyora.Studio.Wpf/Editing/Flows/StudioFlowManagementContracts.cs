namespace Veyora.Studio.Wpf.Editing.Flows
{
    /// <summary>
    /// 流程页签管理（重命名 / 删除）的稳定错误码：界面提示与回归断言只依赖错误码，不依赖文案。
    /// </summary>
    public static class StudioFlowEditErrorCodes
    {
        /// <summary>工程处于只读保护（会话级只读保护或含 Studio 未识别的工具 / 工站 / 顶层扩展数据）。</summary>
        public const string ReadOnlyProtected = "FLOW_EDIT_READ_ONLY_PROTECTED";

        /// <summary>流程名称非法（Trim 后为空、超过 64 字符、含控制字符或非法路径分隔符）。</summary>
        public const string InvalidName = "FLOW_EDIT_INVALID_NAME";

        /// <summary>流程名称与工程内其他流程冲突（含仅大小写不同的冲突）。</summary>
        public const string DuplicateName = "FLOW_EDIT_DUPLICATE_NAME";

        /// <summary>目标流程不存在或不属于当前工程文档。</summary>
        public const string FlowNotFound = "FLOW_EDIT_NOT_FOUND";

        /// <summary>工程至少保留一个流程，不允许删除最后一个流程。</summary>
        public const string CannotDeleteLastFlow = "FLOW_EDIT_CANNOT_DELETE_LAST";

        /// <summary>流程重命名 / 删除后的 studio.layout 同步或清理失败（已完整回滚，文档零修改）。</summary>
        public const string LayoutSyncFailed = "FLOW_EDIT_LAYOUT_SYNC_FAILED";
    }

    /// <summary>
    /// 流程页签管理结果：成功、无变化（NoOp）或显式拒绝；任何非成功/非 NoOp 结果均保证文档零修改。
    /// </summary>
    public sealed class StudioFlowEditResult
    {
        private StudioFlowEditResult(
            bool isSuccess,
            bool isNoOp,
            string errorCode,
            string message,
            string oldFlowName,
            string newFlowName,
            int suggestedSelectedIndex)
        {
            IsSuccess = isSuccess;
            IsNoOp = isNoOp;
            ErrorCode = errorCode ?? string.Empty;
            Message = message ?? string.Empty;
            OldFlowName = oldFlowName ?? string.Empty;
            NewFlowName = newFlowName ?? string.Empty;
            SuggestedSelectedIndex = suggestedSelectedIndex;
        }

        /// <summary>操作是否成功（含无变化 NoOp）。</summary>
        public bool IsSuccess { get; }

        /// <summary>是否为无变化操作（如重命名为与当前完全相同的名称）。</summary>
        public bool IsNoOp { get; }

        /// <summary>稳定错误码（成功或 NoOp 时为空字符串；失败时见 <see cref="StudioFlowEditErrorCodes"/>）。</summary>
        public string ErrorCode { get; }

        /// <summary>面向用户的结果说明（成功为操作摘要，失败为拒绝原因）。</summary>
        public string Message { get; }

        /// <summary>操作前的流程名称（重命名为修改前名称，删除为被删流程名）。</summary>
        public string OldFlowName { get; }

        /// <summary>操作后的流程名称（重命名为 Trim 后的新名称，删除为空字符串）。</summary>
        public string NewFlowName { get; }

        /// <summary>删除后推荐回退的页签索引（优先前一个，否则 0）；重命名为当前流程索引；失败时为 0。</summary>
        public int SuggestedSelectedIndex { get; }

        internal static StudioFlowEditResult Success(
            string oldFlowName,
            string newFlowName,
            int suggestedSelectedIndex,
            string message)
        {
            return new StudioFlowEditResult(true, false, string.Empty, message, oldFlowName, newFlowName, suggestedSelectedIndex);
        }

        internal static StudioFlowEditResult NoOp(
            string flowName,
            int suggestedSelectedIndex,
            string message)
        {
            return new StudioFlowEditResult(true, true, string.Empty, message, flowName, flowName, suggestedSelectedIndex);
        }

        internal static StudioFlowEditResult Failure(
            string errorCode,
            string message,
            string oldFlowName,
            string newFlowName)
        {
            return new StudioFlowEditResult(false, false, errorCode, message, oldFlowName, newFlowName, 0);
        }
    }
}
