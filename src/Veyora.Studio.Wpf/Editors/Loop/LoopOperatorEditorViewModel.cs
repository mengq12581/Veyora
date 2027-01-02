using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.Wpf.Editors.Loop
{
    /// <summary>循环模式选项（枚举值、规范中文落盘文本、界面显示名与内置步长说明）。</summary>
    public sealed class LoopModeOption
    {
        /// <summary>初始化循环模式选项。</summary>
        public LoopModeOption(LoopMode mode, string canonicalText, string displayName, string stepText)
        {
            Mode = mode;
            CanonicalText = canonicalText ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            StepText = stepText ?? string.Empty;
        }

        /// <summary>循环模式枚举（与旧工程 0/1/2 一致）。</summary>
        public LoopMode Mode { get; }

        /// <summary>规范落盘文本（递增 / 递减 / 无限）。</summary>
        public string CanonicalText { get; }

        /// <summary>界面显示名。</summary>
        public string DisplayName { get; }

        /// <summary>内置步长说明（+1 / -1 / 无）。</summary>
        public string StepText { get; }

        /// <summary>返回界面显示名，便于调试与日志。</summary>
        public override string ToString()
        {
            return DisplayName;
        }
    }

    /// <summary>
    /// 循环块（<see cref="ToolTypeIds.Loop"/>）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// <para>
    /// 1. 规范键：<c>mForMode</c>（递增 +1 / 递减 -1 / 无限，兼容加载旧工程 0/1/2 与英文别名）、
    ///    <c>mStarStr</c> / <c>mOverStr</c>（双态直接值 ↔ 引用链接，非无限模式必填）与 <c>maxIterations</c>（&gt;= 0，0 表示不限）；
    /// 2. 无限模式且 <c>maxIterations == 0</c> 给出非阻断 Warning 提示设置安全上限；
    /// 3. 递增模式起始边界大于结束边界、递减模式结束边界小于起始边界时给出非阻断 Warning 提示“将执行 0 次并跳过循环体”，
    ///    与 <c>LoopBlockNodeHandler</c> 实际边界语义一致，不阻断合法提交；
    /// 4. 节点参数中未展示的未知历史键原位保留；修改仅落在独立草稿节点，取消/丢弃后原节点零脏写；只读保护下禁止写入。
    /// </para>
    /// </summary>
    public sealed class LoopOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>唯一页签键（基本参数）。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>旧工程未配置链接的占位文本。</summary>
        public const string LinkSentinel = "数据链接";

        /// <summary>旧工程未配置链接的备选占位文本。</summary>
        public const string LinkSentinelAlternate = "链接数据";

        /// <summary>空值或未配置时的只读占位文本。</summary>
        public const string EmptyDisplayText = "—";

        /// <summary>零次循环警告固定字段键。</summary>
        private const string KeyStart = "mStarStr";
        private const string KeyEnd = "mOverStr";
        private const string KeyMode = "mForMode";
        private const string KeyMaxIterations = "maxIterations";

        private static readonly string[] ModeReadKeys = { "mForMode", "mode", "loopMode" };
        private static readonly string[] StartReadKeys = { "mStarStr", "start", "startExpression", "from" };
        private static readonly string[] EndReadKeys = { "mOverStr", "end", "endExpression", "to" };
        private static readonly string[] MaxIterationsReadKeys = { "maxIterations", "maxIteration", "limit" };

        private readonly OperatorEditorContext _context;
        private readonly IReadOnlyList<LoopModeOption> _modeOptions;
        private readonly IReadOnlyCollection<DataLinkValueKind> _numberKinds;
        private readonly List<DataLinkCandidate> _startCandidates;
        private readonly List<DataLinkCandidate> _endCandidates;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<LoopOperatorEditorView> _views = new List<LoopOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;

        private LoopMode _selectedMode = LoopMode.Increment;
        private ParameterValueMode _startMode = ParameterValueMode.Literal;
        private string _startLiteralText = "0";
        private string _startLinkExpression = string.Empty;
        private ParameterValueMode _endMode = ParameterValueMode.Literal;
        private string _endLiteralText = "0";
        private string _endLinkExpression = string.Empty;
        private string _maxIterationsText = "0";

        private bool _suppressNotifications;
        private int _disposedFlag;

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _trialIndexText = EmptyDisplayText;
        private string _trialResultText = EmptyDisplayText;

        /// <summary>初始化循环块编辑器视图模型并从草稿节点加载当前参数。</summary>
        public LoopOperatorEditorViewModel(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _numberKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Number, DataLinkValueKind.Integer });
            _modeOptions = BuildModeOptions();
            _startCandidates = ResolveCandidates(KeyStart);
            _endCandidates = ResolveCandidates(KeyEnd);
            _draft = context.DraftNode;
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Loop; }
        }

        /// <inheritdoc />
        public bool IsReadOnlyFallback
        {
            get { return false; }
        }

        /// <summary>初始化上下文（供测试与宿主读取工具元数据）。</summary>
        public OperatorEditorContext Context
        {
            get { return _context; }
        }

        /// <summary>当前编辑器是否处于只读打开状态。</summary>
        public bool IsReadOnly
        {
            get { return _context.IsReadOnly; }
        }

        /// <summary>当前是否允许编辑草稿（非只读且未释放）。</summary>
        public bool CanEdit
        {
            get { return !_context.IsReadOnly && !IsDisposed; }
        }

        /// <summary>界面控件是否可编辑（只读打开时为 false）。</summary>
        public bool IsEditable
        {
            get { return CanEdit; }
        }

        /// <summary>是否已释放。</summary>
        public bool IsDisposed
        {
            get { return Volatile.Read(ref _disposedFlag) != 0; }
        }

        /// <inheritdoc />
        public IReadOnlyList<OperatorEditorTabDescriptor> Tabs
        {
            get
            {
                ThrowIfDisposed();
                return _tabs ?? (_tabs = BuildTabs());
            }
        }

        /// <summary>3 种循环模式选项（递增 / 递减 / 无限）。</summary>
        public IReadOnlyList<LoopModeOption> ModeOptions
        {
            get { return _modeOptions; }
        }

        /// <summary>起止边界双态的期望值种类（数值/整数）。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedNumberKinds
        {
            get { return _numberKinds; }
        }

        /// <summary>起始边界候选（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> StartCandidates
        {
            get { return _startCandidates; }
        }

        /// <summary>结束边界候选（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> EndCandidates
        {
            get { return _endCandidates; }
        }

        /// <summary>循环模式（mForMode：递增 / 递减 / 无限，规范落盘为中文文本）。</summary>
        public LoopMode SelectedMode
        {
            get { return _selectedMode; }
            set
            {
                if (SetField(ref _selectedMode, value, nameof(SelectedMode)))
                {
                    OnPropertyChanged(nameof(SelectedModeOption));
                    NotifyComputedState();
                    OnFieldEdited();
                }
            }
        }

        /// <summary>当前选中的循环模式选项（只读派生）。</summary>
        public LoopModeOption SelectedModeOption
        {
            get
            {
                for (int i = 0; i < _modeOptions.Count; i++)
                {
                    if (_modeOptions[i].Mode == _selectedMode)
                    {
                        return _modeOptions[i];
                    }
                }

                return _modeOptions[0];
            }
        }

        /// <summary>当前模式下内置步长与退出方式的明示提示。</summary>
        public string StepHintText
        {
            get
            {
                switch (_selectedMode)
                {
                    case LoopMode.Increment:
                        return "递增模式：内置步长 +1（无需填写步长），从起始边界逐轮加 1，直到超过结束边界（含边界）。";
                    case LoopMode.Decrement:
                        return "递减模式：内置步长 -1（无需填写步长），从结束边界逐轮减 1，直到小于起始边界（含边界）。";
                    default:
                        return "无限模式：不读取起止边界，每轮按 0、1、2… 递增 Index；请设置安全上限或确保循环体可通过条件 / 取消退出。";
                }
            }
        }

        /// <summary>当前模式是否使用起止边界（无限模式下起止边界不参与计算）。</summary>
        public bool IsBoundsEnabled
        {
            get { return _selectedMode != LoopMode.Infinite; }
        }

        /// <summary>起始边界双态模式（mStarStr：直接值 ↔ 链接）。</summary>
        public ParameterValueMode StartMode
        {
            get { return _startMode; }
            set
            {
                if (SetField(ref _startMode, value, nameof(StartMode)))
                {
                    NotifyComputedState();
                    OnFieldEdited();
                }
            }
        }

        /// <summary>起始边界直接值文本。</summary>
        public string StartLiteralText
        {
            get { return _startLiteralText; }
            set
            {
                if (SetField(ref _startLiteralText, value ?? string.Empty, nameof(StartLiteralText)))
                {
                    NotifyComputedState();
                    OnFieldEdited();
                }
            }
        }

        /// <summary>起始边界链接表达式。</summary>
        public string StartLinkExpression
        {
            get { return _startLinkExpression; }
            set
            {
                if (SetField(ref _startLinkExpression, value ?? string.Empty, nameof(StartLinkExpression)))
                {
                    NotifyComputedState();
                    OnFieldEdited();
                }
            }
        }

        /// <summary>结束边界双态模式（mOverStr：直接值 ↔ 链接）。</summary>
        public ParameterValueMode EndMode
        {
            get { return _endMode; }
            set
            {
                if (SetField(ref _endMode, value, nameof(EndMode)))
                {
                    NotifyComputedState();
                    OnFieldEdited();
                }
            }
        }

        /// <summary>结束边界直接值文本。</summary>
        public string EndLiteralText
        {
            get { return _endLiteralText; }
            set
            {
                if (SetField(ref _endLiteralText, value ?? string.Empty, nameof(EndLiteralText)))
                {
                    NotifyComputedState();
                    OnFieldEdited();
                }
            }
        }

        /// <summary>结束边界链接表达式。</summary>
        public string EndLinkExpression
        {
            get { return _endLinkExpression; }
            set
            {
                if (SetField(ref _endLinkExpression, value ?? string.Empty, nameof(EndLinkExpression)))
                {
                    NotifyComputedState();
                    OnFieldEdited();
                }
            }
        }

        /// <summary>最大迭代次数安全上限文本（maxIterations，整数 &gt;= 0，0 表示不限）。</summary>
        public string MaxIterationsText
        {
            get { return _maxIterationsText; }
            set
            {
                if (SetField(ref _maxIterationsText, value ?? string.Empty, nameof(MaxIterationsText)))
                {
                    NotifyComputedState();
                    OnFieldEdited();
                }
            }
        }

        /// <summary>循环配置摘要（模式、步长、预计迭代次数或安全上限）。</summary>
        public string LoopSummaryText
        {
            get { return BuildLoopSummary(); }
        }

        /// <summary>零次循环非阻断 Warning 文案（不触发时为空字符串）。</summary>
        public string ZeroIterationWarningText
        {
            get { return BuildZeroIterationWarning(); }
        }

        /// <summary>无限循环未设置安全上限的非阻断 Warning 文案（不触发时为空字符串）。</summary>
        public string InfiniteIterationWarningText
        {
            get { return BuildInfiniteWarning(); }
        }

        /// <summary>是否存在零次循环 Warning。</summary>
        public bool HasZeroIterationWarning
        {
            get { return ZeroIterationWarningText.Length > 0; }
        }

        /// <summary>是否存在无限循环无上限 Warning。</summary>
        public bool HasInfiniteWarning
        {
            get { return InfiniteIterationWarningText.Length > 0; }
        }

        /// <summary>是否存在任意非阻断 Warning。</summary>
        public bool HasAnyWarning
        {
            get { return HasZeroIterationWarning || HasInfiniteWarning; }
        }

        /// <summary>起始边界校验错误文案。</summary>
        public string StartErrorMessage
        {
            get { return GetFieldError(KeyStart); }
        }

        /// <summary>起始边界是否存在校验错误。</summary>
        public bool StartHasError
        {
            get { return StartErrorMessage.Length > 0; }
        }

        /// <summary>结束边界校验错误文案。</summary>
        public string EndErrorMessage
        {
            get { return GetFieldError(KeyEnd); }
        }

        /// <summary>结束边界是否存在校验错误。</summary>
        public bool EndHasError
        {
            get { return EndErrorMessage.Length > 0; }
        }

        /// <summary>最大迭代次数校验错误文案。</summary>
        public string MaxIterationsErrorMessage
        {
            get { return GetFieldError(KeyMaxIterations); }
        }

        /// <summary>最大迭代次数是否存在校验错误。</summary>
        public bool MaxIterationsHasError
        {
            get { return MaxIterationsErrorMessage.Length > 0; }
        }

        /// <summary>最近一次试算结果状态文案。</summary>
        public string TrialStatusText
        {
            get { return _trialStatusText; }
            private set { SetField(ref _trialStatusText, value ?? string.Empty, nameof(TrialStatusText)); }
        }

        /// <summary>最近一次试算耗时文案。</summary>
        public string TrialElapsedText
        {
            get { return _trialElapsedText; }
            private set { SetField(ref _trialElapsedText, value ?? string.Empty, nameof(TrialElapsedText)); }
        }

        /// <summary>试算结束时循环块最后一次输出的 Index 端口值（只读展示）。</summary>
        public string TrialIndexText
        {
            get { return _trialIndexText; }
            private set { SetField(ref _trialIndexText, value ?? EmptyDisplayText, nameof(TrialIndexText)); }
        }

        /// <summary>试算结束时循环块最后一次输出的 Result 端口值（只读展示）。</summary>
        public string TrialResultText
        {
            get { return _trialResultText; }
            private set { SetField(ref _trialResultText, value ?? EmptyDisplayText, nameof(TrialResultText)); }
        }

        /// <summary>最近一次应用到编辑器的试算代际号。</summary>
        public long LastTrialGenerationId { get; private set; }

        /// <summary>最近一次试算的目标节点运行状态。</summary>
        public StudioNodeRunState LastTrialNodeState { get; private set; }

        /// <inheritdoc />
        public OperatorEditorValidationSummary ValidateAndSyncToDraft(ProjectNode draftNode)
        {
            ThrowIfDisposed();
            if (draftNode == null)
            {
                throw new ArgumentNullException(nameof(draftNode));
            }

            _draft = draftNode;
            var issues = new List<OperatorEditorValidationIssue>();
            if (_context.IsReadOnly)
            {
                var readOnlySummary = new OperatorEditorValidationSummary(issues);
                ApplyFieldErrors(readOnlySummary);
                return readOnlySummary;
            }

            if (_selectedMode != LoopMode.Infinite)
            {
                // 起止边界均须完整校验（不使用短路运算，避免只报告首错而漏报另一侧）。
                ValidateBound(
                    issues,
                    KeyStart,
                    "起始边界",
                    _startMode,
                    _startLiteralText,
                    _startLinkExpression,
                    "LOOP_START_REQUIRED",
                    "LOOP_START_LINK_INVALID",
                    "LOOP_START_INVALID");
                ValidateBound(
                    issues,
                    KeyEnd,
                    "结束边界",
                    _endMode,
                    _endLiteralText,
                    _endLinkExpression,
                    "LOOP_END_REQUIRED",
                    "LOOP_END_LINK_INVALID",
                    "LOOP_END_INVALID");
            }

            int maxIterations;
            bool maxValid = TryValidateMaxIterations(issues, out maxIterations);

            if (_selectedMode == LoopMode.Infinite && maxValid && maxIterations == 0)
            {
                issues.Add(OperatorEditorValidationIssue.Warning(
                    KeyMaxIterations,
                    BasicTabKey,
                    "LOOP_INFINITE_NO_LIMIT",
                    "无限循环未设置安全上限（maxIterations = 0）：建议设置正数安全上限，或确保循环体可通过条件分支 / 外部取消退出。"));
            }

            if (_selectedMode != LoopMode.Infinite)
            {
                double startValue;
                double endValue;
                if (TryResolveLiteralBound(_startMode, _startLiteralText, _startLinkExpression, out startValue)
                    && TryResolveLiteralBound(_endMode, _endLiteralText, _endLinkExpression, out endValue))
                {
                    bool zeroIterations = _selectedMode == LoopMode.Increment ? startValue > endValue : endValue < startValue;
                    if (zeroIterations)
                    {
                        issues.Add(OperatorEditorValidationIssue.Warning(
                            KeyStart,
                            BasicTabKey,
                            "LOOP_ZERO_ITERATIONS",
                            BuildZeroIterationMessage(startValue, endValue)));
                    }
                }
            }

            SyncToDraft(maxValid ? maxIterations : (int?)null);
            var summary = new OperatorEditorValidationSummary(issues);
            ApplyFieldErrors(summary);
            return summary;
        }

        /// <inheritdoc />
        public void ReloadFromDraft(ProjectNode draftNode)
        {
            ThrowIfDisposed();
            if (draftNode == null)
            {
                throw new ArgumentNullException(nameof(draftNode));
            }

            LoadFromDraftCore(draftNode);
        }

        /// <inheritdoc />
        public void OnTrialResultApplied(OperatorEditorTrialSnapshot trialSnapshot)
        {
            ThrowIfDisposed();
            if (trialSnapshot == null)
            {
                throw new ArgumentNullException(nameof(trialSnapshot));
            }

            LastTrialGenerationId = trialSnapshot.GenerationId;
            LastTrialNodeState = trialSnapshot.NodeState;
            TrialIndexText = FormatPortValue(trialSnapshot.NodePortValues, "Index");
            TrialResultText = FormatPortValue(trialSnapshot.NodePortValues, "Result");
            TrialStatusText = DescribeTrialState(trialSnapshot.NodeState, trialSnapshot.Message);
            TrialElapsedText = FormatElapsed(trialSnapshot.ElapsedMs);
        }

        /// <inheritdoc />
        public bool TryFocusField(string tabKey, string fieldKey)
        {
            if (IsDisposed || string.IsNullOrWhiteSpace(fieldKey))
            {
                return false;
            }

            EnsureViews();
            string normalizedField = NormalizeFocusFieldKey(fieldKey);
            string normalizedTab = string.IsNullOrWhiteSpace(tabKey) ? null : tabKey.Trim();
            // 指定页签键时严格按页签过滤：字段不在该页签上返回 false，绝不跨页签误聚焦。
            for (int i = 0; i < _views.Count; i++)
            {
                LoopOperatorEditorView view = _views[i];
                if (normalizedTab != null && !string.Equals(view.TabKey, normalizedTab, StringComparison.Ordinal))
                {
                    continue;
                }

                if (view.TryFocusField(normalizedField))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>释放编辑器：清空视图与错误缓存并抑制后续回调；重复调用幂等安全。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
            {
                return;
            }

            _views.Clear();
            _tabs = null;
            _fieldErrors.Clear();
        }

        private IReadOnlyList<OperatorEditorTabDescriptor> BuildTabs()
        {
            var basicView = new LoopOperatorEditorView();
            basicView.Initialize(this);
            _views.Clear();
            _views.Add(basicView);
            return new ReadOnlyCollection<OperatorEditorTabDescriptor>(new List<OperatorEditorTabDescriptor>
            {
                new OperatorEditorTabDescriptor(BasicTabKey, "基本参数", basicView)
            });
        }

        private void EnsureViews()
        {
            if (_tabs == null)
            {
                _tabs = BuildTabs();
            }
        }

        private void LoadFromDraftCore(ProjectNode draftNode)
        {
            if (draftNode == null)
            {
                return;
            }

            _draft = draftNode;
            _suppressNotifications = true;
            try
            {
                JObject parameters = draftNode.Parameters ?? new JObject();

                bool modePresent;
                JToken modeToken = ReadFirstToken(parameters, ModeReadKeys, out modePresent);
                _selectedMode = modePresent ? ParseLoopModeToken(modeToken, LoopMode.Increment) : LoopMode.Increment;

                bool startPresent;
                string startText = ReadFirstScalarText(parameters, StartReadKeys, out startPresent);
                if (!startPresent)
                {
                    startText = "0";
                }

                LoadOperand(startText, out _startMode, out _startLiteralText, out _startLinkExpression);

                bool endPresent;
                string endText = ReadFirstScalarText(parameters, EndReadKeys, out endPresent);
                if (!endPresent)
                {
                    endText = "0";
                }

                LoadOperand(endText, out _endMode, out _endLiteralText, out _endLinkExpression);

                bool maxPresent;
                string maxText = ReadFirstScalarText(parameters, MaxIterationsReadKeys, out maxPresent);
                _maxIterationsText = maxPresent ? maxText : "0";

                ResetTrialSummary();
            }
            finally
            {
                _suppressNotifications = false;
            }

            _fieldErrors.Clear();
            RaiseAllPropertiesChanged();
        }

        private void ResetTrialSummary()
        {
            LastTrialGenerationId = 0;
            LastTrialNodeState = StudioNodeRunState.NotRun;
            _trialStatusText = "尚未试算";
            _trialElapsedText = string.Empty;
            _trialIndexText = EmptyDisplayText;
            _trialResultText = EmptyDisplayText;
        }

        private void OnFieldEdited()
        {
            if (_suppressNotifications || _context.IsReadOnly || _draft == null)
            {
                return;
            }

            int maxIterations;
            bool maxValid = TryParseMaxIterations(_maxIterationsText, out maxIterations);
            SyncToDraft(maxValid ? maxIterations : (int?)null);
            _context.NotifyDraftMutated();
        }

        private void SyncToDraft(int? maxIterations)
        {
            if (_context.IsReadOnly || _draft == null)
            {
                return;
            }

            JObject parameters = EnsureDraftParameters();
            if (parameters == null)
            {
                return;
            }

            parameters[KeyMode] = DescribeMode(_selectedMode);
            parameters[KeyStart] = EffectiveValue(_startMode, _startLiteralText, _startLinkExpression);
            parameters[KeyEnd] = EffectiveValue(_endMode, _endLiteralText, _endLinkExpression);
            if (maxIterations.HasValue)
            {
                parameters[KeyMaxIterations] = maxIterations.Value;
            }
        }

        private void NotifyComputedState()
        {
            OnPropertyChanged(nameof(StepHintText));
            OnPropertyChanged(nameof(IsBoundsEnabled));
            OnPropertyChanged(nameof(LoopSummaryText));
            OnPropertyChanged(nameof(ZeroIterationWarningText));
            OnPropertyChanged(nameof(InfiniteIterationWarningText));
            OnPropertyChanged(nameof(HasZeroIterationWarning));
            OnPropertyChanged(nameof(HasInfiniteWarning));
            OnPropertyChanged(nameof(HasAnyWarning));
        }

        private bool ValidateBound(
            List<OperatorEditorValidationIssue> issues,
            string fieldKey,
            string label,
            ParameterValueMode mode,
            string literalText,
            string linkExpression,
            string requiredCode,
            string linkInvalidCode,
            string valueInvalidCode)
        {
            string value = EffectiveValue(mode, literalText, linkExpression);
            if (value.Length == 0 || IsSentinel(value))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey,
                    BasicTabKey,
                    requiredCode,
                    label + "必填：请填写数值或选择数值链接（非无限模式起止边界不可留空）。"));
                return false;
            }

            if (mode == ParameterValueMode.Link)
            {
                if (!IsValidLinkExpression(value))
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        fieldKey,
                        BasicTabKey,
                        linkInvalidCode,
                        label + "链接格式无效（应为 @节点ID:端口、节点:端口 或 $变量）。"));
                    return false;
                }

                return true;
            }

            double ignored;
            if (!TryParseFiniteNumber(value, out ignored))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey,
                    BasicTabKey,
                    valueInvalidCode,
                    label + "直接值必须为有限数值（支持小数与负数）。"));
                return false;
            }

            return true;
        }

        private bool TryValidateMaxIterations(List<OperatorEditorValidationIssue> issues, out int maxIterations)
        {
            maxIterations = 0;
            if (string.IsNullOrWhiteSpace(_maxIterationsText))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    KeyMaxIterations,
                    BasicTabKey,
                    "LOOP_MAX_ITERATIONS_REQUIRED",
                    "最大迭代次数（安全上限）必填：请输入不小于 0 的整数，0 表示不限。"));
                return false;
            }

            if (!TryParseMaxIterations(_maxIterationsText, out maxIterations))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    KeyMaxIterations,
                    BasicTabKey,
                    "LOOP_MAX_ITERATIONS_INVALID",
                    "最大迭代次数（安全上限）必须为不小于 0 的 32 位整数（0 表示不限）。"));
                return false;
            }

            return true;
        }

        private string BuildLoopSummary()
        {
            string modeText = DescribeMode(_selectedMode) + "（步长 " + SelectedModeOption.StepText + "）";
            if (_selectedMode == LoopMode.Infinite)
            {
                int maxIterations;
                if (TryParseMaxIterations(_maxIterationsText, out maxIterations) && maxIterations > 0)
                {
                    return "循环模式：" + DescribeMode(_selectedMode) + "（无内置步长）；安全上限：最多执行 "
                        + maxIterations.ToString(CultureInfo.InvariantCulture) + " 次。";
                }

                return "循环模式：" + DescribeMode(_selectedMode) + "（无内置步长）；未设置安全上限。";
            }

            double startValue;
            double endValue;
            if (TryResolveLiteralBound(_startMode, _startLiteralText, _startLinkExpression, out startValue)
                && TryResolveLiteralBound(_endMode, _endLiteralText, _endLinkExpression, out endValue))
            {
                bool zeroIterations = _selectedMode == LoopMode.Increment ? startValue > endValue : endValue < startValue;
                if (zeroIterations)
                {
                    return "循环模式：" + modeText + "；预计迭代：0 次（将跳过循环体）。";
                }

                // 递增（start..end）与递减（end..start）的迭代次数均为 floor(end - start) + 1。
                double count = Math.Floor(endValue - startValue) + 1.0;
                if (count < 0.0 || double.IsNaN(count) || double.IsInfinity(count))
                {
                    return "循环模式：" + modeText + "；预计迭代次数超出可显示范围。";
                }

                return "循环模式：" + modeText + "；预计迭代：约 " + count.ToString("0", CultureInfo.InvariantCulture) + " 次。";
            }

            return "循环模式：" + modeText + "；起止边界为链接或尚未填写时将留待运行时解析。";
        }

        private string BuildZeroIterationWarning()
        {
            if (_selectedMode == LoopMode.Infinite)
            {
                return string.Empty;
            }

            double startValue;
            double endValue;
            if (!TryResolveLiteralBound(_startMode, _startLiteralText, _startLinkExpression, out startValue)
                || !TryResolveLiteralBound(_endMode, _endLiteralText, _endLinkExpression, out endValue))
            {
                return string.Empty;
            }

            bool zeroIterations = _selectedMode == LoopMode.Increment ? startValue > endValue : endValue < startValue;
            return zeroIterations ? BuildZeroIterationMessage(startValue, endValue) : string.Empty;
        }

        private string BuildInfiniteWarning()
        {
            if (_selectedMode != LoopMode.Infinite)
            {
                return string.Empty;
            }

            int maxIterations;
            if (!TryParseMaxIterations(_maxIterationsText, out maxIterations) || maxIterations != 0)
            {
                return string.Empty;
            }

            return "无限循环未设置安全上限（maxIterations = 0）：建议设置正数安全上限，或确保循环体可通过条件分支 / 外部取消退出。";
        }

        private string BuildZeroIterationMessage(double startValue, double endValue)
        {
            if (_selectedMode == LoopMode.Increment)
            {
                return "当前起止边界将执行 0 次并跳过循环体（递增模式下起始边界 "
                    + FormatBound(startValue) + " 大于结束边界 " + FormatBound(endValue) + "）。";
            }

            return "当前起止边界将执行 0 次并跳过循环体（递减模式下结束边界 "
                + FormatBound(endValue) + " 小于起始边界 " + FormatBound(startValue) + "）。";
        }

        private JObject EnsureDraftParameters()
        {
            if (_draft == null)
            {
                return null;
            }

            if (_draft.Parameters == null)
            {
                _draft.Parameters = new JObject();
            }

            return _draft.Parameters;
        }

        private List<DataLinkCandidate> ResolveCandidates(string portKey)
        {
            var result = new List<DataLinkCandidate>();
            Func<string, int, IReadOnlyList<object>> resolver = _context.ResolveLinkCandidates;
            if (resolver == null)
            {
                return result;
            }

            IReadOnlyList<object> raw;
            try
            {
                raw = resolver(portKey, (int)BindingPhase.ComputeInput);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("解析循环块选源候选失败（端口 {0}）：{1}", portKey, ex.Message);
                return result;
            }

            if (raw == null)
            {
                return result;
            }

            for (int i = 0; i < raw.Count; i++)
            {
                var candidate = raw[i] as DataLinkCandidate;
                if (candidate != null)
                {
                    result.Add(candidate);
                }
            }

            return result;
        }

        private static IReadOnlyList<LoopModeOption> BuildModeOptions()
        {
            return new ReadOnlyCollection<LoopModeOption>(new List<LoopModeOption>
            {
                new LoopModeOption(LoopMode.Increment, "递增", "递增（步长 +1）", "+1"),
                new LoopModeOption(LoopMode.Decrement, "递减", "递减（步长 -1）", "-1"),
                new LoopModeOption(LoopMode.Infinite, "无限", "无限循环（无步长）", "无")
            });
        }

        private static string DescribeMode(LoopMode mode)
        {
            switch (mode)
            {
                case LoopMode.Decrement:
                    return "递减";
                case LoopMode.Infinite:
                    return "无限";
                default:
                    return "递增";
            }
        }

        private static string EffectiveValue(ParameterValueMode mode, string literalText, string linkExpression)
        {
            string raw = mode == ParameterValueMode.Link ? linkExpression : literalText;
            return (raw ?? string.Empty).Trim();
        }

        private static bool TryResolveLiteralBound(
            ParameterValueMode mode,
            string literalText,
            string linkExpression,
            out double value)
        {
            value = 0.0;
            if (mode != ParameterValueMode.Literal)
            {
                return false;
            }

            return TryParseFiniteNumber(EffectiveValue(mode, literalText, linkExpression), out value);
        }

        private static string FormatBound(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static void LoadOperand(
            string rawText,
            out ParameterValueMode mode,
            out string literalText,
            out string linkExpression)
        {
            string trimmed = (rawText ?? string.Empty).Trim();
            literalText = string.Empty;
            linkExpression = string.Empty;
            if (trimmed.Length == 0 || IsSentinel(trimmed))
            {
                mode = ParameterValueMode.Literal;
                return;
            }

            if (IsValidLinkExpression(trimmed))
            {
                mode = ParameterValueMode.Link;
                linkExpression = trimmed;
                return;
            }

            mode = ParameterValueMode.Literal;
            literalText = trimmed;
        }

        private static bool IsValidLinkExpression(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string trimmed = text.Trim();
            if (IsSentinel(trimmed))
            {
                return false;
            }

            string nodeName;
            string portName;
            bool isVariable;
            return DataLinkCandidate.TryParseExpression(trimmed, out nodeName, out portName, out isVariable);
        }

        private static bool IsSentinel(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string trimmed = value.Trim();
            return string.Equals(trimmed, LinkSentinel, StringComparison.Ordinal)
                || string.Equals(trimmed, LinkSentinelAlternate, StringComparison.Ordinal);
        }

        private static bool TryParseFiniteNumber(string text, out double value)
        {
            value = 0.0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            double parsed;
            if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
            {
                return false;
            }

            if (double.IsNaN(parsed) || double.IsInfinity(parsed))
            {
                return false;
            }

            value = parsed;
            return true;
        }

        private static bool TryParseMaxIterations(string text, out int maxIterations)
        {
            maxIterations = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            int parsed;
            if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) || parsed < 0)
            {
                return false;
            }

            maxIterations = parsed;
            return true;
        }

        /// <summary>
        /// 兼容解析循环模式：整型/数字字符串 0..2、中文（递增/递减/无限）与英文别名
        /// （increment/inc、decrement/dec、infinite/inf），与 <c>NodeParameterBinder</c> 的 ParseLoopMode 一致；
        /// 无法识别时回退默认递增。
        /// </summary>
        internal static LoopMode ParseLoopModeToken(JToken token, LoopMode defaultValue)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }

            var value = token as JValue;
            if (value == null || value.Value == null)
            {
                return defaultValue;
            }

            if (value.Type == JTokenType.Integer)
            {
                long numeric = Convert.ToInt64(value.Value, CultureInfo.InvariantCulture);
                if (numeric == 0)
                {
                    return LoopMode.Increment;
                }

                if (numeric == 1)
                {
                    return LoopMode.Decrement;
                }

                if (numeric == 2)
                {
                    return LoopMode.Infinite;
                }

                return defaultValue;
            }

            if (value.Type == JTokenType.Float || value.Type == JTokenType.Boolean)
            {
                return defaultValue;
            }

            string text = Convert.ToString(value.Value, CultureInfo.InvariantCulture);
            if (text == null)
            {
                return defaultValue;
            }

            switch (text.Trim().ToLowerInvariant())
            {
                case "0":
                case "递增":
                case "increment":
                case "inc":
                    return LoopMode.Increment;
                case "1":
                case "递减":
                case "decrement":
                case "dec":
                    return LoopMode.Decrement;
                case "2":
                case "无限":
                case "infinite":
                case "inf":
                    return LoopMode.Infinite;
                default:
                    return defaultValue;
            }
        }

        private static JToken ReadFirstToken(JObject parameters, string[] keys, out bool present)
        {
            present = false;
            if (parameters == null)
            {
                return null;
            }

            for (int i = 0; i < keys.Length; i++)
            {
                JToken token;
                if (!parameters.TryGetValue(keys[i], out token))
                {
                    continue;
                }

                if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                {
                    return null;
                }

                present = true;
                return token;
            }

            return null;
        }

        /// <summary>
        /// 按绑定器键查找顺序读取首个存在的标量文本：首个命中键为 JSON null 时按缺失处理（与绑定器一致）。
        /// </summary>
        private static string ReadFirstScalarText(JObject parameters, string[] keys, out bool present)
        {
            present = false;
            JToken token = ReadFirstToken(parameters, keys, out present);
            if (!present)
            {
                return string.Empty;
            }

            return ConvertTokenToText(token);
        }

        private static string ConvertTokenToText(JToken token)
        {
            var value = token as JValue;
            if (value == null)
            {
                return token.ToString(Formatting.None);
            }

            if (value.Value == null)
            {
                return string.Empty;
            }

            if (value.Type == JTokenType.String)
            {
                return ((string)value.Value ?? string.Empty).Trim();
            }

            if (value.Type == JTokenType.Float)
            {
                double number = Convert.ToDouble(value.Value, CultureInfo.InvariantCulture);
                return number.ToString("R", CultureInfo.InvariantCulture);
            }

            return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static string NormalizeFocusFieldKey(string fieldKey)
        {
            string trimmed = fieldKey.Trim();
            switch (trimmed)
            {
                case "mode":
                case "loopMode":
                    return KeyMode;
                case "start":
                case "startExpression":
                case "from":
                    return KeyStart;
                case "end":
                case "endExpression":
                case "to":
                    return KeyEnd;
                case "maxIteration":
                case "limit":
                    return KeyMaxIterations;
                default:
                    return trimmed;
            }
        }

        private string GetFieldError(string fieldKey)
        {
            string message;
            return _fieldErrors.TryGetValue(fieldKey, out message) ? message : string.Empty;
        }

        private void ApplyFieldErrors(OperatorEditorValidationSummary summary)
        {
            _fieldErrors.Clear();
            if (summary != null)
            {
                IReadOnlyList<OperatorEditorValidationIssue> issues = summary.Issues;
                for (int i = 0; i < issues.Count; i++)
                {
                    OperatorEditorValidationIssue issue = issues[i];
                    if (issue == null || issue.IsWarning || string.IsNullOrEmpty(issue.FieldKey))
                    {
                        continue;
                    }

                    if (!_fieldErrors.ContainsKey(issue.FieldKey))
                    {
                        _fieldErrors[issue.FieldKey] = issue.Message ?? string.Empty;
                    }
                }
            }

            OnPropertyChanged(nameof(StartErrorMessage));
            OnPropertyChanged(nameof(StartHasError));
            OnPropertyChanged(nameof(EndErrorMessage));
            OnPropertyChanged(nameof(EndHasError));
            OnPropertyChanged(nameof(MaxIterationsErrorMessage));
            OnPropertyChanged(nameof(MaxIterationsHasError));
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }

        private static string FormatPortValue(IReadOnlyDictionary<string, object> portValues, string key)
        {
            if (portValues == null || string.IsNullOrEmpty(key))
            {
                return EmptyDisplayText;
            }

            object raw;
            if (!portValues.TryGetValue(key, out raw) || raw == null)
            {
                return EmptyDisplayText;
            }

            if (raw is double)
            {
                return ((double)raw).ToString("R", CultureInfo.InvariantCulture);
            }

            if (raw is float)
            {
                return ((float)raw).ToString("R", CultureInfo.InvariantCulture);
            }

            var formattable = raw as IFormattable;
            return formattable != null
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : Convert.ToString(raw, CultureInfo.InvariantCulture) ?? EmptyDisplayText;
        }

        private static string DescribeTrialState(StudioNodeRunState state, string message)
        {
            string stateText;
            switch (state)
            {
                case StudioNodeRunState.Ok:
                    stateText = "试算完成";
                    break;
                case StudioNodeRunState.BusinessNg:
                    stateText = "试算完成（业务 NG）";
                    break;
                case StudioNodeRunState.AlgorithmFailed:
                    stateText = "试算失败";
                    break;
                case StudioNodeRunState.Canceled:
                    stateText = "试算已取消";
                    break;
                case StudioNodeRunState.Skipped:
                    stateText = "节点被跳过";
                    break;
                case StudioNodeRunState.Disabled:
                    stateText = "节点已禁用";
                    break;
                default:
                    stateText = "尚未试算";
                    break;
            }

            if (string.Equals(stateText, "试算完成", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(message))
            {
                return stateText;
            }

            return stateText + "：" + message;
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

        private void RaiseAllPropertiesChanged()
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(string.Empty));
            }
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        private bool SetField<T>(ref T field, T value, string propertyName)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposedFlag) != 0)
            {
                throw new ObjectDisposedException(nameof(LoopOperatorEditorViewModel));
            }
        }
    }
}
