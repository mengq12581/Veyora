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

namespace Veyora.Studio.Wpf.Editors.MeasureCircle
{
    /// <summary>
    /// 测圆（圆卡尺）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// 1. 严格读写 plan §2.4 真实主键（mImages / mCoordName / m_IsCorrect / mIntCircle / mMeasInfo / mDisplayOverlay），
    ///    节点参数与嵌套对象内未展示的历史保留键原位保留不删除；
    /// 2. 圆卡尺几何不硬编码任何演示半径或圆心数值（缺省值完全来自节点参数模板与用户输入），通过 <see cref="BuildCaliperGeometry"/> /
    ///    <see cref="ApplyCaliperFromCanvas"/> 与画布圆卡尺手柄双向同步，内外径映射 innerR = max(0, Radius - Length1)、
    ///    outerR = Radius + Length1；
    /// 3. 显示配置（<see cref="MeasureCircleDisplayConfig"/>）：6 图层眼睛开关 + OK/NG 颜色/线宽/字号覆写 +
    ///    DisplayOverlay 阶段动态文本锚点（支持自绑定当前节点自身 CenterX / CenterY）；修改显示配置只写草稿并触发
    ///    <c>onDisplayConfigChanged</c> 重绘回调，绝不触发算子重跑或写入运行历史。
    /// </summary>
    public sealed class MeasureCircleOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>基本参数页签键。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>卡尺参数页签键。</summary>
        public const string CaliperTabKey = "caliper";

        /// <summary>结果显示配置页签键。</summary>
        public const string DisplayTabKey = "display";

        /// <summary>旧工程未配置链接时的占位文本（mCoordName 默认值）。</summary>
        public const string UnconfiguredLinkSentinel = "数据链接";

        /// <summary>默认顺时针/逆时针点序 positive。</summary>
        public const string DefaultPointOrder = "positive";

        /// <summary>无效或缺失时的只读占位文本。</summary>
        public const string EmptyDisplayText = "—";

        private readonly OperatorEditorContext _context;
        private readonly Action<MeasureCircleDisplayConfig> _onDisplayConfigChanged;
        private readonly Action<CircleCaliperGeometryDto> _onDraftCaliperChanged;
        private readonly IReadOnlyCollection<DataLinkValueKind> _imageKinds;
        private readonly IReadOnlyCollection<DataLinkValueKind> _poseKinds;
        private readonly IReadOnlyCollection<DataLinkValueKind> _numberKinds;
        private readonly IReadOnlyList<string> _pointOrderOptions;
        private readonly double _defaultEndPhiRad = Math.PI * 2.0;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<MeasureCircleOperatorEditorView> _views = new List<MeasureCircleOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private List<DataLinkCandidate> _imageCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _coordCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _textAnchorXCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _textAnchorYCandidates = new List<DataLinkCandidate>();

        private string _imageLink = string.Empty;
        private string _coordLink = string.Empty;
        private bool _isCorrect;

        private string _centerXText = "0";
        private string _centerYText = "0";
        private string _radiusText = "0";
        private string _startPhiRadText = "0";
        private string _endPhiRadText = "0";
        private string _pointOrder = DefaultPointOrder;
        private bool _circleStatus;
        private string _circleType = string.Empty;
        private string _circleColor = string.Empty;

        private string _length1Text = "0";
        private string _length2Text = "0";
        private string _measDisText = "0";
        private string _pointsOrderText = "0";
        private string _thresholdText = "0";

        private bool _showSearchRoi = true;
        private bool _showCaliper = true;
        private bool _showFeaturePoint = true;
        private bool _showResultContour = true;
        private bool _showReferenceDatum = true;
        private bool _showAnnotation = true;
        private string _okColorHex = MeasureCircleDisplayConfig.DefaultOkColorHex;
        private string _ngColorHex = MeasureCircleDisplayConfig.DefaultNgColorHex;
        private string _lineWidthPxText = string.Empty;
        private string _fontSizePtText = string.Empty;
        private string _textAnchorX = string.Empty;
        private string _textAnchorY = string.Empty;
        private string _textTemplate = MeasureCircleDisplayConfig.DefaultTextTemplate;
        private MeasureCircleDisplayConfig _displayConfig = MeasureCircleDisplayConfig.Default;
        private bool _displayTouched;

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _trialCenterXText = EmptyDisplayText;
        private string _trialCenterYText = EmptyDisplayText;
        private string _trialRadiusText = EmptyDisplayText;
        private string _trialIsNoFitText = EmptyDisplayText;
        private string _trialEdgePointCountText = EmptyDisplayText;

        private bool _suppressNotifications;
        private int _disposedFlag;

