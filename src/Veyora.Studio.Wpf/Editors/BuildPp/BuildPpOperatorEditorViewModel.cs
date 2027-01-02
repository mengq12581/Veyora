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

namespace Veyora.Studio.Wpf.Editors.BuildPp
{
    /// <summary>
    /// 点点构建（<see cref="ToolTypeIds.BuildPp"/>）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// 1. 严格读写 plan §2.1 真实主键：mImages（可选参考图像链接）、mPointX1/mPointY1/mPointX2/mPointY2（必填，Literal ↔ Link 双态，单位 px）；
    /// 2. 节点 Parameters 内未展示的历史保留键原位保留不删除；
    /// 3. 试算只读摘要展示 MidX/MidY（px）、DeltaX/DeltaY（px）、Distance（px）、AngleRad（rad）、AngleDeg（deg）；
    /// 4. 校验拦截：必填坐标直接值须为有限数、链接须已配置；<see cref="TryFocusField"/> 聚焦首个出错字段；
    /// 5. 页签视图延迟到 <see cref="Tabs"/> 首次访问时创建，纯逻辑测试无需启动 WPF 界面线程。
    /// </summary>
    public sealed class BuildPpOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>基本参数页签键。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>旧工程未配置链接时的占位文本。</summary>
        public const string UnconfiguredLinkSentinel = "数据链接";

        private const string EmptyPortDisplayText = "—";

        private readonly OperatorEditorContext _context;
        private readonly IReadOnlyCollection<DataLinkValueKind> _imageKinds;
        private readonly IReadOnlyCollection<DataLinkValueKind> _numberKinds;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<BuildPpOperatorEditorView> _views = new List<BuildPpOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private List<DataLinkCandidate> _imageCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _pointX1Candidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _pointY1Candidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _pointX2Candidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _pointY2Candidates = new List<DataLinkCandidate>();

        private string _imageLink = string.Empty;

        private ParameterValueMode _pointX1Mode = ParameterValueMode.Literal;
        private string _pointX1Literal = string.Empty;
        private string _pointX1Link = string.Empty;

        private ParameterValueMode _pointY1Mode = ParameterValueMode.Literal;
        private string _pointY1Literal = string.Empty;
        private string _pointY1Link = string.Empty;

        private ParameterValueMode _pointX2Mode = ParameterValueMode.Literal;
        private string _pointX2Literal = string.Empty;
        private string _pointX2Link = string.Empty;

        private ParameterValueMode _pointY2Mode = ParameterValueMode.Literal;
        private string _pointY2Literal = string.Empty;
        private string _pointY2Link = string.Empty;

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _midXText = EmptyPortDisplayText;
        private string _midYText = EmptyPortDisplayText;
        private string _deltaXText = EmptyPortDisplayText;
        private string _deltaYText = EmptyPortDisplayText;
        private string _distanceText = EmptyPortDisplayText;
        private string _angleRadText = EmptyPortDisplayText;
        private string _angleDegText = EmptyPortDisplayText;

        private bool _suppressNotifications;
        private int _disposedFlag;

