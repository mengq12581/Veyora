using System.Collections.ObjectModel;

using CommunityToolkit.Mvvm.ComponentModel;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>流程页签视图模型：对应工程文档中的一个真实流程（ProjectFlow）。</summary>
    public sealed class StudioFlowTabViewModel : ObservableObject
    {
        private bool _isSelected;

        /// <summary>由底层流程与页签序号构造。</summary>
        public StudioFlowTabViewModel(ProjectFlow<JObject> flow, int index)
        {
            Flow = flow;
            Index = index;
            Nodes = new ObservableCollection<FlowNodeViewModel>();
        }

        /// <summary>底层流程对象（真实节点、变量与工站数据）。</summary>
        public ProjectFlow<JObject> Flow { get; }

        /// <summary>在文档流程列表中的序号。</summary>
        public int Index { get; private set; }

        /// <summary>流程显示名。</summary>
        public string Name => Flow.Name ?? string.Empty;

        /// <summary>当前流程顶层节点（按画布顺序）。</summary>
        public ObservableCollection<FlowNodeViewModel> Nodes { get; }

        /// <summary>是否当前选中页签。</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>页签计数文本。</summary>
        public string NodeCountText => Nodes.Count + " 节点";

        /// <summary>节点数量变化后刷新计数文本。</summary>
        public void NotifyNodeCountChanged()
        {
            OnPropertyChanged(nameof(NodeCountText));
        }

        /// <summary>流程重命名成功后刷新页签显示名（底层流程对象的 Name 已由流程管理服务迁移）。</summary>
        public void NotifyFlowRenamed()
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(NodeCountText));
        }

        /// <summary>删除前序流程后同步页签在文档中的新序号。</summary>
        public void SetIndex(int index)
        {
            if (Index == index)
            {
                return;
            }

            Index = index;
            OnPropertyChanged(nameof(Index));
        }
    }
}
