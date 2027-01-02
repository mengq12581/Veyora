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

namespace Veyora.Studio.Wpf.Editors.LumaCheck
{
    /// <summary>
    /// 亮度检查（<see cref="ToolTypeIds.LumaCheck"/>）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// 1. 严格读写真实主键：mImages / mRoi（ComputeInput 图像链接，至少一项有效）与
    ///    <c>mMinThreshod</c> / <c>mMaxThreshod</c>（历史拼写主键，无字母 l，数值 0..255 且 max &gt;= min）；
    /// 2. 节点 Parameters 内未展示的历史保留键原位保留不删除；
    /// 3. 试算只读摘要展示 Mean / Min / Max / GrayRange / ValidArea（px）；
    /// 4. 校验拦截：来源缺失、阈值越界与区间倒置均明确报错并支持首错聚焦；
    /// 5. 页签视图延迟到 <see cref="Tabs"/> 首次访问时创建，纯逻辑测试无需启动 WPF 界面线程。
    /// </summary>
    public sealed class LumaCheckOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>基本参数页签键。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>历史规范最小阈值键名（严格拼写 mMinThreshod，无字母 l）。</summary>
        public const string MinThresholdKey = "mMinThreshod";

        /// <summary>历史规范最大阈值键名（严格拼写 mMaxThreshod，无字母 l）。</summary>
        public const string MaxThresholdKey = "mMaxThreshod";

        /// <summary>旧工程未配置链接时的占位文本。</summary>
        public const string UnconfiguredLinkSentinel = "数据链接";

        /// <summary>灰度阈值下限。</summary>
        public const double MinGrayBound = 0.0;

        /// <summary>灰度阈值上限。</summary>
        public const double MaxGrayBound = 255.0;

        private const string EmptyPortDisplayText = "—";

        private readonly OperatorEditorContext _context;
        private readonly IReadOnlyCollection<DataLinkValueKind> _imageKinds;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<LumaCheckOperatorEditorView> _views = new List<LumaCheckOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private List<DataLinkCandidate> _imageCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _roiCandidates = new List<DataLinkCandidate>();

        private string _imageLink = string.Empty;
        private string _roiLink = string.Empty;
        private string _minThresholdText = "0";
        private string _maxThresholdText = "255";

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _meanText = EmptyPortDisplayText;
        private string _minText = EmptyPortDisplayText;
        private string _maxText = EmptyPortDisplayText;
        private string _grayRangeText = EmptyPortDisplayText;
        private string _validAreaText = EmptyPortDisplayText;

        private bool _suppressNotifications;
        private int _disposedFlag;