        /// <summary>初始化点点构建编辑器视图模型并从草稿节点加载当前参数。</summary>
        /// <param name="context">编辑器初始化上下文（只操作其深拷贝草稿节点）。</param>
        public BuildPpOperatorEditorViewModel(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _draft = context.DraftNode;
            _imageKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Image });
            _numberKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Number });
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.BuildPp; }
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

        /// <summary>输入参考图像链接（mImages，可选）。</summary>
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

        /// <summary>点 1 X 输入模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode PointX1Mode
        {
            get { return _pointX1Mode; }
            set
            {
                if (SetField(ref _pointX1Mode, value, nameof(PointX1Mode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 1 X 直接值文本（单位 px）。</summary>
        public string PointX1LiteralText
        {
            get { return _pointX1Literal; }
            set
            {
                if (SetField(ref _pointX1Literal, value ?? string.Empty, nameof(PointX1LiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 1 X 引用链接表达式。</summary>
        public string PointX1LinkExpression
        {
            get { return _pointX1Link; }
            set
            {
                if (SetField(ref _pointX1Link, value ?? string.Empty, nameof(PointX1LinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 1 Y 输入模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode PointY1Mode
        {
            get { return _pointY1Mode; }
            set
            {
                if (SetField(ref _pointY1Mode, value, nameof(PointY1Mode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 1 Y 直接值文本（单位 px）。</summary>
        public string PointY1LiteralText
        {
            get { return _pointY1Literal; }
            set
            {
                if (SetField(ref _pointY1Literal, value ?? string.Empty, nameof(PointY1LiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 1 Y 引用链接表达式。</summary>
        public string PointY1LinkExpression
        {
            get { return _pointY1Link; }
            set
            {
                if (SetField(ref _pointY1Link, value ?? string.Empty, nameof(PointY1LinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 2 X 输入模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode PointX2Mode
        {
            get { return _pointX2Mode; }
            set
            {
                if (SetField(ref _pointX2Mode, value, nameof(PointX2Mode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 2 X 直接值文本（单位 px）。</summary>
        public string PointX2LiteralText
        {
            get { return _pointX2Literal; }
            set
            {
                if (SetField(ref _pointX2Literal, value ?? string.Empty, nameof(PointX2LiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 2 X 引用链接表达式。</summary>
        public string PointX2LinkExpression
        {
            get { return _pointX2Link; }
            set
            {
                if (SetField(ref _pointX2Link, value ?? string.Empty, nameof(PointX2LinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 2 Y 输入模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode PointY2Mode
        {
            get { return _pointY2Mode; }
            set
            {
                if (SetField(ref _pointY2Mode, value, nameof(PointY2Mode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 2 Y 直接值文本（单位 px）。</summary>
        public string PointY2LiteralText
        {
            get { return _pointY2Literal; }
            set
            {
                if (SetField(ref _pointY2Literal, value ?? string.Empty, nameof(PointY2LiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点 2 Y 引用链接表达式。</summary>
        public string PointY2LinkExpression
        {
            get { return _pointY2Link; }
            set
            {
                if (SetField(ref _pointY2Link, value ?? string.Empty, nameof(PointY2LinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>最近一次试算的中点 X 输出摘要（px）。</summary>
        public string MidXText
        {
            get { return _midXText; }
            private set { SetField(ref _midXText, value ?? EmptyPortDisplayText, nameof(MidXText)); }
        }

        /// <summary>最近一次试算的中点 Y 输出摘要（px）。</summary>
        public string MidYText
        {
            get { return _midYText; }
            private set { SetField(ref _midYText, value ?? EmptyPortDisplayText, nameof(MidYText)); }
        }

        /// <summary>最近一次试算的 X 差输出摘要（px）。</summary>
        public string DeltaXText
        {
            get { return _deltaXText; }
            private set { SetField(ref _deltaXText, value ?? EmptyPortDisplayText, nameof(DeltaXText)); }
        }

        /// <summary>最近一次试算的 Y 差输出摘要（px）。</summary>
        public string DeltaYText
        {
            get { return _deltaYText; }
            private set { SetField(ref _deltaYText, value ?? EmptyPortDisplayText, nameof(DeltaYText)); }
        }

        /// <summary>最近一次试算的距离输出摘要（px）。</summary>
        public string DistanceText
        {
            get { return _distanceText; }
            private set { SetField(ref _distanceText, value ?? EmptyPortDisplayText, nameof(DistanceText)); }
        }

        /// <summary>最近一次试算的角度输出摘要（rad）。</summary>
        public string AngleRadText
        {
            get { return _angleRadText; }
            private set { SetField(ref _angleRadText, value ?? EmptyPortDisplayText, nameof(AngleRadText)); }
        }

        /// <summary>最近一次试算的角度输出摘要（deg）。</summary>
        public string AngleDegText
        {
            get { return _angleDegText; }
            private set { SetField(ref _angleDegText, value ?? EmptyPortDisplayText, nameof(AngleDegText)); }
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

        /// <summary>输入参考图像链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> ImageCandidates
        {
            get { return _imageCandidates; }
        }

        /// <summary>点 1 X 链接候选项（ComputeInput 阶段，数值型）。</summary>
        public IReadOnlyList<DataLinkCandidate> PointX1Candidates
        {
            get { return _pointX1Candidates; }
        }

        /// <summary>点 1 Y 链接候选项（ComputeInput 阶段，数值型）。</summary>
        public IReadOnlyList<DataLinkCandidate> PointY1Candidates
        {
            get { return _pointY1Candidates; }
        }

        /// <summary>点 2 X 链接候选项（ComputeInput 阶段，数值型）。</summary>
        public IReadOnlyList<DataLinkCandidate> PointX2Candidates
        {
            get { return _pointX2Candidates; }
        }

        /// <summary>点 2 Y 链接候选项（ComputeInput 阶段，数值型）。</summary>
        public IReadOnlyList<DataLinkCandidate> PointY2Candidates
        {
            get { return _pointY2Candidates; }
        }

        /// <summary>图像链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedImageKinds
        {
            get { return _imageKinds; }
        }

        /// <summary>数值链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedNumberKinds
        {
            get { return _numberKinds; }
        }

        /// <summary>输入参考图像链接校验错误文案（可选字段，无错误为空串）。</summary>
        public string ImageErrorMessage
        {
            get { return GetFieldError("mImages"); }
        }

        /// <summary>输入参考图像链接是否存在校验错误。</summary>
        public bool ImageHasError
        {
            get { return ImageErrorMessage.Length > 0; }
        }

        /// <summary>点 1 X 校验错误文案。</summary>
        public string PointX1ErrorMessage
        {
            get { return GetFieldError("mPointX1"); }
        }

        /// <summary>点 1 X 是否存在校验错误。</summary>
        public bool PointX1HasError
        {
            get { return PointX1ErrorMessage.Length > 0; }
        }

        /// <summary>点 1 Y 校验错误文案。</summary>
        public string PointY1ErrorMessage
        {
            get { return GetFieldError("mPointY1"); }
        }

        /// <summary>点 1 Y 是否存在校验错误。</summary>
        public bool PointY1HasError
        {
            get { return PointY1ErrorMessage.Length > 0; }
        }

        /// <summary>点 2 X 校验错误文案。</summary>
        public string PointX2ErrorMessage
        {
            get { return GetFieldError("mPointX2"); }
        }

        /// <summary>点 2 X 是否存在校验错误。</summary>
        public bool PointX2HasError
        {
            get { return PointX2ErrorMessage.Length > 0; }
        }

        /// <summary>点 2 Y 校验错误文案。</summary>
        public string PointY2ErrorMessage
        {
            get { return GetFieldError("mPointY2"); }
        }

        /// <summary>点 2 Y 是否存在校验错误。</summary>
        public bool PointY2HasError
        {
            get { return PointY2ErrorMessage.Length > 0; }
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

            ValidatePointSlot(issues, "mPointX1", "点 1 X", _pointX1Mode, _pointX1Literal, _pointX1Link);
            ValidatePointSlot(issues, "mPointY1", "点 1 Y", _pointY1Mode, _pointY1Literal, _pointY1Link);
            ValidatePointSlot(issues, "mPointX2", "点 2 X", _pointX2Mode, _pointX2Literal, _pointX2Link);
            ValidatePointSlot(issues, "mPointY2", "点 2 Y", _pointY2Mode, _pointY2Literal, _pointY2Link);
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
            MidXText = FormatPortValue(trialSnapshot.NodePortValues, "MidX");
            MidYText = FormatPortValue(trialSnapshot.NodePortValues, "MidY");
            DeltaXText = FormatPortValue(trialSnapshot.NodePortValues, "DeltaX");
            DeltaYText = FormatPortValue(trialSnapshot.NodePortValues, "DeltaY");
            DistanceText = FormatPortValue(trialSnapshot.NodePortValues, "Distance");
            AngleRadText = FormatPortValue(trialSnapshot.NodePortValues, "AngleRad");
            AngleDegText = FormatPortValue(trialSnapshot.NodePortValues, "AngleDeg");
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
                BuildPpOperatorEditorView view = _views[i];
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
            var basicView = new BuildPpOperatorEditorView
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
                LoadPointSlot(parameters, "mPointX1", out _pointX1Mode, out _pointX1Literal, out _pointX1Link);
                LoadPointSlot(parameters, "mPointY1", out _pointY1Mode, out _pointY1Literal, out _pointY1Link);
                LoadPointSlot(parameters, "mPointX2", out _pointX2Mode, out _pointX2Literal, out _pointX2Link);
                LoadPointSlot(parameters, "mPointY2", out _pointY2Mode, out _pointY2Literal, out _pointY2Link);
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

        private static void LoadPointSlot(JObject parameters, string key, out ParameterValueMode mode, out string literal, out string link)
        {
            string raw = ReadString(parameters, key, string.Empty);
            string trimmed = (raw ?? string.Empty).Trim();
            if (IsUnconfiguredLink(trimmed))
            {
                mode = ParameterValueMode.Literal;
                literal = string.Empty;
                link = string.Empty;
                return;
            }

            if (trimmed.StartsWith("$", StringComparison.Ordinal) || trimmed.IndexOf(':') >= 0)
            {
                mode = ParameterValueMode.Link;
                literal = string.Empty;
                link = trimmed;
                return;
            }

            mode = ParameterValueMode.Literal;
            literal = trimmed;
            link = string.Empty;
        }

        private void ResetTrialSummary()
        {
            LastTrialGenerationId = 0;
            LastTrialNodeState = StudioNodeRunState.NotRun;
            _trialStatusText = "尚未试算";
            _trialElapsedText = string.Empty;
            _midXText = EmptyPortDisplayText;
            _midYText = EmptyPortDisplayText;
            _deltaXText = EmptyPortDisplayText;
            _deltaYText = EmptyPortDisplayText;
            _distanceText = EmptyPortDisplayText;
            _angleRadText = EmptyPortDisplayText;
            _angleDegText = EmptyPortDisplayText;
        }

        private void ResolveCandidateLists()
        {
            const int computeInputPhase = (int)BindingPhase.ComputeInput;
            _imageCandidates = ResolveCandidates("mImages", computeInputPhase);
            _pointX1Candidates = ResolveCandidates("mPointX1", computeInputPhase);
            _pointY1Candidates = ResolveCandidates("mPointY1", computeInputPhase);
            _pointX2Candidates = ResolveCandidates("mPointX2", computeInputPhase);
            _pointY2Candidates = ResolveCandidates("mPointY2", computeInputPhase);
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
                Trace.TraceWarning("解析点点构建选源候选失败（端口 {0}）：{1}", portKey, ex.Message);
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

            parameters["mImages"] = _imageLink ?? string.Empty;
            WritePointSlot(parameters, "mPointX1", _pointX1Mode, _pointX1Literal, _pointX1Link);
            WritePointSlot(parameters, "mPointY1", _pointY1Mode, _pointY1Literal, _pointY1Link);
            WritePointSlot(parameters, "mPointX2", _pointX2Mode, _pointX2Literal, _pointX2Link);
            WritePointSlot(parameters, "mPointY2", _pointY2Mode, _pointY2Literal, _pointY2Link);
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

        private static void WritePointSlot(JObject parameters, string key, ParameterValueMode mode, string literal, string link)
        {
            if (parameters == null)
            {
                return;
            }

            if (mode == ParameterValueMode.Link)
            {
                string expression = (link ?? string.Empty).Trim();
                string value = IsUnconfiguredLink(expression) ? string.Empty : expression;
                SetStringIfChanged(parameters, key, value);
                return;
            }

            string text = (literal ?? string.Empty).Trim();
            double parsed;
            if (TryParseFinite(text, out parsed))
            {
                SetStringIfChanged(parameters, key, text);
            }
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

        private void ValidatePointSlot(
            List<OperatorEditorValidationIssue> issues,
            string fieldKey,
            string label,
            ParameterValueMode mode,
            string literal,
            string link)
        {
            if (mode == ParameterValueMode.Link)
            {
                if (IsUnconfiguredLink(link))
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        fieldKey,
                        BasicTabKey,
                        "BUILDPP_POINT_LINK_MISSING",
                        label + "（" + fieldKey + "）已切换为引用链接，请选择上游数值链接或切回直接值。"));
                }

                return;
            }

            double parsed;
            if (!TryParseFinite(literal, out parsed))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey,
                    BasicTabKey,
                    "BUILDPP_POINT_INVALID",
                    label + "（" + fieldKey + "）直接值必须为有限数值（单位 px）。"));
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
            OnPropertyChanged(nameof(PointX1ErrorMessage));
            OnPropertyChanged(nameof(PointX1HasError));
            OnPropertyChanged(nameof(PointY1ErrorMessage));
            OnPropertyChanged(nameof(PointY1HasError));
            OnPropertyChanged(nameof(PointX2ErrorMessage));
            OnPropertyChanged(nameof(PointX2HasError));
            OnPropertyChanged(nameof(PointY2ErrorMessage));
            OnPropertyChanged(nameof(PointY2HasError));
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
                throw new ObjectDisposedException(nameof(BuildPpOperatorEditorViewModel));
            }
        }
    }
}
