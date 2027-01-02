using System;
using System.Collections.Generic;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>
    /// 流程画布上的单个节点视图模型：绑定真实 <see cref="ProjectNode"/>（永久 ID 为身份键），
    /// 位置来自 studio.layout 或界面缺省纵排；B-1d 起接入 7 态运行语义（未运行/禁用/跳过/OK/业务 NG/算法失败/已取消）、
    /// 运行耗时与首错定位高亮，状态全部来自真实调试运行不可变快照，绝不伪造执行结果。
    /// </summary>
    public sealed class FlowNodeViewModel : ObservableObject
    {
        private double _x;
        private double _y;
        private bool _isSelected;
        private StudioNodeRunState _runState;
        private string _runElapsedText = string.Empty;
        private string _runErrorSummary = string.Empty;
        private bool _isFirstIssue;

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
            _runState = node.IsEnabled ? StudioNodeRunState.NotRun : StudioNodeRunState.Disabled;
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

        /// <summary>节点启用状态文本（启用/已禁用，保持既有口径）。</summary>
        public string StatusText => Node.IsEnabled ? "启用" : "已禁用";

        /// <summary>节点 7 态运行语义（未运行时按启用状态显示未运行/已禁用）。</summary>
        public StudioNodeRunState RunState => _runState;

        /// <summary>节点 7 态运行状态中文胶囊文案。</summary>
        public string RunStateText => StudioRunStateFormat.ToText(_runState);

        /// <summary>节点本轮执行耗时文本（如 “12.3 ms”；未执行时为空字符串）。</summary>
        public string RunElapsedText => _runElapsedText;

        /// <summary>是否为本轮首错/首异常定位的顶层画布节点（用于高亮边框）。</summary>
        public bool IsFirstIssue => _isFirstIssue;

        /// <summary>节点本轮错误摘要（含错误码与简述；无错/未执行时为空字符串）。</summary>
        public string RunErrorSummary => _runErrorSummary;

        /// <summary>是否存在错误摘要。</summary>
        public bool HasRunErrorSummary => !string.IsNullOrEmpty(_runErrorSummary);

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
        /// 应用单轮运行不可变快照：按 7 态映射结果刷新胶囊、耗时、错误摘要与首错高亮；
        /// <paramref name="snapshot"/> 为 null 表示本轮报告未覆盖或上下文已重置（回到未运行/禁用）。
        /// </summary>
        public void ApplyRunSnapshot(StudioNodeRunSnapshot snapshot, bool isFirstIssue)
        {
            StudioNodeRunState nextState;
            string nextElapsed;
            string nextError;
            bool nextFirstIssue;

            if (!Node.IsEnabled)
            {
                nextState = StudioNodeRunState.Disabled;
                nextElapsed = string.Empty;
                nextError = string.Empty;
                nextFirstIssue = false;
            }
            else if (snapshot == null)
            {
                nextState = StudioNodeRunState.NotRun;
                nextElapsed = string.Empty;
                nextError = string.Empty;
                nextFirstIssue = false;
            }
            else
            {
                nextState = snapshot.State;
                nextElapsed = snapshot.WasExecuted ? FormatElapsed(snapshot.ElapsedMs) : string.Empty;
                nextError = BuildErrorSummary(snapshot);
                nextFirstIssue = isFirstIssue;
            }

            bool runStateChanged = _runState != nextState;
            _runState = nextState;
            _runElapsedText = nextElapsed ?? string.Empty;
            _runErrorSummary = nextError ?? string.Empty;
            _isFirstIssue = nextFirstIssue;

            if (runStateChanged)
            {
                OnPropertyChanged(nameof(RunState));
                OnPropertyChanged(nameof(RunStateText));
            }

            OnPropertyChanged(nameof(RunElapsedText));
            OnPropertyChanged(nameof(RunErrorSummary));
            OnPropertyChanged(nameof(HasRunErrorSummary));
            OnPropertyChanged(nameof(IsFirstIssue));
        }

        /// <summary>清空运行态展示（切流程/切工程/重载后回到未运行或禁用）。</summary>
        public void ResetRunState()
        {
            ApplyRunSnapshot(null, false);
        }

        /// <summary>
        /// 底层 <see cref="ProjectNode"/> 被节点编辑服务原地修改（改名、禁用/启用、粘贴参数）后，
        /// 通知所有由节点字段派生的只读绑定属性刷新；节点对象与视图模型实例保持不变，避免打断画布订阅。
        /// 启用状态变化同时联动 7 态：禁用立即显示“已禁用”并清空耗时/错误；重新启用则回到“未运行”（等待重跑）。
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

            if (!Node.IsEnabled)
            {
                if (_runState != StudioNodeRunState.Disabled || _runElapsedText.Length > 0 || _runErrorSummary.Length > 0 || _isFirstIssue)
                {
                    ApplyRunSnapshot(null, false);
                }
            }
            else if (_runState == StudioNodeRunState.Disabled)
            {
                ApplyRunSnapshot(null, false);
            }
        }

        private static string BuildErrorSummary(StudioNodeRunSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return string.Empty;
            }

            bool isIssueState = snapshot.State == StudioNodeRunState.AlgorithmFailed
                || snapshot.State == StudioNodeRunState.BusinessNg
                || snapshot.State == StudioNodeRunState.Canceled;
            if (!isIssueState)
            {
                return string.Empty;
            }

            string code = snapshot.ErrorCode ?? string.Empty;
            string message = snapshot.Message ?? string.Empty;
            if (string.IsNullOrWhiteSpace(message))
            {
                message = StudioRunStateFormat.ToText(snapshot.State);
            }

            return string.IsNullOrEmpty(code) ? message : "[" + code + "] " + message;
        }

        private static string FormatElapsed(double elapsedMs)
        {
            if (double.IsNaN(elapsedMs) || double.IsInfinity(elapsedMs) || elapsedMs < 0.0)
            {
                return string.Empty;
            }

            return Math.Round(elapsedMs, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture) + " ms";
        }

        private static readonly IReadOnlyList<PortDescriptor> EmptyPorts = Array.Empty<PortDescriptor>();
    }
}
