using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.Wpf.Editors.PositionCorrection
{
    /// <summary>
    /// 位置修正算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// 1. 严格读写 plan §2.3 真实主键，节点 Parameters 内未展示的历史保留键原位保留不删除；
    /// 2. 单位精确明示：<c>mReference.Phi</c> 恒为 rad；<c>mPositionPhi</c> 单位随 <c>mAngleInDegrees</c> 动态明示 deg/rad；
    ///    <c>mMaxOffsetPhi</c> 与输出 <c>OffsetPhi</c> 恒为 deg；
    /// 3. 「从当前上游位姿创建基准」一键命令通过工厂注入委托读取上游位姿并填充 <c>mReference</c>（X/Y/Phi/Status=true）；
    /// 4. 校验拦截：<c>mReference</c> 缺失或包含非有限数时明确报错，<see cref="TryFocusField"/> 聚焦首个出错字段；
    /// 5. 页签视图延迟到 <see cref="Tabs"/> 首次访问时创建，纯逻辑测试无需启动 WPF 界面线程。
    /// </summary>
    public sealed class PositionCorrectionOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>基本参数页签键。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>偏移限幅页签键。</summary>
        public const string LimitsTabKey = "limits";

        /// <summary>旧工程未配置链接时的占位文本。</summary>
        public const string UnconfiguredLinkSentinel = "数据链接";

        /// <summary>角度输入为度时的单位文本。</summary>
        public const string DegreesUnitText = "deg";

        /// <summary>角度输入为弧度时的单位文本。</summary>
        public const string RadiansUnitText = "rad";

        private const string EmptyPortDisplayText = "—";

        private readonly OperatorEditorContext _context;
        private readonly Func<CancellationToken, Task<ImagePosePx?>> _captureUpstreamPoseAsync;
        private readonly IReadOnlyCollection<DataLinkValueKind> _imageKinds;
        private readonly IReadOnlyCollection<DataLinkValueKind> _poseKinds;
        private readonly IReadOnlyCollection<DataLinkValueKind> _numberKinds;
        private readonly RelayCommand _createReferenceCommand;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<PositionCorrectionOperatorEditorView> _views = new List<PositionCorrectionOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private List<DataLinkCandidate> _imageCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _coordCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _positionXCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _positionYCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _positionPhiCandidates = new List<DataLinkCandidate>();

        private string _imageLink = string.Empty;
        private string _coordLink = string.Empty;
        private bool _useCoord = true;
        private bool _angleInDegrees = true;
        private bool _correctImage = true;

        private ParameterValueMode _positionXMode = ParameterValueMode.Literal;
        private string _positionXLiteral = string.Empty;
        private string _positionXLink = string.Empty;
        private ParameterValueMode _positionYMode = ParameterValueMode.Literal;
        private string _positionYLiteral = string.Empty;
        private string _positionYLink = string.Empty;
        private ParameterValueMode _positionPhiMode = ParameterValueMode.Literal;
        private string _positionPhiLiteral = string.Empty;
        private string _positionPhiLink = string.Empty;

        private string _referenceXText = string.Empty;
        private string _referenceYText = string.Empty;
        private string _referencePhiRadText = string.Empty;
        private bool _referenceStatus;
        private bool _isCapturingReference;
        private string _captureStatusText = string.Empty;

        private string _maxOffsetXText = "0";
        private string _maxOffsetYText = "0";
        private string _maxOffsetPhiText = "0";

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _offsetXText = EmptyPortDisplayText;
        private string _offsetYText = EmptyPortDisplayText;
        private string _offsetPhiText = EmptyPortDisplayText;

        private bool _suppressNotifications;
        private int _disposedFlag;
        private CancellationTokenSource _captureCts;

        /// <summary>初始化位置修正编辑器视图模型并从草稿节点加载当前参数。</summary>
        /// <param name="context">编辑器初始化上下文（只操作其深拷贝草稿节点）。</param>
        /// <param name="captureUpstreamPoseAsync">可选的上游位姿捕获委托。</param>
        public PositionCorrectionOperatorEditorViewModel(
            OperatorEditorContext context,
            Func<CancellationToken, Task<ImagePosePx?>> captureUpstreamPoseAsync = null)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _captureUpstreamPoseAsync = captureUpstreamPoseAsync;
            _draft = context.DraftNode;
            _imageKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Image });
            _poseKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Pose });
            _numberKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Number });
            _createReferenceCommand = new RelayCommand(ExecuteCreateReferenceCommand, CanCreateReference);
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.PositionCorrection; }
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

        /// <summary>位姿来源链接（mCoordName）。</summary>
        public string CoordLink
        {
            get { return _coordLink; }
            set
            {
                if (SetField(ref _coordLink, NormalizeLinkForEdit(value), nameof(CoordLink)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>是否使用上游位姿链接（mUseCoord）。</summary>
        public bool UseCoord
        {
            get { return _useCoord; }
            set
            {
                if (SetField(ref _useCoord, value, nameof(UseCoord)))
                {
                    OnPropertyChanged(nameof(IsCoordSourceVisible));
                    OnPropertyChanged(nameof(IsPositionSourceVisible));
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>位姿链接来源区是否可见。</summary>
        public bool IsCoordSourceVisible
        {
            get { return _useCoord; }
        }

        /// <summary>独立位置输入区是否可见。</summary>
        public bool IsPositionSourceVisible
        {
            get { return !_useCoord; }
        }

        /// <summary>独立角度输入是否按度解释（mAngleInDegrees）。</summary>
        public bool AngleInDegrees
        {
            get { return _angleInDegrees; }
            set
            {
                if (SetField(ref _angleInDegrees, value, nameof(AngleInDegrees)))
                {
                    OnPropertyChanged(nameof(PositionPhiUnit));
                    OnPropertyChanged(nameof(PositionPhiUnitHint));
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>独立角度输入 mPositionPhi 当前单位（deg 或 rad），随 mAngleInDegrees 动态切换。</summary>
        public string PositionPhiUnit
        {
            get { return _angleInDegrees ? DegreesUnitText : RadiansUnitText; }
        }

        /// <summary>单位说明提示文本（基准 Phi 恒 rad，限幅与输出 OffsetPhi 恒 deg）。</summary>
        public string PositionPhiUnitHint
        {
            get
            {
                return "独立角度输入 mPositionPhi 当前单位：" + PositionPhiUnit
                    + "（随 mAngleInDegrees 开关切换）；基准参考位姿 Phi 恒为 rad；限幅 mMaxOffsetPhi 与输出 OffsetPhi 恒为 deg。";
            }
        }

        /// <summary>是否输出修正后的等尺寸图像（mCorrectImage）。</summary>
        public bool CorrectImage
        {
            get { return _correctImage; }
            set
            {
                if (SetField(ref _correctImage, value, nameof(CorrectImage)))
                {
                    OnPropertyChanged(nameof(IsImageLinkRequired));
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>输入图像链接是否必填（输出修正图像时必填）。</summary>
        public bool IsImageLinkRequired
        {
            get { return _correctImage; }
        }

        /// <summary>独立 X 坐标输入模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode PositionXMode
        {
            get { return _positionXMode; }
            set
            {
                if (SetField(ref _positionXMode, value, nameof(PositionXMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>独立 X 坐标直接值文本。</summary>
        public string PositionXLiteralText
        {
            get { return _positionXLiteral; }
            set
            {
                if (SetField(ref _positionXLiteral, value ?? string.Empty, nameof(PositionXLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>独立 X 坐标引用链接表达式。</summary>
        public string PositionXLinkExpression
        {
            get { return _positionXLink; }
            set
            {
                if (SetField(ref _positionXLink, value ?? string.Empty, nameof(PositionXLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>独立 Y 坐标输入模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode PositionYMode
        {
            get { return _positionYMode; }
            set
            {
                if (SetField(ref _positionYMode, value, nameof(PositionYMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>独立 Y 坐标直接值文本。</summary>
        public string PositionYLiteralText
        {
            get { return _positionYLiteral; }
            set
            {
                if (SetField(ref _positionYLiteral, value ?? string.Empty, nameof(PositionYLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>独立 Y 坐标引用链接表达式。</summary>
        public string PositionYLinkExpression
        {
            get { return _positionYLink; }
            set
            {
                if (SetField(ref _positionYLink, value ?? string.Empty, nameof(PositionYLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>独立 Phi 角度输入模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode PositionPhiMode
        {
            get { return _positionPhiMode; }
            set
            {
                if (SetField(ref _positionPhiMode, value, nameof(PositionPhiMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>独立 Phi 角度直接值文本（单位随 <see cref="AngleInDegrees"/> 解释）。</summary>
        public string PositionPhiLiteralText
        {
            get { return _positionPhiLiteral; }
            set
            {
                if (SetField(ref _positionPhiLiteral, value ?? string.Empty, nameof(PositionPhiLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>独立 Phi 角度引用链接表达式。</summary>
        public string PositionPhiLinkExpression
        {
            get { return _positionPhiLink; }
            set
            {
                if (SetField(ref _positionPhiLink, value ?? string.Empty, nameof(PositionPhiLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>基准参考位姿 X（单位 px，对应 mReference.X）。</summary>
        public string ReferenceXText
        {
            get { return _referenceXText; }
            set
            {
                if (SetField(ref _referenceXText, value ?? string.Empty, nameof(ReferenceXText)))
                {
                    RaiseReferenceDerivedProperties();
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>基准参考位姿 Y（单位 px，对应 mReference.Y）。</summary>
        public string ReferenceYText
        {
            get { return _referenceYText; }
            set
            {
                if (SetField(ref _referenceYText, value ?? string.Empty, nameof(ReferenceYText)))
                {
                    RaiseReferenceDerivedProperties();
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>基准参考位姿 Phi（单位恒为 rad，对应 mReference.Phi）。</summary>
        public string ReferencePhiRadText
        {
            get { return _referencePhiRadText; }
            set
            {
                if (SetField(ref _referencePhiRadText, value ?? string.Empty, nameof(ReferencePhiRadText)))
                {
                    RaiseReferenceDerivedProperties();
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>基准参考位姿是否已就绪（Status 为 true 或已填写坐标）。</summary>
        public bool HasReference
        {
            get
            {
                return _referenceStatus
                    || !string.IsNullOrWhiteSpace(_referenceXText)
                    || !string.IsNullOrWhiteSpace(_referenceYText)
                    || !string.IsNullOrWhiteSpace(_referencePhiRadText);
            }
        }

        /// <summary>基准参考位姿状态说明文本。</summary>
        public string ReferenceStatusText
        {
            get
            {
                if (!HasReference)
                {
                    return "尚未创建基准";
                }

                return _referenceStatus ? "基准已就绪（Status=true）" : "基准已填写（Status=false）";
            }
        }

        /// <summary>是否正在读取上游位姿。</summary>
        public bool IsCapturingReference
        {
            get { return _isCapturingReference; }
        }

        /// <summary>一键创建基准的状态/错误提示文本。</summary>
        public string CaptureStatusText
        {
            get { return _captureStatusText; }
            private set
            {
                if (SetField(ref _captureStatusText, value ?? string.Empty, nameof(CaptureStatusText)))
                {
                    OnPropertyChanged(nameof(HasCaptureStatus));
                }
            }
        }

        /// <summary>是否存在创建基准提示文本。</summary>
        public bool HasCaptureStatus
        {
            get { return !string.IsNullOrWhiteSpace(_captureStatusText); }
        }

        /// <summary>一键「从当前上游位姿创建基准」命令。</summary>
        public ICommand CreateReferenceFromUpstreamCommand
        {
            get { return _createReferenceCommand; }
        }

        /// <summary>最大 X 偏移限幅文本（单位 px，0 表示不限）。</summary>
        public string MaxOffsetXText
        {
            get { return _maxOffsetXText; }
            set
            {
                if (SetField(ref _maxOffsetXText, value ?? string.Empty, nameof(MaxOffsetXText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>最大 Y 偏移限幅文本（单位 px，0 表示不限）。</summary>
        public string MaxOffsetYText
        {
            get { return _maxOffsetYText; }
            set
            {
                if (SetField(ref _maxOffsetYText, value ?? string.Empty, nameof(MaxOffsetYText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>最大角度偏移限幅文本（单位恒为 deg，0 表示不限）。</summary>
        public string MaxOffsetPhiText
        {
            get { return _maxOffsetPhiText; }
            set
            {
                if (SetField(ref _maxOffsetPhiText, value ?? string.Empty, nameof(MaxOffsetPhiText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>最近一次试算的偏移输出摘要：OffsetX（px）。</summary>
        public string OffsetXText
        {
            get { return _offsetXText; }
            private set { SetField(ref _offsetXText, value ?? EmptyPortDisplayText, nameof(OffsetXText)); }
        }

        /// <summary>最近一次试算的偏移输出摘要：OffsetY（px）。</summary>
        public string OffsetYText
        {
            get { return _offsetYText; }
            private set { SetField(ref _offsetYText, value ?? EmptyPortDisplayText, nameof(OffsetYText)); }
        }

        /// <summary>最近一次试算的偏移输出摘要：OffsetPhi（deg）。</summary>
        public string OffsetPhiText
        {
            get { return _offsetPhiText; }
            private set { SetField(ref _offsetPhiText, value ?? EmptyPortDisplayText, nameof(OffsetPhiText)); }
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

        /// <summary>位姿链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> CoordCandidates
        {
            get { return _coordCandidates; }
        }

        /// <summary>独立 X 坐标候选项（ComputeInput 阶段，数值型）。</summary>
        public IReadOnlyList<DataLinkCandidate> PositionXCandidates
        {
            get { return _positionXCandidates; }
        }

        /// <summary>独立 Y 坐标候选项（ComputeInput 阶段，数值型）。</summary>
        public IReadOnlyList<DataLinkCandidate> PositionYCandidates
        {
            get { return _positionYCandidates; }
        }

        /// <summary>独立 Phi 角度候选项（ComputeInput 阶段，数值型）。</summary>
        public IReadOnlyList<DataLinkCandidate> PositionPhiCandidates
        {
            get { return _positionPhiCandidates; }
        }

        /// <summary>图像链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedImageKinds
        {
            get { return _imageKinds; }
        }

        /// <summary>位姿链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedPoseKinds
        {
            get { return _poseKinds; }
        }

        /// <summary>数值链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedNumberKinds
        {
            get { return _numberKinds; }
        }

        /// <summary>基准参考位姿校验错误文案（无错误为空串）。</summary>
        public string ReferenceErrorMessage
        {
            get { return GetFieldError("mReference"); }
        }

        /// <summary>基准参考位姿是否存在校验错误。</summary>
        public bool ReferenceHasError
        {
            get { return ReferenceErrorMessage.Length > 0; }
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

        /// <summary>位姿链接校验错误文案。</summary>
        public string CoordErrorMessage
        {
            get { return GetFieldError("mCoordName"); }
        }

        /// <summary>位姿链接是否存在校验错误。</summary>
        public bool CoordHasError
        {
            get { return CoordErrorMessage.Length > 0; }
        }

        /// <summary>独立 X 坐标校验错误文案。</summary>
        public string PositionXErrorMessage
        {
            get { return GetFieldError("mPositionX"); }
        }

        /// <summary>独立 X 坐标是否存在校验错误。</summary>
        public bool PositionXHasError
        {
            get { return PositionXErrorMessage.Length > 0; }
        }

        /// <summary>独立 Y 坐标校验错误文案。</summary>
        public string PositionYErrorMessage
        {
            get { return GetFieldError("mPositionY"); }
        }

        /// <summary>独立 Y 坐标是否存在校验错误。</summary>
        public bool PositionYHasError
        {
            get { return PositionYErrorMessage.Length > 0; }
        }

        /// <summary>独立 Phi 角度校验错误文案。</summary>
        public string PositionPhiErrorMessage
        {
            get { return GetFieldError("mPositionPhi"); }
        }

        /// <summary>独立 Phi 角度是否存在校验错误。</summary>
        public bool PositionPhiHasError
        {
            get { return PositionPhiErrorMessage.Length > 0; }
        }

        /// <summary>最大 X 偏移限幅校验错误文案。</summary>
        public string MaxOffsetXErrorMessage
        {
            get { return GetFieldError("mMaxOffsetX"); }
        }

        /// <summary>最大 X 偏移限幅是否存在校验错误。</summary>
        public bool MaxOffsetXHasError
        {
            get { return MaxOffsetXErrorMessage.Length > 0; }
        }

        /// <summary>最大 Y 偏移限幅校验错误文案。</summary>
        public string MaxOffsetYErrorMessage
        {
            get { return GetFieldError("mMaxOffsetY"); }
        }

        /// <summary>最大 Y 偏移限幅是否存在校验错误。</summary>
        public bool MaxOffsetYHasError
        {
            get { return MaxOffsetYErrorMessage.Length > 0; }
        }

        /// <summary>最大角度偏移限幅校验错误文案。</summary>
        public string MaxOffsetPhiErrorMessage
        {
            get { return GetFieldError("mMaxOffsetPhi"); }
        }

        /// <summary>最大角度偏移限幅是否存在校验错误。</summary>
        public bool MaxOffsetPhiHasError
        {
            get { return MaxOffsetPhiErrorMessage.Length > 0; }
        }

        /// <summary>
        /// 一键「从当前上游位姿创建基准」：成功时填充 mReference（X/Y/Phi/Status=true）并标脏草稿；
        /// 未注入回调、无可用上游位姿、上游位姿非有限或读取异常时显式提示且绝不污染原基准。
        /// </summary>
        public async Task<bool> CreateReferenceFromUpstreamAsync()
        {
            ThrowIfDisposed();
            if (_context.IsReadOnly)
            {
                CaptureStatusText = "当前处于只读模式，无法创建基准参考位姿；原基准保持不变。";
                return false;
            }

            if (_captureUpstreamPoseAsync == null)
            {
                CaptureStatusText = "未接入上游位姿捕获回调，无法创建基准；原基准参考位姿保持不变。";
                return false;
            }

            CancellationTokenSource previousCts = Interlocked.Exchange(ref _captureCts, null);
            CancelAndDisposeCts(previousCts);

            var currentCts = new CancellationTokenSource();
            _captureCts = currentCts;
            CancellationToken ct = currentCts.Token;

            _isCapturingReference = true;
            _createReferenceCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(IsCapturingReference));
            CaptureStatusText = "正在读取当前上游位姿…";
            try
            {
                ImagePosePx? captured = await _captureUpstreamPoseAsync(ct);
                if (IsDisposed || ct.IsCancellationRequested || !ReferenceEquals(_captureCts, currentCts))
                {
                    return false;
                }

                if (!captured.HasValue)
                {
                    CaptureStatusText = "当前没有可用的上游位姿，未修改基准参考位姿。";
                    return false;
                }

                ImagePosePx pose = captured.Value;
                if (!IsFinite(pose.RowPx) || !IsFinite(pose.ColumnPx) || !IsFinite(pose.AngleRad))
                {
                    CaptureStatusText = "上游位姿包含非有限数值，未修改基准参考位姿。";
                    return false;
                }

                _suppressNotifications = true;
                try
                {
                    _referenceXText = FormatDouble(pose.ColumnPx);
                    _referenceYText = FormatDouble(pose.RowPx);
                    _referencePhiRadText = FormatDouble(pose.AngleRad);
                    _referenceStatus = true;
                }
                finally
                {
                    _suppressNotifications = false;
                }

                OnPropertyChanged(nameof(ReferenceXText));
                OnPropertyChanged(nameof(ReferenceYText));
                OnPropertyChanged(nameof(ReferencePhiRadText));
                RaiseReferenceDerivedProperties();
                WriteReferenceToDraft();
                _context.NotifyDraftMutated();
                CaptureStatusText = "已从当前上游位姿创建基准参考位姿（X=" + _referenceXText + " px，Y=" + _referenceYText
                    + " px，Phi=" + _referencePhiRadText + " rad）。";
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                if (IsDisposed || ct.IsCancellationRequested || !ReferenceEquals(_captureCts, currentCts))
                {
                    return false;
                }

                Trace.TraceWarning("位置修正编辑器读取上游位姿失败：{0}", ex.Message);
                CaptureStatusText = "读取上游位姿失败：" + ex.Message + "；原基准参考位姿保持不变。";
                return false;
            }
            finally
            {
                if (ReferenceEquals(_captureCts, currentCts))
                {
                    _captureCts = null;
                    _isCapturingReference = false;
                }

                CancelAndDisposeCts(currentCts);
                if (!IsDisposed)
                {
                    _createReferenceCommand.RaiseCanExecuteChanged();
                    OnPropertyChanged(nameof(IsCapturingReference));
                }
            }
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

            ValidateReference(issues);
            ValidateLinks(issues);
            ValidatePositionInputs(issues);
            ValidateMaxOffsets(issues);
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
            OffsetXText = FormatPortValue(trialSnapshot.NodePortValues, "OffsetX");
            OffsetYText = FormatPortValue(trialSnapshot.NodePortValues, "OffsetY");
            OffsetPhiText = FormatPortValue(trialSnapshot.NodePortValues, "OffsetPhi");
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
                PositionCorrectionOperatorEditorView view = _views[i];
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

        /// <summary>释放编辑器：取消在途基准捕获、清空视图与错误缓存并抑制后续回调；重复调用幂等安全。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
            {
                return;
            }

            CancellationTokenSource pendingCts = Interlocked.Exchange(ref _captureCts, null);
            CancelAndDisposeCts(pendingCts);
            _isCapturingReference = false;
            _views.Clear();
            _tabs = null;
            _fieldErrors.Clear();
            _createReferenceCommand.RaiseCanExecuteChanged();
        }

        private static void CancelAndDisposeCts(CancellationTokenSource cts)
        {
            if (cts == null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                Trace.TraceWarning("取消位置修正上游位姿捕获令牌时令牌已释放：{0}", ex.Message);
            }

            try
            {
                cts.Dispose();
            }
            catch (ObjectDisposedException ex)
            {
                Trace.TraceWarning("释放位置修正上游位姿捕获令牌时令牌已释放：{0}", ex.Message);
            }
        }

        private void ExecuteCreateReferenceCommand()
        {
            _ = CreateReferenceFromUpstreamAsync();
        }

        private bool CanCreateReference()
        {
            return !IsDisposed && !_context.IsReadOnly && !_isCapturingReference;
        }

        private IReadOnlyList<OperatorEditorTabDescriptor> BuildTabs()
        {
            var basicView = new PositionCorrectionOperatorEditorView
            {
                DataContext = this,
                TabKey = BasicTabKey
            };
            var limitsView = new PositionCorrectionOperatorEditorView
            {
                DataContext = this,
                TabKey = LimitsTabKey
            };
            _views.Clear();
            _views.Add(basicView);
            _views.Add(limitsView);
            return new ReadOnlyCollection<OperatorEditorTabDescriptor>(new List<OperatorEditorTabDescriptor>
            {
                new OperatorEditorTabDescriptor(BasicTabKey, "基本参数", basicView),
                new OperatorEditorTabDescriptor(LimitsTabKey, "偏移限幅", limitsView)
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
                _coordLink = NormalizeLinkForEdit(ReadString(parameters, "mCoordName", UnconfiguredLinkSentinel));
                _useCoord = ReadBool(parameters, "mUseCoord", true);
                _angleInDegrees = ReadBool(parameters, "mAngleInDegrees", true);
                _correctImage = ReadBool(parameters, "mCorrectImage", true);
                LoadPositionSlot(parameters, "mPositionX", out _positionXMode, out _positionXLiteral, out _positionXLink);
                LoadPositionSlot(parameters, "mPositionY", out _positionYMode, out _positionYLiteral, out _positionYLink);
                LoadPositionSlot(parameters, "mPositionPhi", out _positionPhiMode, out _positionPhiLiteral, out _positionPhiLink);
                LoadReference(parameters);
                _maxOffsetXText = ReadNumericText(parameters, "mMaxOffsetX", "0");
                _maxOffsetYText = ReadNumericText(parameters, "mMaxOffsetY", "0");
                _maxOffsetPhiText = ReadNumericText(parameters, "mMaxOffsetPhi", "0");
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

        private void LoadPositionSlot(JObject parameters, string key, out ParameterValueMode mode, out string literal, out string link)
        {
            string raw = ReadString(parameters, key, "0");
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

        private void LoadReference(JObject parameters)
        {
            JObject reference = parameters == null ? null : parameters["mReference"] as JObject;
            if (reference == null)
            {
                _referenceXText = string.Empty;
                _referenceYText = string.Empty;
                _referencePhiRadText = string.Empty;
                _referenceStatus = false;
                return;
            }

            _referenceXText = ReadNumericText(reference, "X", string.Empty);
            _referenceYText = ReadNumericText(reference, "Y", string.Empty);
            _referencePhiRadText = ReadNumericText(reference, "Phi", string.Empty);
            _referenceStatus = ReadBool(reference, "Status", false);
        }

        private void ResetTrialSummary()
        {
            LastTrialGenerationId = 0;
            LastTrialNodeState = StudioNodeRunState.NotRun;
            _trialStatusText = "尚未试算";
            _trialElapsedText = string.Empty;
            _offsetXText = EmptyPortDisplayText;
            _offsetYText = EmptyPortDisplayText;
            _offsetPhiText = EmptyPortDisplayText;
        }

        private void ResolveCandidateLists()
        {
            _imageCandidates = ResolveCandidates("mImages", (int)BindingPhase.ComputeInput);
            _coordCandidates = ResolveCandidates("mCoordName", (int)BindingPhase.ComputeInput);
            _positionXCandidates = ResolveCandidates("mPositionX", (int)BindingPhase.ComputeInput);
            _positionYCandidates = ResolveCandidates("mPositionY", (int)BindingPhase.ComputeInput);
            _positionPhiCandidates = ResolveCandidates("mPositionPhi", (int)BindingPhase.ComputeInput);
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
                Trace.TraceWarning("解析位置修正选源候选失败（端口 {0}）：{1}", portKey, ex.Message);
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

            parameters["mImages"] = _imageLink ?? string.Empty;
            parameters["mUseCoord"] = _useCoord;
            parameters["mCoordName"] = string.IsNullOrEmpty(_coordLink) ? UnconfiguredLinkSentinel : _coordLink;
            parameters["mAngleInDegrees"] = _angleInDegrees;
            parameters["mCorrectImage"] = _correctImage;
            WritePositionSlot(parameters, "mPositionX", _positionXMode, _positionXLiteral, _positionXLink);
            WritePositionSlot(parameters, "mPositionY", _positionYMode, _positionYLiteral, _positionYLink);
            WritePositionSlot(parameters, "mPositionPhi", _positionPhiMode, _positionPhiLiteral, _positionPhiLink);
            WriteReferenceToDraft();
            WriteNonNegativeDouble(parameters, "mMaxOffsetX", _maxOffsetXText);
            WriteNonNegativeDouble(parameters, "mMaxOffsetY", _maxOffsetYText);
            WriteNonNegativeDouble(parameters, "mMaxOffsetPhi", _maxOffsetPhiText);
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

            parameters["mImages"] = _imageLink ?? string.Empty;
            parameters["mUseCoord"] = _useCoord;
            parameters["mCoordName"] = string.IsNullOrEmpty(_coordLink) ? UnconfiguredLinkSentinel : _coordLink;
            parameters["mAngleInDegrees"] = _angleInDegrees;
            parameters["mCorrectImage"] = _correctImage;
            WritePositionSlot(parameters, "mPositionX", _positionXMode, _positionXLiteral, _positionXLink);
            WritePositionSlot(parameters, "mPositionY", _positionYMode, _positionYLiteral, _positionYLink);
            WritePositionSlot(parameters, "mPositionPhi", _positionPhiMode, _positionPhiLiteral, _positionPhiLink);
            WriteNonNegativeDouble(parameters, "mMaxOffsetX", _maxOffsetXText);
            WriteNonNegativeDouble(parameters, "mMaxOffsetY", _maxOffsetYText);
            WriteNonNegativeDouble(parameters, "mMaxOffsetPhi", _maxOffsetPhiText);
            WriteReferenceToDraft();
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

        private static void WritePositionSlot(JObject parameters, string key, ParameterValueMode mode, string literal, string link)
        {
            if (parameters == null)
            {
                return;
            }

            if (mode == ParameterValueMode.Link)
            {
                string expression = (link ?? string.Empty).Trim();
                if (!IsUnconfiguredLink(expression))
                {
                    parameters[key] = expression;
                }

                return;
            }

            string text = (literal ?? string.Empty).Trim();
            double parsed;
            if (TryParseFinite(text, out parsed))
            {
                parameters[key] = text;
            }
        }

        private void WriteReferenceToDraft()
        {
            if (_context.IsReadOnly || _draft == null)
            {
                return;
            }

            double x;
            double y;
            double phi;
            if (!TryParseFinite(_referenceXText, out x) || !TryParseFinite(_referenceYText, out y) || !TryParseFinite(_referencePhiRadText, out phi))
            {
                // 非有限或尚未填写完整时不覆盖草稿中的基准对象，避免把非法文本写入节点参数。
                return;
            }

            JObject parameters = EnsureDraftParameters();
            if (parameters == null)
            {
                return;
            }

            JObject reference = parameters["mReference"] as JObject;
            if (reference == null)
            {
                reference = new JObject();
                parameters["mReference"] = reference;
            }

            reference["X"] = x;
            reference["Y"] = y;
            reference["Phi"] = phi;
            reference["Status"] = _referenceStatus;
        }

        private static void WriteNonNegativeDouble(JObject parameters, string key, string text)
        {
            if (parameters == null)
            {
                return;
            }

            double parsed;
            if (TryParseFinite(text, out parsed) && parsed >= 0.0)
            {
                parameters[key] = parsed;
            }
        }

        private void ValidateReference(List<OperatorEditorValidationIssue> issues)
        {
            if (string.IsNullOrWhiteSpace(_referenceXText)
                && string.IsNullOrWhiteSpace(_referenceYText)
                && string.IsNullOrWhiteSpace(_referencePhiRadText))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mReference",
                    BasicTabKey,
                    "POSCORR_REFERENCE_MISSING",
                    "尚未创建基准参考位姿；请点击「从当前上游位姿创建基准」或手动填写 X / Y / Phi（Phi 单位 rad）。"));
                return;
            }

            double x;
            double y;
            double phi;
            if (!TryParseFinite(_referenceXText, out x)
                || !TryParseFinite(_referenceYText, out y)
                || !TryParseFinite(_referencePhiRadText, out phi))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mReference",
                    BasicTabKey,
                    "POSCORR_REFERENCE_INVALID",
                    "基准参考位姿的 X / Y / Phi 必须为有限数值，且 Phi 单位恒为 rad（弧度）。"));
            }
        }

        private void ValidateLinks(List<OperatorEditorValidationIssue> issues)
        {
            if (_correctImage && IsUnconfiguredLink(_imageLink))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mImages",
                    BasicTabKey,
                    "POSCORR_IMAGE_REQUIRED",
                    "启用「输出修正图像」时必须配置输入图像链接（mImages）。"));
            }

            if (_useCoord && IsUnconfiguredLink(_coordLink))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mCoordName",
                    BasicTabKey,
                    "POSCORR_COORD_REQUIRED",
                    "使用上游位姿链接时必须配置位姿来源（mCoordName）。"));
            }
        }

        private void ValidatePositionInputs(List<OperatorEditorValidationIssue> issues)
        {
            if (_useCoord)
            {
                return;
            }

            ValidatePositionSlot(issues, "mPositionX", "mPositionX", "X 坐标", "px", _positionXMode, _positionXLiteral, _positionXLink);
            ValidatePositionSlot(issues, "mPositionY", "mPositionY", "Y 坐标", "px", _positionYMode, _positionYLiteral, _positionYLink);
            ValidatePositionSlot(issues, "mPositionPhi", "mPositionPhi", "Phi 角度", PositionPhiUnit, _positionPhiMode, _positionPhiLiteral, _positionPhiLink);
        }

        private void ValidatePositionSlot(
            List<OperatorEditorValidationIssue> issues,
            string fieldKey,
            string keyName,
            string label,
            string unit,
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
                        "POSCORR_POSITION_LINK_MISSING",
                        label + "（" + keyName + "）已切换为引用链接，请选择上游数值链接或切回直接值。"));
                }

                return;
            }

            double parsed;
            if (!TryParseFinite(literal, out parsed))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey,
                    BasicTabKey,
                    "POSCORR_POSITION_INVALID",
                    label + "（" + keyName + "）直接值必须为有限数值（单位 " + unit + "）。"));
            }
        }

        private void ValidateMaxOffsets(List<OperatorEditorValidationIssue> issues)
        {
            ValidateMaxOffset(issues, "mMaxOffsetX", "最大 X 偏移", "px", _maxOffsetXText);
            ValidateMaxOffset(issues, "mMaxOffsetY", "最大 Y 偏移", "px", _maxOffsetYText);
            ValidateMaxOffset(issues, "mMaxOffsetPhi", "最大角度偏移", "deg", _maxOffsetPhiText);
        }

        private static void ValidateMaxOffset(
            List<OperatorEditorValidationIssue> issues,
            string fieldKey,
            string label,
            string unit,
            string text)
        {
            double parsed;
            if (!TryParseFinite(text, out parsed) || parsed < 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey,
                    LimitsTabKey,
                    "POSCORR_MAX_OFFSET_INVALID",
                    label + "（" + fieldKey + "）必须为不小于 0 的有限数值（单位 " + unit + "；0 表示不限）。"));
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

            OnPropertyChanged(nameof(ReferenceErrorMessage));
            OnPropertyChanged(nameof(ReferenceHasError));
            OnPropertyChanged(nameof(ImageErrorMessage));
            OnPropertyChanged(nameof(ImageHasError));
            OnPropertyChanged(nameof(CoordErrorMessage));
            OnPropertyChanged(nameof(CoordHasError));
            OnPropertyChanged(nameof(PositionXErrorMessage));
            OnPropertyChanged(nameof(PositionXHasError));
            OnPropertyChanged(nameof(PositionYErrorMessage));
            OnPropertyChanged(nameof(PositionYHasError));
            OnPropertyChanged(nameof(PositionPhiErrorMessage));
            OnPropertyChanged(nameof(PositionPhiHasError));
            OnPropertyChanged(nameof(MaxOffsetXErrorMessage));
            OnPropertyChanged(nameof(MaxOffsetXHasError));
            OnPropertyChanged(nameof(MaxOffsetYErrorMessage));
            OnPropertyChanged(nameof(MaxOffsetYHasError));
            OnPropertyChanged(nameof(MaxOffsetPhiErrorMessage));
            OnPropertyChanged(nameof(MaxOffsetPhiHasError));
        }

        private void RaiseReferenceDerivedProperties()
        {
            OnPropertyChanged(nameof(HasReference));
            OnPropertyChanged(nameof(ReferenceStatusText));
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

        private static bool ReadBool(JObject obj, string key, bool defaultValue)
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

            if (token.Type == JTokenType.Boolean)
            {
                return (bool)token;
            }

            if (token.Type == JTokenType.String)
            {
                bool parsed;
                if (bool.TryParse(((string)token ?? string.Empty).Trim(), out parsed))
                {
                    return parsed;
                }
            }

            if (token.Type == JTokenType.Integer)
            {
                return (long)token != 0L;
            }

            return defaultValue;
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
                throw new ObjectDisposedException(nameof(PositionCorrectionOperatorEditorViewModel));
            }
        }

        /// <summary>编辑器局部中继命令：CanExecute 实时反映只读与在途状态。</summary>
        private sealed class RelayCommand : ICommand
        {
            private readonly Action _execute;
            private readonly Func<bool> _canExecute;

            public RelayCommand(Action execute, Func<bool> canExecute)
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
