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

namespace Veyora.Studio.Wpf.Editors.MeasureCalib
{
    /// <summary>
    /// 测量标定（圆孔阵列标定）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// 1. 严格读写 plan §2.2 真实主键 <c>mImages</c> / <c>BoardType</c> / <c>Threshold</c> / <c>Distance</c>，
    ///    节点 Parameters 内未展示的历史保留键原位保留不删除；
    /// 2. 校验：<c>mImages</c> 必填；<c>BoardType</c> 仅支持 0（圆孔阵列标定板）；<c>Threshold</c> 严格开区间 <c>0 &lt; Threshold &lt; 255</c>；
    ///    <c>Distance</c> 严格大于 0（单位 mm）；
    /// 3. 试算只读摘要展示 <c>ScaleX</c> / <c>ScaleY</c>（mm/px）、<c>Rms</c>（px）与 <c>ValidDotCount</c>；
    /// 4. 页签视图延迟到 <see cref="Tabs"/> 首次访问时创建，纯逻辑测试无需启动 WPF 界面线程。
    /// </summary>
    public sealed class MeasureCalibOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>唯一页签键。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>旧工程未配置链接时的占位文本。</summary>
        public const string UnconfiguredLinkSentinel = "数据链接";

        /// <summary>无效或缺失时的只读占位文本。</summary>
        public const string EmptyDisplayText = "—";

        /// <summary>当前唯一支持的标定板类型（圆孔阵列标定板）。</summary>
        public const int SupportedBoardType = 0;

        private readonly OperatorEditorContext _context;
        private readonly IReadOnlyCollection<DataLinkValueKind> _imageKinds;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<MeasureCalibOperatorEditorView> _views = new List<MeasureCalibOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private List<DataLinkCandidate> _imageCandidates = new List<DataLinkCandidate>();

        private string _imageLink = string.Empty;
        private string _boardTypeText = "0";
        private string _thresholdText = "60";
        private string _distanceText = "1";

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _scaleXText = EmptyDisplayText;
        private string _scaleYText = EmptyDisplayText;
        private string _rmsText = EmptyDisplayText;
        private string _validDotCountText = EmptyDisplayText;

        private bool _suppressNotifications;
        private int _disposedFlag;

        /// <summary>初始化测量标定编辑器视图模型并从草稿节点加载当前参数。</summary>
        /// <param name="context">编辑器初始化上下文（只操作其深拷贝草稿节点）。</param>
        public MeasureCalibOperatorEditorViewModel(OperatorEditorContext context)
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
            get { return ToolTypeIds.MeasureCalib; }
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

        /// <summary>输入标定板图像链接（mImages）。</summary>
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

