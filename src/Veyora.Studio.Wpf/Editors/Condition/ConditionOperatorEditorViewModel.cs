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

namespace Veyora.Studio.Wpf.Editors.Condition
{
    /// <summary>条件比较符选项（枚举值、规范中文落盘文本、界面显示名）。</summary>
    public sealed class ConditionComparisonOption
    {
        /// <summary>初始化比较符选项。</summary>
        public ConditionComparisonOption(ConditionComparison value, string canonicalText, string symbolText)
        {
            Value = value;
            CanonicalText = canonicalText ?? string.Empty;
            SymbolText = symbolText ?? string.Empty;
        }

        /// <summary>条件比较类型枚举（与旧工程 0..7 一一对应）。</summary>
        public ConditionComparison Value { get; }

        /// <summary>规范落盘文本（中文：等于/不等于/大于/大于等于/小于/小于等于/包含/不包含）。</summary>
        public string CanonicalText { get; }

        /// <summary>符号或辅助说明文本。</summary>
        public string SymbolText { get; }

        /// <summary>界面显示名。</summary>
        public string DisplayName
        {
            get
            {
                if (string.IsNullOrEmpty(SymbolText) || string.Equals(SymbolText, CanonicalText, StringComparison.Ordinal))
                {
                    return CanonicalText;
                }

                return CanonicalText + " (" + SymbolText + ")";
            }
        }

        /// <summary>返回界面显示名，便于调试与日志。</summary>
        public override string ToString()
        {
            return DisplayName;
        }
    }

    /// <summary>
    /// 条件分支（<see cref="ToolTypeIds.Condition"/>）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// <para>
    /// 1. 第一条件：<c>mFuncStr1</c> / <c>mFuncType1</c> / <c>mFuncData1</c>，比较符 8 选 1（规范中文落盘，
    ///    兼容加载旧工程数值 0..7 与英文别名）；左操作数必填且不得为“数据链接”占位；
    /// 2. 可选第二条件：由「启用第二条件（AND）」勾选框控制；开启时校验规则同第一条件并写入
    ///    <c>mFuncStr2</c> / <c>mFuncType2</c> / <c>mFuncData2</c>，关闭时从草稿移除这 3 个键（保证 HasSecondClause == false）；
    /// 3. 数值比较符（大于/大于等于/小于/小于等于）下，左/右直接值须为有限数；文本比较符忽略大小写；
    /// 4. 节点参数中未展示的未知历史键原位保留；修改仅落在独立草稿节点，取消/丢弃后原节点零脏写；只读保护下禁止写入；
    /// 5. 试算真值摘要读取试算快照 Result 端口布尔值（真 → Then 分支，假 → Else 分支）。
    /// </para>
    /// </summary>
    public sealed class ConditionOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>唯一页签键（基本参数）。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>旧工程未配置链接的占位文本。</summary>
        public const string LinkSentinel = "数据链接";

        /// <summary>旧工程未配置链接的备选占位文本。</summary>
        public const string LinkSentinelAlternate = "链接数据";

        /// <summary>空值或未配置时的只读占位文本。</summary>
        public const string EmptyDisplayText = "—";

        private const string KeyLeft1 = "mFuncStr1";
        private const string KeyType1 = "mFuncType1";
        private const string KeyRight1 = "mFuncData1";
        private const string KeyLeft2 = "mFuncStr2";
        private const string KeyType2 = "mFuncType2";
        private const string KeyRight2 = "mFuncData2";

        private static readonly string[] Left1ReadKeys = { "mFuncStr1", "left", "left1", "operand1", "source1" };
        private static readonly string[] Type1ReadKeys = { "mFuncType1", "operator", "operator1", "comparison", "comparison1", "type1" };
        private static readonly string[] Right1ReadKeys = { "mFuncData1", "right", "right1", "value", "value1" };
        private static readonly string[] Left2ReadKeys = { "mFuncStr2", "left2", "operand2", "source2" };
        private static readonly string[] Type2ReadKeys = { "mFuncType2", "operator2", "comparison2", "type2" };
        private static readonly string[] Right2ReadKeys = { "mFuncData2", "right2", "value2" };

