using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Windows;

using CommunityToolkit.Mvvm.Input;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.Wpf.Editors.DataCompute
{
    /// <summary>
    /// 数据计算（<see cref="ToolTypeIds.DataCompute"/>）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// <para>
    /// 1. 规范键 <c>expression</c>（必填，除非节点保留历史 <c>mChar_Info</c> 运算列表；长度 &lt;= 8192、
    ///    括号匹配、引号闭合、禁止 schemaVersion 3 旧名称引用）与 <c>output</c>（可选合法变量名，支持从流程变量表候选选取）；
    /// 2. 内嵌快捷插入按钮复用 <see cref="DataLinkPickerDialog"/> 选择上游输出端口或流程变量并插入到公式光标处；
    /// 3. 历史 <c>mChar_Info</c> 运算列表只读摘要展示并原位保留，绝不删除或改写；
    /// 4. 节点参数中未展示的未知历史键原位保留；修改仅落在独立草稿节点，取消/丢弃后原节点零脏写；
    /// 5. 只读保护下禁止写入草稿（零脏写）。
    /// </para>
    /// </summary>
    public sealed class DataComputeOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>唯一页签键（基本参数）。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>规范参数键：计算公式。</summary>
        public const string ExpressionKey = "expression";

        /// <summary>规范参数键：输出变量名。</summary>
        public const string OutputKey = "output";

        /// <summary>历史运算列表主键（只读保留）。</summary>
        public const string LegacyOperationsKey = "mChar_Info";

        /// <summary>公式长度上限（与求值器一致）。</summary>
        public const int MaxExpressionLength = 8192;

        /// <summary>节点参数缺失且无历史运算列表时的界面默认公式。</summary>
        public const string DefaultExpression = "0";

        /// <summary>空值或未配置时的只读占位文本。</summary>
        public const string EmptyDisplayText = "—";

        private static readonly string[] ExpressionReadKeys = { "expression", "formula", "expr" };
        private static readonly string[] OutputReadKeys = { "output", "outputVariable", "target" };
        private static readonly string[] LegacyReadKeys = { "mChar_Info", "operations" };
        private static readonly string[] SupportedFunctions = { "abs", "sqrt", "min", "max", "round" };

        private readonly OperatorEditorContext _context;
        private readonly Func<IReadOnlyList<string>> _flowVariableNamesProvider;
        private readonly IReadOnlyCollection<DataLinkValueKind> _numberKinds;
        private readonly RelayCommand _insertLinkCommand;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<DataComputeOperatorEditorView> _views = new List<DataComputeOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private List<DataLinkCandidate> _linkCandidates = new List<DataLinkCandidate>();
        private List<string> _flowVariableNames = new List<string>();
        private IReadOnlyList<string> _flowVariableNamesView;

        private string _expression;
        private string _outputVariable;
        private bool _hasLegacyOperations;
        private string _legacyOperationsSummary = string.Empty;
        private int _insertionIndex = -1;
        private bool _suppressNotifications;
        private int _disposedFlag;

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _trialResultText = EmptyDisplayText;

        /// <summary>初始化数据计算编辑器视图模型并从草稿节点加载当前参数。</summary>
        public DataComputeOperatorEditorViewModel(
            OperatorEditorContext context,
            Func<IReadOnlyList<string>> flowVariableNamesProvider = null)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _flowVariableNamesProvider = flowVariableNamesProvider;
            _numberKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Number, DataLinkValueKind.Integer });
            _insertLinkCommand = new RelayCommand(ExecuteInsertLink, CanInsertLink);
            _draft = context.DraftNode;
            _expression = DefaultExpression;
            _outputVariable = string.Empty;
            _flowVariableNamesView = new ReadOnlyCollection<string>(_flowVariableNames);
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.DataCompute; }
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

        /// <summary>
        /// 快捷插入链接选择委托（测试或宿主可覆盖）；为 null 时使用内建 <see cref="DataLinkPickerDialog"/> 模态选择。
        /// 入参为当前可用候选项集合，返回选中的标准表达式（取消返回 null）。
        /// </summary>
        public Func<IReadOnlyList<DataLinkCandidate>, string> LinkExpressionPicker { get; set; }

        /// <summary>计算公式文本（expression，必填，长度不超过 8192）。</summary>
        public string Expression
        {
            get { return _expression; }
            set
            {
                string normalized = value ?? string.Empty;
                if (SetField(ref _expression, normalized, nameof(Expression)))
                {
                    OnPropertyChanged(nameof(ExpressionLengthText));
                    OnFieldEdited();
                }
            }
        }

        /// <summary>输出变量名（output，可选；填写时须为合法变量名，不带 $ 前缀）。</summary>
        public string OutputVariable
        {
            get { return _outputVariable; }
            set
            {
                string normalized = value ?? string.Empty;
                if (SetField(ref _outputVariable, normalized, nameof(OutputVariable)))
                {
                    OnFieldEdited();
                }
            }
        }

        /// <summary>当前流程变量名候选（来自注入的流程变量表提供者，已去重与过滤非法名）。</summary>
        public IReadOnlyList<string> FlowVariableNames
        {
            get { return _flowVariableNamesView; }
        }

        /// <summary>快捷插入的上游端口/变量候选项（只读副本）。</summary>
        public IReadOnlyList<DataLinkCandidate> LinkCandidates
        {
            get { return _linkCandidates; }
        }

        /// <summary>快捷插入链接选择的期望值种类（数值/整数）。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedNumberKinds
        {
            get { return _numberKinds; }
        }

        /// <summary>当前插入点索引（由视图在公式文本框光标变化时同步；-1 表示默认追加到末尾）。</summary>
        public int InsertionIndex
        {
            get { return _insertionIndex; }
            set { _insertionIndex = value; }
        }

        /// <summary>公式长度提示文本（当前长度 / 上限）。</summary>
        public string ExpressionLengthText
        {
            get
            {
                int length = _expression == null ? 0 : _expression.Length;
                return "长度：" + length.ToString(CultureInfo.InvariantCulture) + " / "
                    + MaxExpressionLength.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>公式语法与可用函数提示文本。</summary>
        public string SyntaxHintText
        {
            get
            {
                return "支持 + - * /、括号、数字与科学计数法；上游端口用 @节点ID:端口（如 @n_0001:Result），"
                    + "流程变量用 $变量名；可用函数：Abs / Sqrt / Min / Max / Round。"
                    + "禁止 schemaVersion 3 旧名称引用（如 节点名:端口）。";
            }
        }

        /// <summary>输出变量说明文本。</summary>
        public string OutputHintText
        {
            get
            {
                return "可留空：计算结果仍输出到 Result 端口；填写后同步写入流程变量表，直接填写变量名，不要带 $ 前缀。";
            }
        }

        /// <summary>原节点是否保留历史 <c>mChar_Info</c> 运算列表（只读保留）。</summary>
        public bool HasLegacyOperations
        {
            get { return _hasLegacyOperations; }
        }

        /// <summary>历史 <c>mChar_Info</c> 运算列表只读摘要文本；不存在时为空字符串。</summary>
        public string LegacyOperationsSummary
        {
            get { return _legacyOperationsSummary; }
        }

        /// <summary>快捷插入命令：选择上游端口或流程变量并插入到公式当前光标处；取消时零副作用。</summary>
        public RelayCommand InsertLinkCommand
        {
            get { return _insertLinkCommand; }
        }

        /// <summary>计算公式校验错误文案。</summary>
        public string ExpressionErrorMessage
        {
            get { return GetFieldError(ExpressionKey); }
        }

        /// <summary>计算公式是否存在校验错误。</summary>
        public bool ExpressionHasError
        {
            get { return ExpressionErrorMessage.Length > 0; }
        }

        /// <summary>输出变量校验错误文案。</summary>
        public string OutputErrorMessage
        {
            get { return GetFieldError(OutputKey); }
        }

        /// <summary>输出变量是否存在校验错误。</summary>
        public bool OutputHasError
        {
            get { return OutputErrorMessage.Length > 0; }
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

        /// <summary>
        /// 在公式当前插入点插入指定链接或变量表达式（测试与快捷按钮共用）：
        /// 插入点位于公式末尾或 <see cref="InsertionIndex"/> 处，相邻非空白/运算符字符处自动补空格分隔；
        /// 只读、空令牌或已释放时返回 false 且零改动。
        /// </summary>
        public bool InsertExpressionToken(string token)
        {
            ThrowIfDisposed();
            if (_context.IsReadOnly || string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            string current = _expression ?? string.Empty;
            string inserted = token.Trim();
            int position = _insertionIndex;
            if (position < 0 || position > current.Length)
            {
                position = current.Length;
            }

            bool needLeadingSpace = position > 0 && !IsSpacingBoundaryBefore(current[position - 1]);
            bool needTrailingSpace = position < current.Length && !IsSpacingBoundaryAfter(current[position]);

            var builder = new StringBuilder(current.Length + inserted.Length + 2);
            builder.Append(current, 0, position);
            if (needLeadingSpace)
            {
                builder.Append(' ');
            }

            builder.Append(inserted);
            if (needTrailingSpace)
            {
                builder.Append(' ');
            }

            builder.Append(current, position, current.Length - position);
            _insertionIndex = position + (needLeadingSpace ? 1 : 0) + inserted.Length;
            Expression = builder.ToString();
            return true;
        }

        /// <summary>
        /// 打开端口/变量选择器并返回选中的标准表达式（取消返回 null）；
        /// 优先使用注入的 <see cref="LinkExpressionPicker"/>，否则模态弹出 <see cref="DataLinkPickerDialog"/>。
        /// </summary>
        public string PickLinkExpression()
        {
            ThrowIfDisposed();
            if (_context.IsReadOnly)
            {
                return null;
            }

            IReadOnlyList<DataLinkCandidate> candidates = BuildLinkCandidates();
            Func<IReadOnlyList<DataLinkCandidate>, string> picker = LinkExpressionPicker;
            if (picker != null)
            {
                return picker(candidates);
            }

            Window owner = Application.Current != null ? Application.Current.MainWindow : null;
            return DataLinkPickerDialog.ShowPicker(owner, candidates, _numberKinds, _expression);
        }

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

            RefreshLegacyOperationsState(draftNode.Parameters ?? new JObject());
            ValidateExpression(issues);
            ValidateOutputVariable(issues);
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
                DataComputeOperatorEditorView view = _views[i];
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
            var basicView = new DataComputeOperatorEditorView();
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
                _linkCandidates = ResolveLinkCandidates();
                _insertionIndex = -1;

                JObject parameters = draftNode.Parameters ?? new JObject();
                RefreshLegacyOperationsState(parameters);

                string expressionText;
                bool expressionFound = TryReadFirstScalarText(parameters, ExpressionReadKeys, out expressionText);
                if (expressionFound)
                {
                    _expression = expressionText;
                }
                else
                {
                    // 无公式键时：保留历史 mChar_Info 的节点不写入默认公式（避免遮蔽旧运算列表）；其余显示默认 0。
                    _expression = _hasLegacyOperations ? string.Empty : DefaultExpression;
                }

                string outputText;
                bool outputFound = TryReadFirstScalarText(parameters, OutputReadKeys, out outputText);
                _outputVariable = outputFound ? outputText.Trim() : string.Empty;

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

            parameters[ExpressionKey] = (_expression ?? string.Empty).Trim();
            parameters[OutputKey] = (_outputVariable ?? string.Empty).Trim();
        }

        private bool CanInsertLink()
        {
            return CanEdit;
        }

        private void ExecuteInsertLink()
        {
            if (!CanInsertLink())
            {
                return;
            }

            string token = PickLinkExpression();
            if (string.IsNullOrWhiteSpace(token))
            {
                // 取消 / 关闭选择器：保持公式原文与插入点不变（零副作用）。
                return;
            }

            InsertExpressionToken(token);
        }

        private IReadOnlyList<DataLinkCandidate> BuildLinkCandidates()
        {
            return _linkCandidates;
        }

        private List<DataLinkCandidate> ResolveLinkCandidates()
        {
            var result = new List<DataLinkCandidate>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            Func<string, int, IReadOnlyList<object>> resolver = _context.ResolveLinkCandidates;
            if (resolver != null)
            {
                IReadOnlyList<object> raw = null;
                try
                {
                    raw = resolver(ExpressionKey, (int)BindingPhase.ComputeInput);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    Trace.TraceWarning("解析数据计算选源候选失败：{0}", ex.Message);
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
                DataLinkCandidate variable = DataLinkCandidate.Variable(_flowVariableNames[i], DataLinkValueKind.Number);
                if (seen.Add(variable.Expression))
                {
                    result.Add(variable);
                }
            }

            return result;
        }

        private List<string> LoadFlowVariableNames()
        {
            var names = new List<string>();
            Func<IReadOnlyList<string>> provider = _flowVariableNamesProvider;
            if (provider == null)
            {
                return names;
            }

            IReadOnlyList<string> raw = null;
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

        private void RefreshLegacyOperationsState(JObject parameters)
        {
            bool hasLegacy;
            string summary;
            BuildLegacySummary(parameters, out hasLegacy, out summary);
            _hasLegacyOperations = hasLegacy;
            _legacyOperationsSummary = summary;
        }

        private void ValidateExpression(List<OperatorEditorValidationIssue> issues)
        {
            string raw = _expression ?? string.Empty;
            string trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                if (!_hasLegacyOperations)
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        ExpressionKey,
                        BasicTabKey,
                        "DATA_COMPUTE_EXPRESSION_REQUIRED",
                        "必须填写计算公式（expression）；仅当节点保留历史运算列表 mChar_Info 时允许留空。"));
                }

                return;
            }

            if (raw.Length > MaxExpressionLength)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    ExpressionKey,
                    BasicTabKey,
                    "DATA_COMPUTE_EXPRESSION_TOO_LONG",
                    "计算公式长度不能超过 8192 个字符（当前 " + raw.Length.ToString(CultureInfo.InvariantCulture) + "）。"));
                return;
            }

            string errorCode;
            string message;
            if (!ValidateExpressionSyntax(trimmed, out errorCode, out message))
            {
                issues.Add(OperatorEditorValidationIssue.Error(ExpressionKey, BasicTabKey, errorCode, message));
            }
        }

        private void ValidateOutputVariable(List<OperatorEditorValidationIssue> issues)
        {
            string trimmed = (_outputVariable ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return;
            }

            if (trimmed.StartsWith("$", StringComparison.Ordinal))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    OutputKey,
                    BasicTabKey,
                    "DATA_COMPUTE_OUTPUT_INVALID",
                    "输出变量名不要包含 $ 前缀，直接填写变量名即可。"));
                return;
            }

            if (!IsValidVariableName(trimmed))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    OutputKey,
                    BasicTabKey,
                    "DATA_COMPUTE_OUTPUT_INVALID",
                    "输出变量名只能由字母、数字、下划线与中文组成，且首字符不能是数字，不得包含空白及 : @ 等符号。"));
            }
        }

        /// <summary>
        /// 词法级公式校验：括号匹配、引号闭合、禁止 schemaVersion 3 旧名称引用、节点/变量引用形态与函数白名单。
        /// 规则与 <c>DataComputeExpressionEvaluator</c> 及 <c>NodeReferenceSchema</c> 对齐。
        /// </summary>
        private static bool ValidateExpressionSyntax(string expression, out string errorCode, out string message)
        {
            errorCode = string.Empty;
            message = string.Empty;
            if (string.IsNullOrEmpty(expression))
            {
                return true;
            }

            int length = expression.Length;
            int index = 0;
            int parenDepth = 0;
            while (index < length)
            {
                char current = expression[index];
                if (char.IsWhiteSpace(current))
                {
                    index++;
                    continue;
                }

                if (current == '\'' || current == '"')
                {
                    int quoteStart = index;
                    char quote = current;
                    index++;
                    var inner = new StringBuilder();
                    bool closed = false;
                    while (index < length)
                    {
                        char ch = expression[index];
                        if (ch == '\\' && index + 1 < length)
                        {
                            inner.Append(expression[index + 1]);
                            index += 2;
                            continue;
                        }

                        if (ch == quote)
                        {
                            index++;
                            closed = true;
                            break;
                        }

                        inner.Append(ch);
                        index++;
                    }

                    if (!closed)
                    {
                        errorCode = "DATA_COMPUTE_QUOTE_UNCLOSED";
                        message = "计算公式第 " + (quoteStart + 1).ToString(CultureInfo.InvariantCulture)
                            + " 个字符处的引号 " + quote + " 未闭合。";
                        return false;
                    }

                    if (!ValidateQuotedOperand(inner.ToString(), quoteStart, out errorCode, out message))
                    {
                        return false;
                    }

                    continue;
                }

                if (IsDigit(current) || (current == '.' && index + 1 < length && IsDigit(expression[index + 1])))
                {
                    index++;
                    while (index < length && (IsDigit(expression[index]) || expression[index] == '.'))
                    {
                        index++;
                    }

                    if (index < length && (expression[index] == 'e' || expression[index] == 'E'))
                    {
                        int exponentMark = index;
                        index++;
                        if (index < length && (expression[index] == '+' || expression[index] == '-'))
                        {
                            index++;
                        }

                        int exponentDigits = index;
                        while (index < length && IsDigit(expression[index]))
                        {
                            index++;
                        }

                        if (index == exponentDigits)
                        {
                            index = exponentMark;
                        }
                    }

                    continue;
                }

                if (IsIdentifierStart(current))
                {
                    int identifierStart = index;
                    index++;
                    while (index < length && IsIdentifierPart(expression[index]))
                    {
                        index++;
                    }

                    string identifier = expression.Substring(identifierStart, index - identifierStart);
                    if (!ValidateIdentifierToken(identifier, identifierStart, expression, index, out errorCode, out message))
                    {
                        return false;
                    }

                    continue;
                }

                if (current == '(')
                {
                    parenDepth++;
                    index++;
                    continue;
                }

                if (current == ')')
                {
                    if (parenDepth == 0)
                    {
                        errorCode = "DATA_COMPUTE_PAREN_UNBALANCED";
                        message = "计算公式括号不匹配：第 " + (index + 1).ToString(CultureInfo.InvariantCulture)
                            + " 个字符处出现多余的右括号 ')'。";
                        return false;
                    }

                    parenDepth--;
                    index++;
                    continue;
                }

                if (current == '+' || current == '-' || current == '*' || current == '/' || current == ',')
                {
                    index++;
                    continue;
                }

                errorCode = "DATA_COMPUTE_INVALID_CHARACTER";
                message = "计算公式第 " + (index + 1).ToString(CultureInfo.InvariantCulture)
                    + " 个字符 '" + current + "' 无法识别。";
                return false;
            }

            if (parenDepth != 0)
            {
                errorCode = "DATA_COMPUTE_PAREN_UNBALANCED";
                message = "计算公式括号不匹配：缺少 " + parenDepth.ToString(CultureInfo.InvariantCulture)
                    + " 个右括号 ')'。";
                return false;
            }

            return true;
        }

        private static bool ValidateQuotedOperand(string inner, int quoteStart, out string errorCode, out string message)
        {
            errorCode = string.Empty;
            message = string.Empty;
            string trimmed = (inner ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return true;
            }

            if (trimmed[0] == '@')
            {
                string nodeId;
                string port;
                if (!DataLinkCandidate.TryParseIdReference(trimmed, out nodeId, out port))
                {
                    errorCode = "DATA_COMPUTE_NODE_REF_INVALID";
                    message = "计算公式第 " + (quoteStart + 1).ToString(CultureInfo.InvariantCulture)
                        + " 个字符处的节点引用格式无效：" + trimmed + "（应为 @节点ID:端口）。";
                    return false;
                }

                return true;
            }

            if (trimmed[0] == '$')
            {
                string variableName = trimmed.Substring(1);
                if (!IsValidVariableName(variableName))
                {
                    errorCode = "DATA_COMPUTE_VARIABLE_REF_INVALID";
                    message = "变量引用格式无效：" + trimmed
                        + "（应为 $变量名，变量名仅由字母、数字、下划线与中文组成，且首字符不能是数字）。";
                    return false;
                }

                return true;
            }

            if (trimmed.IndexOf(':') >= 0)
            {
                errorCode = "DATA_COMPUTE_LEGACY_REF_FORBIDDEN";
                message = "计算公式使用了 schemaVersion 3 禁止的旧名称引用：" + trimmed
                    + "；请改用 @节点ID:端口。";
                return false;
            }

            return true;
        }

        private static bool ValidateIdentifierToken(
            string identifier,
            int identifierStart,
            string expression,
            int afterIdentifierIndex,
            out string errorCode,
            out string message)
        {
            errorCode = string.Empty;
            message = string.Empty;
            if (string.IsNullOrEmpty(identifier))
            {
                return true;
            }

            char first = identifier[0];
            if (first == '@')
            {
                string nodeId;
                string port;
                if (identifier.IndexOf(':') <= 0 || !DataLinkCandidate.TryParseIdReference(identifier, out nodeId, out port))
                {
                    errorCode = "DATA_COMPUTE_NODE_REF_INVALID";
                    message = "计算公式第 " + (identifierStart + 1).ToString(CultureInfo.InvariantCulture)
                        + " 个字符处的节点引用格式无效：" + identifier + "（应为 @节点ID:端口）。";
                    return false;
                }

                return true;
            }

            if (identifier.IndexOf(':') >= 0)
            {
                errorCode = "DATA_COMPUTE_LEGACY_REF_FORBIDDEN";
                message = "计算公式第 " + (identifierStart + 1).ToString(CultureInfo.InvariantCulture)
                    + " 个字符处使用了 schemaVersion 3 禁止的旧名称引用：" + identifier
                    + "；请改用 @节点ID:端口。";
                return false;
            }

            if (first == '$')
            {
                string variableName = identifier.Substring(1);
                if (!IsValidVariableName(variableName))
                {
                    errorCode = "DATA_COMPUTE_VARIABLE_REF_INVALID";
                    message = "变量引用格式无效：" + identifier
                        + "（应为 $变量名，变量名仅由字母、数字、下划线与中文组成，且首字符不能是数字）。";
                    return false;
                }

                return true;
            }

            int next = afterIdentifierIndex;
            while (next < expression.Length && char.IsWhiteSpace(expression[next]))
            {
                next++;
            }

            if (next < expression.Length && expression[next] == '(')
            {
                string lowered = identifier.ToLowerInvariant();
                bool supported = false;
                for (int i = 0; i < SupportedFunctions.Length; i++)
                {
                    if (string.Equals(SupportedFunctions[i], lowered, StringComparison.Ordinal))
                    {
                        supported = true;
                        break;
                    }
                }

                if (!supported)
                {
                    errorCode = "DATA_COMPUTE_FUNCTION_UNSUPPORTED";
                    message = "不支持的函数：" + identifier + "；目前仅支持 Abs / Sqrt / Min / Max / Round。";
                    return false;
                }
            }

            return true;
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

        private static bool IsSpacingBoundaryBefore(char ch)
        {
            return char.IsWhiteSpace(ch) || ch == '(' || ch == ',' || ch == '+' || ch == '-' || ch == '*' || ch == '/';
        }

        private static bool IsSpacingBoundaryAfter(char ch)
        {
            return char.IsWhiteSpace(ch) || ch == ')' || ch == ',' || ch == '+' || ch == '-' || ch == '*' || ch == '/';
        }

        private static bool IsDigit(char ch)
        {
            return ch >= '0' && ch <= '9';
        }

        private static bool IsIdentifierStart(char ch)
        {
            return char.IsLetter(ch) || ch == '_' || ch == '$' || ch == '@';
        }

        private static bool IsIdentifierPart(char ch)
        {
            return char.IsLetterOrDigit(ch) || ch == '_' || ch == '$' || ch == ':' || ch == '.';
        }

        private static void BuildLegacySummary(JObject parameters, out bool hasLegacy, out string summary)
        {
            hasLegacy = false;
            summary = string.Empty;
            if (parameters == null)
            {
                return;
            }

            JToken token = null;
            bool found = false;
            for (int i = 0; i < LegacyReadKeys.Length; i++)
            {
                if (parameters.TryGetValue(LegacyReadKeys[i], out token))
                {
                    found = true;
                    break;
                }
            }

            if (!found || token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return;
            }

            JArray array = token as JArray;
            if (array == null)
            {
                summary = "历史 mChar_Info 不是运算列表数组（已原位只读保留）：" + TruncateText(token.ToString(Formatting.None), 200);
                return;
            }

            if (array.Count == 0)
            {
                summary = "历史 mChar_Info 运算列表为空（已原位只读保留）。";
                return;
            }

            hasLegacy = true;
            var builder = new StringBuilder();
            builder.Append("历史运算列表 mChar_Info（只读保留，共 ")
                .Append(array.Count.ToString(CultureInfo.InvariantCulture))
                .Append(" 条；不参与公式求值，原位保留不丢失）：");
            for (int i = 0; i < array.Count; i++)
            {
                builder.Append('\n').Append(DescribeLegacyItem(array[i], i));
            }

            summary = builder.ToString();
        }

        private static string DescribeLegacyItem(JToken item, int zeroBasedIndex)
        {
            string prefix = (zeroBasedIndex + 1).ToString(CultureInfo.InvariantCulture) + ". ";
            JObject entry = item as JObject;
            if (entry == null)
            {
                string raw = item == null ? "(空)" : item.ToString(Formatting.None);
                return prefix + TruncateText(raw, 120);
            }

            string link1 = ReadNestedScalarText(entry, new[] { "Link1", "link1", "left" });
            string link2 = ReadNestedScalarText(entry, new[] { "Link2", "link2", "right" });
            string operation = ReadNestedScalarText(entry, new[] { "CharType", "charType", "operator", "op" });
            string symbol = DescribeOperationSymbol(operation);
            return prefix + DescribeOperand(link1) + " " + symbol + " " + DescribeOperand(link2);
        }

        private static string DescribeOperand(string text)
        {
            return string.IsNullOrWhiteSpace(text) ? "(空)" : text.Trim();
        }

        private static string DescribeOperationSymbol(string operation)
        {
            string normalized = (operation ?? string.Empty).Trim().ToLowerInvariant();
            switch (normalized)
            {
                case "加":
                case "add":
                case "+":
                case "plus":
                    return "+";
                case "减":
                case "sub":
                case "subtract":
                case "-":
                case "minus":
                    return "−";
                case "乘":
                case "mul":
                case "multiply":
                case "*":
                case "×":
                    return "×";
                case "除":
                case "div":
                case "divide":
                case "/":
                case "÷":
                    return "÷";
                default:
                    return string.IsNullOrWhiteSpace(operation) ? "?" : operation.Trim();
            }
        }

        private static string ReadNestedScalarText(JObject entry, string[] keys)
        {
            if (entry == null)
            {
                return string.Empty;
            }

            for (int i = 0; i < keys.Length; i++)
            {
                JToken token;
                if (!entry.TryGetValue(keys[i], out token))
                {
                    continue;
                }

                if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                {
                    return string.Empty;
                }

                return ConvertTokenToText(token);
            }

            return string.Empty;
        }

        private static string TruncateText(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
            {
                return text ?? string.Empty;
            }

            return text.Substring(0, maxLength) + "…";
        }

        /// <summary>
        /// 按绑定器键查找顺序读取首个存在的标量文本：首个命中键为 JSON null 时按缺失处理（与绑定器一致）。
        /// </summary>
        private static bool TryReadFirstScalarText(JObject parameters, string[] keys, out string text)
        {
            text = string.Empty;
            if (parameters == null)
            {
                return false;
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
                    return false;
                }

                text = ConvertTokenToText(token);
                return true;
            }

            return false;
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

            OnPropertyChanged(nameof(ExpressionErrorMessage));
            OnPropertyChanged(nameof(ExpressionHasError));
            OnPropertyChanged(nameof(OutputErrorMessage));
            OnPropertyChanged(nameof(OutputHasError));
        }

        private static string NormalizeFocusFieldKey(string fieldKey)
        {
            string trimmed = fieldKey.Trim();
            if (string.Equals(trimmed, "formula", StringComparison.Ordinal)
                || string.Equals(trimmed, "expr", StringComparison.Ordinal))
            {
                return ExpressionKey;
            }

            if (string.Equals(trimmed, "outputVariable", StringComparison.Ordinal)
                || string.Equals(trimmed, "target", StringComparison.Ordinal))
            {
                return OutputKey;
            }

            return trimmed;
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }

        private static string FormatDouble(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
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
                return FormatDouble((double)raw);
            }

            if (raw is float)
            {
                return FormatDouble((float)raw);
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
                throw new ObjectDisposedException(nameof(DataComputeOperatorEditorViewModel));
            }
        }
    }
}