        /// <summary>初始化测圆编辑器视图模型并从草稿节点加载当前参数。</summary>
        public MeasureCircleOperatorEditorViewModel(
            OperatorEditorContext context,
            Action<MeasureCircleDisplayConfig> onDisplayConfigChanged = null,
            Action<CircleCaliperGeometryDto> onDraftCaliperChanged = null)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _onDisplayConfigChanged = onDisplayConfigChanged;
            _onDraftCaliperChanged = onDraftCaliperChanged;
            _draft = context.DraftNode;
            _imageKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Image });
            _poseKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Pose });
            _numberKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Number });
            _pointOrderOptions = new ReadOnlyCollection<string>(new[] { "positive", "negative" });
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.MeasureCircle; }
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
                    OnScalarFieldEdited();
                }
            }
        }

        /// <summary>位置修正链接（mCoordName）。</summary>
        public string CoordLink
        {
            get { return _coordLink; }
            set
            {
                if (SetField(ref _coordLink, NormalizeLinkForEdit(value), nameof(CoordLink)))
                {
                    OnScalarFieldEdited();
                }
            }
        }

        /// <summary>是否启用位置修正（m_IsCorrect）。</summary>
        public bool IsCorrect
        {
            get { return _isCorrect; }
            set
            {
                if (SetField(ref _isCorrect, value, nameof(IsCorrect)))
                {
                    OnScalarFieldEdited();
                }
            }
        }

        /// <summary>初始搜索圆圆心 X（mIntCircle.CenterX，单位 px）。</summary>
        public string CenterXText
        {
            get { return _centerXText; }
            set
            {
                if (SetField(ref _centerXText, value ?? string.Empty, nameof(CenterXText)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>初始搜索圆圆心 Y（mIntCircle.CenterY，单位 px）。</summary>
        public string CenterYText
        {
            get { return _centerYText; }
            set
            {
                if (SetField(ref _centerYText, value ?? string.Empty, nameof(CenterYText)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>初始搜索圆半径（mIntCircle.Radius，单位 px，必须大于 0）。</summary>
        public string RadiusText
        {
            get { return _radiusText; }
            set
            {
                if (SetField(ref _radiusText, value ?? string.Empty, nameof(RadiusText)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>起始角（mIntCircle.StartPhi，单位 rad）。</summary>
        public string StartPhiRadText
        {
            get { return _startPhiRadText; }
            set
            {
                if (SetField(ref _startPhiRadText, value ?? string.Empty, nameof(StartPhiRadText)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>终止角（mIntCircle.EndPhi，单位 rad，默认 2π）。</summary>
        public string EndPhiRadText
        {
            get { return _endPhiRadText; }
            set
            {
                if (SetField(ref _endPhiRadText, value ?? string.Empty, nameof(EndPhiRadText)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>点序方向（mIntCircle.PointOrder：positive / negative）。</summary>
        public string PointOrder
        {
            get { return _pointOrder; }
            set
            {
                if (SetField(ref _pointOrder, value ?? string.Empty, nameof(PointOrder)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>初始圆示教有效标志（mIntCircle.Status，仅保留展示，不参与运行判定）。</summary>
        public bool CircleStatus
        {
            get { return _circleStatus; }
            set
            {
                if (SetField(ref _circleStatus, value, nameof(CircleStatus)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>圆区域类型保留键（mIntCircle.Type）。</summary>
        public string CircleType
        {
            get { return _circleType; }
            set
            {
                if (SetField(ref _circleType, value ?? string.Empty, nameof(CircleType)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>圆区域颜色保留键（mIntCircle.Color）。</summary>
        public string CircleColor
        {
            get { return _circleColor; }
            set
            {
                if (SetField(ref _circleColor, value ?? string.Empty, nameof(CircleColor)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>卡尺径向半长（mMeasInfo.Length1，单位 px，必须大于 0）。</summary>
        public string Length1Text
        {
            get { return _length1Text; }
            set
            {
                if (SetField(ref _length1Text, value ?? string.Empty, nameof(Length1Text)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>卡尺切向半宽（mMeasInfo.Length2，单位 px，必须大于 0）。</summary>
        public string Length2Text
        {
            get { return _length2Text; }
            set
            {
                if (SetField(ref _length2Text, value ?? string.Empty, nameof(Length2Text)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>卡尺间距（mMeasInfo.MeasDis，单位 px，不小于 0）。</summary>
        public string MeasDisText
        {
            get { return _measDisText; }
            set
            {
                if (SetField(ref _measDisText, value ?? string.Empty, nameof(MeasDisText)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>极性/平滑索引（mMeasInfo.PointsOrder，不小于 0 的整数）。</summary>
        public string PointsOrderText
        {
            get { return _pointsOrderText; }
            set
            {
                if (SetField(ref _pointsOrderText, value ?? string.Empty, nameof(PointsOrderText)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>边缘阈值（mMeasInfo.Threshold，不小于 0）。</summary>
        public string ThresholdText
        {
            get { return _thresholdText; }
            set
            {
                if (SetField(ref _thresholdText, value ?? string.Empty, nameof(ThresholdText)))
                {
                    OnCaliperFieldEdited();
                }
            }
        }

        /// <summary>内外径映射只读展示：内径 max(0, Radius - Length1)（单位 px）。</summary>
        public string InnerRadiusText
        {
            get
            {
                double radius;
                double length1;
                if (TryParseFinite(_radiusText, out radius) && TryParseFinite(_length1Text, out length1))
                {
                    return FormatDouble(Math.Max(0.0, radius - length1));
                }

                return EmptyDisplayText;
            }
        }

        /// <summary>内外径映射只读展示：外径 Radius + Length1（单位 px）。</summary>
        public string OuterRadiusText
        {
            get
            {
                double radius;
                double length1;
                if (TryParseFinite(_radiusText, out radius) && TryParseFinite(_length1Text, out length1))
                {
                    return FormatDouble(radius + length1);
                }

                return EmptyDisplayText;
            }
        }

        /// <summary>点序可选值列表（positive / negative）。</summary>
        public IReadOnlyList<string> PointOrderOptions
        {
            get { return _pointOrderOptions; }
        }

        /// <summary>搜索圆/区域图层是否显示。</summary>
        public bool ShowSearchRoi
        {
            get { return _showSearchRoi; }
            set
            {
                if (SetField(ref _showSearchRoi, value, nameof(ShowSearchRoi)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>卡尺图层是否显示。</summary>
        public bool ShowCaliper
        {
            get { return _showCaliper; }
            set
            {
                if (SetField(ref _showCaliper, value, nameof(ShowCaliper)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>特征点图层是否显示。</summary>
        public bool ShowFeaturePoint
        {
            get { return _showFeaturePoint; }
            set
            {
                if (SetField(ref _showFeaturePoint, value, nameof(ShowFeaturePoint)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>结果轮廓图层是否显示。</summary>
        public bool ShowResultContour
        {
            get { return _showResultContour; }
            set
            {
                if (SetField(ref _showResultContour, value, nameof(ShowResultContour)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>参考基准图层是否显示。</summary>
        public bool ShowReferenceDatum
        {
            get { return _showReferenceDatum; }
            set
            {
                if (SetField(ref _showReferenceDatum, value, nameof(ShowReferenceDatum)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>文本标注图层是否显示。</summary>
        public bool ShowAnnotation
        {
            get { return _showAnnotation; }
            set
            {
                if (SetField(ref _showAnnotation, value, nameof(ShowAnnotation)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>OK 颜色覆写（十六进制）。</summary>
        public string OkColorHex
        {
            get { return _okColorHex; }
            set
            {
                if (SetField(ref _okColorHex, value ?? string.Empty, nameof(OkColorHex)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>NG 颜色覆写（十六进制）。</summary>
        public string NgColorHex
        {
            get { return _ngColorHex; }
            set
            {
                if (SetField(ref _ngColorHex, value ?? string.Empty, nameof(NgColorHex)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>线宽覆写文本（单位 px，必须大于 0）。</summary>
        public string LineWidthPxText
        {
            get { return _lineWidthPxText; }
            set
            {
                if (SetField(ref _lineWidthPxText, value ?? string.Empty, nameof(LineWidthPxText)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>字号覆写文本（单位 pt，必须大于 0）。</summary>
        public string FontSizePtText
        {
            get { return _fontSizePtText; }
            set
            {
                if (SetField(ref _fontSizePtText, value ?? string.Empty, nameof(FontSizePtText)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>动态文本 X 锚点表达式（DisplayOverlay 阶段允许自绑定当前节点自身 CenterX）。</summary>
        public string TextAnchorX
        {
            get { return _textAnchorX; }
            set
            {
                if (SetField(ref _textAnchorX, value ?? string.Empty, nameof(TextAnchorX)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>动态文本 Y 锚点表达式（DisplayOverlay 阶段允许自绑定当前节点自身 CenterY）。</summary>
        public string TextAnchorY
        {
            get { return _textAnchorY; }
            set
            {
                if (SetField(ref _textAnchorY, value ?? string.Empty, nameof(TextAnchorY)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>动态文本模板。</summary>
        public string TextTemplate
        {
            get { return _textTemplate; }
            set
            {
                if (SetField(ref _textTemplate, value ?? string.Empty, nameof(TextTemplate)))
                {
                    OnDisplayFieldEdited();
                }
            }
        }

        /// <summary>当前生效的显示配置快照（纯值）。</summary>
        public MeasureCircleDisplayConfig CurrentDisplayConfig
        {
            get { return _displayConfig; }
        }

        /// <summary>显示配置作用阶段提示文本。</summary>
        public string DisplayOverlayPhaseHint
        {
            get { return "文本锚点按展示期叠加阶段（DisplayOverlay）解析，可选择当前节点自身输出的 CenterX / CenterY；修改显示配置仅刷新画布叠加层，不会执行算子或写入运行历史。"; }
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

        /// <summary>试算拟合结果：CenterX（只读，px）。</summary>
        public string TrialCenterXText
        {
            get { return _trialCenterXText; }
            private set { SetField(ref _trialCenterXText, value ?? EmptyDisplayText, nameof(TrialCenterXText)); }
        }

        /// <summary>试算拟合结果：CenterY（只读，px）。</summary>
        public string TrialCenterYText
        {
            get { return _trialCenterYText; }
            private set { SetField(ref _trialCenterYText, value ?? EmptyDisplayText, nameof(TrialCenterYText)); }
        }

        /// <summary>试算拟合结果：Radius（只读，px）。</summary>
        public string TrialRadiusText
        {
            get { return _trialRadiusText; }
            private set { SetField(ref _trialRadiusText, value ?? EmptyDisplayText, nameof(TrialRadiusText)); }
        }

        /// <summary>试算拟合结果：IsNoFit（只读，是/否）。</summary>
        public string TrialIsNoFitText
        {
            get { return _trialIsNoFitText; }
            private set { SetField(ref _trialIsNoFitText, value ?? EmptyDisplayText, nameof(TrialIsNoFitText)); }
        }

        /// <summary>试算拟合结果：EdgePointCount（只读）。</summary>
        public string TrialEdgePointCountText
        {
            get { return _trialEdgePointCountText; }
            private set { SetField(ref _trialEdgePointCountText, value ?? EmptyDisplayText, nameof(TrialEdgePointCountText)); }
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

        /// <summary>位置修正链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> CoordCandidates
        {
            get { return _coordCandidates; }
        }

        /// <summary>动态文本 X 锚点候选项（DisplayOverlay 阶段，包含自身输出）。</summary>
        public IReadOnlyList<DataLinkCandidate> TextAnchorXCandidates
        {
            get { return _textAnchorXCandidates; }
        }

        /// <summary>动态文本 Y 锚点候选项（DisplayOverlay 阶段，包含自身输出）。</summary>
        public IReadOnlyList<DataLinkCandidate> TextAnchorYCandidates
        {
            get { return _textAnchorYCandidates; }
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

        /// <summary>位置修正链接校验错误文案。</summary>
        public string CoordErrorMessage
        {
            get { return GetFieldError("mCoordName"); }
        }

        /// <summary>位置修正链接是否存在校验错误。</summary>
        public bool CoordHasError
        {
            get { return CoordErrorMessage.Length > 0; }
        }

        /// <summary>初始圆几何校验错误文案。</summary>
        public string CircleErrorMessage
        {
            get { return GetFieldError("mIntCircle"); }
        }

        /// <summary>初始圆几何是否存在校验错误。</summary>
        public bool CircleHasError
        {
            get { return CircleErrorMessage.Length > 0; }
        }

        /// <summary>卡尺测量参数校验错误文案。</summary>
        public string CaliperErrorMessage
        {
            get { return GetFieldError("mMeasInfo"); }
        }

        /// <summary>卡尺测量参数是否存在校验错误。</summary>
        public bool CaliperHasError
        {
            get { return CaliperErrorMessage.Length > 0; }
        }

        /// <summary>显示配置校验错误文案。</summary>
        public string DisplayErrorMessage
        {
            get { return GetFieldError("mDisplayOverlay"); }
        }

        /// <summary>显示配置是否存在校验错误。</summary>
        public bool DisplayHasError
        {
            get { return DisplayErrorMessage.Length > 0; }
        }

        /// <summary>按当前草稿字段生成圆卡尺几何纯值 DTO（供推送画布手柄）。</summary>
        public CircleCaliperGeometryDto BuildCaliperGeometry()
        {
            double endPhi;
            if (!TryParseFinite(_endPhiRadText, out endPhi))
            {
                endPhi = _defaultEndPhiRad;
            }

            return new CircleCaliperGeometryDto(
                ParseOrZero(_centerXText),
                ParseOrZero(_centerYText),
                ParseOrZero(_radiusText),
                ParseOrZero(_length1Text),
                ParseOrZero(_length2Text),
                ParseOrZero(_startPhiRadText),
                endPhi,
                ParseOrZero(_measDisText));
        }

        /// <summary>
        /// 接收画布圆卡尺手柄拖动后的几何回写：同步更新界面字段与草稿并标脏，不回发 <c>onDraftCaliperChanged</c> 防止回路；
        /// 只读、空 DTO 或含非有限数值时拒绝并返回 false（零改动）。
        /// </summary>
        public bool ApplyCaliperFromCanvas(CircleCaliperGeometryDto caliper)
        {
            ThrowIfDisposed();
            if (caliper == null || _context.IsReadOnly || !caliper.IsFinite)
            {
                return false;
            }

            _suppressNotifications = true;
            try
            {
                _centerXText = FormatDouble(caliper.CenterXPx);
                _centerYText = FormatDouble(caliper.CenterYPx);
                _radiusText = FormatDouble(caliper.RadiusPx);
                _startPhiRadText = FormatDouble(caliper.StartPhiRad);
                _endPhiRadText = FormatDouble(caliper.EndPhiRad);
                _length1Text = FormatDouble(caliper.HalfLength1Px);
                _length2Text = FormatDouble(caliper.HalfLength2Px);
                _measDisText = FormatDouble(caliper.CaliperSpacingPx);
            }
            finally
            {
                _suppressNotifications = false;
            }

            SyncNonDisplayToDraft();
            _context.NotifyDraftMutated();
            RaiseAllPropertiesChanged();
            return true;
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

            ValidateLinksAndCircle(issues);
            ValidateCaliper(issues);
            ValidateDisplay(issues);
            SyncNonDisplayToDraft();
            if (_displayTouched || (_draft.Parameters != null && _draft.Parameters[MeasureCircleDisplayConfig.DisplayOverlayKey] is JObject))
            {
                SyncDisplayToDraft(_displayConfig);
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
            TrialCenterXText = FormatPortValue(trialSnapshot.NodePortValues, "CenterX");
            TrialCenterYText = FormatPortValue(trialSnapshot.NodePortValues, "CenterY");
            TrialRadiusText = FormatPortValue(trialSnapshot.NodePortValues, "Radius");
            TrialIsNoFitText = FormatBoolPortValue(trialSnapshot.NodePortValues, "IsNoFit");
            TrialEdgePointCountText = FormatPortValue(trialSnapshot.NodePortValues, "EdgePointCount");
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
                MeasureCircleOperatorEditorView view = _views[i];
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
            var basicView = new MeasureCircleOperatorEditorView
            {
                DataContext = this,
                TabKey = BasicTabKey
            };
            var caliperView = new MeasureCircleOperatorEditorView
            {
                DataContext = this,
                TabKey = CaliperTabKey
            };
            var displayView = new MeasureCircleOperatorEditorView
            {
                DataContext = this,
                TabKey = DisplayTabKey
            };
            _views.Clear();
            _views.Add(basicView);
            _views.Add(caliperView);
            _views.Add(displayView);
            return new ReadOnlyCollection<OperatorEditorTabDescriptor>(new List<OperatorEditorTabDescriptor>
            {
                new OperatorEditorTabDescriptor(BasicTabKey, "基本参数", basicView),
                new OperatorEditorTabDescriptor(CaliperTabKey, "卡尺参数", caliperView),
                new OperatorEditorTabDescriptor(DisplayTabKey, "结果显示", displayView)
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
                _isCorrect = ReadBool(parameters, "m_IsCorrect", false);

                JObject circle = parameters["mIntCircle"] as JObject;
                _centerXText = ReadNumericText(circle, "CenterX", "0");
                _centerYText = ReadNumericText(circle, "CenterY", "0");
                _radiusText = ReadNumericText(circle, "Radius", "0");
                _startPhiRadText = ReadNumericText(circle, "StartPhi", "0");
                _endPhiRadText = ReadNumericText(circle, "EndPhi", FormatDouble(_defaultEndPhiRad));
                string pointOrder = ReadString(circle, "PointOrder", DefaultPointOrder);
                _pointOrder = string.IsNullOrWhiteSpace(pointOrder) ? DefaultPointOrder : pointOrder.Trim();
                _circleStatus = ReadBool(circle, "Status", false);
                _circleType = ReadString(circle, "Type", string.Empty);
                _circleColor = ReadString(circle, "Color", string.Empty);

                JObject measure = parameters["mMeasInfo"] as JObject;
                _length1Text = ReadNumericText(measure, "Length1", "0");
                _length2Text = ReadNumericText(measure, "Length2", "0");
                _measDisText = ReadNumericText(measure, "MeasDis", "0");
                _pointsOrderText = ReadNumericText(measure, "PointsOrder", "0");
                _thresholdText = ReadNumericText(measure, "Threshold", "0");

                JObject overlay = parameters[MeasureCircleDisplayConfig.DisplayOverlayKey] as JObject;
                MeasureCircleDisplayConfig display = MeasureCircleDisplayConfig.FromJObject(overlay);
                _displayConfig = display;
                _displayTouched = overlay != null;
                _showSearchRoi = display.ShowSearchRoi;
                _showCaliper = display.ShowCaliper;
                _showFeaturePoint = display.ShowFeaturePoint;
                _showResultContour = display.ShowResultContour;
                _showReferenceDatum = display.ShowReferenceDatum;
                _showAnnotation = display.ShowAnnotation;
                _okColorHex = display.OkColorHex;
                _ngColorHex = display.NgColorHex;
                _lineWidthPxText = FormatDouble(display.LineWidthPx);
                _fontSizePtText = FormatDouble(display.FontSizePt);
                _textAnchorX = display.TextAnchorX;
                _textAnchorY = display.TextAnchorY;
                _textTemplate = display.TextTemplate;

                ResetTrialSummary();
                ResolveCandidateLists();
            }
            finally
            {
                _suppressNotifications = false;
            }

            _fieldErrors.Clear();
            RaiseAllPropertiesChanged();
            NotifyCaliperChangedSilently();
        }

        private void ResetTrialSummary()
        {
            LastTrialGenerationId = 0;
            LastTrialNodeState = StudioNodeRunState.NotRun;
            _trialStatusText = "尚未试算";
            _trialElapsedText = string.Empty;
            _trialCenterXText = EmptyDisplayText;
            _trialCenterYText = EmptyDisplayText;
            _trialRadiusText = EmptyDisplayText;
            _trialIsNoFitText = EmptyDisplayText;
            _trialEdgePointCountText = EmptyDisplayText;
        }

        private void ResolveCandidateLists()
        {
            _imageCandidates = ResolveCandidates("mImages", (int)BindingPhase.ComputeInput);
            _coordCandidates = ResolveCandidates("mCoordName", (int)BindingPhase.ComputeInput);
            _textAnchorXCandidates = ResolveCandidates(MeasureCircleDisplayConfig.KeyTextAnchorX, (int)BindingPhase.DisplayOverlay);
            _textAnchorYCandidates = ResolveCandidates(MeasureCircleDisplayConfig.KeyTextAnchorY, (int)BindingPhase.DisplayOverlay);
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
                Trace.TraceWarning("解析测圆选源候选失败（端口 {0}）：{1}", portKey, ex.Message);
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

        private void OnScalarFieldEdited()
        {
            if (_suppressNotifications || _context.IsReadOnly || _draft == null)
            {
                return;
            }

            SyncNonDisplayToDraft();
            _context.NotifyDraftMutated();
        }

        private void OnCaliperFieldEdited()
        {
            OnPropertyChanged(nameof(InnerRadiusText));
            OnPropertyChanged(nameof(OuterRadiusText));
            if (_suppressNotifications || _context.IsReadOnly || _draft == null)
            {
                return;
            }

            SyncNonDisplayToDraft();
            _context.NotifyDraftMutated();
            Action<CircleCaliperGeometryDto> handler = _onDraftCaliperChanged;
            if (handler != null)
            {
                handler(BuildCaliperGeometry());
            }
        }

        private void OnDisplayFieldEdited()
        {
            if (_suppressNotifications || _context.IsReadOnly || _draft == null)
            {
                return;
            }

            _displayTouched = true;
            MeasureCircleDisplayConfig config = BuildDisplayConfig();
            _displayConfig = config;
            SyncDisplayToDraft(config);
            _context.NotifyDraftMutated();
            Action<MeasureCircleDisplayConfig> handler = _onDisplayConfigChanged;
            if (handler != null)
            {
                handler(config);
            }
        }

        private void NotifyCaliperChangedSilently()
        {
            Action<CircleCaliperGeometryDto> handler = _onDraftCaliperChanged;
            if (handler != null)
            {
                handler(BuildCaliperGeometry());
            }
        }

        private MeasureCircleDisplayConfig BuildDisplayConfig()
        {
            double width = _displayConfig.LineWidthPx;
            double parsedWidth;
            if (TryParseFinite(_lineWidthPxText, out parsedWidth) && parsedWidth > 0.0)
            {
                width = parsedWidth;
            }

            double fontSize = _displayConfig.FontSizePt;
            double parsedFontSize;
            if (TryParseFinite(_fontSizePtText, out parsedFontSize) && parsedFontSize > 0.0)
            {
                fontSize = parsedFontSize;
            }

            return new MeasureCircleDisplayConfig(
                _showSearchRoi,
                _showCaliper,
                _showFeaturePoint,
                _showResultContour,
                _showReferenceDatum,
                _showAnnotation,
                _okColorHex,
                _ngColorHex,
                width,
                fontSize,
                _textAnchorX,
                _textAnchorY,
                _textTemplate);
        }

        private void SyncNonDisplayToDraft()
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
            parameters["mCoordName"] = string.IsNullOrEmpty(_coordLink) ? UnconfiguredLinkSentinel : _coordLink;
            parameters["m_IsCorrect"] = _isCorrect;

            JObject circle = parameters["mIntCircle"] as JObject;
            if (circle == null)
            {
                circle = new JObject();
                parameters["mIntCircle"] = circle;
            }

            WriteDoubleOrKeep(circle, "CenterX", _centerXText);
            WriteDoubleOrKeep(circle, "CenterY", _centerYText);
            WriteDoubleOrKeep(circle, "Radius", _radiusText);
            WriteDoubleOrKeep(circle, "StartPhi", _startPhiRadText);
            WriteDoubleOrKeep(circle, "EndPhi", _endPhiRadText);
            if (string.Equals(_pointOrder, "positive", StringComparison.Ordinal)
                || string.Equals(_pointOrder, "negative", StringComparison.Ordinal))
            {
                circle["PointOrder"] = _pointOrder;
            }

            circle["Status"] = _circleStatus;
            circle["Type"] = _circleType ?? string.Empty;
            circle["Color"] = _circleColor ?? string.Empty;

            JObject measure = parameters["mMeasInfo"] as JObject;
            if (measure == null)
            {
                measure = new JObject();
                parameters["mMeasInfo"] = measure;
            }

            WriteDoubleOrKeep(measure, "Length1", _length1Text);
            WriteDoubleOrKeep(measure, "Length2", _length2Text);
            WriteDoubleOrKeep(measure, "MeasDis", _measDisText);
            int pointsOrder;
            if (TryParseNonNegativeInt(_pointsOrderText, out pointsOrder))
            {
                measure["PointsOrder"] = pointsOrder;
            }

            WriteDoubleOrKeep(measure, "Threshold", _thresholdText);

            if (_displayTouched || parameters[MeasureCircleDisplayConfig.DisplayOverlayKey] is JObject)
            {
                SyncDisplayToDraft(_displayConfig);
            }
        }

        private void SyncDisplayToDraft(MeasureCircleDisplayConfig config)
        {
            if (_context.IsReadOnly || _draft == null || config == null)
            {
                return;
            }

            JObject parameters = EnsureDraftParameters();
            if (parameters == null)
            {
                return;
            }

            JObject overlay = parameters[MeasureCircleDisplayConfig.DisplayOverlayKey] as JObject;
            if (overlay == null)
            {
                overlay = new JObject();
                parameters[MeasureCircleDisplayConfig.DisplayOverlayKey] = overlay;
            }

            config.WriteInto(overlay);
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

        private static void WriteDoubleOrKeep(JObject target, string key, string text)
        {
            if (target == null)
            {
                return;
            }

            double parsed;
            if (TryParseFinite(text, out parsed))
            {
                target[key] = parsed;
            }
        }

        private void ValidateLinksAndCircle(List<OperatorEditorValidationIssue> issues)
        {
            if (IsUnconfiguredLink(_imageLink))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mImages",
                    BasicTabKey,
                    "MC_IMAGE_REQUIRED",
                    "必须配置输入图像链接（mImages）。"));
            }

            if (_isCorrect && IsUnconfiguredLink(_coordLink))
            {
                issues.Add(OperatorEditorValidationIssue.Warning(
                    "mCoordName",
                    BasicTabKey,
                    "MC_COORD_MISSING",
                    "已启用位置修正（m_IsCorrect=true）但尚未选择位姿链接（mCoordName）。"));
            }

            double centerX;
            double centerY;
            if (!TryParseFinite(_centerXText, out centerX) || !TryParseFinite(_centerYText, out centerY))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntCircle",
                    BasicTabKey,
                    "MC_CIRCLE_CENTER_INVALID",
                    "初始搜索圆的圆心 CenterX / CenterY 必须为有限数值（单位 px）。"));
            }

            double radius;
            if (!TryParseFinite(_radiusText, out radius) || radius <= 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntCircle",
                    BasicTabKey,
                    "MC_RADIUS_INVALID",
                    "初始搜索圆的半径 Radius 必须为大于 0 的有限数值（单位 px）。"));
            }

            double startPhi;
            double endPhi;
            if (!TryParseFinite(_startPhiRadText, out startPhi) || !TryParseFinite(_endPhiRadText, out endPhi))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntCircle",
                    BasicTabKey,
                    "MC_CIRCLE_ANGLE_INVALID",
                    "起止角 StartPhi / EndPhi 必须为有限数值（单位 rad）。"));
            }

            if (!string.Equals(_pointOrder, "positive", StringComparison.Ordinal)
                && !string.Equals(_pointOrder, "negative", StringComparison.Ordinal))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntCircle",
                    BasicTabKey,
                    "MC_POINT_ORDER_INVALID",
                    "点序方向 PointOrder 只能为 positive 或 negative。"));
            }
        }

        private void ValidateCaliper(List<OperatorEditorValidationIssue> issues)
        {
            double length1;
            if (!TryParseFinite(_length1Text, out length1) || length1 <= 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mMeasInfo",
                    CaliperTabKey,
                    "MC_LENGTH1_INVALID",
                    "卡尺径向半长 Length1 必须为大于 0 的有限数值（单位 px）。"));
            }

            double length2;
            if (!TryParseFinite(_length2Text, out length2) || length2 <= 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mMeasInfo",
                    CaliperTabKey,
                    "MC_LENGTH2_INVALID",
                    "卡尺切向半宽 Length2 必须为大于 0 的有限数值（单位 px）。"));
            }

            double measDis;
            if (!TryParseFinite(_measDisText, out measDis) || measDis < 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mMeasInfo",
                    CaliperTabKey,
                    "MC_MEASDIS_INVALID",
                    "卡尺间距 MeasDis 必须为不小于 0 的有限数值（单位 px）。"));
            }

            int pointsOrder;
            if (!TryParseNonNegativeInt(_pointsOrderText, out pointsOrder))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mMeasInfo",
                    CaliperTabKey,
                    "MC_POINTSORDER_INVALID",
                    "PointsOrder 必须为不小于 0 的整数。"));
            }

            double threshold;
            if (!TryParseFinite(_thresholdText, out threshold) || threshold < 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mMeasInfo",
                    CaliperTabKey,
                    "MC_THRESHOLD_INVALID",
                    "边缘阈值 Threshold 必须为不小于 0 的有限数值。"));
            }
        }

        private void ValidateDisplay(List<OperatorEditorValidationIssue> issues)
        {
            if (!IsValidHexColor(_okColorHex))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mDisplayOverlay",
                    DisplayTabKey,
                    "MC_OK_COLOR_INVALID",
                    "OK 颜色必须为 #RGB、#RRGGBB 或 #AARRGGBB 十六进制颜色。"));
            }

            if (!IsValidHexColor(_ngColorHex))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mDisplayOverlay",
                    DisplayTabKey,
                    "MC_NG_COLOR_INVALID",
                    "NG 颜色必须为 #RGB、#RRGGBB 或 #AARRGGBB 十六进制颜色。"));
            }

            double lineWidth;
            if (!TryParseFinite(_lineWidthPxText, out lineWidth) || lineWidth <= 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mDisplayOverlay",
                    DisplayTabKey,
                    "MC_LINE_WIDTH_INVALID",
                    "显示线宽必须为大于 0 的有限数值（单位 px）。"));
            }

            double fontSize;
            if (!TryParseFinite(_fontSizePtText, out fontSize) || fontSize <= 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mDisplayOverlay",
                    DisplayTabKey,
                    "MC_FONT_SIZE_INVALID",
                    "显示字号必须为大于 0 的有限数值（单位 pt）。"));
            }

            if (!IsValidAnchorExpression(_textAnchorX))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mDisplayOverlay",
                    DisplayTabKey,
                    "MC_TEXT_ANCHOR_X_INVALID",
                    "文本 X 锚点必须为数值或有效链接表达式（如 @节点ID:CenterX 或 $变量）。"));
            }

            if (!IsValidAnchorExpression(_textAnchorY))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mDisplayOverlay",
                    DisplayTabKey,
                    "MC_TEXT_ANCHOR_Y_INVALID",
                    "文本 Y 锚点必须为数值或有效链接表达式（如 @节点ID:CenterY 或 $变量）。"));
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
            OnPropertyChanged(nameof(CoordErrorMessage));
            OnPropertyChanged(nameof(CoordHasError));
            OnPropertyChanged(nameof(CircleErrorMessage));
            OnPropertyChanged(nameof(CircleHasError));
            OnPropertyChanged(nameof(CaliperErrorMessage));
            OnPropertyChanged(nameof(CaliperHasError));
            OnPropertyChanged(nameof(DisplayErrorMessage));
            OnPropertyChanged(nameof(DisplayHasError));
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

        private static bool IsValidHexColor(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string trimmed = value.Trim();
            if (trimmed[0] != '#')
            {
                return false;
            }

            int digits = trimmed.Length - 1;
            if (digits != 3 && digits != 6 && digits != 8)
            {
                return false;
            }

            for (int i = 1; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                bool isHex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
                if (!isHex)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsValidAnchorExpression(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return true;
            }

            string trimmed = raw.Trim();
            double number;
            if (TryParseFinite(trimmed, out number))
            {
                return true;
            }

            if (trimmed.StartsWith("$", StringComparison.Ordinal))
            {
                return trimmed.Length > 1 && trimmed.IndexOf(':') < 0;
            }

            if (trimmed.StartsWith("@", StringComparison.Ordinal))
            {
                string sourceNodeId;
                string portName;
                return DataLinkCandidate.TryParseIdReference(trimmed, out sourceNodeId, out portName);
            }

            int colon = trimmed.IndexOf(':');
            if (colon <= 0 || colon >= trimmed.Length - 1)
            {
                return false;
            }

            string nodeToken = trimmed.Substring(0, colon).Trim();
            string portToken = trimmed.Substring(colon + 1).Trim();
            return nodeToken.Length > 0 && portToken.Length > 0;
        }

        private static string FormatDouble(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static double ParseOrZero(string text)
        {
            double parsed;
            return TryParseFinite(text, out parsed) ? parsed : 0.0;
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

        private static bool TryParseNonNegativeInt(string text, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            int parsed;
            if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) || parsed < 0)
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

        private static string FormatBoolPortValue(IReadOnlyDictionary<string, object> portValues, string key)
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

            if (raw is bool)
            {
                return (bool)raw ? "是" : "否";
            }

            var text = raw as string;
            if (text != null)
            {
                bool parsed;
                if (bool.TryParse(text.Trim(), out parsed))
                {
                    return parsed ? "是" : "否";
                }
            }

            return Convert.ToString(raw, CultureInfo.InvariantCulture) ?? EmptyDisplayText;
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
                throw new ObjectDisposedException(nameof(MeasureCircleOperatorEditorViewModel));
            }
        }
    }
}