        private readonly OperatorEditorContext _context;
        private readonly IReadOnlyList<ConditionComparisonOption> _comparisonOptions;
        private readonly IReadOnlyCollection<DataLinkValueKind> _anyKinds;
        private readonly List<DataLinkCandidate> _firstLeftCandidates;
        private readonly List<DataLinkCandidate> _firstRightCandidates;
        private readonly List<DataLinkCandidate> _secondLeftCandidates;
        private readonly List<DataLinkCandidate> _secondRightCandidates;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<ConditionOperatorEditorView> _views = new List<ConditionOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;

        private ParameterValueMode _firstLeftMode = ParameterValueMode.Literal;
        private string _firstLeftLiteralText = string.Empty;
        private string _firstLeftLinkExpression = string.Empty;
        private ConditionComparison _firstComparison = ConditionComparison.Equals;
        private ParameterValueMode _firstRightMode = ParameterValueMode.Literal;
        private string _firstRightLiteralText = string.Empty;
        private string _firstRightLinkExpression = string.Empty;

        private bool _hasSecondClause;
        private ParameterValueMode _secondLeftMode = ParameterValueMode.Literal;
        private string _secondLeftLiteralText = string.Empty;
        private string _secondLeftLinkExpression = string.Empty;
        private ConditionComparison _secondComparison = ConditionComparison.Equals;
        private ParameterValueMode _secondRightMode = ParameterValueMode.Literal;
        private string _secondRightLiteralText = string.Empty;
        private string _secondRightLinkExpression = string.Empty;

        private bool _suppressNotifications;
        private int _disposedFlag;

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _trialResultText = EmptyDisplayText;
        private bool _trialResultKnown;
        private bool _trialResultValue;

