using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>
    /// 二级参数编辑器宿主的单个 Schema 页签描述：按工具模块 Schema 动态提供 1～4 个页签，
    /// 内容既可为现成 WPF 元素，也可为配合 <see cref="ContentTemplate"/> 的视图模型对象。
    /// </summary>
    public sealed class OperatorEditorHostTabItem
    {
        /// <summary>由页签键、标题、内容与可选内容模板构造页签。</summary>
        public OperatorEditorHostTabItem(string tabKey, string title, object content, DataTemplate contentTemplate = null)
        {
            TabKey = tabKey ?? string.Empty;
            Title = string.IsNullOrWhiteSpace(title) ? TabKey : title.Trim();
            Content = content;
            ContentTemplate = contentTemplate;
        }

        /// <summary>页签稳定键（如 basic / template / run / display）。</summary>
        public string TabKey { get; }

        /// <summary>页签显示标题（如“基本参数”“运行参数”）。</summary>
        public string Title { get; }

        /// <summary>页签内容：WPF 元素、视图模型对象或纯文本。</summary>
        public object Content { get; }

        /// <summary>可选内容数据模板；内容为带模板的视图模型时由宿主内容呈现器应用。</summary>
        public DataTemplate ContentTemplate { get; }
    }

    /// <summary>
    /// 二级参数编辑器浮窗宿主的纯视图模型契约（不依赖 Editors 事务实现，供协调器适配器与测试替身实现）：
    /// 提供标题/只读/脏标、动态页签、校验首错、草稿试算状态与底部操作命令。
    /// 交互约定：<see cref="IsReadOnly"/> 或 <see cref="IsReadOnlyFallback"/> 为真时“确定”“重置”“执行试算”不可用，
    /// 但“取消/关闭”始终可用；试算在途（<see cref="IsTrialRunning"/>）时允许通过 <see cref="CancelTrialCommand"/> 取消试算。
    /// </summary>
    public interface IOperatorEditorHostViewModel : INotifyPropertyChanged
    {
        /// <summary>节点显示名（如“模板匹配0”）。</summary>
        string NodeDisplayName { get; }

        /// <summary>工具显示名（如“模板匹配”）。</summary>
        string ToolDisplayName { get; }

        /// <summary>持久节点标识（schemaVersion 3 节点 ID，如 n_0001）。</summary>
        string NodeId { get; }

        /// <summary>当前二级草稿相对原节点是否存在未提交改动。</summary>
        bool IsDirty { get; }

        /// <summary>是否处于只读打开状态（工程只读保护或无工厂降级）。</summary>
        bool IsReadOnly { get; }

        /// <summary>只读原因说明（只读或降级时展示给用户，允许为空串）。</summary>
        string ReadOnlyReason { get; }

        /// <summary>是否因未注册可用编辑器工厂而进入只读降级视图。</summary>
        bool IsReadOnlyFallback { get; }

        /// <summary>按模块 Schema 动态生成的页签集合（1～4 个）。</summary>
        IReadOnlyList<OperatorEditorHostTabItem> Tabs { get; }

        /// <summary>当前选中页签（支持双向切换）。</summary>
        OperatorEditorHostTabItem SelectedTab { get; set; }

        /// <summary>当前是否存在校验错误。</summary>
        bool HasValidationErrors { get; }

        /// <summary>首条校验错误汇总文案（无错误时为空串）。</summary>
        string FirstValidationErrorSummary { get; }

        /// <summary>定位到首个出错页签并滚动聚焦到对应字段。</summary>
        ICommand JumpToFirstErrorCommand { get; }

        /// <summary>草稿试算是否在途。</summary>
        bool IsTrialRunning { get; }

        /// <summary>试算状态文案（如“尚未试算”“正在试算草稿…”“试算完成”）。</summary>
        string TrialStatusText { get; }

        /// <summary>试算耗时文案（无耗时时为空串）。</summary>
        string TrialElapsedText { get; }

        /// <summary>发起当前二级草稿的前缀试算（只读或降级状态不可用）。</summary>
        ICommand TrialRunCommand { get; }

        /// <summary>取消在途试算（试算忙碌时可用）。</summary>
        ICommand CancelTrialCommand { get; }

        /// <summary>确定：校验通过后原子提交草稿、标脏工程并关闭编辑器。</summary>
        ICommand ConfirmCommand { get; }

        /// <summary>取消/关闭：无改动直接关闭；有未提交改动时由外层协调脏草稿确认。</summary>
        ICommand CancelCommand { get; }

        /// <summary>重置当前二级草稿到打开时的基线快照。</summary>
        ICommand ResetDraftCommand { get; }
    }
}
