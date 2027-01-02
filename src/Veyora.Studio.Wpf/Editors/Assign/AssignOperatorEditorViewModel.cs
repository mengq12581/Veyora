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

namespace Veyora.Studio.Wpf.Editors.Assign
{
    /// <summary>赋值值类型选项（枚举值、规范落盘文本与界面显示名）。</summary>
    public sealed class AssignValueTypeOption
    {
        /// <summary>初始化赋值值类型选项。</summary>
        public AssignValueTypeOption(AssignValueKind kind, string canonicalText, string displayName)
        {
            Kind = kind;
            CanonicalText = canonicalText ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
        }

        /// <summary>赋值值类型枚举。</summary>
        public AssignValueKind Kind { get; }

        /// <summary>规范落盘文本（Auto / Number / Integer / Flag / Text）。</summary>
        public string CanonicalText { get; }

        /// <summary>界面显示名。</summary>
        public string DisplayName { get; }

        /// <summary>返回界面显示名，便于调试与日志。</summary>
        public override string ToString()
        {
            return DisplayName;
        }
    }

    /// <summary>
    /// 变量赋值（<see cref="ToolTypeIds.Assign"/>）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// <para>
    /// 1. 规范键：<c>target</c>（必填合法变量名，可从流程变量表下拉选择或手填）、
    ///    <c>valueType</c>（Auto / Number / Integer / Flag / Text）与 <c>value</c>（双态直接值 ↔ 引用链接，必填）；
    /// 2. <c>Literal</c> 模式按 <c>valueType</c> 强类型校验并按对应 JSON 原生类型落盘
    ///    （Number → double、Integer → long、Flag → bool、Text → string、Auto → 按内容推断为 bool/long/double/string）；
    ///    <c>Link</c> 模式写入 <c>@节点ID:端口</c> / <c>节点:端口</c> / <c>$变量</c> 引用字符串；
    /// 3. 节点参数中未展示的未知历史键原位保留；修改仅落在独立草稿节点，取消/丢弃后原节点零脏写；只读保护下禁止写入。
    /// </para>
    /// </summary>
    public sealed class AssignOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>唯一页签键（基本参数）。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>规范参数键：目标变量名。</summary>
        public const string TargetKey = "target";

        /// <summary>规范参数键：值类型。</summary>
        public const string ValueTypeKey = "valueType";

        /// <summary>规范参数键：赋值内容。</summary>
        public const string ValueKey = "value";

        /// <summary>旧工程未配置链接的占位文本。</summary>
        public const string LinkSentinel = "数据链接";

        /// <summary>旧工程未配置链接的备选占位文本。</summary>
        public const string LinkSentinelAlternate = "链接数据";

        /// <summary>节点参数缺失时的默认直接值文本。</summary>
        public const string DefaultValueText = "0";

        /// <summary>空值或未配置时的只读占位文本。</summary>
        public const string EmptyDisplayText = "—";

        private static readonly string[] TargetReadKeys = { "target", "variable", "varName" };
        private static readonly string[] ValueTypeReadKeys = { "valueType", "kind", "type" };
        private static readonly string[] ValueReadKeys = { "value", "expression", "source" };

        private readonly OperatorEditorContext _context;
        private readonly Func<IReadOnlyList<string>> _flowVariableNamesProvider;
        private readonly IReadOnlyList<AssignValueTypeOption> _valueTypeOptions;
        private readonly IReadOnlyCollection<DataLinkValueKind> _anyKinds;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<AssignOperatorEditorView> _views = new List<AssignOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private List<string> _flowVariableNames = new List<string>();
        private IReadOnlyList<string> _flowVariableNamesView;
        private List<DataLinkCandidate> _valueCandidates = new List<DataLinkCandidate>();

        private string _target = string.Empty;
        private AssignValueKind _valueType = AssignValueKind.Auto;
        private ParameterValueMode _valueMode = ParameterValueMode.Literal;
        private string _valueLiteralText = DefaultValueText;
        private string _valueLinkExpression = string.Empty;
        private bool _suppressNotifications;
        private int _disposedFlag;

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _trialResultText = EmptyDisplayText;

