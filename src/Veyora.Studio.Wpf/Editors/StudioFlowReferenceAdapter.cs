using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.ViewModels;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.Wpf.Editors
{
    /// <summary>
    /// Studio 总装桥接层（静态纯函数集合）：
    /// 1. 将 <see cref="FlowReferenceAnalyzer.AnalyzeNode{TStation}"/> 的 <see cref="LinkCandidateDescriptor"/>
    ///    映射为 <see cref="DataLinkCandidate"/>（v3 "@节点ID:端口" 与变量，携带可达性徽章语义）；
    /// 2. 为编辑器上下文提供 (portKey, bindingPhase) → 候选集合 的解析入口，供参数编辑器直接消费。
    /// </summary>
    public static class StudioFlowReferenceAdapter
    {
        /// <summary>将流程分析层可达性级别映射为公共选源视图枚举（数值一一对应）。</summary>
        public static DataLinkReachability MapReachability(ReferenceReachability reachability)
        {
            switch (reachability)
            {
                case ReferenceReachability.Conditional:
                    return DataLinkReachability.Conditional;
                case ReferenceReachability.Unreachable:
                    return DataLinkReachability.Unreachable;
                case ReferenceReachability.SelfOutput:
                    return DataLinkReachability.SelfOutput;
                default:
                    return DataLinkReachability.Guaranteed;
            }
        }

        /// <summary>将流程层端口值种类映射为公共选源视图枚举（两者数值口径一致）。</summary>
        public static DataLinkValueKind MapValueKind(ToolPortValueKind valueKind)
        {
            switch (valueKind)
            {
                case ToolPortValueKind.Number:
                    return DataLinkValueKind.Number;
                case ToolPortValueKind.Integer:
                    return DataLinkValueKind.Integer;
                case ToolPortValueKind.Boolean:
                    return DataLinkValueKind.Boolean;
                case ToolPortValueKind.Text:
                    return DataLinkValueKind.Text;
                case ToolPortValueKind.Image:
                    return DataLinkValueKind.Image;
                case ToolPortValueKind.Pose:
                    return DataLinkValueKind.Pose;
                case ToolPortValueKind.Circle:
                    return DataLinkValueKind.Circle;
                case ToolPortValueKind.Point:
                    return DataLinkValueKind.Point;
                case ToolPortValueKind.Line:
                    return DataLinkValueKind.Line;
                case ToolPortValueKind.Region:
                    return DataLinkValueKind.Region;
                case ToolPortValueKind.AffineMatrix:
                    return DataLinkValueKind.AffineMatrix;
                default:
                    return DataLinkValueKind.Any;
            }
        }

        /// <summary>
        /// 将单条分析候选映射为公共 <see cref="DataLinkCandidate"/>：
        /// v3 节点引用生成 "@节点ID:端口"（保留友好显示名、单位、分组、可达性与条件输出标记）；
        /// 变量生成 "$变量名"；legacy 名称引用降级为旧格式候选；无法解析的候选返回 null。
        /// </summary>
        public static DataLinkCandidate ToDataLinkCandidate(LinkCandidateDescriptor descriptor)
        {
            if (descriptor == null)
            {
                return null;
            }

            DataLinkValueKind valueKind = MapValueKind(descriptor.ValueKind);
            if (descriptor.IsVariable)
            {
                string variableName = descriptor.PortName ?? string.Empty;
                if (variableName.StartsWith("$", StringComparison.Ordinal))
                {
                    variableName = variableName.Substring(1);
                }

                if (string.IsNullOrWhiteSpace(variableName))
                {
                    return null;
                }

                if (variableName.IndexOf(':') >= 0)
                {
                    return null;
                }

                return DataLinkCandidate.Variable(variableName, valueKind, valueKind.ToString(), descriptor.Unit, null);
            }

            string parsedNodeId;
            string parsedPortName;
            if (DataLinkCandidate.TryParseIdReference(descriptor.Expression, out parsedNodeId, out parsedPortName))
            {
                string portName = string.IsNullOrWhiteSpace(descriptor.PortName) ? parsedPortName : descriptor.PortName;
                if (portName.IndexOf(':') >= 0)
                {
                    portName = parsedPortName;
                }

                return DataLinkCandidate.NodePortById(
                    parsedNodeId,
                    descriptor.SourceNodeName,
                    portName,
                    valueKind,
                    descriptor.PortDisplayName,
                    descriptor.Unit,
                    descriptor.GroupName,
                    MapReachability(descriptor.Reachability),
                    descriptor.IsConditionalOutput,
                    descriptor.ReachabilityNote);
            }

            // legacy（v1/v2 无永久节点 ID）仅支持旧格式 "节点名:端口" 候选。
            string legacyNodeName = descriptor.SourceNodeName ?? string.Empty;
            string legacyPortName = descriptor.PortName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(legacyNodeName) || string.IsNullOrWhiteSpace(legacyPortName)
                || legacyNodeName.IndexOf(':') >= 0 || legacyPortName.IndexOf(':') >= 0)
            {
                return null;
            }

            return DataLinkCandidate.NodePort(
                legacyNodeName,
                legacyPortName,
                valueKind,
                valueKind.ToString(),
                descriptor.Unit,
                null);
        }

        /// <summary>
        /// 分析目标节点在指定绑定阶段的可选引用候选（强类型 `DataLinkCandidate` 列表）。
        /// </summary>
        public static IReadOnlyList<DataLinkCandidate> ResolveDataLinkCandidates(
            ProjectFlow<JObject> flow,
            string targetNodeId,
            BindingPhase phase,
            IReadOnlyDictionary<string, VisionToolDescriptor> descriptors,
            bool includeUnreachable = true)
        {
            var mapped = new List<DataLinkCandidate>();
            if (flow == null || string.IsNullOrWhiteSpace(targetNodeId))
            {
                return new ReadOnlyCollection<DataLinkCandidate>(mapped);
            }

            NodeReachabilityReport report = FlowReferenceAnalyzer.AnalyzeNode(flow, targetNodeId, phase, descriptors, includeUnreachable);
            if (report == null || report.Candidates == null)
            {
                return new ReadOnlyCollection<DataLinkCandidate>(mapped);
            }

            for (int i = 0; i < report.Candidates.Count; i++)
            {
                DataLinkCandidate candidate = ToDataLinkCandidate(report.Candidates[i]);
                if (candidate != null)
                {
                    mapped.Add(candidate);
                }
            }

            return new ReadOnlyCollection<DataLinkCandidate>(mapped);
        }

        /// <summary>
        /// 编辑器上下文解析入口：按绑定阶段（0=ComputeInput，1=DisplayOverlay）返回装箱为 object 的
        /// <see cref="DataLinkCandidate"/> 候选只读列表，不可达项一并返回供选择器灰显。
        /// </summary>
        public static IReadOnlyList<object> ResolveLinkCandidates(
            ProjectFlow<JObject> flow,
            string targetNodeId,
            int bindingPhase,
            IReadOnlyDictionary<string, VisionToolDescriptor> descriptors)
        {
            BindingPhase phase = bindingPhase == (int)BindingPhase.DisplayOverlay
                ? BindingPhase.DisplayOverlay
                : BindingPhase.ComputeInput;
            IReadOnlyList<DataLinkCandidate> candidates = ResolveDataLinkCandidates(flow, targetNodeId, phase, descriptors, true);
            var boxed = new List<object>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                boxed.Add(candidates[i]);
            }

            return new ReadOnlyCollection<object>(boxed);
        }
    }

    /// <summary>
    /// 二级算子编辑器宿主视图模型适配器：把 <see cref="OperatorEditorCoordinator"/>、
    /// <see cref="OperatorEditorSession"/> 与 <see cref="OperatorDraftTrialService"/> 适配为
    /// <see cref="IOperatorEditorHostViewModel"/>，供 <c>OperatorEditorHostControl</c> 直接绑定。
    /// 线程规则：由 UI 线程创建与调用；草稿试算等待续体优先回到创建时的同步上下文。
    /// </summary>
    public sealed class StudioOperatorEditorHostViewModel : IOperatorEditorHostViewModel, IDisposable
    {
        private static readonly SolidColorBrush PrimaryTextBrush = CreateFrozenBrush(0xE8, 0xED, 0xF2);
        private static readonly SolidColorBrush SecondaryTextBrush = CreateFrozenBrush(0xB6, 0xC0, 0xCC);

        private readonly OperatorEditorCoordinator _coordinator;
        private readonly OperatorEditorSession _session;
        private readonly OperatorDraftTrialService _trialService;
        private readonly Func<ProjectFlow<JObject>> _sourceFlowProvider;
        private readonly Func<StudioDebugRunOptions> _trialOptionsProvider;
        private readonly Func<ProjectNode> _targetNodeProvider;
        private readonly Action<string> _log;
        private readonly IReadOnlyList<OperatorEditorHostTabItem> _tabs;
        private readonly HostRelayCommand _jumpToFirstErrorCommand;
        private readonly HostRelayCommand _trialRunCommand;
        private readonly HostRelayCommand _cancelTrialCommand;
        private readonly HostRelayCommand _confirmCommand;
        private readonly HostRelayCommand _cancelCommand;
        private readonly HostRelayCommand _resetDraftCommand;

        private OperatorEditorHostTabItem _selectedTab;
        private bool _hasValidationErrors;
        private string _firstValidationErrorSummary = string.Empty;
        private bool _trialInFlight;
        private int _trialAttempt;
        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private OperatorEditorTrialSnapshot _lastTrialSnapshot;
        private bool _detached;

        /// <summary>初始化宿主视图模型适配器并读取会话编辑器页签与初始校验状态。</summary>
        public StudioOperatorEditorHostViewModel(
            OperatorEditorCoordinator coordinator,
            OperatorEditorSession session,
            OperatorDraftTrialService trialService,
            Func<ProjectFlow<JObject>> sourceFlowProvider,
            Func<StudioDebugRunOptions> trialOptionsProvider,
            Func<ProjectNode> targetNodeProvider,
            Action<string> log = null)
        {
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _trialService = trialService;
            _sourceFlowProvider = sourceFlowProvider;
            _trialOptionsProvider = trialOptionsProvider;
            _targetNodeProvider = targetNodeProvider;
            _log = log;
            _tabs = BuildTabs(session);
            _selectedTab = _tabs.Count > 0 ? _tabs[0] : null;

            _jumpToFirstErrorCommand = new HostRelayCommand(JumpToFirstError, () => HasValidationErrors && !_detached);
            _trialRunCommand = new HostRelayCommand(() => _ = RunTrialAsync(), CanEditDraft);
            _cancelTrialCommand = new HostRelayCommand(() => _ = CancelTrialAsync(), () => IsTrialRunning);
            _confirmCommand = new HostRelayCommand(() => Confirm(), CanEditDraft);
            _cancelCommand = new HostRelayCommand(() => _ = CancelAsync(), () => !_detached);
            _resetDraftCommand = new HostRelayCommand(ResetDraft, CanEditDraft);
            SyncValidationFromSession();
        }

        /// <summary>确认提交成功后触发（此时会话草稿已原子写回目标原节点且脏状态清零）。</summary>
        public event EventHandler Committed;

        /// <summary>取消/关闭成功丢弃会话后触发（调用方据此清理浮窗呈现状态）。</summary>
        public event EventHandler Closed;

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string NodeDisplayName
        {
            get
            {
                string name = _session.Context.NodeName;
                return string.IsNullOrWhiteSpace(name) ? _session.NodeId : name;
            }
        }

        /// <inheritdoc />
        public string ToolDisplayName
        {
            get { return _session.Context.ToolDisplayName; }
        }

        /// <inheritdoc />
        public string NodeId
        {
            get { return _session.NodeId; }
        }

        /// <inheritdoc />
        public bool IsDirty
        {
            get { return !_detached && _session.IsDirty; }
        }

        /// <inheritdoc />
        public bool IsReadOnly
        {
            get { return _session.IsReadOnly; }
        }

        /// <inheritdoc />
        public string ReadOnlyReason
        {
            get { return _session.ReadOnlyReason ?? string.Empty; }
        }

        /// <inheritdoc />
        public bool IsReadOnlyFallback
        {
            get { return _session.Editor != null && _session.Editor.IsReadOnlyFallback; }
        }

        /// <inheritdoc />
        public IReadOnlyList<OperatorEditorHostTabItem> Tabs
        {
            get { return _tabs; }
        }

        /// <inheritdoc />
        public OperatorEditorHostTabItem SelectedTab
        {
            get { return _selectedTab; }
            set
            {
                if (ReferenceEquals(_selectedTab, value))
                {
                    return;
                }

                _selectedTab = value;
                OnPropertyChanged(nameof(SelectedTab));
            }
        }

        /// <inheritdoc />
        public bool HasValidationErrors
        {
            get { return _hasValidationErrors; }
        }

        /// <inheritdoc />
        public string FirstValidationErrorSummary
        {
            get { return _firstValidationErrorSummary; }
        }

        /// <inheritdoc />
        public ICommand JumpToFirstErrorCommand
        {
            get { return _jumpToFirstErrorCommand; }
        }

        /// <inheritdoc />
        public bool IsTrialRunning
        {
            get { return _trialInFlight; }
        }

        /// <inheritdoc />
        public string TrialStatusText
        {
            get { return _trialStatusText; }
        }

        /// <inheritdoc />
        public string TrialElapsedText
        {
            get { return _trialElapsedText; }
        }

        /// <inheritdoc />
        public ICommand TrialRunCommand
        {
            get { return _trialRunCommand; }
        }

        /// <inheritdoc />
        public ICommand CancelTrialCommand
        {
            get { return _cancelTrialCommand; }
        }

        /// <inheritdoc />
        public ICommand ConfirmCommand
        {
            get { return _confirmCommand; }
        }

        /// <inheritdoc />
        public ICommand CancelCommand
        {
            get { return _cancelCommand; }
        }

        /// <inheritdoc />
        public ICommand ResetDraftCommand
        {
            get { return _resetDraftCommand; }
        }

        /// <summary>最近一次被接受的草稿试算快照（保留至下次试算替换或会话关闭时释放）；无有效试算时为 null。</summary>
        public OperatorEditorTrialSnapshot LastTrialSnapshot
        {
            get { return _lastTrialSnapshot; }
        }

        /// <summary>本适配器绑定的二级事务会话（供宿主与验收测试访问草稿/子草稿能力）。</summary>
        public OperatorEditorSession Session
        {
            get { return _session; }
        }

        /// <summary>编辑器直接改写草稿并调用 NotifyDraftMutated 后，由宿主或测试显式刷新全部派生属性。</summary>
        public void RefreshFromSession()
        {
            SyncValidationFromSession();
            OnPropertyChanged(nameof(NodeDisplayName));
            OnPropertyChanged(nameof(ToolDisplayName));
            OnPropertyChanged(nameof(NodeId));
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(IsReadOnly));
            OnPropertyChanged(nameof(ReadOnlyReason));
            OnPropertyChanged(nameof(IsReadOnlyFallback));
            OnPropertyChanged(nameof(SelectedTab));
            OnPropertyChanged(nameof(HasValidationErrors));
            OnPropertyChanged(nameof(FirstValidationErrorSummary));
            OnPropertyChanged(nameof(IsTrialRunning));
            OnPropertyChanged(nameof(TrialStatusText));
            OnPropertyChanged(nameof(TrialElapsedText));
            RaiseCommandStates();
        }

        /// <summary>
        /// TBD-29「确定」：先全量校验，非法则阻止提交、展示首错汇总并聚焦首错（原节点零改动）；
        /// 全部通过则原子提交到目标原节点并触发 <see cref="Committed"/>。
        /// </summary>
        public bool Confirm()
        {
            if (_detached || IsReadOnly || IsReadOnlyFallback)
            {
                return false;
            }

            ProjectNode target = _targetNodeProvider != null ? _targetNodeProvider() : null;
            if (target == null)
            {
                ApplyValidationSummary(new OperatorEditorValidationSummary(new[]
                {
                    OperatorEditorValidationIssue.Error(string.Empty, string.Empty, "OPERATOR_EDITOR_TARGET_MISSING", "未找到可提交的目标节点，已拒绝提交。")
                }));
                JumpToFirstError();
                return false;
            }

            OperatorEditorValidationSummary validation = OperatorEditorValidationSummary.Valid;
            bool committed;
            try
            {
                committed = _session.TryCommitToTarget(target, out validation);
            }
            catch (ObjectDisposedException ex)
            {
                ApplyValidationSummary(new OperatorEditorValidationSummary(new[]
                {
                    OperatorEditorValidationIssue.Error(string.Empty, string.Empty, "OPERATOR_EDITOR_DISPOSED", "编辑器会话已关闭，无法提交：" + ex.Message)
                }));
                return false;
            }
            catch (InvalidOperationException ex)
            {
                ApplyValidationSummary(new OperatorEditorValidationSummary(new[]
                {
                    OperatorEditorValidationIssue.Error(string.Empty, string.Empty, "OPERATOR_EDITOR_COMMIT_REJECTED", "提交参数失败：" + ex.Message)
                }));
                JumpToFirstError();
                return false;
            }

            ApplyValidationSummary(validation);
            if (!committed)
            {
                JumpToFirstError();
                return false;
            }

            _detached = true;
            _hasValidationErrors = false;
            _firstValidationErrorSummary = string.Empty;
            DisposeLastTrialSnapshot();
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(HasValidationErrors));
            OnPropertyChanged(nameof(FirstValidationErrorSummary));
            RaiseCommandStates();

            EventHandler handler = Committed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }

            return true;
        }

        /// <summary>TBD-29「取消/关闭」：经协调器执行脏草稿询问与试算排空，确认放弃后丢弃会话并触发 <see cref="Closed"/>。</summary>
        public async Task<bool> CancelAsync()
        {
            if (_detached)
            {
                return true;
            }

            try
            {
                bool closed = await _coordinator.CloseAsync().ConfigureAwait(true);
                if (!closed)
                {
                    return false;
                }

                _detached = true;
                DisposeLastTrialSnapshot();
                RaiseCommandStates();
                EventHandler handler = Closed;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }

                return true;
            }
            catch (ObjectDisposedException ex)
            {
                Trace.TraceWarning("关闭算子编辑器时会话已释放：{0}", ex.Message);
                _detached = true;
                DisposeLastTrialSnapshot();
                return true;
            }
        }

        /// <summary>重置二级草稿到打开时基线并清理试算快照与校验错误。</summary>
        public void ResetDraft()
        {
            if (_detached || IsReadOnly || IsReadOnlyFallback)
            {
                return;
            }

            _session.ResetDraft();
            DisposeLastTrialSnapshot();
            _trialStatusText = "尚未试算";
            _trialElapsedText = string.Empty;
            SyncValidationFromSession();
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(HasValidationErrors));
            OnPropertyChanged(nameof(FirstValidationErrorSummary));
            OnPropertyChanged(nameof(TrialStatusText));
            OnPropertyChanged(nameof(TrialElapsedText));
            RaiseCommandStates();
        }

        /// <summary>
        /// TBD-29「执行（试算）」：以后台前缀克隆流试算当前二级草稿，绝不修改原节点或主流程历史；
        /// 迟到/被取代结果当场释放；有效结果回调编辑器并保留至下次替换或关闭。
        /// </summary>
        public async Task<OperatorEditorTrialSnapshot> RunTrialAsync()
        {
            if (_detached || IsReadOnly || IsReadOnlyFallback || _trialService == null)
            {
                return null;
            }

            OperatorEditorSession session = _session;
            ProjectFlow<JObject> flow = _sourceFlowProvider != null ? _sourceFlowProvider() : null;
            if (flow == null)
            {
                _trialStatusText = "当前没有可试算的流程";
                OnPropertyChanged(nameof(TrialStatusText));
                return null;
            }

            StudioDebugRunOptions options = _trialOptionsProvider != null ? _trialOptionsProvider() : null;
            if (options == null)
            {
                options = StudioDebugRunOptions.Default;
            }

            // 再次点击「执行试算」时由试算服务按递增代际号取消前一次在途试算，迟到回调以本地尝试序号与代际号双重过滤。
            int attempt = ++_trialAttempt;
            _trialInFlight = true;
            _trialStatusText = "正在试算草稿…";
            _trialElapsedText = string.Empty;
            OnPropertyChanged(nameof(IsTrialRunning));
            OnPropertyChanged(nameof(TrialStatusText));
            OnPropertyChanged(nameof(TrialElapsedText));
            RaiseCommandStates();

            OperatorEditorTrialSnapshot accepted = null;
            try
            {
                OperatorEditorTrialSnapshot snapshot = await _coordinator
                    .RunActiveDraftTrialAsync(flow, options, System.Threading.CancellationToken.None)
                    .ConfigureAwait(true);
                bool isCurrentAttempt = !_detached && attempt == _trialAttempt;
                if (snapshot == null)
                {
                    if (isCurrentAttempt)
                    {
                        _trialStatusText = "试算结果已过期，已丢弃";
                        _trialElapsedText = string.Empty;
                    }
                }
                else if (!isCurrentAttempt
                    || !ReferenceEquals(_coordinator.ActiveSession, session)
                    || snapshot.GenerationId != _trialService.CurrentGenerationId)
                {
                    snapshot.Dispose();
                    if (isCurrentAttempt)
                    {
                        _trialStatusText = "试算结果已过期，已丢弃";
                        _trialElapsedText = string.Empty;
                    }
                }
                else if (IsCanceledOrSuperseded(snapshot.ErrorCode))
                {
                    _trialStatusText = snapshot.ErrorCode == OperatorTrialErrorCodes.Busy
                        ? "上一次试算尚未结束，本次未启动"
                        : "试算已取消";
                    _trialElapsedText = string.Empty;
                    snapshot.Dispose();
                }
                else
                {
                    // 新快照在成功移交给 _lastTrialSnapshot 之前由本方法确定性持有：
                    // 无论编辑器回调还是旧快照释放抛异常，均在 finally 兜底释放，绝不泄漏显示帧。
                    bool adopted = false;
                    try
                    {
                        IStudioOperatorEditor editor = session.Editor;
                        if (editor != null)
                        {
                            editor.OnTrialResultApplied(snapshot);
                        }

                        DisposeLastTrialSnapshot();
                        _lastTrialSnapshot = snapshot;
                        accepted = snapshot;
                        adopted = true;
                        _trialStatusText = DescribeTrialStatus(snapshot);
                        _trialElapsedText = FormatElapsed(snapshot.ElapsedMs);
                    }
                    finally
                    {
                        if (!adopted)
                        {
                            snapshot.Dispose();
                        }
                    }
                }
            }
            catch (ObjectDisposedException ex)
            {
                Trace.TraceWarning("草稿试算时会话已释放：{0}", ex.Message);
                if (attempt == _trialAttempt)
                {
                    _trialStatusText = "试算服务已关闭，未能执行试算";
                    _trialElapsedText = string.Empty;
                }
            }
            catch (InvalidOperationException ex)
            {
                Log("草稿试算被拒绝：" + ex.Message);
                if (attempt == _trialAttempt)
                {
                    _trialStatusText = "试算未执行：" + ex.Message;
                    _trialElapsedText = string.Empty;
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("草稿试算失败：{0}", ex.Message);
                if (attempt == _trialAttempt)
                {
                    _trialStatusText = "试算失败：" + ex.Message;
                    _trialElapsedText = string.Empty;
                }
            }
            finally
            {
                if (attempt == _trialAttempt)
                {
                    _trialInFlight = false;
                    OnPropertyChanged(nameof(IsTrialRunning));
                    OnPropertyChanged(nameof(TrialStatusText));
                    OnPropertyChanged(nameof(TrialElapsedText));
                    RaiseCommandStates();
                }
            }

            return accepted;
        }

        /// <summary>取消在途草稿试算并进行有界排空；迟到结果由试算服务按代际号丢弃并释放。</summary>
        public async Task CancelTrialAsync()
        {
            if (_detached || _trialService == null)
            {
                return;
            }

            _trialService.RequestCancelCurrent();
            bool drained;
            try
            {
                drained = await _trialService.CancelAndDrainAsync(3000).ConfigureAwait(true);
            }
            catch (ObjectDisposedException ex)
            {
                Trace.TraceWarning("取消草稿试算时服务已释放：{0}", ex.Message);
                return;
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("取消草稿试算排空失败：{0}", ex.Message);
                return;
            }

            if (!drained)
            {
                _trialStatusText = "取消试算超时，草稿试算仍在运行";
                _trialElapsedText = string.Empty;
                OnPropertyChanged(nameof(TrialStatusText));
                OnPropertyChanged(nameof(TrialElapsedText));
                return;
            }

            if (!_trialInFlight)
            {
                _trialStatusText = "试算已取消";
                _trialElapsedText = string.Empty;
                OnPropertyChanged(nameof(TrialStatusText));
                OnPropertyChanged(nameof(TrialElapsedText));
            }
        }

        /// <summary>脱离宿主：置位已关闭标记并释放最近一次试算快照持有的显示帧；重复调用幂等安全。</summary>
        public void Detach()
        {
            _detached = true;
            DisposeLastTrialSnapshot();
            RaiseCommandStates();
        }

        /// <summary>释放适配器（等价于 <see cref="Detach"/>）；不释放协调器与调试会话（由视图模型统一释放）。</summary>
        public void Dispose()
        {
            Detach();
        }

        private bool CanEditDraft()
        {
            return !_detached && !IsReadOnly && !IsReadOnlyFallback;
        }

        private void JumpToFirstError()
        {
            OperatorEditorValidationSummary summary = _session.LastValidation;
            OperatorEditorValidationIssue firstError = summary != null ? summary.FirstError : null;
            if (firstError == null)
            {
                return;
            }

            OperatorEditorHostTabItem targetTab = FindTab(firstError.TabKey);
            if (targetTab != null && !ReferenceEquals(SelectedTab, targetTab))
            {
                SelectedTab = targetTab;
            }

            IStudioOperatorEditor editor = _session.Editor;
            if (editor != null)
            {
                editor.TryFocusField(firstError.TabKey, firstError.FieldKey);
            }
        }

        private OperatorEditorHostTabItem FindTab(string tabKey)
        {
            if (string.IsNullOrEmpty(tabKey))
            {
                return null;
            }

            for (int i = 0; i < _tabs.Count; i++)
            {
                if (string.Equals(_tabs[i].TabKey, tabKey, StringComparison.Ordinal))
                {
                    return _tabs[i];
                }
            }

            return null;
        }

        private void SyncValidationFromSession()
        {
            ApplyValidationSummary(_session.LastValidation);
        }

        private void ApplyValidationSummary(OperatorEditorValidationSummary summary)
        {
            OperatorEditorValidationIssue firstError = summary != null ? summary.FirstError : null;
            _hasValidationErrors = firstError != null;
            _firstValidationErrorSummary = firstError != null ? FormatValidationIssue(firstError) : string.Empty;
            OnPropertyChanged(nameof(HasValidationErrors));
            OnPropertyChanged(nameof(FirstValidationErrorSummary));
            RaiseCommandStates();
        }

        private static string FormatValidationIssue(OperatorEditorValidationIssue issue)
        {
            if (issue == null)
            {
                return string.Empty;
            }

            string message = issue.Message ?? string.Empty;
            if (string.IsNullOrWhiteSpace(message))
            {
                message = string.IsNullOrWhiteSpace(issue.ErrorCode) ? "参数校验未通过。" : issue.ErrorCode;
            }

            return message;
        }

        private static string DescribeTrialStatus(OperatorEditorTrialSnapshot snapshot)
        {
            if (snapshot.NodeState == StudioNodeRunState.Ok)
            {
                return "试算完成";
            }

            string stateText = StudioRunStateFormat.ToText(snapshot.NodeState);
            if (!string.IsNullOrWhiteSpace(snapshot.Message))
            {
                return "试算完成（" + stateText + "）：" + snapshot.Message;
            }

            return "试算完成（" + stateText + "）";
        }

        private static string FormatElapsed(double elapsedMs)
        {
            if (double.IsNaN(elapsedMs) || double.IsInfinity(elapsedMs) || elapsedMs < 0.0)
            {
                return string.Empty;
            }

            if (elapsedMs >= 1000.0)
            {
                return (elapsedMs / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " s";
            }

            return Math.Round(elapsedMs, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture) + " ms";
        }

        private static bool IsCanceledOrSuperseded(string errorCode)
        {
            return string.Equals(errorCode, OperatorTrialErrorCodes.Canceled, StringComparison.Ordinal)
                || string.Equals(errorCode, OperatorTrialErrorCodes.Superseded, StringComparison.Ordinal)
                || string.Equals(errorCode, OperatorTrialErrorCodes.Busy, StringComparison.Ordinal);
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }

        private void DisposeLastTrialSnapshot()
        {
            OperatorEditorTrialSnapshot snapshot = _lastTrialSnapshot;
            _lastTrialSnapshot = null;
            if (snapshot != null)
            {
                snapshot.Dispose();
            }
        }

        private void Log(string message)
        {
            if (_log != null && !string.IsNullOrWhiteSpace(message))
            {
                _log(message);
            }
        }

        private void RaiseCommandStates()
        {
            _jumpToFirstErrorCommand.RaiseCanExecuteChanged();
            _trialRunCommand.RaiseCanExecuteChanged();
            _cancelTrialCommand.RaiseCanExecuteChanged();
            _confirmCommand.RaiseCanExecuteChanged();
            _cancelCommand.RaiseCanExecuteChanged();
            _resetDraftCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(IsReadOnly));
            OnPropertyChanged(nameof(IsReadOnlyFallback));
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        private static IReadOnlyList<OperatorEditorHostTabItem> BuildTabs(OperatorEditorSession session)
        {
            var tabs = new List<OperatorEditorHostTabItem>();
            IStudioOperatorEditor editor = session.Editor;
            if (editor == null || editor.Tabs == null)
            {
                return new ReadOnlyCollection<OperatorEditorHostTabItem>(tabs);
            }

            for (int i = 0; i < editor.Tabs.Count; i++)
            {
                OperatorEditorTabDescriptor descriptor = editor.Tabs[i];
                if (descriptor == null)
                {
                    continue;
                }

                tabs.Add(new OperatorEditorHostTabItem(descriptor.TabKey, descriptor.Title, ConvertTabContent(descriptor.Content)));
            }

            return new ReadOnlyCollection<OperatorEditorHostTabItem>(tabs);
        }

        private static object ConvertTabContent(object content)
        {
            var parameterEntries = content as IReadOnlyList<ReadOnlyFallbackParameterEntry>;
            if (parameterEntries != null)
            {
                var rows = new List<string>(parameterEntries.Count);
                for (int i = 0; i < parameterEntries.Count; i++)
                {
                    ReadOnlyFallbackParameterEntry entry = parameterEntries[i];
                    if (entry != null)
                    {
                        rows.Add(entry.Key + "：" + entry.Value);
                    }
                }

                return BuildReadOnlyRowsPanel(rows, "该节点没有参数记录。");
            }

            var portEntries = content as IReadOnlyList<ReadOnlyFallbackPortEntry>;
            if (portEntries != null)
            {
                var rows = new List<string>(portEntries.Count);
                for (int i = 0; i < portEntries.Count; i++)
                {
                    ReadOnlyFallbackPortEntry entry = portEntries[i];
                    if (entry != null)
                    {
                        rows.Add(entry.DisplayName + "（" + entry.Name + " · " + entry.ValueKindText + "）");
                    }
                }

                return BuildReadOnlyRowsPanel(rows, "该工具未定义输出端口。");
            }

            return content;
        }

        private static FrameworkElement BuildReadOnlyRowsPanel(IReadOnlyList<string> rows, string emptyText)
        {
            var panel = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
            if (rows == null || rows.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = emptyText,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    FontSize = 11.5,
                    Foreground = SecondaryTextBrush,
                    TextWrapping = TextWrapping.Wrap
                });
                return panel;
            }

            for (int i = 0; i < rows.Count; i++)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = rows[i],
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    FontSize = 11.5,
                    Foreground = i == 0 ? PrimaryTextBrush : SecondaryTextBrush,
                    Margin = new Thickness(0, 0, 0, 5),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            return panel;
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        /// <summary>宿主视图模型轻量中继命令：CanExecute 由宿主状态实时计算。</summary>
        private sealed class HostRelayCommand : ICommand
        {
            private readonly Action _execute;
            private readonly Func<bool> _canExecute;

            public HostRelayCommand(Action execute, Func<bool> canExecute)
            {
                _execute = execute ?? throw new ArgumentNullException(nameof(execute));
                _canExecute = canExecute;
            }

            public event EventHandler CanExecuteChanged;

            public bool CanExecute(object parameter)
            {
                return _canExecute == null || _canExecute();
            }

            public void Execute(object parameter)
            {
                if (!CanExecute(parameter))
                {
                    return;
                }

                _execute();
            }

            public void RaiseCanExecuteChanged()
            {
                EventHandler handler = CanExecuteChanged;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            }
        }
    }
}