        /// <summary>标定板类型文本（BoardType，当前仅支持 0 圆孔阵列标定板）。</summary>
        public string BoardTypeText
        {
            get { return _boardTypeText; }
            set
            {
                if (SetField(ref _boardTypeText, value ?? string.Empty, nameof(BoardTypeText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>灰度阈值文本（Threshold，严格开区间 0 &lt; Threshold &lt; 255）。</summary>
        public string ThresholdText
        {
            get { return _thresholdText; }
            set
            {
                if (SetField(ref _thresholdText, value ?? string.Empty, nameof(ThresholdText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>圆孔中心物理间距文本（Distance，单位 mm，严格大于 0）。</summary>
        public string DistanceText
        {
            get { return _distanceText; }
            set
            {
                if (SetField(ref _distanceText, value ?? string.Empty, nameof(DistanceText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>标定板类型说明提示文本。</summary>
        public string BoardTypeHint
        {
            get { return "当前仅支持 0（圆孔阵列标定板），其他取值将被校验拦截。"; }
        }

        /// <summary>阈值与间距校验说明提示文本。</summary>
        public string ThresholdAndDistanceHint
        {
            get { return "阈值 Threshold 为灰度值，必须严格位于 0 与 255 之间；间距 Distance 为圆孔中心物理间距（mm），必须大于 0。"; }
        }

        /// <summary>输入图像链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> ImageCandidates
        {
            get { return _imageCandidates; }
        }

        /// <summary>图像链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedImageKinds
        {
            get { return _imageKinds; }
        }

        /// <summary>输入图像链接校验错误文案（无错误为空串）。</summary>
        public string ImageErrorMessage
        {
            get { return GetFieldError("mImages"); }
        }

        /// <summary>输入图像链接是否存在校验错误。</summary>
        public bool ImageHasError
        {
            get { return ImageErrorMessage.Length > 0; }
        }

        /// <summary>标定板类型校验错误文案。</summary>
        public string BoardTypeErrorMessage
        {
            get { return GetFieldError("BoardType"); }
        }

        /// <summary>标定板类型是否存在校验错误。</summary>
        public bool BoardTypeHasError
        {
            get { return BoardTypeErrorMessage.Length > 0; }
        }

        /// <summary>灰度阈值校验错误文案。</summary>
        public string ThresholdErrorMessage
        {
            get { return GetFieldError("Threshold"); }
        }

        /// <summary>灰度阈值是否存在校验错误。</summary>
        public bool ThresholdHasError
        {
            get { return ThresholdErrorMessage.Length > 0; }
        }

        /// <summary>圆孔间距校验错误文案。</summary>
        public string DistanceErrorMessage
        {
            get { return GetFieldError("Distance"); }
        }

        /// <summary>圆孔间距是否存在校验错误。</summary>
        public bool DistanceHasError
        {
            get { return DistanceErrorMessage.Length > 0; }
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

        /// <summary>试算只读摘要：ScaleX（mm/px）。</summary>
        public string ScaleXText
        {
            get { return _scaleXText; }
            private set { SetField(ref _scaleXText, value ?? EmptyDisplayText, nameof(ScaleXText)); }
        }

        /// <summary>试算只读摘要：ScaleY（mm/px）。</summary>
        public string ScaleYText
        {
            get { return _scaleYText; }
            private set { SetField(ref _scaleYText, value ?? EmptyDisplayText, nameof(ScaleYText)); }
        }

        /// <summary>试算只读摘要：Rms（px）。</summary>
        public string RmsText
        {
            get { return _rmsText; }
            private set { SetField(ref _rmsText, value ?? EmptyDisplayText, nameof(RmsText)); }
        }

        /// <summary>试算只读摘要：ValidDotCount（有效圆孔点数）。</summary>
        public string ValidDotCountText
        {
            get { return _validDotCountText; }
            private set { SetField(ref _validDotCountText, value ?? EmptyDisplayText, nameof(ValidDotCountText)); }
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

            ValidateImage(issues);
            ValidateBoardType(issues);
            ValidateThreshold(issues);
            ValidateDistance(issues);
            SyncAllToDraft();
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
            ScaleXText = FormatPortValue(trialSnapshot.NodePortValues, "ScaleX");
            ScaleYText = FormatPortValue(trialSnapshot.NodePortValues, "ScaleY");
            RmsText = FormatPortValue(trialSnapshot.NodePortValues, "Rms");
            ValidDotCountText = FormatPortValue(trialSnapshot.NodePortValues, "ValidDotCount");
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
                MeasureCalibOperatorEditorView view = _views[i];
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
            var basicView = new MeasureCalibOperatorEditorView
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
                _boardTypeText = ReadNumericText(parameters, "BoardType", "0");
                _thresholdText = ReadNumericText(parameters, "Threshold", "60");
                _distanceText = ReadNumericText(parameters, "Distance", "1");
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
            _scaleXText = EmptyDisplayText;
            _scaleYText = EmptyDisplayText;
            _rmsText = EmptyDisplayText;
            _validDotCountText = EmptyDisplayText;
        }

        private void ResolveCandidateLists()
        {
            _imageCandidates = ResolveCandidates("mImages", (int)BindingPhase.ComputeInput);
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
                Trace.TraceWarning("解析测量标定选源候选失败（端口 {0}）：{1}", portKey, ex.Message);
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
            if (_suppressNotifications || _context.IsReadOnly || _draft == null)
            {
                return;
            }

            JObject parameters = EnsureDraftParameters();
            if (parameters == null)
            {
                return;
            }

            WriteScalarFields(parameters);
            _context.NotifyDraftMutated();
        }

        private void SyncAllToDraft()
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

            WriteScalarFields(parameters);
            _context.NotifyDraftMutated();
        }

        private void WriteScalarFields(JObject parameters)
        {
            parameters["mImages"] = _imageLink ?? string.Empty;
            int boardType;
            if (TryParseInt(_boardTypeText, out boardType))
            {
                parameters["BoardType"] = boardType;
            }

            double threshold;
            if (TryParseFinite(_thresholdText, out threshold))
            {
                parameters["Threshold"] = threshold;
            }

            double distance;
            if (TryParseFinite(_distanceText, out distance))
            {
                parameters["Distance"] = distance;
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

        private void ValidateImage(List<OperatorEditorValidationIssue> issues)
        {
            if (IsUnconfiguredLink(_imageLink))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mImages",
                    BasicTabKey,
                    "MEASURECALIB_IMAGE_REQUIRED",
                    "必须配置输入标定板图像链接（mImages）。"));
            }
        }

        private void ValidateBoardType(List<OperatorEditorValidationIssue> issues)
        {
            int boardType;
            if (!TryParseInt(_boardTypeText, out boardType) || boardType != SupportedBoardType)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "BoardType",
                    BasicTabKey,
                    "MEASURECALIB_BOARDTYPE_UNSUPPORTED",
                    "标定板类型 BoardType 当前仅支持 0（圆孔阵列标定板）。"));
            }
        }

        private void ValidateThreshold(List<OperatorEditorValidationIssue> issues)
        {
            double threshold;
            if (!TryParseFinite(_thresholdText, out threshold) || !(threshold > 0.0) || !(threshold < 255.0))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "Threshold",
                    BasicTabKey,
                    "MEASURECALIB_THRESHOLD_INVALID",
                    "灰度阈值 Threshold 必须为严格位于 0 与 255 之间的有限数值（0 < Threshold < 255）。"));
            }
        }

        private void ValidateDistance(List<OperatorEditorValidationIssue> issues)
        {
            double distance;
            if (!TryParseFinite(_distanceText, out distance) || !(distance > 0.0))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "Distance",
                    BasicTabKey,
                    "MEASURECALIB_DISTANCE_INVALID",
                    "圆孔中心间距 Distance 必须为大于 0 的有限数值（单位 mm）。"));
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
            OnPropertyChanged(nameof(BoardTypeErrorMessage));
            OnPropertyChanged(nameof(BoardTypeHasError));
            OnPropertyChanged(nameof(ThresholdErrorMessage));
            OnPropertyChanged(nameof(ThresholdHasError));
            OnPropertyChanged(nameof(DistanceErrorMessage));
            OnPropertyChanged(nameof(DistanceHasError));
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

        private static bool TryParseInt(string text, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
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
                throw new ObjectDisposedException(nameof(MeasureCalibOperatorEditorViewModel));
            }
        }
    }
}
