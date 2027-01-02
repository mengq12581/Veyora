using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Threading;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;

namespace Veyora.Studio.Wpf.Editors.Delay
{
    /// <summary>
    /// 延时（<see cref="ToolTypeIds.Delay"/>）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// <para>
    /// 1. 规范键 <c>durationMs</c>（32 位整数且 &gt;= 0，单位 ms，必填），界面明示毫秒单位与可取消语义；
    /// 2. 读写遵循 <c>NodeParameterBinder.BindDelay</c> 的优先级 <c>mDelayTime &gt; durationMs &gt; delayMs &gt; duration</c>，
    ///    写回草稿时统一写规范键 <c>durationMs</c> 并移除冲突旧别名（<c>mDelayTime</c>/<c>delayMs</c>/<c>duration</c>），
    ///    防止旧导入工程节点因 <c>mDelayTime</c> 遮蔽导致修改无效；
    /// 3. 节点参数中未展示的历史保留键原位保留；所有修改仅落在独立草稿节点，取消/丢弃后原节点零脏写；
    /// 4. 只读保护下禁止写入草稿（零脏写）并拒绝切换可编辑状态。
    /// </para>
    /// </summary>
    public sealed class DelayOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>唯一页签键（基本参数）。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>规范参数键：延时时长（单位 ms）。</summary>
        public const string DurationKey = "durationMs";

        /// <summary>节点参数缺失时的界面默认延时（ms），对齐内建工具模板默认值。</summary>
        public const int DefaultDurationMs = 100;

        /// <summary>延时单位文本。</summary>
        public const string DurationUnitText = "ms";

        /// <summary>写回时必须清理的历史冲突别名，顺序与 <c>BindDelay</c> 读取优先级一致。</summary>
        private static readonly string[] LegacyAliasKeys = { "mDelayTime", "delayMs", "duration" };

        /// <summary>读取时按绑定器优先级排列的候选键。</summary>
        private static readonly string[] ReadPriorityKeys = { "mDelayTime", "durationMs", "delayMs", "duration" };

        private readonly OperatorEditorContext _context;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<DelayOperatorEditorView> _views = new List<DelayOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private string _durationText;
        private bool _suppressNotifications;
        private int _disposedFlag;

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;

        /// <summary>初始化延时编辑器视图模型并从草稿节点加载当前参数。</summary>
        public DelayOperatorEditorViewModel(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _draft = context.DraftNode;
            _durationText = FormatInt(DefaultDurationMs);
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Delay; }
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

        /// <summary>延时时长文本（durationMs，单位 ms，必须为不小于 0 的 32 位整数）。</summary>
        public string DurationText
        {
            get { return _durationText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (SetField(ref _durationText, normalized, nameof(DurationText)))
                {
                    OnDurationFieldEdited();
                }
            }
        }

        /// <summary>单位文本（恒为 ms），供界面与测试确认单位明示。</summary>
        public string UnitText
        {
            get { return DurationUnitText; }
        }

        /// <summary>延时时长的可读摘要（如 “约 0.1 秒（100 ms）”）；输入非法时为占位文本。</summary>
        public string DurationSummaryText
        {
            get
            {
                int durationMs;
                if (!TryParseDuration(_durationText, out durationMs))
                {
                    return "—";
                }

                if (durationMs < 1000)
                {
                    return durationMs.ToString(CultureInfo.InvariantCulture) + " ms（不足 1 秒）";
                }

                double seconds = durationMs / 1000.0;
                return "约 " + seconds.ToString("0.###", CultureInfo.InvariantCulture) + " 秒（"
                    + durationMs.ToString(CultureInfo.InvariantCulture) + " ms）";
            }
        }

        /// <summary>取消语义提示文本。</summary>
        public string CancellationHintText
        {
            get
            {
                return "执行期使用可取消等待：流程停止或取消令牌触发时立即中断延时并返回“已取消”，不阻塞界面线程。"
                    + "写回草稿时统一写规范键 durationMs 并清理旧别名 mDelayTime / delayMs / duration，确保修改立即生效。";
            }
        }

