using System.Collections.Generic;

using CommunityToolkit.Mvvm.ComponentModel;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>
    /// 流程画布上的单个节点视图模型：绑定真实 <see cref="ProjectNode"/>（永久 ID 为身份键），
    /// 位置来自 studio.layout 或界面缺省纵排；运行状态在首批仅区分启用/禁用，不伪造执行结果。
    /// </summary>
    public sealed class FlowNodeViewModel : ObservableObject
    {
        private double _x;
        private double _y;
        private bool _isSelected;

        /// <summary>由项目节点与工具描述（未识别工具为 null）构造视图模型。</summary>
        public FlowNodeViewModel(ProjectNode node, VisionToolDescriptor descriptor, int ordinal)
        {
            Node = node;
            Ordinal = ordinal;
            Descriptor = descriptor;
            ToolDisplayName = descriptor != null ? descriptor.DisplayName : (node.ToolTypeId ?? "未识别工具") + "（未识别）";
            CategoryName = descriptor != null ? descriptor.Category : "未识别";
            CategoryKey = StudioToolCatalog.ResolveCategoryKey(CategoryName);
            IconKey = StudioToolCatalog.ResolveCategoryIconKey(CategoryKey);
        }

        /// <summary>底层项目节点（真实参数与启用状态来源）。</summary>
        public ProjectNode Node { get; }

        /// <summary>在当前流程顶层节点列表中的序号（复制/删除/重排后由主视图模型同步）。</summary>
        public int Ordinal { get; private set; }

        /// <summary>工具描述；未注册扩展工具（如 6418 ScrewResult）为 null。</summary>
        public VisionToolDescriptor Descriptor { get; }

        /// <summary>永久节点 ID（旧版只读保护工程可能为空）。</summary>
        public string NodeId => Node.Id ?? string.Empty;

        /// <summary>界面显示的节点 ID 文本（旧版无 ID 时显式提示）。</summary>
        public string NodeIdDisplay => string.IsNullOrEmpty(Node.Id) ? "旧版无 ID" : Node.Id;

        /// <summary>节点显示名（可改，不作为身份键）。</summary>
        public string Name => Node.Name ?? string.Empty;

        /// <summary>稳定工具类型标识。</summary>
        public string ToolTypeId => Node.ToolTypeId ?? string.Empty;

        /// <summary>工具显示名（未识别工具明确标注）。</summary>
        public string ToolDisplayName { get; }

        /// <summary>工具分类显示名。</summary>
        public string CategoryName { get; }

        /// <summary>工具分类键（用于颜色/图标映射）。</summary>
        public string CategoryKey { get; }

        /// <summary>分类图标键（StudioIcon.IconKey）。</summary>
        public string IconKey { get; }

        /// <summary>是否识别到已注册工具描述。</summary>
        public bool IsKnownTool => Descriptor != null;

        /// <summary>节点是否启用。</summary>
        public bool IsEnabled => Node.IsEnabled;

        /// <summary>节点启用状态文本（不伪造运行状态）。</summary>
        public string StatusText => Node.IsEnabled ? "启用" : "已禁用";

        /// <summary>卡片副标题：工具显示名 + 永久 ID。</summary>
        public string TypeAndIdText => ToolDisplayName + " · " + NodeIdDisplay;

        /// <summary>输出端口描述（未识别工具为空）。</summary>
        public IReadOnlyList<PortDescriptor> Outputs => Descriptor != null ? Descriptor.Outputs : EmptyPorts;

        /// <summary>输入端口描述（未识别工具为空）。</summary>
        public IReadOnlyList<PortDescriptor> Inputs => Descriptor != null ? Descriptor.Inputs : EmptyPorts;

        /// <summary>节点参数快照（只读展示用，界面不修改）。</summary>
        public JObject Parameters => Node.Parameters ?? new JObject();

        /// <summary>画布世界坐标 X（DIP）。</summary>
        public double X
        {
            get => _x;
            set => SetProperty(ref _x, value);
        }

        /// <summary>画布世界坐标 Y（DIP）。</summary>
        public double Y
        {
            get => _y;
            set => SetProperty(ref _y, value);
        }

        /// <summary>是否处于选中高亮状态（由主视图模型统一维护单选）。</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>更新节点在当前流程顶层列表中的序号（重排/删除/复制后由主视图模型调用）。</summary>
        public void SetOrdinal(int ordinal)
        {
            if (Ordinal == ordinal)
            {
                return;
            }

            Ordinal = ordinal;
            OnPropertyChanged(nameof(Ordinal));
        }

        /// <summary>
        /// 底层 <see cref="ProjectNode"/> 被节点编辑服务原地修改（改名、禁用/启用、粘贴参数）后，
        /// 通知所有由节点字段派生的只读绑定属性刷新；节点对象与视图模型实例保持不变，避免打断画布订阅。
        /// </summary>
        public void RefreshFromNode()
        {
            OnPropertyChanged(nameof(NodeId));
            OnPropertyChanged(nameof(NodeIdDisplay));
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(TypeAndIdText));
            OnPropertyChanged(nameof(Parameters));
        }

        private static readonly IReadOnlyList<PortDescriptor> EmptyPorts = new List<PortDescriptor>();
    }
}
