namespace Veyora.Studio.Wpf.Editing.Links
{
    /// <summary>手动连线交互请求（预检 → 顺序变化确认 → 应用）的终态分类，供界面反馈与集成回归断言使用。</summary>
    public enum StudioLinkRequestOutcome
    {
        /// <summary>预检通过、用户确认并成功应用了执行顺序调整。</summary>
        Applied = 0,

        /// <summary>目标节点已紧邻源节点之后，无需调整（未修改文档、未标脏）。</summary>
        NoOp = 1,

        /// <summary>预检通过但用户在顺序变化确认时取消，流程保持不变。</summary>
        Cancelled = 2,

        /// <summary>预检拒绝（自环、跨流程、嵌套边界、破坏数据依赖等），文档保持不变。</summary>
        Rejected = 3,

        /// <summary>当前工程不可编辑（未打开、只读保护、节点不属于当前流程），未执行预检。</summary>
        Blocked = 4,

        /// <summary>预检或应用阶段发生意外失败（服务已回滚，文档保持调用前状态）。</summary>
        Failed = 5
    }
}