        /// <summary>初始化条件分支编辑器视图模型并从草稿节点加载当前参数。</summary>
        public ConditionOperatorEditorViewModel(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _anyKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Any });
            _comparisonOptions = BuildComparisonOptions();
            _firstLeftCandidates = ResolveCandidates(KeyLeft1);
            _firstRightCandidates = ResolveCandidates(KeyRight1);
            _secondLeftCandidates = ResolveCandidates(KeyLeft2);
            _secondRightCandidates = ResolveCandidates(KeyRight2);
            _draft = context.DraftNode;
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Condition; }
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

        /// <summary>8 种比较符选项（中文字面 + 英文/符号别名兼容加载）。</summary>
        public IReadOnlyList<ConditionComparisonOption> ComparisonOptions
        {
            get { return _comparisonOptions; }
        }

        /// <summary>双态操作数的期望值种类（任意类型）。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedAnyKinds
        {
            get { return _anyKinds; }
        }

        /// <summary>第一条件左操作数候选（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> FirstLeftCandidates
        {
            get { return _firstLeftCandidates; }
        }

        /// <summary>第一条件右操作数候选（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> FirstRightCandidates
        {
            get { return _firstRightCandidates; }
        }

        /// <summary>第二条件左操作数候选（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> SecondLeftCandidates
        {
            get { return _secondLeftCandidates; }
        }

        /// <summary>第二条件右操作数候选（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> SecondRightCandidates
        {
            get { return _secondRightCandidates; }
        }

        /// <summary>第一条件左操作数双态模式（mFuncStr1：直接值 ↔ 链接）。</summary>
        public ParameterValueMode FirstLeftMode
        {
            get { return _firstLeftMode; }
            set
            {
                if (SetField(ref _firstLeftMode, value, nameof(FirstLeftMode)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第一条件左操作数直接值文本。</summary>
        public string FirstLeftLiteralText
        {
            get { return _firstLeftLiteralText; }
            set
            {
                if (SetField(ref _firstLeftLiteralText, value ?? string.Empty, nameof(FirstLeftLiteralText)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第一条件左操作数链接表达式。</summary>
        public string FirstLeftLinkExpression
        {
            get { return _firstLeftLinkExpression; }
            set
            {
                if (SetField(ref _firstLeftLinkExpression, value ?? string.Empty, nameof(FirstLeftLinkExpression)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第一条件比较符（mFuncType1，规范落盘为中文文本）。</summary>
        public ConditionComparison FirstComparison
        {
            get { return _firstComparison; }
            set
            {
                if (SetField(ref _firstComparison, value, nameof(FirstComparison)))
                {
                    OnPropertyChanged(nameof(ClauseSummaryText));
                    OnFieldEdited();
                }
            }
        }

        /// <summary>第一条件右操作数双态模式（mFuncData1：直接值 ↔ 链接）。</summary>
        public ParameterValueMode FirstRightMode
        {
            get { return _firstRightMode; }
            set
            {
                if (SetField(ref _firstRightMode, value, nameof(FirstRightMode)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第一条件右操作数直接值文本。</summary>
        public string FirstRightLiteralText
        {
            get { return _firstRightLiteralText; }
            set
            {
                if (SetField(ref _firstRightLiteralText, value ?? string.Empty, nameof(FirstRightLiteralText)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第一条件右操作数链接表达式。</summary>
        public string FirstRightLinkExpression
        {
            get { return _firstRightLinkExpression; }
            set
            {
                if (SetField(ref _firstRightLinkExpression, value ?? string.Empty, nameof(FirstRightLinkExpression)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>是否启用第二条件（AND 逻辑组合）；关闭时从草稿移除第二条件 3 键。</summary>
        public bool HasSecondClause
        {
            get { return _hasSecondClause; }
            set
            {
                if (SetField(ref _hasSecondClause, value, nameof(HasSecondClause)))
                {
                    OnPropertyChanged(nameof(ClauseSummaryText));
                    OnFieldEdited();
                }
            }
        }

        /// <summary>第二条件左操作数双态模式（mFuncStr2：直接值 ↔ 链接）。</summary>
        public ParameterValueMode SecondLeftMode
        {
            get { return _secondLeftMode; }
            set
            {
                if (SetField(ref _secondLeftMode, value, nameof(SecondLeftMode)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第二条件左操作数直接值文本。</summary>
        public string SecondLeftLiteralText
        {
            get { return _secondLeftLiteralText; }
            set
            {
                if (SetField(ref _secondLeftLiteralText, value ?? string.Empty, nameof(SecondLeftLiteralText)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第二条件左操作数链接表达式。</summary>
        public string SecondLeftLinkExpression
        {
            get { return _secondLeftLinkExpression; }
            set
            {
                if (SetField(ref _secondLeftLinkExpression, value ?? string.Empty, nameof(SecondLeftLinkExpression)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第二条件比较符（mFuncType2，规范落盘为中文文本）。</summary>
        public ConditionComparison SecondComparison
        {
            get { return _secondComparison; }
            set
            {
                if (SetField(ref _secondComparison, value, nameof(SecondComparison)))
                {
                    OnPropertyChanged(nameof(ClauseSummaryText));
                    OnFieldEdited();
                }
            }
        }

        /// <summary>第二条件右操作数双态模式（mFuncData2：直接值 ↔ 链接）。</summary>
        public ParameterValueMode SecondRightMode
        {
            get { return _secondRightMode; }
            set
            {
                if (SetField(ref _secondRightMode, value, nameof(SecondRightMode)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第二条件右操作数直接值文本。</summary>
        public string SecondRightLiteralText
        {
            get { return _secondRightLiteralText; }
            set
            {
                if (SetField(ref _secondRightLiteralText, value ?? string.Empty, nameof(SecondRightLiteralText)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>第二条件右操作数链接表达式。</summary>
        public string SecondRightLinkExpression
        {
            get { return _secondRightLinkExpression; }
            set
            {
                if (SetField(ref _secondRightLinkExpression, value ?? string.Empty, nameof(SecondRightLinkExpression)))
                {
                    OnOperandFieldEdited();
                }
            }
        }

        /// <summary>当前条件组合摘要（单条件或 AND 双条件）。</summary>
        public string ClauseSummaryText
        {
            get
            {
                string text = "条件组合：条件1（" + DescribeComparison(_firstComparison) + "）";
                if (_hasSecondClause)
                {
                    text += " AND 条件2（" + DescribeComparison(_secondComparison) + "）";
                }

                return text;
            }
        }

        /// <summary>试算真值摘要（真 → Then 分支，假 → Else 分支，未试算时提示尚未试算）。</summary>
        public string TrialTruthSummaryText
        {
            get
            {
                if (!_trialResultKnown)
                {
                    return "试算真值：尚未试算";
                }

                return _trialResultValue
                    ? "试算真值：真（条件成立，进入 Then 分支）"
                    : "试算真值：假（条件不成立，进入 Else 分支）";
            }
        }

        /// <summary>第一条件左操作数校验错误文案。</summary>
        public string FirstLeftErrorMessage
        {
            get { return GetFieldError(KeyLeft1); }
        }

        /// <summary>第一条件左操作数是否存在校验错误。</summary>
        public bool FirstLeftHasError
        {
            get { return FirstLeftErrorMessage.Length > 0; }
        }

        /// <summary>第一条件比较符校验错误文案。</summary>
        public string FirstComparisonErrorMessage
        {
            get { return GetFieldError(KeyType1); }
        }

        /// <summary>第一条件比较符是否存在校验错误。</summary>
        public bool FirstComparisonHasError
        {
            get { return FirstComparisonErrorMessage.Length > 0; }
        }

        /// <summary>第一条件右操作数校验错误文案。</summary>
        public string FirstRightErrorMessage
        {
            get { return GetFieldError(KeyRight1); }
        }

        /// <summary>第一条件右操作数是否存在校验错误。</summary>
        public bool FirstRightHasError
        {
            get { return FirstRightErrorMessage.Length > 0; }
        }

        /// <summary>第二条件左操作数校验错误文案。</summary>
        public string SecondLeftErrorMessage
        {
            get { return GetFieldError(KeyLeft2); }
        }

        /// <summary>第二条件左操作数是否存在校验错误。</summary>
        public bool SecondLeftHasError
        {
            get { return SecondLeftErrorMessage.Length > 0; }
        }

        /// <summary>第二条件比较符校验错误文案。</summary>
        public string SecondComparisonErrorMessage
        {
            get { return GetFieldError(KeyType2); }
        }

        /// <summary>第二条件比较符是否存在校验错误。</summary>
        public bool SecondComparisonHasError
        {
            get { return SecondComparisonErrorMessage.Length > 0; }
        }

        /// <summary>第二条件右操作数校验错误文案。</summary>
        public string SecondRightErrorMessage
        {
            get { return GetFieldError(KeyRight2); }
        }

        /// <summary>第二条件右操作数是否存在校验错误。</summary>
        public bool SecondRightHasError
        {
            get { return SecondRightErrorMessage.Length > 0; }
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

        /// <summary>试算输出 Result 端口值（真/假/占位）。</summary>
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

            ValidateClause(
                issues,
                KeyLeft1,
                KeyType1,
                KeyRight1,
                "第一条件",
                _firstLeftMode,
                _firstLeftLiteralText,
                _firstLeftLinkExpression,
                _firstComparison,
                _firstRightMode,
                _firstRightLiteralText,
                _firstRightLinkExpression,
                "CONDITION_LEFT1_REQUIRED",
                "CONDITION_LEFT1_LINK_INVALID",
                "CONDITION_LEFT1_NUMERIC_INVALID",
                "CONDITION_RIGHT1_LINK_INVALID",
                "CONDITION_RIGHT1_NUMERIC_INVALID");
            if (_hasSecondClause)
            {
                ValidateClause(
                    issues,
                    KeyLeft2,
                    KeyType2,
                    KeyRight2,
                    "第二条件",
                    _secondLeftMode,
                    _secondLeftLiteralText,
                    _secondLeftLinkExpression,
                    _secondComparison,
                    _secondRightMode,
                    _secondRightLiteralText,
                    _secondRightLinkExpression,
                    "CONDITION_LEFT2_REQUIRED",
                    "CONDITION_LEFT2_LINK_INVALID",
                    "CONDITION_LEFT2_NUMERIC_INVALID",
                    "CONDITION_RIGHT2_LINK_INVALID",
                    "CONDITION_RIGHT2_NUMERIC_INVALID");
            }

            SyncToDraft();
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
            bool value;
            bool known = TryReadBoolPort(trialSnapshot.NodePortValues, "Result", out value);
            _trialResultKnown = known;
            _trialResultValue = value;
            TrialResultText = known ? (value ? "真" : "假") : EmptyDisplayText;
            OnPropertyChanged(nameof(TrialTruthSummaryText));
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
                ConditionOperatorEditorView view = _views[i];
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
            var basicView = new ConditionOperatorEditorView();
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

                string left1Text = ReadFirstScalarText(parameters, Left1ReadKeys);
                LoadOperand(left1Text, out _firstLeftMode, out _firstLeftLiteralText, out _firstLeftLinkExpression);
                _firstComparison = ReadComparison(parameters, Type1ReadKeys, ConditionComparison.Equals);
                string right1Text = ReadFirstScalarText(parameters, Right1ReadKeys);
                LoadOperand(right1Text, out _firstRightMode, out _firstRightLiteralText, out _firstRightLinkExpression);

                bool left2Present;
                string left2Text = ReadFirstScalarTextWithPresence(parameters, Left2ReadKeys, out left2Present);
                bool type2Present;
                JToken type2Token = ReadFirstToken(parameters, Type2ReadKeys, out type2Present);
                bool right2Present;
                string right2Text = ReadFirstScalarTextWithPresence(parameters, Right2ReadKeys, out right2Present);

                LoadOperand(left2Text, out _secondLeftMode, out _secondLeftLiteralText, out _secondLeftLinkExpression);
                _secondComparison = type2Present
                    ? ParseComparisonToken(type2Token, ConditionComparison.Equals)
                    : ConditionComparison.Equals;
                LoadOperand(right2Text, out _secondRightMode, out _secondRightLiteralText, out _secondRightLinkExpression);

                string left2Trimmed = (left2Text ?? string.Empty).Trim();
                _hasSecondClause = (left2Present || type2Present || right2Present)
                    && left2Trimmed.Length > 0
                    && !string.Equals(left2Trimmed, LinkSentinel, StringComparison.Ordinal);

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
            _trialResultText = EmptyDisplayText;
            _trialResultKnown = false;
            _trialResultValue = false;
        }

        private void OnOperandFieldEdited()
        {
            OnFieldEdited();
        }

        private void OnFieldEdited()
        {
            if (_suppressNotifications || _context.IsReadOnly || _draft == null)
            {
                return;
            }

            SyncToDraft();
            _context.NotifyDraftMutated();
        }

        private void SyncToDraft()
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

            parameters[KeyLeft1] = EffectiveValue(_firstLeftMode, _firstLeftLiteralText, _firstLeftLinkExpression);
            parameters[KeyType1] = DescribeComparison(_firstComparison);
            parameters[KeyRight1] = EffectiveValue(_firstRightMode, _firstRightLiteralText, _firstRightLinkExpression);

            if (_hasSecondClause)
            {
                parameters[KeyLeft2] = EffectiveValue(_secondLeftMode, _secondLeftLiteralText, _secondLeftLinkExpression);
                parameters[KeyType2] = DescribeComparison(_secondComparison);
                parameters[KeyRight2] = EffectiveValue(_secondRightMode, _secondRightLiteralText, _secondRightLinkExpression);
            }
            else
            {
                // 关闭第二条件时必须移除规范键与全部历史别名键，保证运行期 BindCondition 的 HasSecondClause == false。
                RemoveKeys(parameters, Left2ReadKeys);
                RemoveKeys(parameters, Type2ReadKeys);
                RemoveKeys(parameters, Right2ReadKeys);
            }
        }

        private static void RemoveKeys(JObject parameters, string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                parameters.Remove(keys[i]);
            }
        }

        private void ValidateClause(
            List<OperatorEditorValidationIssue> issues,
            string leftFieldKey,
            string typeFieldKey,
            string rightFieldKey,
            string clauseLabel,
            ParameterValueMode leftMode,
            string leftLiteral,
            string leftLink,
            ConditionComparison comparison,
            ParameterValueMode rightMode,
            string rightLiteral,
            string rightLink,
            string leftRequiredCode,
            string leftLinkInvalidCode,
            string leftNumericInvalidCode,
            string rightLinkInvalidCode,
            string rightNumericInvalidCode)
        {
            string leftValue = EffectiveValue(leftMode, leftLiteral, leftLink);
            if (leftValue.Length == 0 || IsSentinel(leftValue))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    leftFieldKey,
                    BasicTabKey,
                    leftRequiredCode,
                    clauseLabel + "的左操作数必填，且不能是未配置的占位文本“数据链接”。"));
            }
            else if (leftMode == ParameterValueMode.Link)
            {
                if (!IsValidLinkExpression(leftValue))
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        leftFieldKey,
                        BasicTabKey,
                        leftLinkInvalidCode,
                        clauseLabel + "的左操作数链接格式无效（应为 @节点ID:端口、节点:端口 或 $变量）。"));
                }
            }
            else if (IsNumericComparison(comparison) && !IsFiniteNumber(leftValue))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    leftFieldKey,
                    BasicTabKey,
                    leftNumericInvalidCode,
                    clauseLabel + "的比较符为数值比较（大于/大于等于/小于/小于等于），左操作数直接值必须为有限数值。"));
            }

            string rightValue = EffectiveValue(rightMode, rightLiteral, rightLink);
            if (rightMode == ParameterValueMode.Link)
            {
                if (rightValue.Length == 0)
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        rightFieldKey,
                        BasicTabKey,
                        rightLinkInvalidCode,
                        clauseLabel + "的右操作数已选择链接模式，但尚未填写链接表达式。"));
                }
                else if (IsSentinel(rightValue) || !IsValidLinkExpression(rightValue))
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        rightFieldKey,
                        BasicTabKey,
                        rightLinkInvalidCode,
                        clauseLabel + "的右操作数链接格式无效（应为 @节点ID:端口、节点:端口 或 $变量）。"));
                }
            }
            else if (IsNumericComparison(comparison) && !IsFiniteNumber(rightValue))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    rightFieldKey,
                    BasicTabKey,
                    rightNumericInvalidCode,
                    clauseLabel + "的比较符为数值比较（大于/大于等于/小于/小于等于），右操作数直接值必须为有限数值。"));
            }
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
                Trace.TraceWarning("解析条件分支选源候选失败（端口 {0}）：{1}", portKey, ex.Message);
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

        private static IReadOnlyList<ConditionComparisonOption> BuildComparisonOptions()
        {
            return new ReadOnlyCollection<ConditionComparisonOption>(new List<ConditionComparisonOption>
            {
                new ConditionComparisonOption(ConditionComparison.Equals, "等于", "=="),
                new ConditionComparisonOption(ConditionComparison.NotEquals, "不等于", "!="),
                new ConditionComparisonOption(ConditionComparison.GreaterThan, "大于", ">"),
                new ConditionComparisonOption(ConditionComparison.GreaterThanOrEqual, "大于等于", ">="),
                new ConditionComparisonOption(ConditionComparison.LessThan, "小于", "<"),
                new ConditionComparisonOption(ConditionComparison.LessThanOrEqual, "小于等于", "<="),
                new ConditionComparisonOption(ConditionComparison.Contains, "包含", "包含"),
                new ConditionComparisonOption(ConditionComparison.NotContains, "不包含", "不包含")
            });
        }

        private static string DescribeComparison(ConditionComparison comparison)
        {
            switch (comparison)
            {
                case ConditionComparison.Equals:
                    return "等于";
                case ConditionComparison.NotEquals:
                    return "不等于";
                case ConditionComparison.GreaterThan:
                    return "大于";
                case ConditionComparison.GreaterThanOrEqual:
                    return "大于等于";
                case ConditionComparison.LessThan:
                    return "小于";
                case ConditionComparison.LessThanOrEqual:
                    return "小于等于";
                case ConditionComparison.Contains:
                    return "包含";
                case ConditionComparison.NotContains:
                    return "不包含";
                default:
                    return "等于";
            }
        }

        private static bool IsNumericComparison(ConditionComparison comparison)
        {
            return comparison == ConditionComparison.GreaterThan
                || comparison == ConditionComparison.GreaterThanOrEqual
                || comparison == ConditionComparison.LessThan
                || comparison == ConditionComparison.LessThanOrEqual;
        }

        private static string EffectiveValue(ParameterValueMode mode, string literalText, string linkExpression)
        {
            string raw = mode == ParameterValueMode.Link ? linkExpression : literalText;
            return (raw ?? string.Empty).Trim();
        }

        /// <summary>按落盘文本还原双态槽位：链接形态进入链接槽，占位文本视为未配置，其余进入直接值槽。</summary>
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

        private static bool IsFiniteNumber(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            double parsed;
            if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
            {
                return false;
            }

            return !double.IsNaN(parsed) && !double.IsInfinity(parsed);
        }

        private static ConditionComparison ReadComparison(JObject parameters, string[] keys, ConditionComparison defaultValue)
        {
            bool present;
            JToken token = ReadFirstToken(parameters, keys, out present);
            return present ? ParseComparisonToken(token, defaultValue) : defaultValue;
        }

        /// <summary>
        /// 兼容解析比较符：数值 0..7（整型或数字字符串）、8 种中文文本、符号（= == != &gt; &gt;= &lt; &lt;= 等）与英文别名，
        /// 与 <c>NodeParameterBinder</c> 的 ParseComparison 规则一致；无法识别时回退默认值。
        /// </summary>
        internal static ConditionComparison ParseComparisonToken(JToken token, ConditionComparison defaultValue)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }

            var value = token as JValue;
            if (value == null)
            {
                return defaultValue;
            }

            object raw = value.Value;
            if (raw == null)
            {
                return defaultValue;
            }

            if (value.Type == JTokenType.Integer)
            {
                long numeric = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                return numeric >= 0 && numeric <= 7 ? (ConditionComparison)(int)numeric : defaultValue;
            }

            if (value.Type == JTokenType.Float)
            {
                return defaultValue;
            }

            if (value.Type == JTokenType.Boolean)
            {
                return defaultValue;
            }

            string text = Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (text == null)
            {
                return defaultValue;
            }

            string normalized = text.Trim().ToLowerInvariant();
            long parsedInteger;
            if (long.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedInteger))
            {
                return parsedInteger >= 0 && parsedInteger <= 7 ? (ConditionComparison)(int)parsedInteger : defaultValue;
            }

            switch (normalized)
            {
                case "等于":
                case "=":
                case "==":
                case "equals":
                case "equal":
                case "eq":
                    return ConditionComparison.Equals;
                case "不等于":
                case "!=":
                case "≠":
                case "notequals":
                case "notequal":
                case "ne":
                    return ConditionComparison.NotEquals;
                case "大于":
                case ">":
                case "greaterthan":
                case "gt":
                    return ConditionComparison.GreaterThan;
                case "大于等于":
                case ">=":
                case "≥":
                case "greaterthanorequal":
                case "greaterthanorequalto":
                case "ge":
                case "gte":
                    return ConditionComparison.GreaterThanOrEqual;
                case "小于":
                case "<":
                case "lessthan":
                case "lt":
                    return ConditionComparison.LessThan;
                case "小于等于":
                case "<=":
                case "≤":
                case "lessthanorequal":
                case "lessthanorequalto":
                case "le":
                case "lte":
                    return ConditionComparison.LessThanOrEqual;
                case "包含":
                case "contains":
                    return ConditionComparison.Contains;
                case "不包含":
                case "notcontains":
                    return ConditionComparison.NotContains;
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

        private static string ReadFirstScalarText(JObject parameters, string[] keys)
        {
            bool present;
            return ReadFirstScalarTextWithPresence(parameters, keys, out present);
        }

        /// <summary>
        /// 按绑定器键查找顺序读取首个存在的标量文本：首个命中键为 JSON null 时按缺失处理（与绑定器一致）。
        /// </summary>
        private static string ReadFirstScalarTextWithPresence(JObject parameters, string[] keys, out bool present)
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
                return (string)value.Value ?? string.Empty;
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
                case "left":
                case "left1":
                case "operand1":
                case "source1":
                    return KeyLeft1;
                case "operator":
                case "operator1":
                case "comparison":
                case "comparison1":
                case "type1":
                    return KeyType1;
                case "right":
                case "right1":
                case "value":
                case "value1":
                    return KeyRight1;
                case "left2":
                case "operand2":
                case "source2":
                    return KeyLeft2;
                case "operator2":
                case "comparison2":
                case "type2":
                    return KeyType2;
                case "right2":
                case "value2":
                    return KeyRight2;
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

            OnPropertyChanged(nameof(FirstLeftErrorMessage));
            OnPropertyChanged(nameof(FirstLeftHasError));
            OnPropertyChanged(nameof(FirstComparisonErrorMessage));
            OnPropertyChanged(nameof(FirstComparisonHasError));
            OnPropertyChanged(nameof(FirstRightErrorMessage));
            OnPropertyChanged(nameof(FirstRightHasError));
            OnPropertyChanged(nameof(SecondLeftErrorMessage));
            OnPropertyChanged(nameof(SecondLeftHasError));
            OnPropertyChanged(nameof(SecondComparisonErrorMessage));
            OnPropertyChanged(nameof(SecondComparisonHasError));
            OnPropertyChanged(nameof(SecondRightErrorMessage));
            OnPropertyChanged(nameof(SecondRightHasError));
        }

        private static bool TryReadBoolPort(IReadOnlyDictionary<string, object> portValues, string key, out bool value)
        {
            value = false;
            if (portValues == null || string.IsNullOrEmpty(key))
            {
                return false;
            }

            object raw;
            if (!portValues.TryGetValue(key, out raw) || raw == null)
            {
                return false;
            }

            if (raw is bool)
            {
                value = (bool)raw;
                return true;
            }

            var text = raw as string;
            if (text != null)
            {
                string trimmed = text.Trim();
                if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(trimmed, "1", StringComparison.Ordinal))
                {
                    value = true;
                    return true;
                }

                if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(trimmed, "0", StringComparison.Ordinal))
                {
                    value = false;
                    return true;
                }

                return false;
            }

            if (raw is long || raw is int)
            {
                long numeric = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                value = numeric != 0L;
                return true;
            }

            return false;
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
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
                throw new ObjectDisposedException(nameof(ConditionOperatorEditorViewModel));
            }
        }
    }
}