        /// <summary>初始化变量赋值编辑器视图模型并从草稿节点加载当前参数。</summary>
        public AssignOperatorEditorViewModel(
            OperatorEditorContext context,
            Func<IReadOnlyList<string>> flowVariableNamesProvider = null)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _flowVariableNamesProvider = flowVariableNamesProvider;
            _anyKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Any });
            _valueTypeOptions = BuildValueTypeOptions();
            _flowVariableNamesView = new ReadOnlyCollection<string>(_flowVariableNames);
            _draft = context.DraftNode;
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Assign; }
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

        /// <summary>值类型选项（Auto / Number / Integer / Flag / Text）。</summary>
        public IReadOnlyList<AssignValueTypeOption> ValueTypeOptions
        {
            get { return _valueTypeOptions; }
        }

        /// <summary>赋值内容双态的期望值种类（任意类型）。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedAnyKinds
        {
            get { return _anyKinds; }
        }

        /// <summary>当前流程变量名候选（来自注入的流程变量表提供者，已去重与过滤非法名）。</summary>
        public IReadOnlyList<string> FlowVariableNames
        {
            get { return _flowVariableNamesView; }
        }

        /// <summary>赋值内容链接候选（ComputeInput 阶段端口 + 流程变量）。</summary>
        public IReadOnlyList<DataLinkCandidate> ValueCandidates
        {
            get { return _valueCandidates; }
        }

        /// <summary>目标变量名（target，必填合法变量名）。</summary>
        public string Target
        {
            get { return _target; }
            set
            {
                if (SetField(ref _target, value ?? string.Empty, nameof(Target)))
                {
                    OnFieldEdited();
                }
            }
        }

        /// <summary>值类型（valueType：Auto / Number / Integer / Flag / Text）。</summary>
        public AssignValueKind ValueType
        {
            get { return _valueType; }
            set
            {
                if (SetField(ref _valueType, value, nameof(ValueType)))
                {
                    OnPropertyChanged(nameof(ValueTypeHintText));
                    OnPropertyChanged(nameof(ResolvedValuePreviewText));
                    OnFieldEdited();
                }
            }
        }

        /// <summary>赋值内容双态模式（value：直接值 ↔ 引用链接）。</summary>
        public ParameterValueMode ValueMode
        {
            get { return _valueMode; }
            set
            {
                if (SetField(ref _valueMode, value, nameof(ValueMode)))
                {
                    OnPropertyChanged(nameof(ValueTypeHintText));
                    OnPropertyChanged(nameof(ResolvedValuePreviewText));
                    OnFieldEdited();
                }
            }
        }

        /// <summary>赋值内容直接值文本。</summary>
        public string ValueLiteralText
        {
            get { return _valueLiteralText; }
            set
            {
                if (SetField(ref _valueLiteralText, value ?? string.Empty, nameof(ValueLiteralText)))
                {
                    OnPropertyChanged(nameof(ResolvedValuePreviewText));
                    OnFieldEdited();
                }
            }
        }

        /// <summary>赋值内容链接表达式。</summary>
        public string ValueLinkExpression
        {
            get { return _valueLinkExpression; }
            set
            {
                if (SetField(ref _valueLinkExpression, value ?? string.Empty, nameof(ValueLinkExpression)))
                {
                    OnPropertyChanged(nameof(ResolvedValuePreviewText));
                    OnFieldEdited();
                }
            }
        }

        /// <summary>当前值类型与输入模式下的填写说明。</summary>
        public string ValueTypeHintText
        {
            get
            {
                if (_valueMode == ParameterValueMode.Link)
                {
                    return "链接模式（Link）：写入 @节点ID:端口、节点:端口 或 $变量 引用，运行时按该引用解析出赋值结果。";
                }

                switch (_valueType)
                {
                    case AssignValueKind.Number:
                        return "Number（浮点）：直接值必须为有限浮点数（如 12.5），按 JSON double 落盘。";
                    case AssignValueKind.Integer:
                        return "Integer（整数）：直接值必须为 64 位整数（如 42），按 JSON long 落盘。";
                    case AssignValueKind.Flag:
                        return "Flag（布尔）：直接值必须为 true 或 false，按 JSON bool 落盘。";
                    case AssignValueKind.Text:
                        return "Text（文本）：直接值原样按 JSON string 落盘，不做数值解析。";
                    default:
                        return "Auto（自动推断）：按输入内容推断落盘类型——true/false → 布尔，整数 → 整数，小数 → 浮点，其余 → 文本。";
                }
            }
        }

        /// <summary>当前输入将落盘的 JSON 原生类型与值预览。</summary>
        public string ResolvedValuePreviewText
        {
            get
            {
                if (_valueMode == ParameterValueMode.Link)
                {
                    string link = (_valueLinkExpression ?? string.Empty).Trim();
                    return link.Length == 0 ? "将按引用链接写入：" + EmptyDisplayText : "将按引用链接写入：" + link;
                }

                JToken token;
                if (!TryBuildLiteralToken(_valueType, out token) || token == null)
                {
                    return "将按直接值写入：" + EmptyDisplayText;
                }

                if (token.Type == JTokenType.Integer)
                {
                    return "将按 整数 (long) 写入：" + token.ToString(Formatting.None);
                }

                if (token.Type == JTokenType.Float)
                {
                    return "将按 浮点 (double) 写入：" + token.ToString(Formatting.None);
                }

                if (token.Type == JTokenType.Boolean)
                {
                    return "将按 布尔 (bool) 写入：" + (((bool)token) ? "true" : "false");
                }

                return "将按 文本 (string) 写入：“" + token.Value<string>() + "”";
            }
        }

        /// <summary>目标变量校验错误文案。</summary>
        public string TargetErrorMessage
        {
            get { return GetFieldError(TargetKey); }
        }

        /// <summary>目标变量是否存在校验错误。</summary>
        public bool TargetHasError
        {
            get { return TargetErrorMessage.Length > 0; }
        }

        /// <summary>赋值内容校验错误文案。</summary>
        public string ValueErrorMessage
        {
            get { return GetFieldError(ValueKey); }
        }

        /// <summary>赋值内容是否存在校验错误。</summary>
        public bool ValueHasError
        {
            get { return ValueErrorMessage.Length > 0; }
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

        /// <summary>试算输出 Result 端口值（只读展示）。</summary>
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

            ValidateTarget(issues);
            ValidateValue(issues);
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
                AssignOperatorEditorView view = _views[i];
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
            var basicView = new AssignOperatorEditorView();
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
                _flowVariableNames = LoadFlowVariableNames();
                _flowVariableNamesView = new ReadOnlyCollection<string>(_flowVariableNames);
                _valueCandidates = ResolveCandidates();

                JObject parameters = draftNode.Parameters ?? new JObject();

                bool targetPresent;
                string targetText = ReadFirstScalarText(parameters, TargetReadKeys, out targetPresent);
                _target = targetPresent ? targetText.Trim() : string.Empty;

                bool valueTypePresent;
                JToken valueTypeToken = ReadFirstToken(parameters, ValueTypeReadKeys, out valueTypePresent);
                _valueType = valueTypePresent ? ParseAssignKindToken(valueTypeToken, AssignValueKind.Auto) : AssignValueKind.Auto;

                bool valuePresent;
                JToken valueToken = ReadFirstToken(parameters, ValueReadKeys, out valuePresent);
                if (valuePresent)
                {
                    LoadValueToken(valueToken, out _valueMode, out _valueLiteralText, out _valueLinkExpression);
                }
                else
                {
                    _valueMode = ParameterValueMode.Literal;
                    _valueLiteralText = DefaultValueText;
                    _valueLinkExpression = string.Empty;
                }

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

            parameters[TargetKey] = (_target ?? string.Empty).Trim();
            parameters[ValueTypeKey] = DescribeValueType(_valueType);

            if (_valueMode == ParameterValueMode.Link)
            {
                parameters[ValueKey] = (_valueLinkExpression ?? string.Empty).Trim();
                return;
            }

            JToken literalToken;
            if (TryBuildLiteralToken(_valueType, out literalToken) && literalToken != null)
            {
                parameters[ValueKey] = literalToken;
            }
        }

        private void ValidateTarget(List<OperatorEditorValidationIssue> issues)
        {
            string trimmed = (_target ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    TargetKey,
                    BasicTabKey,
                    "ASSIGN_TARGET_REQUIRED",
                    "目标变量名必填：可从现有流程变量中选择，或直接填写新变量名。"));
                return;
            }

            if (!IsValidVariableName(trimmed))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    TargetKey,
                    BasicTabKey,
                    "ASSIGN_TARGET_INVALID",
                    "目标变量名只能由字母、数字、下划线与中文组成，且首字符不能是数字，不得包含空白及 $ : @ 等符号。"));
            }
        }

        private void ValidateValue(List<OperatorEditorValidationIssue> issues)
        {
            if (_valueMode == ParameterValueMode.Link)
            {
                string link = (_valueLinkExpression ?? string.Empty).Trim();
                if (link.Length == 0)
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        ValueKey,
                        BasicTabKey,
                        "ASSIGN_VALUE_REQUIRED",
                        "赋值内容必填：请填写链接表达式，或切换为直接值输入。"));
                    return;
                }

                if (IsSentinel(link) || !IsValidLinkExpression(link))
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        ValueKey,
                        BasicTabKey,
                        "ASSIGN_VALUE_LINK_INVALID",
                        "赋值链接格式无效（应为 @节点ID:端口、节点:端口 或 $变量）。"));
                }

                return;
            }

            string raw = _valueLiteralText ?? string.Empty;
            string trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    ValueKey,
                    BasicTabKey,
                    "ASSIGN_VALUE_REQUIRED",
                    "赋值内容必填：请填写要写入变量的直接值。"));
                return;
            }

            switch (_valueType)
            {
                case AssignValueKind.Number:
                    {
                        double number;
                        if (!TryParseFinite(trimmed, out number))
                        {
                            issues.Add(OperatorEditorValidationIssue.Error(
                                ValueKey,
                                BasicTabKey,
                                "ASSIGN_VALUE_NUMBER_INVALID",
                                "Number（浮点）类型要求直接值为有限浮点数（例如 12.5）。"));
                        }

                        break;
                    }

                case AssignValueKind.Integer:
                    {
                        long integer;
                        if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out integer))
                        {
                            issues.Add(OperatorEditorValidationIssue.Error(
                                ValueKey,
                                BasicTabKey,
                                "ASSIGN_VALUE_INTEGER_INVALID",
                                "Integer（整数）类型要求直接值为 64 位整数（例如 42）。"));
                        }

                        break;
                    }

                case AssignValueKind.Flag:
                    {
                        bool flag;
                        if (!TryParseFlag(trimmed, out flag))
                        {
                            issues.Add(OperatorEditorValidationIssue.Error(
                                ValueKey,
                                BasicTabKey,
                                "ASSIGN_VALUE_FLAG_INVALID",
                                "Flag（布尔）类型要求直接值为 true 或 false。"));
                        }

                        break;
                    }
            }
        }

        private bool TryBuildLiteralToken(AssignValueKind kind, out JToken token)
        {
            token = null;
            string raw = _valueLiteralText ?? string.Empty;
            string trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                return false;
            }

            switch (kind)
            {
                case AssignValueKind.Number:
                    {
                        double number;
                        if (!TryParseFinite(trimmed, out number))
                        {
                            return false;
                        }

                        token = new JValue(number);
                        return true;
                    }

                case AssignValueKind.Integer:
                    {
                        long integer;
                        if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out integer))
                        {
                            return false;
                        }

                        token = new JValue(integer);
                        return true;
                    }

                case AssignValueKind.Flag:
                    {
                        bool flag;
                        if (!TryParseFlag(trimmed, out flag))
                        {
                            return false;
                        }

                        token = new JValue(flag);
                        return true;
                    }

                case AssignValueKind.Text:
                    token = new JValue(raw);
                    return true;

                default:
                    {
                        // Auto：按内容推断原生 JSON 类型，使运行期 AssignNodeHandler 自动推断得到一致结果。
                        bool autoFlag;
                        if (TryParseFlag(trimmed, out autoFlag))
                        {
                            token = new JValue(autoFlag);
                            return true;
                        }

                        long autoInteger;
                        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out autoInteger))
                        {
                            token = new JValue(autoInteger);
                            return true;
                        }

                        double autoNumber;
                        if (TryParseFinite(trimmed, out autoNumber))
                        {
                            token = new JValue(autoNumber);
                            return true;
                        }

                        token = new JValue(raw);
                        return true;
                    }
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

        private List<string> LoadFlowVariableNames()
        {
            var names = new List<string>();
            Func<IReadOnlyList<string>> provider = _flowVariableNamesProvider;
            if (provider == null)
            {
                return names;
            }

            IReadOnlyList<string> raw;
            try
            {
                raw = provider();
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("读取流程变量候选失败：{0}", ex.Message);
                return names;
            }

            if (raw == null)
            {
                return names;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < raw.Count; i++)
            {
                string name = raw[i];
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string trimmed = name.Trim();
                if (IsValidVariableName(trimmed) && seen.Add(trimmed))
                {
                    names.Add(trimmed);
                }
            }

            return names;
        }

        private List<DataLinkCandidate> ResolveCandidates()
        {
            var result = new List<DataLinkCandidate>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            Func<string, int, IReadOnlyList<object>> resolver = _context.ResolveLinkCandidates;
            if (resolver != null)
            {
                IReadOnlyList<object> raw = null;
                try
                {
                    raw = resolver(ValueKey, (int)BindingPhase.ComputeInput);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    Trace.TraceWarning("解析变量赋值选源候选失败：{0}", ex.Message);
                }

                if (raw != null)
                {
                    for (int i = 0; i < raw.Count; i++)
                    {
                        var candidate = raw[i] as DataLinkCandidate;
                        if (candidate != null && !string.IsNullOrEmpty(candidate.Expression) && seen.Add(candidate.Expression))
                        {
                            result.Add(candidate);
                        }
                    }
                }
            }

            for (int i = 0; i < _flowVariableNames.Count; i++)
            {
                DataLinkCandidate variable = DataLinkCandidate.Variable(_flowVariableNames[i], DataLinkValueKind.Any);
                if (seen.Add(variable.Expression))
                {
                    result.Add(variable);
                }
            }

            return result;
        }

        private static IReadOnlyList<AssignValueTypeOption> BuildValueTypeOptions()
        {
            return new ReadOnlyCollection<AssignValueTypeOption>(new List<AssignValueTypeOption>
            {
                new AssignValueTypeOption(AssignValueKind.Auto, "Auto", "自动推断 (Auto)"),
                new AssignValueTypeOption(AssignValueKind.Number, "Number", "浮点 (Number)"),
                new AssignValueTypeOption(AssignValueKind.Integer, "Integer", "整数 (Integer)"),
                new AssignValueTypeOption(AssignValueKind.Flag, "Flag", "布尔 (Flag)"),
                new AssignValueTypeOption(AssignValueKind.Text, "Text", "文本 (Text)")
            });
        }

        private static string DescribeValueType(AssignValueKind kind)
        {
            switch (kind)
            {
                case AssignValueKind.Number:
                    return "Number";
                case AssignValueKind.Integer:
                    return "Integer";
                case AssignValueKind.Flag:
                    return "Flag";
                case AssignValueKind.Text:
                    return "Text";
                default:
                    return "Auto";
            }
        }

        private static void LoadValueToken(
            JToken token,
            out ParameterValueMode mode,
            out string literalText,
            out string linkExpression)
        {
            literalText = string.Empty;
            linkExpression = string.Empty;
            mode = ParameterValueMode.Literal;
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return;
            }

            var value = token as JValue;
            if (value == null)
            {
                literalText = token.ToString(Formatting.None);
                return;
            }

            if (value.Value == null)
            {
                return;
            }

            if (value.Type == JTokenType.String)
            {
                string raw = (string)value.Value ?? string.Empty;
                string trimmed = raw.Trim();
                if (trimmed.Length == 0 || IsSentinel(trimmed))
                {
                    mode = ParameterValueMode.Literal;
                    literalText = string.Empty;
                    return;
                }

                if (IsValidLinkExpression(trimmed))
                {
                    mode = ParameterValueMode.Link;
                    linkExpression = trimmed;
                    return;
                }

                mode = ParameterValueMode.Literal;
                literalText = raw;
                return;
            }

            if (value.Type == JTokenType.Integer)
            {
                literalText = Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                return;
            }

            if (value.Type == JTokenType.Float)
            {
                double number = Convert.ToDouble(value.Value, CultureInfo.InvariantCulture);
                literalText = number.ToString("R", CultureInfo.InvariantCulture);
                return;
            }

            if (value.Type == JTokenType.Boolean)
            {
                literalText = ((bool)value.Value) ? "true" : "false";
                return;
            }

            literalText = Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        /// <summary>
        /// 兼容解析值类型：auto/自动/空、number/double/float/数值、integer/int/long/整数、flag/bool/boolean/布尔、
        /// text/string/文本，与 <c>NodeParameterBinder</c> 的 ParseAssignKind 一致；无法识别时回退 Auto。
        /// </summary>
        private static AssignValueKind ParseAssignKindToken(JToken token, AssignValueKind defaultValue)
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

            if (value.Type != JTokenType.String)
            {
                if (value.Type == JTokenType.Boolean)
                {
                    return defaultValue;
                }

                string numericText = Convert.ToString(value.Value, CultureInfo.InvariantCulture);
                if (numericText != null)
                {
                    return ParseAssignKindText(numericText, defaultValue);
                }

                return defaultValue;
            }

            return ParseAssignKindText((string)value.Value, defaultValue);
        }

        private static AssignValueKind ParseAssignKindText(string text, AssignValueKind defaultValue)
        {
            string normalized = (text ?? string.Empty).Trim().ToLowerInvariant();
            switch (normalized)
            {
                case "auto":
                case "自动":
                case "":
                    return AssignValueKind.Auto;
                case "number":
                case "double":
                case "float":
                case "数值":
                    return AssignValueKind.Number;
                case "integer":
                case "int":
                case "long":
                case "整数":
                    return AssignValueKind.Integer;
                case "flag":
                case "bool":
                case "boolean":
                case "布尔":
                    return AssignValueKind.Flag;
                case "text":
                case "string":
                case "文本":
                    return AssignValueKind.Text;
                default:
                    return defaultValue;
            }
        }

        /// <summary>校验变量名：非空，首字符为字母/下划线/中文，其余仅含字母、数字、下划线或中文。</summary>
        public static bool IsValidVariableName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            char first = name[0];
            if (!(char.IsLetter(first) || first == '_'))
            {
                return false;
            }

            for (int i = 1; i < name.Length; i++)
            {
                char ch = name[i];
                if (!(char.IsLetterOrDigit(ch) || ch == '_'))
                {
                    return false;
                }
            }

            return true;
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

        private static bool TryParseFinite(string text, out double value)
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

        private static bool TryParseFlag(string text, out bool value)
        {
            value = false;
            string trimmed = (text ?? string.Empty).Trim();
            if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }

            if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }

            return false;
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
                case "variable":
                case "varName":
                    return TargetKey;
                case "kind":
                case "type":
                    return ValueTypeKey;
                case "expression":
                case "source":
                    return ValueKey;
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

            OnPropertyChanged(nameof(TargetErrorMessage));
            OnPropertyChanged(nameof(TargetHasError));
            OnPropertyChanged(nameof(ValueErrorMessage));
            OnPropertyChanged(nameof(ValueHasError));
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

            if (raw is bool)
            {
                return ((bool)raw) ? "true" : "false";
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
                throw new ObjectDisposedException(nameof(AssignOperatorEditorViewModel));
            }
        }
    }
}