        /// <summary>初始化亮度检查编辑器视图模型并从草稿节点加载当前参数。</summary>
        /// <param name="context">编辑器初始化上下文（只操作其深拷贝草稿节点）。</param>
        public LumaCheckOperatorEditorViewModel(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _draft = context.DraftNode;
            _imageKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Image });
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.LumaCheck; }
        }

        /// <inheritdoc />
        public bool IsReadOnlyFallback
        {
            get { return false; }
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

        /// <summary>是否已释放。</summary>
        public bool IsDisposed
        {
            get { return Volatile.Read(ref _disposedFlag) != 0; }
        }

        /// <summary>初始化上下文（供测试与宿主读取工具元数据）。</summary>
        public OperatorEditorContext Context
        {
            get { return _context; }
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

        /// <summary>输入图像链接（mImages）。</summary>
        public string ImageLink
        {
            get { return _imageLink; }
            set
            {
                if (SetField(ref _imageLink, NormalizeLinkForEdit(value), nameof(ImageLink)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>裁剪区域图像链接（mRoi，可选；未配置时处理器回退 mImages）。</summary>
        public string RoiLink
        {
            get { return _roiLink; }
            set
            {
                if (SetField(ref _roiLink, NormalizeLinkForEdit(value), nameof(RoiLink)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>最小灰度阈值文本（mMinThreshod，范围 0..255）。</summary>
        public string MinThresholdText
        {
            get { return _minThresholdText; }
            set
            {
                if (SetField(ref _minThresholdText, value ?? string.Empty, nameof(MinThresholdText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>最大灰度阈值文本（mMaxThreshod，范围 0..255 且不小于最小阈值）。</summary>
        public string MaxThresholdText
        {
            get { return _maxThresholdText; }
            set
            {
                if (SetField(ref _maxThresholdText, value ?? string.Empty, nameof(MaxThresholdText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>最近一次试算的均值输出摘要（Mean）。</summary>
        public string MeanText
        {
            get { return _meanText; }
            private set { SetField(ref _meanText, value ?? EmptyPortDisplayText, nameof(MeanText)); }
        }

        /// <summary>最近一次试算的最小灰度输出摘要（Min）。</summary>
        public string MinText
        {
            get { return _minText; }
            private set { SetField(ref _minText, value ?? EmptyPortDisplayText, nameof(MinText)); }
        }

        /// <summary>最近一次试算的最大灰度输出摘要（Max）。</summary>
        public string MaxText
        {
            get { return _maxText; }
            private set { SetField(ref _maxText, value ?? EmptyPortDisplayText, nameof(MaxText)); }
        }

        /// <summary>最近一次试算的灰度范围输出摘要（GrayRange）。</summary>
        public string GrayRangeText
        {
            get { return _grayRangeText; }
            private set { SetField(ref _grayRangeText, value ?? EmptyPortDisplayText, nameof(GrayRangeText)); }
        }

        /// <summary>最近一次试算的有效面积输出摘要（ValidArea，单位 px）。</summary>
        public string ValidAreaText
        {
            get { return _validAreaText; }
            private set { SetField(ref _validAreaText, value ?? EmptyPortDisplayText, nameof(ValidAreaText)); }
        }

        /// <summary>最近一次试算状态文案。</summary>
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

        /// <summary>输入图像链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> ImageCandidates
        {
            get { return _imageCandidates; }
        }

        /// <summary>裁剪区域图像链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> RoiCandidates
        {
            get { return _roiCandidates; }
        }

        /// <summary>图像链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedImageKinds
        {
            get { return _imageKinds; }
        }

        /// <summary>输入图像链接校验错误文案。</summary>
        public string ImageErrorMessage
        {
            get { return GetFieldError("mImages"); }
        }

        /// <summary>输入图像链接是否存在校验错误。</summary>
        public bool ImageHasError
        {
            get { return ImageErrorMessage.Length > 0; }
        }

        /// <summary>裁剪区域链接校验错误文案。</summary>
        public string RoiErrorMessage
        {
            get { return GetFieldError("mRoi"); }
        }

        /// <summary>裁剪区域链接是否存在校验错误。</summary>
        public bool RoiHasError
        {
            get { return RoiErrorMessage.Length > 0; }
        }

        /// <summary>最小灰度阈值校验错误文案。</summary>
        public string MinThresholdErrorMessage
        {
            get { return GetFieldError(MinThresholdKey); }
        }

        /// <summary>最小灰度阈值是否存在校验错误。</summary>
        public bool MinThresholdHasError
        {
            get { return MinThresholdErrorMessage.Length > 0; }
        }

        /// <summary>最大灰度阈值校验错误文案。</summary>
        public string MaxThresholdErrorMessage
        {
            get { return GetFieldError(MaxThresholdKey); }
        }

        /// <summary>最大灰度阈值是否存在校验错误。</summary>
        public bool MaxThresholdHasError
        {
            get { return MaxThresholdErrorMessage.Length > 0; }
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

            ValidateSource(issues);
            double minValue;
            double maxValue;
            bool minValid = TryParseGrayThreshold(_minThresholdText, out minValue);
            bool maxValid = TryParseGrayThreshold(_maxThresholdText, out maxValue);
            if (!minValid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MinThresholdKey,
                    BasicTabKey,
                    "LUMACHECK_MIN_INVALID",
                    "最小灰度阈值（" + MinThresholdKey + "）必须为 0 到 255 之间的有限数值。"));
            }

            if (!maxValid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MaxThresholdKey,
                    BasicTabKey,
                    "LUMACHECK_MAX_INVALID",
                    "最大灰度阈值（" + MaxThresholdKey + "）必须为 0 到 255 之间的有限数值。"));
            }

            if (minValid && maxValid && maxValue < minValue)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MaxThresholdKey,
                    BasicTabKey,
                    "LUMACHECK_RANGE_INVALID",
                    "最大灰度阈值（" + MaxThresholdKey + "）不得小于最小灰度阈值（" + MinThresholdKey + "）。"));
            }

            SyncScalarToDraft();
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
            MeanText = FormatPortValue(trialSnapshot.NodePortValues, "Mean");
            MinText = FormatPortValue(trialSnapshot.NodePortValues, "Min");
            MaxText = FormatPortValue(trialSnapshot.NodePortValues, "Max");
            GrayRangeText = FormatPortValue(trialSnapshot.NodePortValues, "GrayRange");
            ValidAreaText = FormatPortValue(trialSnapshot.NodePortValues, "ValidArea");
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
            string normalizedField = fieldKey.Trim();
            string normalizedTab = string.IsNullOrWhiteSpace(tabKey) ? null : tabKey.Trim();
            for (int i = 0; i < _views.Count; i++)
            {
                LumaCheckOperatorEditorView view = _views[i];
                if (normalizedTab != null && !string.Equals(view.TabKey, normalizedTab, StringComparison.Ordinal))
                {
                    continue;
                }

                if (view.TryFocusField(normalizedField))
                {
                    return true;
                }
            }

            for (int i = 0; i < _views.Count; i++)
            {
                if (_views[i].TryFocusField(normalizedField))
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
            var basicView = new LumaCheckOperatorEditorView
            {
                DataContext = this,
                TabKey = BasicTabKey
            };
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
                _imageLink = NormalizeLinkForEdit(ReadString(parameters, "mImages", string.Empty));
                _roiLink = NormalizeLinkForEdit(ReadString(parameters, "mRoi", string.Empty));
                _minThresholdText = ReadNumericText(parameters, MinThresholdKey, FormatDouble(MinGrayBound));
                _maxThresholdText = ReadNumericText(parameters, MaxThresholdKey, FormatDouble(MaxGrayBound));
                ResetTrialSummary();
                ResolveCandidateLists();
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
            _meanText = EmptyPortDisplayText;
            _minText = EmptyPortDisplayText;
            _maxText = EmptyPortDisplayText;
            _grayRangeText = EmptyPortDisplayText;
            _validAreaText = EmptyPortDisplayText;
        }

        private void ResolveCandidateLists()
        {
            const int computeInputPhase = (int)BindingPhase.ComputeInput;
            _imageCandidates = ResolveCandidates("mImages", computeInputPhase);
            _roiCandidates = ResolveCandidates("mRoi", computeInputPhase);
        }

        private List<DataLinkCandidate> ResolveCandidates(string portKey, int bindingPhase)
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
                raw = resolver(portKey, bindingPhase);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("解析亮度检查选源候选失败（端口 {0}）：{1}", portKey, ex.Message);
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

        private void SyncScalarToDraft()
        {
            if (_suppressNotifications || _context.IsReadOnly || IsDisposed || _draft == null)
            {
                return;
            }

            JObject parameters = EnsureDraftParameters();
            if (parameters == null)
            {
                return;
            }

            SetStringIfChanged(parameters, "mImages", _imageLink ?? string.Empty);
            SetStringIfChanged(parameters, "mRoi", _roiLink ?? string.Empty);
            double minValue;
            if (TryParseGrayThreshold(_minThresholdText, out minValue))
            {
                SetDoubleIfChanged(parameters, MinThresholdKey, minValue);
            }

            double maxValue;
            if (TryParseGrayThreshold(_maxThresholdText, out maxValue))
            {
                SetDoubleIfChanged(parameters, MaxThresholdKey, maxValue);
            }

            _context.NotifyDraftMutated();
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

        private void ValidateSource(List<OperatorEditorValidationIssue> issues)
        {
            if (IsUnconfiguredLink(_imageLink) && IsUnconfiguredLink(_roiLink))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mImages",
                    BasicTabKey,
                    "LUMACHECK_SOURCE_MISSING",
                    "输入图像（mImages）与裁剪区域（mRoi）至少需要配置一项有效链接。"));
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

            OnPropertyChanged(nameof(ImageErrorMessage));
            OnPropertyChanged(nameof(ImageHasError));
            OnPropertyChanged(nameof(RoiErrorMessage));
            OnPropertyChanged(nameof(RoiHasError));
            OnPropertyChanged(nameof(MinThresholdErrorMessage));
            OnPropertyChanged(nameof(MinThresholdHasError));
            OnPropertyChanged(nameof(MaxThresholdErrorMessage));
            OnPropertyChanged(nameof(MaxThresholdHasError));
        }

        private static void SetStringIfChanged(JObject parameters, string key, string value)
        {
            JToken existing;
            if (parameters.TryGetValue(key, out existing) && existing != null && existing.Type == JTokenType.String
                && string.Equals((string)existing, value, StringComparison.Ordinal))
            {
                return;
            }

            parameters[key] = value;
        }

        private static void SetDoubleIfChanged(JObject parameters, string key, double value)
        {
            JToken existing;
            double current;
            if (parameters.TryGetValue(key, out existing) && TryReadFiniteDouble(existing, out current)
                && current.Equals(value))
            {
                return;
            }

            parameters[key] = value;
        }

        private static bool TryReadFiniteDouble(JToken token, out double value)
        {
            value = 0.0;
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return false;
            }

            try
            {
                if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer)
                {
                    value = token.Value<double>();
                    return IsFinite(value);
                }

                if (token.Type == JTokenType.String)
                {
                    return TryParseFinite((string)token, out value);
                }
            }
            catch (Exception ex) when (ex is FormatException || ex is InvalidCastException || ex is OverflowException)
            {
                Trace.TraceWarning("读取数值型令牌失败：{0}", ex.Message);
            }

            return false;
        }

        private static bool TryParseGrayThreshold(string text, out double value)
        {
            if (!TryParseFinite(text, out value))
            {
                return false;
            }

            return value >= MinGrayBound && value <= MaxGrayBound;
        }

        private static string NormalizeLinkForEdit(string raw)
        {
            string trimmed = (raw ?? string.Empty).Trim();
            return IsUnconfiguredLink(trimmed) ? string.Empty : trimmed;
        }

        private static bool IsUnconfiguredLink(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return true;
            }

            string trimmed = value.Trim();
            return string.Equals(trimmed, UnconfiguredLinkSentinel, StringComparison.Ordinal)
                || string.Equals(trimmed, "链接数据", StringComparison.Ordinal);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static string FormatDouble(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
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

            if (!IsFinite(parsed))
            {
                return false;
            }

            value = parsed;
            return true;
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }

        private static string ReadString(JObject obj, string key, string defaultValue)
        {
            if (obj == null)
            {
                return defaultValue;
            }

            JToken token;
            if (!obj.TryGetValue(key, out token) || token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }

            var value = token as JValue;
            if (value != null)
            {
                if (value.Value == null)
                {
                    return defaultValue;
                }

                if (value.Type == JTokenType.String)
                {
                    return ((string)value.Value ?? string.Empty).Trim();
                }

                var formattable = value.Value as IFormattable;
                return formattable != null
                    ? formattable.ToString(null, CultureInfo.InvariantCulture)
                    : Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? defaultValue;
            }

            return token.ToString(Formatting.None);
        }

        private static string ReadNumericText(JObject obj, string key, string defaultValue)
        {
            if (obj == null)
            {
                return defaultValue;
            }

            JToken token;
            if (!obj.TryGetValue(key, out token) || token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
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
                return ((string)value.Value ?? string.Empty).Trim();
            }

            if (value.Value is double)
            {
                return FormatDouble((double)value.Value);
            }

            if (value.Value is float)
            {
                return FormatDouble((float)value.Value);
            }

            return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static string FormatPortValue(IReadOnlyDictionary<string, object> portValues, string key)
        {
            if (portValues == null || string.IsNullOrEmpty(key))
            {
                return EmptyPortDisplayText;
            }

            object raw;
            if (!portValues.TryGetValue(key, out raw) || raw == null)
            {
                return EmptyPortDisplayText;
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
                : Convert.ToString(raw, CultureInfo.InvariantCulture) ?? EmptyPortDisplayText;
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
                throw new ObjectDisposedException(nameof(LumaCheckOperatorEditorViewModel));
            }
        }
    }
}
