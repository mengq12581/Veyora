using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

using Newtonsoft.Json.Linq;

using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Platform.FlowAdapters;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.Wpf.Editors.CreateRoi
{
    /// <summary>ROI 形状选项（mROIType 枚举值与中文显示名）。</summary>
    public sealed class RoiTypeOption
    {
        /// <summary>初始化 ROI 形状选项。</summary>
        public RoiTypeOption(int roiType, string displayName)
        {
            RoiType = roiType;
            DisplayName = displayName ?? string.Empty;
        }

        /// <summary>规范 mROIType 数值（0..5）。</summary>
        public int RoiType { get; }

        /// <summary>界面显示名。</summary>
        public string DisplayName { get; }

        /// <summary>返回显示名，便于调试与日志。</summary>
        public override string ToString()
        {
            return DisplayName;
        }
    }

    /// <summary>
    /// CreateROI 节点参数编辑器（2 页签：basic 输入/中心链接/形状切换 / geometry 当前形状几何参数与画布同步状态）：
    /// <para>
    /// 1. mROIType 映射保持历史兼容：0=Rectangle2、1=Circle，新增 2=Rectangle1、3=Annulus、4=Line、5=Point；
    /// 2. 规范键：mImages、mCoordName、mROIType、mCropImage、mCentreX、mCentreY 及 6 种形状几何对象，
    ///    几何对象内未展示的附加键原位保留；未展示的其他历史参数键原位保留；
    /// 3. mCentreX/mCentreY 使用 ParameterValueEditorControl 双态（直接值 ↔ 引用链接）；
    /// 4. 双向同步：编辑几何/形状后经注入回调推送当前草稿 RoiShape；<see cref="ApplyRoiFromCanvas"/> 回填画布几何并同步草稿；
    /// 5. 所有修改仅落在独立草稿节点，取消/丢弃后原节点零脏写。
    /// </para>
    /// </summary>
    public sealed class CreateRoiOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>默认画布同步提示文本。</summary>
        public const string DefaultCanvasSyncText = "画布同步：修改几何参数会推送到画布；在画布上拖动 ROI 会回填到当前参数。";

        /// <summary>旧工程“未配置链接”占位文本。</summary>
        public const string LinkSentinel = "数据链接";

        private const string LinkSentinelAlternate = "链接数据";
        private const int DefaultRoiType = 1;

        private static readonly IReadOnlyList<DataLinkCandidate> EmptyCandidates =
            new ReadOnlyCollection<DataLinkCandidate>(new List<DataLinkCandidate>());

        private static readonly IReadOnlyCollection<DataLinkValueKind> ImageKindFilter =
            new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Image });

        private static readonly IReadOnlyCollection<DataLinkValueKind> PoseKindFilter =
            new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Pose });

        private static readonly IReadOnlyCollection<DataLinkValueKind> NumberKindFilter =
            new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Number, DataLinkValueKind.Integer });

        private readonly OperatorEditorContext _context;
        private readonly Action<RoiShape> _onDraftRoiChanged;
        private readonly IReadOnlyList<DataLinkCandidate> _imageCandidates;
        private readonly IReadOnlyList<DataLinkCandidate> _coordCandidates;
        private readonly IReadOnlyList<DataLinkCandidate> _centreXCandidates;
        private readonly IReadOnlyList<DataLinkCandidate> _centreYCandidates;
        private readonly IReadOnlyList<RoiTypeOption> _roiTypeOptions;
        private readonly Dictionary<string, OperatorEditorValidationIssue> _fieldErrors =
            new Dictionary<string, OperatorEditorValidationIssue>(StringComparer.Ordinal);
        private readonly CreateRoiOperatorEditorView _basicView;
        private readonly CreateRoiOperatorEditorView _geometryView;
        private readonly IReadOnlyList<OperatorEditorTabDescriptor> _tabs;

        private bool _loading;
        private bool _suppressCallback;
        private bool _disposed;

        private int _roiType = DefaultRoiType;
        private bool _cropImage = true;

        private ParameterValueMode _imageMode = ParameterValueMode.Link;
        private string _imageLiteralText = string.Empty;
        private string _imageLinkExpression = string.Empty;
        private string _imageUnconfigured = string.Empty;

        private ParameterValueMode _coordMode = ParameterValueMode.Link;
        private string _coordLiteralText = string.Empty;
        private string _coordLinkExpression = string.Empty;
        private string _coordUnconfigured = LinkSentinel;

        private ParameterValueMode _centreXMode = ParameterValueMode.Literal;
        private string _centreXLiteralText = string.Empty;
        private string _centreXLinkExpression = string.Empty;
        private string _centreXUnconfigured = LinkSentinel;

        private ParameterValueMode _centreYMode = ParameterValueMode.Literal;
        private string _centreYLiteralText = string.Empty;
        private string _centreYLinkExpression = string.Empty;
        private string _centreYUnconfigured = LinkSentinel;

        private string _circleCenterXText = "0";
        private string _circleCenterYText = "0";
        private string _circleRadiusText = "0";

        private string _rect2CenterXText = "0";
        private string _rect2CenterYText = "0";
        private string _rect2PhiText = "0";
        private string _rect2Length1Text = "0";
        private string _rect2Length2Text = "0";

        private string _rect1Row1Text = "0";
        private string _rect1Col1Text = "0";
        private string _rect1Row2Text = "0";
        private string _rect1Col2Text = "0";

        private string _annulusCenterXText = "0";
        private string _annulusCenterYText = "0";
        private string _annulusInnerRadiusText = "0";
        private string _annulusOuterRadiusText = "0";

        private string _lineStartRowText = "0";
        private string _lineStartColText = "0";
        private string _lineEndRowText = "0";
        private string _lineEndColText = "0";

        private string _pointRowText = "0";
        private string _pointColText = "0";

        private string _canvasSyncText = DefaultCanvasSyncText;
        private long _lastTrialGenerationId;
        private StudioNodeRunState _lastTrialNodeState = StudioNodeRunState.NotRun;
        private string _lastTrialMessage = string.Empty;
        private string _trialStatusText = "尚未试算";

        /// <summary>初始化 CreateROI 编辑器视图模型并按上下文草稿加载参数。</summary>
        public CreateRoiOperatorEditorViewModel(OperatorEditorContext context, Action<RoiShape> onDraftRoiChanged = null)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _onDraftRoiChanged = onDraftRoiChanged;

            _roiTypeOptions = new ReadOnlyCollection<RoiTypeOption>(new List<RoiTypeOption>
            {
                new RoiTypeOption(0, "旋转矩形 (Rectangle2)"),
                new RoiTypeOption(1, "圆 (Circle)"),
                new RoiTypeOption(2, "轴对齐矩形 (Rectangle1)"),
                new RoiTypeOption(3, "圆环 (Annulus)"),
                new RoiTypeOption(4, "线段 (Line)"),
                new RoiTypeOption(5, "点 (Point)")
            });

            _imageCandidates = ResolveCandidates("mImages");
            _coordCandidates = ResolveCandidates("mCoordName");
            _centreXCandidates = ResolveCandidates("mCentreX");
            _centreYCandidates = ResolveCandidates("mCentreY");

            LoadFromDraft(_context.DraftNode);

            _basicView = new CreateRoiOperatorEditorView();
            _basicView.Initialize(this, "basic");
            _geometryView = new CreateRoiOperatorEditorView();
            _geometryView.Initialize(this, "geometry");
            _tabs = new ReadOnlyCollection<OperatorEditorTabDescriptor>(new List<OperatorEditorTabDescriptor>
            {
                new OperatorEditorTabDescriptor("basic", "基本参数", _basicView),
                new OperatorEditorTabDescriptor("geometry", "几何参数", _geometryView)
            });
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>编辑器初始化上下文（只读能力视图，草稿与本编辑器操作对象一致）。</summary>
        public OperatorEditorContext Context
        {
            get { return _context; }
        }

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return _context.ToolTypeId; }
        }

        /// <inheritdoc />
        public bool IsReadOnlyFallback
        {
            get { return false; }
        }

        /// <inheritdoc />
        public IReadOnlyList<OperatorEditorTabDescriptor> Tabs
        {
            get { return _tabs; }
        }

        /// <summary>当前会话是否处于只读模式。</summary>
        public bool IsReadOnly
        {
            get { return _context.IsReadOnly; }
        }

        /// <summary>当前是否允许编辑（非只读）。</summary>
        public bool IsEditable
        {
            get { return !IsReadOnly; }
        }

        /// <summary>6 种 ROI 形状候选项（按 mROIType 0..5 顺序）。</summary>
        public IReadOnlyList<RoiTypeOption> RoiTypeOptions
        {
            get { return _roiTypeOptions; }
        }

        /// <summary>当前 mROIType 数值。</summary>
        public int SelectedRoiType
        {
            get { return _roiType; }
            set { ApplyRoiType(value, true); }
        }

        /// <summary>当前选中形状选项（未知 mROIType 时返回 null）。</summary>
        public RoiTypeOption SelectedRoiTypeOption
        {
            get { return FindOption(_roiType); }
            set
            {
                if (value == null)
                {
                    return;
                }

                ApplyRoiType(value.RoiType, true);
            }
        }

        /// <summary>当前形状的几何页表单键（供 XAML 触发器切换 6 种几何表单）。</summary>
        public string SelectedShapeKey
        {
            get { return DescribeShapeKey(_roiType); }
        }

        /// <summary>当前形状是否支持 mCentreX/mCentreY 动态中心覆盖（Circle/Rectangle2/Annulus/Point）。</summary>
        public bool IsCentreOverrideSupported
        {
            get { return SupportsCentreOverride(_roiType); }
        }

        /// <summary>是否输出裁剪图（mCropImage）。</summary>
        public bool CropImage
        {
            get { return _cropImage; }
            set
            {
                if (_cropImage == value)
                {
                    return;
                }

                _cropImage = value;
                OnPropertyChanged(nameof(CropImage));
                OnBasicFieldEdited("mCropImage");
            }
        }

        /// <summary>输入图像链接模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode ImageMode
        {
            get { return _imageMode; }
            set
            {
                if (_imageMode == value)
                {
                    return;
                }

                _imageMode = value;
                OnPropertyChanged(nameof(ImageMode));
                OnBasicFieldEdited("mImages");
            }
        }

        /// <summary>输入图像直接值槽位文本。</summary>
        public string ImageLiteralText
        {
            get { return _imageLiteralText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_imageLiteralText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _imageLiteralText = normalized;
                OnPropertyChanged(nameof(ImageLiteralText));
                OnBasicFieldEdited("mImages");
            }
        }

        /// <summary>输入图像引用链接表达式（mImages）。</summary>
        public string ImageLinkExpression
        {
            get { return _imageLinkExpression; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_imageLinkExpression, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _imageLinkExpression = normalized;
                OnPropertyChanged(nameof(ImageLinkExpression));
                OnBasicFieldEdited("mImages");
            }
        }

        /// <summary>输入图像链接候选项。</summary>
        public IReadOnlyList<DataLinkCandidate> ImageCandidates
        {
            get { return _imageCandidates; }
        }

        /// <summary>输入图像期望的值种类（Image）。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ImageExpectedKinds
        {
            get { return ImageKindFilter; }
        }

        /// <summary>位置修正链接模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode CoordMode
        {
            get { return _coordMode; }
            set
            {
                if (_coordMode == value)
                {
                    return;
                }

                _coordMode = value;
                OnPropertyChanged(nameof(CoordMode));
                OnBasicFieldEdited("mCoordName");
            }
        }

        /// <summary>位置修正直接值槽位文本。</summary>
        public string CoordLiteralText
        {
            get { return _coordLiteralText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_coordLiteralText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _coordLiteralText = normalized;
                OnPropertyChanged(nameof(CoordLiteralText));
                OnBasicFieldEdited("mCoordName");
            }
        }

        /// <summary>位置修正引用链接表达式（mCoordName）。</summary>
        public string CoordLinkExpression
        {
            get { return _coordLinkExpression; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_coordLinkExpression, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _coordLinkExpression = normalized;
                OnPropertyChanged(nameof(CoordLinkExpression));
                OnBasicFieldEdited("mCoordName");
            }
        }

        /// <summary>位置修正链接候选项。</summary>
        public IReadOnlyList<DataLinkCandidate> CoordCandidates
        {
            get { return _coordCandidates; }
        }

        /// <summary>位置修正期望的值种类（Pose）。</summary>
        public IReadOnlyCollection<DataLinkValueKind> CoordExpectedKinds
        {
            get { return PoseKindFilter; }
        }

        /// <summary>动态中心 X 模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode CentreXMode
        {
            get { return _centreXMode; }
            set
            {
                if (_centreXMode == value)
                {
                    return;
                }

                _centreXMode = value;
                OnPropertyChanged(nameof(CentreXMode));
                OnBasicFieldEdited("mCentreX");
            }
        }

        /// <summary>动态中心 X 直接值槽位文本（px）。</summary>
        public string CentreXLiteralText
        {
            get { return _centreXLiteralText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_centreXLiteralText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _centreXLiteralText = normalized;
                OnPropertyChanged(nameof(CentreXLiteralText));
                OnBasicFieldEdited("mCentreX");
            }
        }

        /// <summary>动态中心 X 引用链接表达式（mCentreX）。</summary>
        public string CentreXLinkExpression
        {
            get { return _centreXLinkExpression; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_centreXLinkExpression, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _centreXLinkExpression = normalized;
                OnPropertyChanged(nameof(CentreXLinkExpression));
                OnBasicFieldEdited("mCentreX");
            }
        }

        /// <summary>动态中心 X 链接候选项。</summary>
        public IReadOnlyList<DataLinkCandidate> CentreXCandidates
        {
            get { return _centreXCandidates; }
        }

        /// <summary>动态中心 Y 模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode CentreYMode
        {
            get { return _centreYMode; }
            set
            {
                if (_centreYMode == value)
                {
                    return;
                }

                _centreYMode = value;
                OnPropertyChanged(nameof(CentreYMode));
                OnBasicFieldEdited("mCentreY");
            }
        }

        /// <summary>动态中心 Y 直接值槽位文本（px）。</summary>
        public string CentreYLiteralText
        {
            get { return _centreYLiteralText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_centreYLiteralText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _centreYLiteralText = normalized;
                OnPropertyChanged(nameof(CentreYLiteralText));
                OnBasicFieldEdited("mCentreY");
            }
        }

        /// <summary>动态中心 Y 引用链接表达式（mCentreY）。</summary>
        public string CentreYLinkExpression
        {
            get { return _centreYLinkExpression; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_centreYLinkExpression, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _centreYLinkExpression = normalized;
                OnPropertyChanged(nameof(CentreYLinkExpression));
                OnBasicFieldEdited("mCentreY");
            }
        }

        /// <summary>动态中心 Y 链接候选项。</summary>
        public IReadOnlyList<DataLinkCandidate> CentreYCandidates
        {
            get { return _centreYCandidates; }
        }

        /// <summary>动态中心期望的值种类（Number / Integer）。</summary>
        public IReadOnlyCollection<DataLinkValueKind> CentreExpectedKinds
        {
            get { return NumberKindFilter; }
        }

        /// <summary>圆 ROI 圆心 X 文本（mIntCircle.CenterX，px）。</summary>
        public string CircleCenterXText
        {
            get { return _circleCenterXText; }
            set { SetGeometryField(ref _circleCenterXText, value, nameof(CircleCenterXText), "mIntCircle.CenterX"); }
        }

        /// <summary>圆 ROI 圆心 Y 文本（mIntCircle.CenterY，px）。</summary>
        public string CircleCenterYText
        {
            get { return _circleCenterYText; }
            set { SetGeometryField(ref _circleCenterYText, value, nameof(CircleCenterYText), "mIntCircle.CenterY"); }
        }

        /// <summary>圆 ROI 半径文本（mIntCircle.Radius，px）。</summary>
        public string CircleRadiusText
        {
            get { return _circleRadiusText; }
            set { SetGeometryField(ref _circleRadiusText, value, nameof(CircleRadiusText), "mIntCircle.Radius"); }
        }

        /// <summary>旋转矩形中心 X 文本（mIntRect2.CenterX，px）。</summary>
        public string Rect2CenterXText
        {
            get { return _rect2CenterXText; }
            set { SetGeometryField(ref _rect2CenterXText, value, nameof(Rect2CenterXText), "mIntRect2.CenterX"); }
        }

        /// <summary>旋转矩形中心 Y 文本（mIntRect2.CenterY，px）。</summary>
        public string Rect2CenterYText
        {
            get { return _rect2CenterYText; }
            set { SetGeometryField(ref _rect2CenterYText, value, nameof(Rect2CenterYText), "mIntRect2.CenterY"); }
        }

        /// <summary>旋转矩形旋转角文本（mIntRect2.Phi，rad）。</summary>
        public string Rect2PhiText
        {
            get { return _rect2PhiText; }
            set { SetGeometryField(ref _rect2PhiText, value, nameof(Rect2PhiText), "mIntRect2.Phi"); }
        }

        /// <summary>旋转矩形半长 1 文本（mIntRect2.Length1，px）。</summary>
        public string Rect2Length1Text
        {
            get { return _rect2Length1Text; }
            set { SetGeometryField(ref _rect2Length1Text, value, nameof(Rect2Length1Text), "mIntRect2.Length1"); }
        }

        /// <summary>旋转矩形半长 2 文本（mIntRect2.Length2，px）。</summary>
        public string Rect2Length2Text
        {
            get { return _rect2Length2Text; }
            set { SetGeometryField(ref _rect2Length2Text, value, nameof(Rect2Length2Text), "mIntRect2.Length2"); }
        }

        /// <summary>轴对齐矩形起始行文本（mIntRect1.Row1，px）。</summary>
        public string Rect1Row1Text
        {
            get { return _rect1Row1Text; }
            set { SetGeometryField(ref _rect1Row1Text, value, nameof(Rect1Row1Text), "mIntRect1.Row1"); }
        }

        /// <summary>轴对齐矩形起始列文本（mIntRect1.Col1，px）。</summary>
        public string Rect1Col1Text
        {
            get { return _rect1Col1Text; }
            set { SetGeometryField(ref _rect1Col1Text, value, nameof(Rect1Col1Text), "mIntRect1.Col1"); }
        }

        /// <summary>轴对齐矩形结束行文本（mIntRect1.Row2，px）。</summary>
        public string Rect1Row2Text
        {
            get { return _rect1Row2Text; }
            set { SetGeometryField(ref _rect1Row2Text, value, nameof(Rect1Row2Text), "mIntRect1.Row2"); }
        }

        /// <summary>轴对齐矩形结束列文本（mIntRect1.Col2，px）。</summary>
        public string Rect1Col2Text
        {
            get { return _rect1Col2Text; }
            set { SetGeometryField(ref _rect1Col2Text, value, nameof(Rect1Col2Text), "mIntRect1.Col2"); }
        }

        /// <summary>圆环中心 X 文本（mIntAnnulus.CenterX，px）。</summary>
        public string AnnulusCenterXText
        {
            get { return _annulusCenterXText; }
            set { SetGeometryField(ref _annulusCenterXText, value, nameof(AnnulusCenterXText), "mIntAnnulus.CenterX"); }
        }

        /// <summary>圆环中心 Y 文本（mIntAnnulus.CenterY，px）。</summary>
        public string AnnulusCenterYText
        {
            get { return _annulusCenterYText; }
            set { SetGeometryField(ref _annulusCenterYText, value, nameof(AnnulusCenterYText), "mIntAnnulus.CenterY"); }
        }

        /// <summary>圆环内半径文本（mIntAnnulus.InnerRadius，px）。</summary>
        public string AnnulusInnerRadiusText
        {
            get { return _annulusInnerRadiusText; }
            set { SetGeometryField(ref _annulusInnerRadiusText, value, nameof(AnnulusInnerRadiusText), "mIntAnnulus.InnerRadius"); }
        }

        /// <summary>圆环外半径文本（mIntAnnulus.OuterRadius，px）。</summary>
        public string AnnulusOuterRadiusText
        {
            get { return _annulusOuterRadiusText; }
            set { SetGeometryField(ref _annulusOuterRadiusText, value, nameof(AnnulusOuterRadiusText), "mIntAnnulus.OuterRadius"); }
        }

        /// <summary>线段起点行文本（mIntLine.StartRow，px）。</summary>
        public string LineStartRowText
        {
            get { return _lineStartRowText; }
            set { SetGeometryField(ref _lineStartRowText, value, nameof(LineStartRowText), "mIntLine.StartRow"); }
        }

        /// <summary>线段起点列文本（mIntLine.StartCol，px）。</summary>
        public string LineStartColText
        {
            get { return _lineStartColText; }
            set { SetGeometryField(ref _lineStartColText, value, nameof(LineStartColText), "mIntLine.StartCol"); }
        }

        /// <summary>线段终点行文本（mIntLine.EndRow，px）。</summary>
        public string LineEndRowText
        {
            get { return _lineEndRowText; }
            set { SetGeometryField(ref _lineEndRowText, value, nameof(LineEndRowText), "mIntLine.EndRow"); }
        }

        /// <summary>线段终点列文本（mIntLine.EndCol，px）。</summary>
        public string LineEndColText
        {
            get { return _lineEndColText; }
            set { SetGeometryField(ref _lineEndColText, value, nameof(LineEndColText), "mIntLine.EndCol"); }
        }

        /// <summary>点行坐标文本（mIntPoint.Row，px）。</summary>
        public string PointRowText
        {
            get { return _pointRowText; }
            set { SetGeometryField(ref _pointRowText, value, nameof(PointRowText), "mIntPoint.Row"); }
        }

        /// <summary>点列坐标文本（mIntPoint.Col，px）。</summary>
        public string PointColText
        {
            get { return _pointColText; }
            set { SetGeometryField(ref _pointColText, value, nameof(PointColText), "mIntPoint.Col"); }
        }

        /// <summary>画布双向同步状态提示文本。</summary>
        public string CanvasSyncText
        {
            get { return _canvasSyncText; }
        }

        /// <summary>最近一次试算代际号；尚未收到试算结果时为 0。</summary>
        public long LastTrialGenerationId
        {
            get { return _lastTrialGenerationId; }
        }

        /// <summary>最近一次试算结果的目标节点运行语义。</summary>
        public StudioNodeRunState LastTrialNodeState
        {
            get { return _lastTrialNodeState; }
        }

        /// <summary>最近一次试算结果说明。</summary>
        public string LastTrialMessage
        {
            get { return _lastTrialMessage; }
        }

        /// <summary>面向用户的试算结果状态提示文本。</summary>
        public string TrialStatusText
        {
            get { return _trialStatusText; }
        }

        /// <summary>
        /// 把画布回传的 ROI 几何回填到当前编辑状态并同步到草稿（不重复触发向外推送回调）；
        /// 取消/丢弃会话后原节点零改动。
        /// </summary>
        public void ApplyRoiFromCanvas(RoiShape shape)
        {
            ThrowIfDisposed();
            if (shape == null)
            {
                throw new ArgumentNullException(nameof(shape));
            }

            if (IsReadOnly)
            {
                return;
            }

            _suppressCallback = true;
            try
            {
                ApplyShapeGeometryFields(shape);
                _fieldErrors.Remove("mROIType");
                ClearAllGeometryErrors();
                if (_context.DraftNode != null)
                {
                    SyncBasicFields(_context.DraftNode);
                    SyncActiveGeometry(_context.DraftNode, false);
                }

                _canvasSyncText = "已从画布同步：" + DescribeShape(shape);
                _context.NotifyDraftMutated();
            }
            finally
            {
                _suppressCallback = false;
            }

            ApplyErrorsToViews();
            OnPropertyChanged(string.Empty);
        }

        /// <summary>
        /// 按当前编辑状态构建 ROI 几何（几何无效或形状未知时返回 null）；用于向外推送画布草稿预览。
        /// </summary>
        public RoiShape BuildCurrentRoiShape()
        {
            string id = ResolveShapeId();
            switch (_roiType)
            {
                case 1:
                {
                    double centerX;
                    double centerY;
                    double radius;
                    if (!TryParseFinite(_circleCenterXText, out centerX)
                        || !TryParseFinite(_circleCenterYText, out centerY)
                        || !TryParseFinite(_circleRadiusText, out radius)
                        || radius <= 0.0)
                    {
                        return null;
                    }

                    return new CircleRoiShape(id, centerY, centerX, radius);
                }

                case 0:
                {
                    double centerX;
                    double centerY;
                    double phi;
                    double length1;
                    double length2;
                    if (!TryParseFinite(_rect2CenterXText, out centerX)
                        || !TryParseFinite(_rect2CenterYText, out centerY)
                        || !TryParseFinite(_rect2PhiText, out phi)
                        || !TryParseFinite(_rect2Length1Text, out length1)
                        || !TryParseFinite(_rect2Length2Text, out length2)
                        || length1 <= 0.0
                        || length2 <= 0.0)
                    {
                        return null;
                    }

                    return new Rectangle2RoiShape(id, centerY, centerX, phi, length1, length2);
                }

                case 2:
                {
                    double row1;
                    double col1;
                    double row2;
                    double col2;
                    if (!TryParseFinite(_rect1Row1Text, out row1)
                        || !TryParseFinite(_rect1Col1Text, out col1)
                        || !TryParseFinite(_rect1Row2Text, out row2)
                        || !TryParseFinite(_rect1Col2Text, out col2)
                        || row2 <= row1
                        || col2 <= col1)
                    {
                        return null;
                    }

                    return new Rectangle1RoiShape(id, row1, col1, row2, col2);
                }

                case 3:
                {
                    double centerX;
                    double centerY;
                    double inner;
                    double outer;
                    if (!TryParseFinite(_annulusCenterXText, out centerX)
                        || !TryParseFinite(_annulusCenterYText, out centerY)
                        || !TryParseFinite(_annulusInnerRadiusText, out inner)
                        || !TryParseFinite(_annulusOuterRadiusText, out outer)
                        || inner < 0.0
                        || outer <= 0.0
                        || outer <= inner)
                    {
                        return null;
                    }

                    return new AnnulusRoiShape(id, centerY, centerX, inner, outer);
                }

                case 4:
                {
                    double startRow;
                    double startCol;
                    double endRow;
                    double endCol;
                    if (!TryParseFinite(_lineStartRowText, out startRow)
                        || !TryParseFinite(_lineStartColText, out startCol)
                        || !TryParseFinite(_lineEndRowText, out endRow)
                        || !TryParseFinite(_lineEndColText, out endCol)
                        || (startRow == endRow && startCol == endCol))
                    {
                        return null;
                    }

                    return new LineRoiShape(id, startRow, startCol, endRow, endCol);
                }

                case 5:
                {
                    double row;
                    double col;
                    if (!TryParseFinite(_pointRowText, out row) || !TryParseFinite(_pointColText, out col))
                    {
                        return null;
                    }

                    return new PointRoiShape(id, row, col);
                }

                default:
                    return null;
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

            List<OperatorEditorValidationIssue> issues = BuildValidationIssues();
            _fieldErrors.Clear();
            for (int i = 0; i < issues.Count; i++)
            {
                OperatorEditorValidationIssue issue = issues[i];
                if (!issue.IsWarning && !_fieldErrors.ContainsKey(issue.FieldKey))
                {
                    _fieldErrors[issue.FieldKey] = issue;
                }
            }

            ApplyErrorsToViews();
            OperatorEditorValidationSummary summary = issues.Count == 0
                ? OperatorEditorValidationSummary.Valid
                : new OperatorEditorValidationSummary(issues);
            if (summary.IsValid && !IsReadOnly)
            {
                SyncBasicFields(draftNode);
                SyncActiveGeometry(draftNode, false);
            }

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

            LoadFromDraft(draftNode);
            _fieldErrors.Clear();
            ApplyErrorsToViews();
            OnPropertyChanged(string.Empty);
        }

        /// <inheritdoc />
        public void OnTrialResultApplied(OperatorEditorTrialSnapshot trialSnapshot)
        {
            ThrowIfDisposed();
            if (trialSnapshot == null)
            {
                throw new ArgumentNullException(nameof(trialSnapshot));
            }

            _lastTrialGenerationId = trialSnapshot.GenerationId;
            _lastTrialNodeState = trialSnapshot.NodeState;
            _lastTrialMessage = trialSnapshot.Message ?? string.Empty;
            _trialStatusText = DescribeTrialState(trialSnapshot);
            OnPropertyChanged(nameof(LastTrialGenerationId));
            OnPropertyChanged(nameof(LastTrialNodeState));
            OnPropertyChanged(nameof(LastTrialMessage));
            OnPropertyChanged(nameof(TrialStatusText));
        }

        /// <inheritdoc />
        public bool TryFocusField(string tabKey, string fieldKey)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(fieldKey))
            {
                return false;
            }

            if (string.Equals(tabKey, "basic", StringComparison.Ordinal))
            {
                return _basicView.TryFocusField(fieldKey);
            }

            if (string.Equals(tabKey, "geometry", StringComparison.Ordinal))
            {
                return _geometryView.TryFocusField(fieldKey);
            }

            return _basicView.TryFocusField(fieldKey) || _geometryView.TryFocusField(fieldKey);
        }

        /// <summary>释放编辑器；重复调用幂等安全。</summary>
        public void Dispose()
        {
            _disposed = true;
            _fieldErrors.Clear();
        }

        /// <summary>判断 mROIType 是否在支持的 0..5 范围内。</summary>
        public static bool IsSupportedRoiType(int roiType)
        {
            return roiType >= 0 && roiType <= 5;
        }

        /// <summary>判断指定形状是否支持动态中心覆盖（Circle/Rectangle2/Annulus/Point）。</summary>
        public static bool SupportsCentreOverride(int roiType)
        {
            return roiType == 0 || roiType == 1 || roiType == 3 || roiType == 5;
        }

        /// <summary>把 RoiShapeKind 映射回 mROIType 数值（Shape 内建类型枚举与 mROIType 编号不同）。</summary>
        public static int ToRoiType(RoiShape shape)
        {
            if (shape is Rectangle2RoiShape)
            {
                return 0;
            }

            if (shape is CircleRoiShape)
            {
                return 1;
            }

            if (shape is Rectangle1RoiShape)
            {
                return 2;
            }

            if (shape is AnnulusRoiShape)
            {
                return 3;
            }

            if (shape is LineRoiShape)
            {
                return 4;
            }

            if (shape is PointRoiShape)
            {
                return 5;
            }

            throw new ArgumentException("不支持的 ROI 几何形状：" + (shape == null ? "(null)" : shape.GetType().Name), nameof(shape));
        }

        private void ApplyRoiType(int roiType, bool fromUser)
        {
            ThrowIfDisposed();
            if (fromUser && IsReadOnly)
            {
                return;
            }

            if (_roiType == roiType)
            {
                return;
            }

            _roiType = roiType;
            OnPropertyChanged(nameof(SelectedRoiType));
            OnPropertyChanged(nameof(SelectedRoiTypeOption));
            OnPropertyChanged(nameof(SelectedShapeKey));
            OnPropertyChanged(nameof(IsCentreOverrideSupported));
            if (!fromUser || _loading || _disposed)
            {
                return;
            }

            if (_fieldErrors.Remove("mROIType"))
            {
                ClearAllGeometryErrors();
                ApplyErrorsToViews();
            }

            if (_context.DraftNode != null)
            {
                SyncBasicFields(_context.DraftNode);
            }

            _context.NotifyDraftMutated();
            NotifyDraftRoiChanged();
        }

        private void SetGeometryField(ref string field, string value, string propertyName, string fieldKey)
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(field, normalized, StringComparison.Ordinal))
            {
                return;
            }

            field = normalized;
            OnPropertyChanged(propertyName);
            OnGeometryEdited(fieldKey);
        }

        private void OnBasicFieldEdited(string fieldKey)
        {
            if (_loading || _disposed || IsReadOnly)
            {
                return;
            }

            if (_fieldErrors.Remove(fieldKey))
            {
                ApplyErrorsToViews();
            }

            if (_context.DraftNode != null)
            {
                SyncBasicFields(_context.DraftNode);
            }

            _context.NotifyDraftMutated();
        }

        private void OnGeometryEdited(string fieldKey)
        {
            if (_loading || _disposed || IsReadOnly)
            {
                return;
            }

            if (_fieldErrors.Remove(fieldKey))
            {
                ApplyErrorsToViews();
            }

            if (_context.DraftNode != null)
            {
                SyncActiveGeometry(_context.DraftNode, true);
            }

            _context.NotifyDraftMutated();
            NotifyDraftRoiChanged();
        }

        private void NotifyDraftRoiChanged()
        {
            if (_loading || _suppressCallback || _disposed || _onDraftRoiChanged == null)
            {
                return;
            }

            RoiShape shape = BuildCurrentRoiShape();
            if (shape == null)
            {
                return;
            }

            try
            {
                _onDraftRoiChanged(shape);
                string text = "已推送当前编辑：" + DescribeShape(shape);
                if (!string.Equals(_canvasSyncText, text, StringComparison.Ordinal))
                {
                    _canvasSyncText = text;
                    OnPropertyChanged(nameof(CanvasSyncText));
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("推送 CreateROI 草稿几何到画布失败：{0}", ex.Message);
            }
        }

        private IReadOnlyList<DataLinkCandidate> ResolveCandidates(string portKey)
        {
            if (_context.ResolveLinkCandidates == null)
            {
                return EmptyCandidates;
            }

            try
            {
                IReadOnlyList<object> raw = _context.ResolveLinkCandidates(portKey, (int)BindingPhase.ComputeInput);
                if (raw == null || raw.Count == 0)
                {
                    return EmptyCandidates;
                }

                var candidates = new List<DataLinkCandidate>(raw.Count);
                for (int i = 0; i < raw.Count; i++)
                {
                    DataLinkCandidate candidate = raw[i] as DataLinkCandidate;
                    if (candidate != null)
                    {
                        candidates.Add(candidate);
                    }
                }

                return candidates.Count == 0
                    ? EmptyCandidates
                    : new ReadOnlyCollection<DataLinkCandidate>(candidates);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("解析 CreateROI 编辑器选源候选失败：{0}", ex.Message);
                return EmptyCandidates;
            }
        }

        private void LoadFromDraft(ProjectNode draftNode)
        {
            _loading = true;
            try
            {
                JObject parameters = draftNode != null ? draftNode.Parameters : null;

                _roiType = ReadInt(parameters, "mROIType", DefaultRoiType);
                _cropImage = ReadBool(parameters, "mCropImage", true);

                string imageRaw = ReadString(parameters, "mImages", string.Empty) ?? string.Empty;
                LoadImageField(
                    imageRaw,
                    out _imageMode,
                    out _imageLiteralText,
                    out _imageLinkExpression,
                    out _imageUnconfigured);

                string coordRaw = ReadString(parameters, "mCoordName", LinkSentinel) ?? LinkSentinel;
                LoadCoordField(
                    coordRaw,
                    out _coordMode,
                    out _coordLiteralText,
                    out _coordLinkExpression,
                    out _coordUnconfigured);

                string centreXRaw = ReadString(parameters, "mCentreX", LinkSentinel) ?? LinkSentinel;
                LoadCentreField(
                    centreXRaw,
                    out _centreXMode,
                    out _centreXLiteralText,
                    out _centreXLinkExpression,
                    out _centreXUnconfigured);

                string centreYRaw = ReadString(parameters, "mCentreY", LinkSentinel) ?? LinkSentinel;
                LoadCentreField(
                    centreYRaw,
                    out _centreYMode,
                    out _centreYLiteralText,
                    out _centreYLinkExpression,
                    out _centreYUnconfigured);

                JObject circle = ReadObject(parameters, "mIntCircle");
                _circleCenterXText = ReadNumberText(circle, new[] { "CenterX", "centerX" }, "0");
                _circleCenterYText = ReadNumberText(circle, new[] { "CenterY", "centerY" }, "0");
                _circleRadiusText = ReadNumberText(circle, new[] { "Radius", "radius" }, "0");

                JObject rect2 = ReadObject(parameters, "mIntRect2");
                _rect2CenterXText = ReadNumberText(rect2, new[] { "CenterX", "centerX", "MidC", "midC" }, "0");
                _rect2CenterYText = ReadNumberText(rect2, new[] { "CenterY", "centerY", "MidR", "midR" }, "0");
                _rect2PhiText = ReadNumberText(rect2, new[] { "Phi", "phi" }, "0");
                _rect2Length1Text = ReadNumberText(rect2, new[] { "Length1", "length1" }, "0");
                _rect2Length2Text = ReadNumberText(rect2, new[] { "Length2", "length2" }, "0");

                JObject rect1 = ReadObject(parameters, "mIntRect1");
                _rect1Row1Text = ReadNumberText(rect1, new[] { "Row1", "row1" }, "0");
                _rect1Col1Text = ReadNumberText(rect1, new[] { "Col1", "col1", "Column1", "column1" }, "0");
                _rect1Row2Text = ReadNumberText(rect1, new[] { "Row2", "row2" }, "0");
                _rect1Col2Text = ReadNumberText(rect1, new[] { "Col2", "col2", "Column2", "column2" }, "0");

                JObject annulus = ReadObject(parameters, "mIntAnnulus");
                _annulusCenterXText = ReadNumberText(annulus, new[] { "CenterX", "centerX" }, "0");
                _annulusCenterYText = ReadNumberText(annulus, new[] { "CenterY", "centerY" }, "0");
                _annulusInnerRadiusText = ReadNumberText(annulus, new[] { "InnerRadius", "innerRadius" }, "0");
                _annulusOuterRadiusText = ReadNumberText(annulus, new[] { "OuterRadius", "outerRadius" }, "0");

                JObject line = ReadObject(parameters, "mIntLine");
                _lineStartRowText = ReadNumberText(line, new[] { "StartRow", "startRow" }, "0");
                _lineStartColText = ReadNumberText(line, new[] { "StartCol", "startCol", "StartColumn", "startColumn" }, "0");
                _lineEndRowText = ReadNumberText(line, new[] { "EndRow", "endRow" }, "0");
                _lineEndColText = ReadNumberText(line, new[] { "EndCol", "endCol", "EndColumn", "endColumn" }, "0");

                JObject point = ReadObject(parameters, "mIntPoint");
                _pointRowText = ReadNumberText(point, new[] { "Row", "row" }, "0");
                _pointColText = ReadNumberText(point, new[] { "Col", "col", "Column", "column" }, "0");

                _canvasSyncText = DefaultCanvasSyncText;
            }
            finally
            {
                _loading = false;
            }
        }

        private void ApplyShapeGeometryFields(RoiShape shape)
        {
            CircleRoiShape circle = shape as CircleRoiShape;
            if (circle != null)
            {
                _roiType = 1;
                _circleCenterXText = FormatNumber(circle.CenterColumnPx);
                _circleCenterYText = FormatNumber(circle.CenterRowPx);
                _circleRadiusText = FormatNumber(circle.RadiusPx);
                return;
            }

            Rectangle2RoiShape rectangle2 = shape as Rectangle2RoiShape;
            if (rectangle2 != null)
            {
                _roiType = 0;
                _rect2CenterXText = FormatNumber(rectangle2.CenterColumnPx);
                _rect2CenterYText = FormatNumber(rectangle2.CenterRowPx);
                _rect2PhiText = FormatNumber(rectangle2.PhiRad);
                _rect2Length1Text = FormatNumber(rectangle2.HalfLength1Px);
                _rect2Length2Text = FormatNumber(rectangle2.HalfLength2Px);
                return;
            }

            Rectangle1RoiShape rectangle1 = shape as Rectangle1RoiShape;
            if (rectangle1 != null)
            {
                _roiType = 2;
                _rect1Row1Text = FormatNumber(rectangle1.Row1Px);
                _rect1Col1Text = FormatNumber(rectangle1.Column1Px);
                _rect1Row2Text = FormatNumber(rectangle1.Row2Px);
                _rect1Col2Text = FormatNumber(rectangle1.Column2Px);
                return;
            }

            AnnulusRoiShape annulus = shape as AnnulusRoiShape;
            if (annulus != null)
            {
                _roiType = 3;
                _annulusCenterXText = FormatNumber(annulus.CenterColumnPx);
                _annulusCenterYText = FormatNumber(annulus.CenterRowPx);
                _annulusInnerRadiusText = FormatNumber(annulus.InnerRadiusPx);
                _annulusOuterRadiusText = FormatNumber(annulus.OuterRadiusPx);
                return;
            }

            LineRoiShape line = shape as LineRoiShape;
            if (line != null)
            {
                _roiType = 4;
                _lineStartRowText = FormatNumber(line.StartRowPx);
                _lineStartColText = FormatNumber(line.StartColumnPx);
                _lineEndRowText = FormatNumber(line.EndRowPx);
                _lineEndColText = FormatNumber(line.EndColumnPx);
                return;
            }

            PointRoiShape point = shape as PointRoiShape;
            if (point != null)
            {
                _roiType = 5;
                _pointRowText = FormatNumber(point.RowPx);
                _pointColText = FormatNumber(point.ColumnPx);
                return;
            }

            throw new ArgumentException("不支持的 ROI 几何形状：" + shape.GetType().Name, nameof(shape));
        }

        private void SyncBasicFields(ProjectNode draftNode)
        {
            JObject parameters = EnsureParameters(draftNode);
            parameters["mImages"] = EffectiveLinkValue(
                _imageMode, _imageLiteralText, _imageLinkExpression, _imageUnconfigured);
            parameters["mCoordName"] = EffectiveLinkValue(
                _coordMode, _coordLiteralText, _coordLinkExpression, _coordUnconfigured);
            parameters["mROIType"] = _roiType;
            parameters["mCropImage"] = _cropImage;
            parameters["mCentreX"] = EffectiveLinkValue(
                _centreXMode, _centreXLiteralText, _centreXLinkExpression, _centreXUnconfigured);
            parameters["mCentreY"] = EffectiveLinkValue(
                _centreYMode, _centreYLiteralText, _centreYLinkExpression, _centreYUnconfigured);
        }

        private void SyncActiveGeometry(ProjectNode draftNode, bool lenient)
        {
            JObject parameters = EnsureParameters(draftNode);
            switch (_roiType)
            {
                case 0:
                {
                    JObject existing = ReadObject(parameters, "mIntRect2");
                    JObject target = existing != null ? (JObject)existing.DeepClone() : new JObject();
                    bool modified = false;
                    modified = WriteNumber(target, "CenterX", _rect2CenterXText, lenient) || modified;
                    modified = WriteNumber(target, "CenterY", _rect2CenterYText, lenient) || modified;
                    modified = WriteNumber(target, "Phi", _rect2PhiText, lenient) || modified;
                    modified = WriteNumber(target, "Length1", _rect2Length1Text, lenient) || modified;
                    modified = WriteNumber(target, "Length2", _rect2Length2Text, lenient) || modified;
                    if (modified || existing != null)
                    {
                        parameters["mIntRect2"] = target;
                    }

                    break;
                }

                case 1:
                {
                    JObject existing = ReadObject(parameters, "mIntCircle");
                    JObject target = existing != null ? (JObject)existing.DeepClone() : new JObject();
                    bool modified = false;
                    modified = WriteNumber(target, "CenterX", _circleCenterXText, lenient) || modified;
                    modified = WriteNumber(target, "CenterY", _circleCenterYText, lenient) || modified;
                    modified = WriteNumber(target, "Radius", _circleRadiusText, lenient) || modified;
                    if (modified || existing != null)
                    {
                        parameters["mIntCircle"] = target;
                    }

                    break;
                }

                case 2:
                {
                    JObject existing = ReadObject(parameters, "mIntRect1");
                    JObject target = existing != null ? (JObject)existing.DeepClone() : new JObject();
                    bool modified = false;
                    modified = WriteNumber(target, "Row1", _rect1Row1Text, lenient) || modified;
                    modified = WriteNumber(target, "Col1", _rect1Col1Text, lenient) || modified;
                    modified = WriteNumber(target, "Row2", _rect1Row2Text, lenient) || modified;
                    modified = WriteNumber(target, "Col2", _rect1Col2Text, lenient) || modified;
                    if (modified || existing != null)
                    {
                        parameters["mIntRect1"] = target;
                    }

                    break;
                }

                case 3:
                {
                    JObject existing = ReadObject(parameters, "mIntAnnulus");
                    JObject target = existing != null ? (JObject)existing.DeepClone() : new JObject();
                    bool modified = false;
                    modified = WriteNumber(target, "CenterX", _annulusCenterXText, lenient) || modified;
                    modified = WriteNumber(target, "CenterY", _annulusCenterYText, lenient) || modified;
                    modified = WriteNumber(target, "InnerRadius", _annulusInnerRadiusText, lenient) || modified;
                    modified = WriteNumber(target, "OuterRadius", _annulusOuterRadiusText, lenient) || modified;
                    if (modified || existing != null)
                    {
                        parameters["mIntAnnulus"] = target;
                    }

                    break;
                }

                case 4:
                {
                    JObject existing = ReadObject(parameters, "mIntLine");
                    JObject target = existing != null ? (JObject)existing.DeepClone() : new JObject();
                    bool modified = false;
                    modified = WriteNumber(target, "StartRow", _lineStartRowText, lenient) || modified;
                    modified = WriteNumber(target, "StartCol", _lineStartColText, lenient) || modified;
                    modified = WriteNumber(target, "EndRow", _lineEndRowText, lenient) || modified;
                    modified = WriteNumber(target, "EndCol", _lineEndColText, lenient) || modified;
                    if (modified || existing != null)
                    {
                        parameters["mIntLine"] = target;
                    }

                    break;
                }

                case 5:
                {
                    JObject existing = ReadObject(parameters, "mIntPoint");
                    JObject target = existing != null ? (JObject)existing.DeepClone() : new JObject();
                    bool modified = false;
                    modified = WriteNumber(target, "Row", _pointRowText, lenient) || modified;
                    modified = WriteNumber(target, "Col", _pointColText, lenient) || modified;
                    if (modified || existing != null)
                    {
                        parameters["mIntPoint"] = target;
                    }

                    break;
                }

                default:
                    break;
            }
        }

        private List<OperatorEditorValidationIssue> BuildValidationIssues()
        {
            var issues = new List<OperatorEditorValidationIssue>();

            string imageValue = EffectiveLinkValue(
                _imageMode, _imageLiteralText, _imageLinkExpression, _imageUnconfigured);
            if (string.IsNullOrWhiteSpace(imageValue) || IsLinkSentinel(imageValue))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mImages", "basic", "CREATE_ROI_IMAGE_REQUIRED", "输入图像链接不能为空。"));
            }
            else if (!IsNodePortLink(imageValue))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mImages", "basic", "CREATE_ROI_IMAGE_LINK_INVALID",
                    "输入图像必须引用上游图像输出端口（如 节点:Image 或 @节点ID:Image）。"));
            }

            string coordValue = EffectiveLinkValue(
                _coordMode, _coordLiteralText, _coordLinkExpression, _coordUnconfigured);
            if (!string.IsNullOrWhiteSpace(coordValue) && !IsLinkSentinel(coordValue) && !IsAnyLinkExpression(coordValue))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mCoordName", "basic", "CREATE_ROI_COORD_LINK_INVALID",
                    "位置修正链接格式无效（应为 节点:端口、@节点ID:端口 或 $变量）。"));
            }

            if (!IsSupportedRoiType(_roiType))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mROIType", "basic", "CREATE_ROI_TYPE_UNSUPPORTED",
                    "不支持的 ROI 类型：" + _roiType.ToString(CultureInfo.InvariantCulture) + "。"));
            }

            if (SupportsCentreOverride(_roiType))
            {
                string centreXError = ValidateCentreValue(_centreXMode, _centreXLiteralText, _centreXLinkExpression);
                if (centreXError != null)
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        "mCentreX", "basic", "CREATE_ROI_CENTRE_X_INVALID", "动态中心 X " + centreXError));
                }

                string centreYError = ValidateCentreValue(_centreYMode, _centreYLiteralText, _centreYLinkExpression);
                if (centreYError != null)
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        "mCentreY", "basic", "CREATE_ROI_CENTRE_Y_INVALID", "动态中心 Y " + centreYError));
                }
            }

            switch (_roiType)
            {
                case 0:
                    ValidateRect2(issues);
                    break;
                case 1:
                    ValidateCircle(issues);
                    break;
                case 2:
                    ValidateRect1(issues);
                    break;
                case 3:
                    ValidateAnnulus(issues);
                    break;
                case 4:
                    ValidateLine(issues);
                    break;
                case 5:
                    ValidatePoint(issues);
                    break;
                default:
                    break;
            }

            return issues;
        }

        private void ValidateCircle(List<OperatorEditorValidationIssue> issues)
        {
            AddFiniteGeometryIssue(
                issues, _circleCenterXText, "mIntCircle.CenterX", "CREATE_ROI_CIRCLE_CENTER_INVALID", "圆心 X 必须为有限数值（px）。");
            AddFiniteGeometryIssue(
                issues, _circleCenterYText, "mIntCircle.CenterY", "CREATE_ROI_CIRCLE_CENTER_INVALID", "圆心 Y 必须为有限数值（px）。");
            double radius;
            if (!TryParseFinite(_circleRadiusText, out radius) || radius <= 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntCircle.Radius", "geometry", "CREATE_ROI_CIRCLE_RADIUS_INVALID", "圆半径必须为大于 0 的有限数值（px）。"));
            }
        }

        private void ValidateRect2(List<OperatorEditorValidationIssue> issues)
        {
            AddFiniteGeometryIssue(
                issues, _rect2CenterXText, "mIntRect2.CenterX", "CREATE_ROI_RECT2_CENTER_INVALID", "旋转矩形中心 X 必须为有限数值（px）。");
            AddFiniteGeometryIssue(
                issues, _rect2CenterYText, "mIntRect2.CenterY", "CREATE_ROI_RECT2_CENTER_INVALID", "旋转矩形中心 Y 必须为有限数值（px）。");
            double phi;
            if (!TryParseFinite(_rect2PhiText, out phi))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntRect2.Phi", "geometry", "CREATE_ROI_RECT2_PHI_INVALID", "旋转角必须为有限数值（rad）。"));
            }

            double length1;
            if (!TryParseFinite(_rect2Length1Text, out length1) || length1 <= 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntRect2.Length1", "geometry", "CREATE_ROI_RECT2_LENGTH_INVALID", "半长 1 必须为大于 0 的有限数值（px）。"));
            }

            double length2;
            if (!TryParseFinite(_rect2Length2Text, out length2) || length2 <= 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntRect2.Length2", "geometry", "CREATE_ROI_RECT2_LENGTH_INVALID", "半长 2 必须为大于 0 的有限数值（px）。"));
            }
        }

        private void ValidateRect1(List<OperatorEditorValidationIssue> issues)
        {
            double row1;
            bool row1Valid = TryParseFinite(_rect1Row1Text, out row1);
            if (!row1Valid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntRect1.Row1", "geometry", "CREATE_ROI_RECT1_COORD_INVALID", "矩形 Row1 必须为有限数值（px）。"));
            }

            double col1;
            bool col1Valid = TryParseFinite(_rect1Col1Text, out col1);
            if (!col1Valid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntRect1.Col1", "geometry", "CREATE_ROI_RECT1_COORD_INVALID", "矩形 Col1 必须为有限数值（px）。"));
            }

            double row2;
            bool row2Valid = TryParseFinite(_rect1Row2Text, out row2);
            if (!row2Valid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntRect1.Row2", "geometry", "CREATE_ROI_RECT1_COORD_INVALID", "矩形 Row2 必须为有限数值（px）。"));
            }
            else if (row1Valid && row2 <= row1)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntRect1.Row2", "geometry", "CREATE_ROI_RECT1_RANGE_INVALID", "矩形 Row2 必须严格大于 Row1。"));
            }

            double col2;
            bool col2Valid = TryParseFinite(_rect1Col2Text, out col2);
            if (!col2Valid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntRect1.Col2", "geometry", "CREATE_ROI_RECT1_COORD_INVALID", "矩形 Col2 必须为有限数值（px）。"));
            }
            else if (col1Valid && col2 <= col1)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntRect1.Col2", "geometry", "CREATE_ROI_RECT1_RANGE_INVALID", "矩形 Col2 必须严格大于 Col1。"));
            }
        }

        private void ValidateAnnulus(List<OperatorEditorValidationIssue> issues)
        {
            AddFiniteGeometryIssue(
                issues, _annulusCenterXText, "mIntAnnulus.CenterX", "CREATE_ROI_ANNULUS_CENTER_INVALID", "圆环中心 X 必须为有限数值（px）。");
            AddFiniteGeometryIssue(
                issues, _annulusCenterYText, "mIntAnnulus.CenterY", "CREATE_ROI_ANNULUS_CENTER_INVALID", "圆环中心 Y 必须为有限数值（px）。");
            double inner;
            bool innerValid = TryParseFinite(_annulusInnerRadiusText, out inner) && inner >= 0.0;
            if (!innerValid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntAnnulus.InnerRadius", "geometry", "CREATE_ROI_ANNULUS_RADIUS_INVALID", "内半径必须为大于等于 0 的有限数值（px）。"));
            }

            double outer;
            bool outerValid = TryParseFinite(_annulusOuterRadiusText, out outer) && outer > 0.0;
            if (!outerValid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntAnnulus.OuterRadius", "geometry", "CREATE_ROI_ANNULUS_RADIUS_INVALID", "外半径必须为大于 0 的有限数值（px）。"));
            }
            else if (innerValid && outer <= inner)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntAnnulus.OuterRadius", "geometry", "CREATE_ROI_ANNULUS_RADIUS_INVALID", "外半径必须严格大于内半径（px）。"));
            }
        }

        private void ValidateLine(List<OperatorEditorValidationIssue> issues)
        {
            double startRow;
            double startCol;
            double endRow;
            double endCol;
            bool startRowValid = TryParseFinite(_lineStartRowText, out startRow);
            if (!startRowValid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntLine.StartRow", "geometry", "CREATE_ROI_LINE_COORD_INVALID", "线段起点行必须为有限数值（px）。"));
            }

            bool startColValid = TryParseFinite(_lineStartColText, out startCol);
            if (!startColValid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntLine.StartCol", "geometry", "CREATE_ROI_LINE_COORD_INVALID", "线段起点列必须为有限数值（px）。"));
            }

            bool endRowValid = TryParseFinite(_lineEndRowText, out endRow);
            if (!endRowValid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntLine.EndRow", "geometry", "CREATE_ROI_LINE_COORD_INVALID", "线段终点行必须为有限数值（px）。"));
            }

            bool endColValid = TryParseFinite(_lineEndColText, out endCol);
            if (!endColValid)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntLine.EndCol", "geometry", "CREATE_ROI_LINE_COORD_INVALID", "线段终点列必须为有限数值（px）。"));
            }

            if (startRowValid && startColValid && endRowValid && endColValid
                && startRow == endRow && startCol == endCol)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mIntLine.EndRow", "geometry", "CREATE_ROI_LINE_DEGENERATE", "线段起点与终点不能重合。"));
            }
        }

        private void ValidatePoint(List<OperatorEditorValidationIssue> issues)
        {
            AddFiniteGeometryIssue(
                issues, _pointRowText, "mIntPoint.Row", "CREATE_ROI_POINT_COORD_INVALID", "点行坐标必须为有限数值（px）。");
            AddFiniteGeometryIssue(
                issues, _pointColText, "mIntPoint.Col", "CREATE_ROI_POINT_COORD_INVALID", "点列坐标必须为有限数值（px）。");
        }

        private static void AddFiniteGeometryIssue(
            List<OperatorEditorValidationIssue> issues,
            string text,
            string fieldKey,
            string errorCode,
            string message)
        {
            double value;
            if (!TryParseFinite(text, out value))
            {
                issues.Add(OperatorEditorValidationIssue.Error(fieldKey, "geometry", errorCode, message));
            }
        }

        private void ClearAllGeometryErrors()
        {
            var keys = new List<string>();
            foreach (KeyValuePair<string, OperatorEditorValidationIssue> pair in _fieldErrors)
            {
                if (IsGeometryFieldKey(pair.Key))
                {
                    keys.Add(pair.Key);
                }
            }

            for (int i = 0; i < keys.Count; i++)
            {
                _fieldErrors.Remove(keys[i]);
            }
        }

        private static bool IsGeometryFieldKey(string fieldKey)
        {
            if (string.IsNullOrEmpty(fieldKey))
            {
                return false;
            }

            for (int roiType = 0; roiType <= 5; roiType++)
            {
                string prefix = GeometryObjectKey(roiType) + ".";
                if (fieldKey.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private void ApplyErrorsToViews()
        {
            Dictionary<string, string> messages = null;
            if (_fieldErrors.Count > 0)
            {
                messages = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, OperatorEditorValidationIssue> pair in _fieldErrors)
                {
                    messages[pair.Key] = pair.Value.Message;
                }
            }

            _basicView.ApplyValidation(messages);
            _geometryView.ApplyValidation(messages);
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(CreateRoiOperatorEditorViewModel));
            }
        }

        private string ResolveShapeId()
        {
            if (!string.IsNullOrWhiteSpace(_context.NodeName))
            {
                return _context.NodeName;
            }

            if (!string.IsNullOrWhiteSpace(_context.NodeId))
            {
                return _context.NodeId;
            }

            return "CreateROI";
        }

        private RoiTypeOption FindOption(int roiType)
        {
            for (int i = 0; i < _roiTypeOptions.Count; i++)
            {
                if (_roiTypeOptions[i].RoiType == roiType)
                {
                    return _roiTypeOptions[i];
                }
            }

            return null;
        }

        private static string DescribeShapeKey(int roiType)
        {
            switch (roiType)
            {
                case 0:
                    return "Rectangle2";
                case 1:
                    return "Circle";
                case 2:
                    return "Rectangle1";
                case 3:
                    return "Annulus";
                case 4:
                    return "Line";
                case 5:
                    return "Point";
                default:
                    return "Unknown";
            }
        }

        private static string GeometryObjectKey(int roiType)
        {
            switch (roiType)
            {
                case 0:
                    return "mIntRect2";
                case 1:
                    return "mIntCircle";
                case 2:
                    return "mIntRect1";
                case 3:
                    return "mIntAnnulus";
                case 4:
                    return "mIntLine";
                case 5:
                    return "mIntPoint";
                default:
                    return null;
            }
        }

        private static string DescribeShape(RoiShape shape)
        {
            CircleRoiShape circle = shape as CircleRoiShape;
            if (circle != null)
            {
                return "圆（中心 X=" + FormatDisplay(circle.CenterColumnPx)
                    + "，Y=" + FormatDisplay(circle.CenterRowPx)
                    + "，半径 " + FormatDisplay(circle.RadiusPx) + " px）";
            }

            Rectangle2RoiShape rectangle2 = shape as Rectangle2RoiShape;
            if (rectangle2 != null)
            {
                return "旋转矩形（中心 X=" + FormatDisplay(rectangle2.CenterColumnPx)
                    + "，Y=" + FormatDisplay(rectangle2.CenterRowPx)
                    + "，Phi=" + FormatDisplay(rectangle2.PhiRad) + " rad）";
            }

            Rectangle1RoiShape rectangle1 = shape as Rectangle1RoiShape;
            if (rectangle1 != null)
            {
                return "轴对齐矩形（行 " + FormatDisplay(rectangle1.Row1Px) + "–" + FormatDisplay(rectangle1.Row2Px)
                    + "，列 " + FormatDisplay(rectangle1.Column1Px) + "–" + FormatDisplay(rectangle1.Column2Px) + " px）";
            }

            AnnulusRoiShape annulus = shape as AnnulusRoiShape;
            if (annulus != null)
            {
                return "圆环（中心 X=" + FormatDisplay(annulus.CenterColumnPx)
                    + "，Y=" + FormatDisplay(annulus.CenterRowPx)
                    + "，内径 " + FormatDisplay(annulus.InnerRadiusPx)
                    + "，外径 " + FormatDisplay(annulus.OuterRadiusPx) + " px）";
            }

            LineRoiShape line = shape as LineRoiShape;
            if (line != null)
            {
                return "线段（(" + FormatDisplay(line.StartColumnPx) + "," + FormatDisplay(line.StartRowPx)
                    + ") → (" + FormatDisplay(line.EndColumnPx) + "," + FormatDisplay(line.EndRowPx) + ") px）";
            }

            PointRoiShape point = shape as PointRoiShape;
            if (point != null)
            {
                return "点（行 " + FormatDisplay(point.RowPx) + "，列 " + FormatDisplay(point.ColumnPx) + " px）";
            }

            return shape.Kind.ToString();
        }

        private static string DescribeTrialState(OperatorEditorTrialSnapshot snapshot)
        {
            switch (snapshot.NodeState)
            {
                case StudioNodeRunState.Ok:
                {
                    int width;
                    int height;
                    if (snapshot.NodePortValues != null
                        && TryGetPortInt(snapshot.NodePortValues, PlatformFlowPorts.Width, out width)
                        && TryGetPortInt(snapshot.NodePortValues, PlatformFlowPorts.Height, out height))
                    {
                        return "试算成功：裁剪图 " + width.ToString(CultureInfo.InvariantCulture)
                            + " × " + height.ToString(CultureInfo.InvariantCulture) + " px。";
                    }

                    return "试算成功。";
                }

                case StudioNodeRunState.Canceled:
                    return "试算已取消。";
                case StudioNodeRunState.Skipped:
                    return "试算未执行：节点已跳过。";
                case StudioNodeRunState.Disabled:
                    return "试算未执行：节点已禁用。";
                default:
                    return string.IsNullOrWhiteSpace(snapshot.Message) ? "试算失败。" : "试算失败：" + snapshot.Message;
            }
        }

        private static bool TryGetPortInt(IReadOnlyDictionary<string, object> values, string key, out int value)
        {
            value = 0;
            object raw;
            if (values == null || !values.TryGetValue(key, out raw) || raw == null)
            {
                return false;
            }

            if (raw is int)
            {
                value = (int)raw;
                return true;
            }

            if (raw is long)
            {
                long longValue = (long)raw;
                if (longValue >= int.MinValue && longValue <= int.MaxValue)
                {
                    value = (int)longValue;
                    return true;
                }
            }

            if (raw is short || raw is byte)
            {
                value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
                return true;
            }

            return false;
        }

        private static void LoadImageField(
            string raw,
            out ParameterValueMode mode,
            out string literalText,
            out string linkExpression,
            out string unconfiguredValue)
        {
            string text = (raw ?? string.Empty).Trim();
            literalText = string.Empty;
            linkExpression = string.Empty;
            if (text.Length == 0)
            {
                mode = ParameterValueMode.Link;
                unconfiguredValue = string.Empty;
                return;
            }

            if (IsLinkSentinel(text))
            {
                mode = ParameterValueMode.Link;
                unconfiguredValue = text;
                return;
            }

            if (IsAnyLinkExpression(text))
            {
                mode = ParameterValueMode.Link;
                linkExpression = text;
                unconfiguredValue = string.Empty;
                return;
            }

            mode = ParameterValueMode.Literal;
            literalText = text;
            unconfiguredValue = string.Empty;
        }

        private static void LoadCoordField(
            string raw,
            out ParameterValueMode mode,
            out string literalText,
            out string linkExpression,
            out string unconfiguredValue)
        {
            string text = (raw ?? string.Empty).Trim();
            literalText = string.Empty;
            linkExpression = string.Empty;
            if (text.Length == 0)
            {
                mode = ParameterValueMode.Link;
                unconfiguredValue = string.Empty;
                return;
            }

            if (IsLinkSentinel(text))
            {
                mode = ParameterValueMode.Link;
                unconfiguredValue = text;
                return;
            }

            if (IsAnyLinkExpression(text))
            {
                mode = ParameterValueMode.Link;
                linkExpression = text;
                unconfiguredValue = LinkSentinel;
                return;
            }

            mode = ParameterValueMode.Literal;
            literalText = text;
            unconfiguredValue = LinkSentinel;
        }

        private static void LoadCentreField(
            string raw,
            out ParameterValueMode mode,
            out string literalText,
            out string linkExpression,
            out string unconfiguredValue)
        {
            string text = (raw ?? string.Empty).Trim();
            literalText = string.Empty;
            linkExpression = string.Empty;
            if (text.Length == 0)
            {
                mode = ParameterValueMode.Literal;
                unconfiguredValue = string.Empty;
                return;
            }

            if (IsLinkSentinel(text))
            {
                mode = ParameterValueMode.Literal;
                unconfiguredValue = text;
                return;
            }

            if (IsAnyLinkExpression(text))
            {
                mode = ParameterValueMode.Link;
                linkExpression = text;
                unconfiguredValue = LinkSentinel;
                return;
            }

            mode = ParameterValueMode.Literal;
            literalText = text;
            unconfiguredValue = LinkSentinel;
        }

        private static string ValidateCentreValue(ParameterValueMode mode, string literalText, string linkExpression)
        {
            if (mode == ParameterValueMode.Link)
            {
                string expression = (linkExpression ?? string.Empty).Trim();
                if (expression.Length == 0 || IsLinkSentinel(expression))
                {
                    return null;
                }

                return IsAnyLinkExpression(expression)
                    ? null
                    : "必须为有效引用链接（节点:端口、@节点ID:端口 或 $变量），或留空。";
            }

            string literal = (literalText ?? string.Empty).Trim();
            if (literal.Length == 0)
            {
                return null;
            }

            double value;
            return TryParseFinite(literal, out value)
                ? null
                : "必须为有限数值（px），或切换到引用链接模式后填写链接。";
        }

        private static string EffectiveLinkValue(
            ParameterValueMode mode,
            string literalText,
            string linkExpression,
            string unconfiguredValue)
        {
            string trimmed = mode == ParameterValueMode.Link
                ? (linkExpression ?? string.Empty).Trim()
                : (literalText ?? string.Empty).Trim();
            return trimmed.Length == 0 ? (unconfiguredValue ?? string.Empty) : trimmed;
        }

        private static bool IsNodePortLink(string expression)
        {
            string nodeName;
            string portName;
            bool isVariable;
            return DataLinkCandidate.TryParseExpression(expression, out nodeName, out portName, out isVariable) && !isVariable;
        }

        private static bool IsAnyLinkExpression(string expression)
        {
            string nodeName;
            string portName;
            bool isVariable;
            return DataLinkCandidate.TryParseExpression(expression, out nodeName, out portName, out isVariable);
        }

        private static bool IsLinkSentinel(string text)
        {
            string trimmed = (text ?? string.Empty).Trim();
            return string.Equals(trimmed, LinkSentinel, StringComparison.Ordinal)
                || string.Equals(trimmed, LinkSentinelAlternate, StringComparison.Ordinal);
        }

        private static JObject EnsureParameters(ProjectNode draftNode)
        {
            JObject parameters = draftNode.Parameters;
            if (parameters == null)
            {
                parameters = new JObject();
                draftNode.Parameters = parameters;
            }

            return parameters;
        }

        private static JObject ReadObject(JObject parameters, string key)
        {
            if (parameters == null)
            {
                return null;
            }

            JToken token;
            if (!parameters.TryGetValue(key, out token) || token == null || token.Type != JTokenType.Object)
            {
                return null;
            }

            return (JObject)token;
        }

        private static bool HasValue(JObject parameters, string key)
        {
            JToken token;
            return parameters != null
                && parameters.TryGetValue(key, out token)
                && token != null
                && token.Type != JTokenType.Null
                && token.Type != JTokenType.Undefined;
        }

        private static string ReadString(JObject parameters, string key, string fallback)
        {
            if (!HasValue(parameters, key))
            {
                return fallback;
            }

            JToken token;
            parameters.TryGetValue(key, out token);
            JValue value = token as JValue;
            if (value == null || value.Value == null)
            {
                return fallback;
            }

            string text = value.Value as string;
            if (text != null)
            {
                return text;
            }

            IFormattable formattable = value.Value as IFormattable;
            if (formattable != null)
            {
                return formattable.ToString(null, CultureInfo.InvariantCulture);
            }

            return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? fallback;
        }

        private static int ReadInt(JObject parameters, string key, int fallback)
        {
            string text = ReadString(parameters, key, null);
            if (text == null)
            {
                return fallback;
            }

            int value;
            return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private static bool ReadBool(JObject parameters, string key, bool fallback)
        {
            if (!HasValue(parameters, key))
            {
                return fallback;
            }

            JToken token;
            parameters.TryGetValue(key, out token);
            JValue value = token as JValue;
            if (value == null || value.Value == null)
            {
                return fallback;
            }

            if (value.Value is bool)
            {
                return (bool)value.Value;
            }

            string text = Convert.ToString(value.Value, CultureInfo.InvariantCulture);
            bool parsed;
            return text != null && bool.TryParse(text.Trim(), out parsed) ? parsed : fallback;
        }

        private static string ReadNumberText(JObject obj, string[] keys, string fallback)
        {
            if (obj == null || keys == null)
            {
                return fallback;
            }

            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                if (!HasValue(obj, key))
                {
                    continue;
                }

                JToken token;
                obj.TryGetValue(key, out token);
                JValue value = token as JValue;
                if (value == null || value.Value == null)
                {
                    return fallback;
                }

                if (value.Value is double)
                {
                    return ((double)value.Value).ToString("R", CultureInfo.InvariantCulture);
                }

                if (value.Value is float)
                {
                    return ((float)value.Value).ToString("R", CultureInfo.InvariantCulture);
                }

                if (value.Value is decimal)
                {
                    return ((decimal)value.Value).ToString(CultureInfo.InvariantCulture);
                }

                if (value.Value is long || value.Value is int || value.Value is short || value.Value is byte)
                {
                    return Convert.ToInt64(value.Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                }

                string text = Convert.ToString(value.Value, CultureInfo.InvariantCulture);
                return text != null ? text.Trim() : fallback;
            }

            return fallback;
        }

        private static bool WriteNumber(JObject target, string key, string text, bool lenient)
        {
            double value;
            if (!TryParseDouble(text, out value))
            {
                return false;
            }

            if (lenient && !IsFinite(value))
            {
                return false;
            }

            target[key] = value;
            return true;
        }

        private static string FormatNumber(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string FormatDisplay(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static bool TryParseDouble(string text, out double value)
        {
            return double.TryParse(
                (text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseFinite(string text, out double value)
        {
            return TryParseDouble(text, out value) && IsFinite(value);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }
    }
}