        /// <summary>延时时长校验错误文案。</summary>
        public string DurationErrorMessage
        {
            get { return GetFieldError(DurationKey); }
        }

        /// <summary>延时时长是否存在校验错误。</summary>
        public bool DurationHasError
        {
            get { return DurationErrorMessage.Length > 0; }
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

            int durationMs;
            string errorCode;
            string errorMessage;
            if (TryValidateDuration(_durationText, out durationMs, out errorCode, out errorMessage))
            {
                SyncDurationToDraft(durationMs);
            }
            else
            {
                issues.Add(OperatorEditorValidationIssue.Error(DurationKey, BasicTabKey, errorCode, errorMessage));
            }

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
                DelayOperatorEditorView view = _views[i];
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
            var basicView = new DelayOperatorEditorView();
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
                string rawText;
                bool found = TryReadFirstText(parameters, ReadPriorityKeys, out rawText);
                _durationText = found ? rawText : FormatInt(DefaultDurationMs);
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
        }

        private void OnDurationFieldEdited()
        {
            OnPropertyChanged(nameof(DurationSummaryText));
            if (_suppressNotifications || _context.IsReadOnly || _draft == null)
            {
                return;
            }

            int durationMs;
            if (!TryParseDuration(_durationText, out durationMs))
            {
                // 非法输入不回写草稿，避免把脏数据写入规范键；提交时由校验阻断。
                return;
            }

            SyncDurationToDraft(durationMs);
            _context.NotifyDraftMutated();
        }

        private void SyncDurationToDraft(int durationMs)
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

            parameters[DurationKey] = durationMs;
            for (int i = 0; i < LegacyAliasKeys.Length; i++)
            {
                parameters.Remove(LegacyAliasKeys[i]);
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

            OnPropertyChanged(nameof(DurationErrorMessage));
            OnPropertyChanged(nameof(DurationHasError));
        }

        private static bool TryValidateDuration(string text, out int durationMs, out string errorCode, out string errorMessage)
        {
            durationMs = 0;
            errorCode = string.Empty;
            errorMessage = string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                errorCode = "DELAY_DURATION_REQUIRED";
                errorMessage = "延时时长必填，请输入不小于 0 的整数（单位 ms）。";
                return false;
            }

            if (!TryParseDuration(text, out durationMs))
            {
                errorCode = "DELAY_DURATION_INVALID";
                errorMessage = "延时时长必须为不小于 0 的 32 位整数（单位 ms），且不超过 2147483647。";
                return false;
            }

            return true;
        }

        private static bool TryParseDuration(string text, out int durationMs)
        {
            durationMs = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            int parsed;
            if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) || parsed < 0)
            {
                return false;
            }

            durationMs = parsed;
            return true;
        }

        private static string NormalizeFocusFieldKey(string fieldKey)
        {
            string trimmed = fieldKey.Trim();
            for (int i = 0; i < ReadPriorityKeys.Length; i++)
            {
                if (string.Equals(trimmed, ReadPriorityKeys[i], StringComparison.Ordinal))
                {
                    return DurationKey;
                }
            }

            return trimmed;
        }

        /// <summary>
        /// 按 <c>BindDelay</c> 的键查找顺序读取首个存在的标量：首个命中键为 JSON null 时按缺失处理（与绑定器一致）。
        /// </summary>
        private static bool TryReadFirstText(JObject parameters, string[] keys, out string text)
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
                return ((string)value.Value ?? string.Empty).Trim();
            }

            if (value.Type == JTokenType.Integer)
            {
                return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            if (value.Type == JTokenType.Float)
            {
                double number = Convert.ToDouble(value.Value, CultureInfo.InvariantCulture);
                return number.ToString("R", CultureInfo.InvariantCulture);
            }

            return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static string FormatInt(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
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
                throw new ObjectDisposedException(nameof(DelayOperatorEditorViewModel));
            }
        }
    }
}
