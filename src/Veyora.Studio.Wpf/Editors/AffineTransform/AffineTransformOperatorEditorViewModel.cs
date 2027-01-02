using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Core.Geometry;
using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.Wpf.Editors.AffineTransform
{
    /// <summary>
    /// 仿射变换（<see cref="ToolTypeIds.AffineTransform"/>）算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// 1. 支持刚体起止位姿模式与显式 2×3 矩阵模式；显式模式必填 6 个有限数 <c>matrix</c>，
    ///    切回刚体模式时移除 <c>matrix</c> 与历史别名 <c>mMatrix</c>，使 BindAffineTransform 走刚体分支；
    /// 2. 角度单位明示：<c>mFormR</c> / <c>mToR</c> 落盘恒按处理器约定的 rad；
    ///    Literal 模式支持切 deg/rad 并精确换算（记录界面偏好 mAngleDisplayUnit），Link 模式显式按 rad 解析；
    /// 3. <c>mMapPointX</c> / <c>mMapPointY</c> 为可选待变换点，须同时配置或同时留空/占位；
    /// 4. 节点 Parameters 内未展示的历史保留键原位保留不删除；
    /// 5. 试算只读摘要展示 Matrix（6 元素）与条件输出 OutX/OutY（px）；
    /// 6. 页签视图延迟到 <see cref="Tabs"/> 首次访问时创建，纯逻辑测试无需启动 WPF 界面线程。
    /// </summary>
    public sealed class AffineTransformOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>变换参数页签键。</summary>
        public const string TransformTabKey = "transform";

        /// <summary>待变换点与试算摘要页签键。</summary>
        public const string PointTabKey = "point";

        /// <summary>刚体起止位姿模式键。</summary>
        public const string RigidModeKey = "rigid";

        /// <summary>显式 2×3 矩阵模式键。</summary>
        public const string MatrixModeKey = "matrix";

        /// <summary>刚体起止位姿模式界面显示名。</summary>
        public const string RigidModeDisplayText = "刚体起止位姿";

        /// <summary>显式 2×3 矩阵模式界面显示名。</summary>
        public const string MatrixModeDisplayText = "显式 2×3 矩阵";

        /// <summary>角度展示与输入单位：度。</summary>
        public const string DegreesUnitText = "deg";

        /// <summary>角度展示与输入单位：弧度（处理器落盘约定单位）。</summary>
        public const string RadiansUnitText = "rad";

        /// <summary>未经配置的待变换点占位文本。</summary>
        public const string UnconfiguredPointSentinel = "数据链接";

        /// <summary>界面角度单位偏好键（BindAffineTransform 安全忽略未知键）。</summary>
        public const string AngleDisplayUnitKey = "mAngleDisplayUnit";

        private const string EmptyDisplayText = "—";
        private const double DegreesPerRadian = 180.0 / Math.PI;
        private const double RadiansPerDegree = Math.PI / 180.0;

        private readonly OperatorEditorContext _context;
        private readonly IReadOnlyList<string> _transformModeOptions;
        private readonly IReadOnlyList<string> _angleUnitOptions;
        private readonly IReadOnlyCollection<DataLinkValueKind> _imageKinds;
        private readonly IReadOnlyCollection<DataLinkValueKind> _numberKinds;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<AffineTransformOperatorEditorView> _views = new List<AffineTransformOperatorEditorView>();

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private List<DataLinkCandidate> _imageCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _formXCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _formYCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _formRCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _toXCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _toYCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _toRCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _mapPointXCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _mapPointYCandidates = new List<DataLinkCandidate>();

        private bool _isMatrixMode;
        private string _imageLink = string.Empty;

        private ParameterValueMode _formXMode = ParameterValueMode.Literal;
        private string _formXLiteral = "0";
        private string _formXLink = string.Empty;

        private ParameterValueMode _formYMode = ParameterValueMode.Literal;
        private string _formYLiteral = "0";
        private string _formYLink = string.Empty;

        private ParameterValueMode _toXMode = ParameterValueMode.Literal;
        private string _toXLiteral = "0";
        private string _toXLink = string.Empty;

        private ParameterValueMode _toYMode = ParameterValueMode.Literal;
        private string _toYLiteral = "0";
        private string _toYLink = string.Empty;

        private readonly AngleSlot _formRSlot = new AngleSlot();
        private readonly AngleSlot _toRSlot = new AngleSlot();
        private string _angleDisplayUnit = RadiansUnitText;

        private string _matrixM00 = "1";
        private string _matrixM01 = "0";
        private string _matrixM02 = "0";
        private string _matrixM10 = "0";
        private string _matrixM11 = "1";
        private string _matrixM12 = "0";

        private ParameterValueMode _mapPointXMode = ParameterValueMode.Literal;
        private string _mapPointXLiteral = string.Empty;
        private string _mapPointXLink = string.Empty;

        private ParameterValueMode _mapPointYMode = ParameterValueMode.Literal;
        private string _mapPointYLiteral = string.Empty;
        private string _mapPointYLink = string.Empty;

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _trialMatrixText = EmptyDisplayText;
        private string _outXText = EmptyDisplayText;
        private string _outYText = EmptyDisplayText;

        private bool _suppressNotifications;
        private int _disposedFlag;

        /// <summary>初始化仿射变换编辑器视图模型并从草稿节点加载当前参数。</summary>
        /// <param name="context">编辑器初始化上下文（只操作其深拷贝草稿节点）。</param>
        public AffineTransformOperatorEditorViewModel(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _draft = context.DraftNode;
            _transformModeOptions = new ReadOnlyCollection<string>(new[] { RigidModeDisplayText, MatrixModeDisplayText });
            _angleUnitOptions = new ReadOnlyCollection<string>(new[] { RadiansUnitText, DegreesUnitText });
            _imageKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Image });
            _numberKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Number });
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.AffineTransform; }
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

        /// <summary>变换模式下拉候选项（刚体起止位姿 / 显式 2×3 矩阵）。</summary>
        public IReadOnlyList<string> TransformModeOptions
        {
            get { return _transformModeOptions; }
        }

        /// <summary>角度输入单位下拉候选项（rad / deg）。</summary>
        public IReadOnlyList<string> AngleUnitOptions
        {
            get { return _angleUnitOptions; }
        }

        /// <summary>是否为显式 2×3 矩阵模式（false 为刚体起止位姿模式）。</summary>
        public bool IsMatrixMode
        {
            get { return _isMatrixMode; }
            set
            {
                if (SetField(ref _isMatrixMode, value, nameof(IsMatrixMode)))
                {
                    RaiseModeDerivedProperties();
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>是否为刚体起止位姿模式。</summary>
        public bool IsRigidMode
        {
            get { return !_isMatrixMode; }
        }

        /// <summary>当前变换模式键（rigid / matrix）。</summary>
        public string TransformMode
        {
            get { return _isMatrixMode ? MatrixModeKey : RigidModeKey; }
            set
            {
                if (string.Equals(value, MatrixModeKey, StringComparison.OrdinalIgnoreCase))
                {
                    IsMatrixMode = true;
                }
                else if (string.Equals(value, RigidModeKey, StringComparison.OrdinalIgnoreCase))
                {
                    IsMatrixMode = false;
                }
            }
        }

        /// <summary>变换模式下拉选中项（界面显示文本）。</summary>
        public string SelectedTransformModeDisplay
        {
            get { return _isMatrixMode ? MatrixModeDisplayText : RigidModeDisplayText; }
            set
            {
                if (string.Equals(value, MatrixModeDisplayText, StringComparison.Ordinal))
                {
                    IsMatrixMode = true;
                }
                else if (string.Equals(value, RigidModeDisplayText, StringComparison.Ordinal))
                {
                    IsMatrixMode = false;
                }
            }
        }

        /// <summary>角度输入展示单位（deg / rad）；切换时做精确无损换算，落盘恒按 rad。</summary>
        public string AngleDisplayUnit
        {
            get { return _angleDisplayUnit; }
            set
            {
                string normalized = NormalizeAngleUnit(value);
                if (string.Equals(_angleDisplayUnit, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                ConvertAngleSlotForUnitChange(_formRSlot, _angleDisplayUnit, normalized);
                ConvertAngleSlotForUnitChange(_toRSlot, _angleDisplayUnit, normalized);
                _angleDisplayUnit = normalized;
                OnPropertyChanged(nameof(AngleDisplayUnit));
                OnPropertyChanged(nameof(FormRUnit));
                OnPropertyChanged(nameof(ToRUnit));
                OnPropertyChanged(nameof(AngleUnitHint));
                OnPropertyChanged(nameof(FormRLiteralText));
                OnPropertyChanged(nameof(ToRLiteralText));
                SyncScalarToDraft();
            }
        }

        /// <summary>mFormR 当前输入/显示单位：Literal 模式随 <see cref="AngleDisplayUnit"/>，Link 模式恒标注 rad。</summary>
        public string FormRUnit
        {
            get { return _formRSlot.Mode == ParameterValueMode.Link ? RadiansUnitText : _angleDisplayUnit; }
        }

        /// <summary>mToR 当前输入/显示单位：Literal 模式随 <see cref="AngleDisplayUnit"/>，Link 模式恒标注 rad。</summary>
        public string ToRUnit
        {
            get { return _toRSlot.Mode == ParameterValueMode.Link ? RadiansUnitText : _angleDisplayUnit; }
        }

        /// <summary>角度单位与落盘约定说明文本。</summary>
        public string AngleUnitHint
        {
            get
            {
                return "角度落盘恒按弧度 rad：直接值当前单位 " + _angleDisplayUnit
                    + "（切换单位时自动精确换算，写回 JSON 恒换算为 rad）；引用链接值由处理器按 rad 解析，链接模式显式标注 rad。";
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

        /// <summary>源位姿 X 输入模式（mFormX）。</summary>
        public ParameterValueMode FormXMode
        {
            get { return _formXMode; }
            set
            {
                if (SetField(ref _formXMode, value, nameof(FormXMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>源位姿 X 直接值文本（单位 px）。</summary>
        public string FormXLiteralText
        {
            get { return _formXLiteral; }
            set
            {
                if (SetField(ref _formXLiteral, value ?? string.Empty, nameof(FormXLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>源位姿 X 引用链接表达式。</summary>
        public string FormXLinkExpression
        {
            get { return _formXLink; }
            set
            {
                if (SetField(ref _formXLink, value ?? string.Empty, nameof(FormXLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>源位姿 Y 输入模式（mFormY）。</summary>
        public ParameterValueMode FormYMode
        {
            get { return _formYMode; }
            set
            {
                if (SetField(ref _formYMode, value, nameof(FormYMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>源位姿 Y 直接值文本（单位 px）。</summary>
        public string FormYLiteralText
        {
            get { return _formYLiteral; }
            set
            {
                if (SetField(ref _formYLiteral, value ?? string.Empty, nameof(FormYLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>源位姿 Y 引用链接表达式。</summary>
        public string FormYLinkExpression
        {
            get { return _formYLink; }
            set
            {
                if (SetField(ref _formYLink, value ?? string.Empty, nameof(FormYLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>源角度输入模式（mFormR，落盘恒为 rad）。</summary>
        public ParameterValueMode FormRMode
        {
            get { return _formRSlot.Mode; }
            set
            {
                if (SetField(ref _formRSlot.Mode, value, nameof(FormRMode)))
                {
                    OnPropertyChanged(nameof(FormRUnit));
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>源角度直接值文本（按 <see cref="AngleDisplayUnit"/> 解释，落盘换算为 rad）。</summary>
        public string FormRLiteralText
        {
            get { return _formRSlot.Literal; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_formRSlot.Literal, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _formRSlot.Literal = normalized;
                ClearAngleCache(_formRSlot);
                OnPropertyChanged(nameof(FormRLiteralText));
                SyncScalarToDraft();
            }
        }

        /// <summary>源角度引用链接表达式（处理器按 rad 解析）。</summary>
        public string FormRLinkExpression
        {
            get { return _formRSlot.Link; }
            set
            {
                if (SetField(ref _formRSlot.Link, value ?? string.Empty, nameof(FormRLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>目标位姿 X 输入模式（mToX）。</summary>
        public ParameterValueMode ToXMode
        {
            get { return _toXMode; }
            set
            {
                if (SetField(ref _toXMode, value, nameof(ToXMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>目标位姿 X 直接值文本（单位 px）。</summary>
        public string ToXLiteralText
        {
            get { return _toXLiteral; }
            set
            {
                if (SetField(ref _toXLiteral, value ?? string.Empty, nameof(ToXLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>目标位姿 X 引用链接表达式。</summary>
        public string ToXLinkExpression
        {
            get { return _toXLink; }
            set
            {
                if (SetField(ref _toXLink, value ?? string.Empty, nameof(ToXLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>目标位姿 Y 输入模式（mToY）。</summary>
        public ParameterValueMode ToYMode
        {
            get { return _toYMode; }
            set
            {
                if (SetField(ref _toYMode, value, nameof(ToYMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>目标位姿 Y 直接值文本（单位 px）。</summary>
        public string ToYLiteralText
        {
            get { return _toYLiteral; }
            set
            {
                if (SetField(ref _toYLiteral, value ?? string.Empty, nameof(ToYLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>目标位姿 Y 引用链接表达式。</summary>
        public string ToYLinkExpression
        {
            get { return _toYLink; }
            set
            {
                if (SetField(ref _toYLink, value ?? string.Empty, nameof(ToYLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>目标角度输入模式（mToR，落盘恒为 rad）。</summary>
        public ParameterValueMode ToRMode
        {
            get { return _toRSlot.Mode; }
            set
            {
                if (SetField(ref _toRSlot.Mode, value, nameof(ToRMode)))
                {
                    OnPropertyChanged(nameof(ToRUnit));
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>目标角度直接值文本（按 <see cref="AngleDisplayUnit"/> 解释，落盘换算为 rad）。</summary>
        public string ToRLiteralText
        {
            get { return _toRSlot.Literal; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_toRSlot.Literal, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _toRSlot.Literal = normalized;
                ClearAngleCache(_toRSlot);
                OnPropertyChanged(nameof(ToRLiteralText));
                SyncScalarToDraft();
            }
        }

        /// <summary>目标角度引用链接表达式（处理器按 rad 解析）。</summary>
        public string ToRLinkExpression
        {
            get { return _toRSlot.Link; }
            set
            {
                if (SetField(ref _toRSlot.Link, value ?? string.Empty, nameof(ToRLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>显式矩阵元素 m00 文本。</summary>
        public string MatrixM00Text
        {
            get { return _matrixM00; }
            set
            {
                if (SetField(ref _matrixM00, value ?? string.Empty, nameof(MatrixM00Text)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>显式矩阵元素 m01 文本。</summary>
        public string MatrixM01Text
        {
            get { return _matrixM01; }
            set
            {
                if (SetField(ref _matrixM01, value ?? string.Empty, nameof(MatrixM01Text)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>显式矩阵元素 m02（X 平移）文本。</summary>
        public string MatrixM02Text
        {
            get { return _matrixM02; }
            set
            {
                if (SetField(ref _matrixM02, value ?? string.Empty, nameof(MatrixM02Text)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>显式矩阵元素 m10 文本。</summary>
        public string MatrixM10Text
        {
            get { return _matrixM10; }
            set
            {
                if (SetField(ref _matrixM10, value ?? string.Empty, nameof(MatrixM10Text)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>显式矩阵元素 m11 文本。</summary>
        public string MatrixM11Text
        {
            get { return _matrixM11; }
            set
            {
                if (SetField(ref _matrixM11, value ?? string.Empty, nameof(MatrixM11Text)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>显式矩阵元素 m12（Y 平移）文本。</summary>
        public string MatrixM12Text
        {
            get { return _matrixM12; }
            set
            {
                if (SetField(ref _matrixM12, value ?? string.Empty, nameof(MatrixM12Text)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>待变换点 X 输入模式（mMapPointX，可选）。</summary>
        public ParameterValueMode MapPointXMode
        {
            get { return _mapPointXMode; }
            set
            {
                if (SetField(ref _mapPointXMode, value, nameof(MapPointXMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>待变换点 X 直接值文本（单位 px）。</summary>
        public string MapPointXLiteralText
        {
            get { return _mapPointXLiteral; }
            set
            {
                if (SetField(ref _mapPointXLiteral, value ?? string.Empty, nameof(MapPointXLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>待变换点 X 引用链接表达式。</summary>
        public string MapPointXLinkExpression
        {
            get { return _mapPointXLink; }
            set
            {
                if (SetField(ref _mapPointXLink, value ?? string.Empty, nameof(MapPointXLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>待变换点 Y 输入模式（mMapPointY，可选）。</summary>
        public ParameterValueMode MapPointYMode
        {
            get { return _mapPointYMode; }
            set
            {
                if (SetField(ref _mapPointYMode, value, nameof(MapPointYMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>待变换点 Y 直接值文本（单位 px）。</summary>
        public string MapPointYLiteralText
        {
            get { return _mapPointYLiteral; }
            set
            {
                if (SetField(ref _mapPointYLiteral, value ?? string.Empty, nameof(MapPointYLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>待变换点 Y 引用链接表达式。</summary>
        public string MapPointYLinkExpression
        {
            get { return _mapPointYLink; }
            set
            {
                if (SetField(ref _mapPointYLink, value ?? string.Empty, nameof(MapPointYLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>按当前有效参数实时构造的 2×3 矩阵只读预览文本（6 元素）。</summary>
        public string MatrixPreviewText
        {
            get
            {
                double[] values;
                if (TryBuildPreviewMatrix(out values))
                {
                    return FormatMatrixValues(values);
                }

                return EmptyDisplayText;
            }
        }

        /// <summary>最近一次试算的 Matrix 输出（6 元素）摘要文本。</summary>
        public string TrialMatrixText
        {
            get { return _trialMatrixText; }
            private set { SetField(ref _trialMatrixText, value ?? EmptyDisplayText, nameof(TrialMatrixText)); }
        }

        /// <summary>最近一次试算的条件输出 OutX 摘要（px）。</summary>
        public string OutXText
        {
            get { return _outXText; }
            private set { SetField(ref _outXText, value ?? EmptyDisplayText, nameof(OutXText)); }
        }

        /// <summary>最近一次试算的条件输出 OutY 摘要（px）。</summary>
        public string OutYText
        {
            get { return _outYText; }
            private set { SetField(ref _outYText, value ?? EmptyDisplayText, nameof(OutYText)); }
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
        public IReadOnlyList<DataLinkCandidate> ImageCandidates { get { return _imageCandidates; } }

        /// <summary>源位姿 X 链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> FormXCandidates { get { return _formXCandidates; } }

        /// <summary>源位姿 Y 链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> FormYCandidates { get { return _formYCandidates; } }

        /// <summary>源角度链接候选项（ComputeInput 阶段，按 rad 解析）。</summary>
        public IReadOnlyList<DataLinkCandidate> FormRCandidates { get { return _formRCandidates; } }

        /// <summary>目标位姿 X 链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> ToXCandidates { get { return _toXCandidates; } }

        /// <summary>目标位姿 Y 链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> ToYCandidates { get { return _toYCandidates; } }

        /// <summary>目标角度链接候选项（ComputeInput 阶段，按 rad 解析）。</summary>
        public IReadOnlyList<DataLinkCandidate> ToRCandidates { get { return _toRCandidates; } }

        /// <summary>待变换点 X 链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> MapPointXCandidates { get { return _mapPointXCandidates; } }

        /// <summary>待变换点 Y 链接候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> MapPointYCandidates { get { return _mapPointYCandidates; } }

        /// <summary>图像链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedImageKinds { get { return _imageKinds; } }

        /// <summary>数值链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedNumberKinds { get { return _numberKinds; } }

        /// <summary>输入参考图像链接校验错误文案。</summary>
        public string ImageErrorMessage { get { return GetFieldError("mImages"); } }

        /// <summary>输入参考图像链接是否存在校验错误。</summary>
        public bool ImageHasError { get { return ImageErrorMessage.Length > 0; } }

        /// <summary>源位姿 X 校验错误文案。</summary>
        public string FormXErrorMessage { get { return GetFieldError("mFormX"); } }

        /// <summary>源位姿 X 是否存在校验错误。</summary>
        public bool FormXHasError { get { return FormXErrorMessage.Length > 0; } }

        /// <summary>源位姿 Y 校验错误文案。</summary>
        public string FormYErrorMessage { get { return GetFieldError("mFormY"); } }

        /// <summary>源位姿 Y 是否存在校验错误。</summary>
        public bool FormYHasError { get { return FormYErrorMessage.Length > 0; } }

        /// <summary>源角度校验错误文案。</summary>
        public string FormRErrorMessage { get { return GetFieldError("mFormR"); } }

        /// <summary>源角度是否存在校验错误。</summary>
        public bool FormRHasError { get { return FormRErrorMessage.Length > 0; } }

        /// <summary>目标位姿 X 校验错误文案。</summary>
        public string ToXErrorMessage { get { return GetFieldError("mToX"); } }

        /// <summary>目标位姿 X 是否存在校验错误。</summary>
        public bool ToXHasError { get { return ToXErrorMessage.Length > 0; } }

        /// <summary>目标位姿 Y 校验错误文案。</summary>
        public string ToYErrorMessage { get { return GetFieldError("mToY"); } }

        /// <summary>目标位姿 Y 是否存在校验错误。</summary>
        public bool ToYHasError { get { return ToYErrorMessage.Length > 0; } }

        /// <summary>目标角度校验错误文案。</summary>
        public string ToRErrorMessage { get { return GetFieldError("mToR"); } }

        /// <summary>目标角度是否存在校验错误。</summary>
        public bool ToRHasError { get { return ToRErrorMessage.Length > 0; } }

        /// <summary>显式矩阵校验错误文案。</summary>
        public string MatrixErrorMessage { get { return GetFieldError("matrix"); } }

        /// <summary>显式矩阵是否存在校验错误。</summary>
        public bool MatrixHasError { get { return MatrixErrorMessage.Length > 0; } }

        /// <summary>待变换点 X 校验错误文案。</summary>
        public string MapPointXErrorMessage { get { return GetFieldError("mMapPointX"); } }

        /// <summary>待变换点 X 是否存在校验错误。</summary>
        public bool MapPointXHasError { get { return MapPointXErrorMessage.Length > 0; } }

        /// <summary>待变换点 Y 校验错误文案。</summary>
        public string MapPointYErrorMessage { get { return GetFieldError("mMapPointY"); } }

        /// <summary>待变换点 Y 是否存在校验错误。</summary>
        public bool MapPointYHasError { get { return MapPointYErrorMessage.Length > 0; } }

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

            if (_isMatrixMode)
            {
                ValidateMatrix(issues);
            }
            else
            {
                ValidateRigidNumberSlot(issues, "mFormX", "源位姿 X", _formXMode, _formXLiteral, _formXLink);
                ValidateRigidNumberSlot(issues, "mFormY", "源位姿 Y", _formYMode, _formYLiteral, _formYLink);
                ValidateAngleSlot(issues, "mFormR", "源角度", _formRSlot);
                ValidateRigidNumberSlot(issues, "mToX", "目标位姿 X", _toXMode, _toXLiteral, _toXLink);
                ValidateRigidNumberSlot(issues, "mToY", "目标位姿 Y", _toYMode, _toYLiteral, _toYLink);
                ValidateAngleSlot(issues, "mToR", "目标角度", _toRSlot);
            }

            ValidateMapPoint(issues);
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
            OutXText = FormatPortValue(trialSnapshot.NodePortValues, "OutX");
            OutYText = FormatPortValue(trialSnapshot.NodePortValues, "OutY");
            string matrixText = FormatMatrixPortValue(trialSnapshot.NodePortValues, "Matrix");
            if (matrixText == null)
            {
                matrixText = FormatMatrixPortValue(trialSnapshot.NodePortValues, "HomMat2D");
            }

            TrialMatrixText = matrixText ?? EmptyDisplayText;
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
                AffineTransformOperatorEditorView view = _views[i];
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
            var transformView = new AffineTransformOperatorEditorView
            {
                DataContext = this,
                TabKey = TransformTabKey
            };
            var pointView = new AffineTransformOperatorEditorView
            {
                DataContext = this,
                TabKey = PointTabKey
            };
            _views.Clear();
            _views.Add(transformView);
            _views.Add(pointView);
            return new ReadOnlyCollection<OperatorEditorTabDescriptor>(new List<OperatorEditorTabDescriptor>
            {
                new OperatorEditorTabDescriptor(TransformTabKey, "变换参数", transformView),
                new OperatorEditorTabDescriptor(PointTabKey, "待变换点与试算", pointView)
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
                _angleDisplayUnit = NormalizeAngleUnit(ReadString(parameters, AngleDisplayUnitKey, RadiansUnitText));
                LoadNumberSlot(parameters, "mFormX", "0", out _formXMode, out _formXLiteral, out _formXLink);
                LoadNumberSlot(parameters, "mFormY", "0", out _formYMode, out _formYLiteral, out _formYLink);
                LoadNumberSlot(parameters, "mToX", "0", out _toXMode, out _toXLiteral, out _toXLink);
                LoadNumberSlot(parameters, "mToY", "0", out _toYMode, out _toYLiteral, out _toYLink);
                LoadAngleSlot(parameters, "mFormR", _angleDisplayUnit, _formRSlot);
                LoadAngleSlot(parameters, "mToR", _angleDisplayUnit, _toRSlot);
                LoadMapPointSlot(parameters, "mMapPointX", out _mapPointXMode, out _mapPointXLiteral, out _mapPointXLink);
                LoadMapPointSlot(parameters, "mMapPointY", out _mapPointYMode, out _mapPointYLiteral, out _mapPointYLink);
                LoadMatrix(parameters);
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
            _trialMatrixText = EmptyDisplayText;
            _outXText = EmptyDisplayText;
            _outYText = EmptyDisplayText;
        }

        private void LoadMatrix(JObject parameters)
        {
            _matrixM00 = "1";
            _matrixM01 = "0";
            _matrixM02 = "0";
            _matrixM10 = "0";
            _matrixM11 = "1";
            _matrixM12 = "0";
            bool hasCanonical = HasValueToken(parameters, "matrix", out JToken canonicalToken);
            bool hasLegacy = HasValueToken(parameters, "mMatrix", out JToken legacyToken);
            _isMatrixMode = hasCanonical || hasLegacy;
            if (!_isMatrixMode)
            {
                return;
            }

            JToken token = hasCanonical ? canonicalToken : legacyToken;
            var array = token as JArray;
            if (array == null || array.Count != 6)
            {
                // 键存在但结构非法：保留矩阵模式并清空 6 个输入，由校验拦截提示用户修正，绝不静默改写为刚体。
                _matrixM00 = string.Empty;
                _matrixM01 = string.Empty;
                _matrixM02 = string.Empty;
                _matrixM10 = string.Empty;
                _matrixM11 = string.Empty;
                _matrixM12 = string.Empty;
                return;
            }

            _matrixM00 = ReadTokenText(array[0]);
            _matrixM01 = ReadTokenText(array[1]);
            _matrixM02 = ReadTokenText(array[2]);
            _matrixM10 = ReadTokenText(array[3]);
            _matrixM11 = ReadTokenText(array[4]);
            _matrixM12 = ReadTokenText(array[5]);
        }

        private static void LoadNumberSlot(JObject parameters, string key, string defaultValue, out ParameterValueMode mode, out string literal, out string link)
        {
            string raw = ReadString(parameters, key, defaultValue);
            string trimmed = (raw ?? string.Empty).Trim();
            if (trimmed.StartsWith("$", StringComparison.Ordinal) || trimmed.IndexOf(':') >= 0)
            {
                mode = ParameterValueMode.Link;
                literal = string.Empty;
                link = trimmed;
                return;
            }

            mode = ParameterValueMode.Literal;
            literal = IsUnconfiguredLink(trimmed) ? string.Empty : trimmed;
            link = string.Empty;
        }

        private static void LoadAngleSlot(JObject parameters, string key, string displayUnit, AngleSlot slot)
        {
            string raw = ReadString(parameters, key, "0");
            string trimmed = (raw ?? string.Empty).Trim();
            ClearAngleCache(slot);
            if (trimmed.StartsWith("$", StringComparison.Ordinal) || trimmed.IndexOf(':') >= 0)
            {
                slot.Mode = ParameterValueMode.Link;
                slot.Link = trimmed;
                slot.Literal = string.Empty;
                return;
            }

            slot.Mode = ParameterValueMode.Literal;
            slot.Link = string.Empty;
            double rad;
            if (!IsUnconfiguredLink(trimmed) && TryParseFinite(trimmed, out rad))
            {
                // 节点落盘角度恒为 rad；按展示偏好单位换算显示（rad 时保留原文本）。
                if (string.Equals(displayUnit, DegreesUnitText, StringComparison.Ordinal))
                {
                    slot.Literal = FormatDouble(FromRadians(rad, displayUnit));
                    slot.CachedRad = rad;
                    slot.CachedText = slot.Literal;
                    slot.CachedUnit = displayUnit;
                }
                else
                {
                    slot.Literal = trimmed;
                }

                return;
            }

            slot.Literal = IsUnconfiguredLink(trimmed) ? string.Empty : trimmed;
        }

        private static void LoadMapPointSlot(JObject parameters, string key, out ParameterValueMode mode, out string literal, out string link)
        {
            string raw = ReadString(parameters, key, UnconfiguredPointSentinel);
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

        private void ResolveCandidateLists()
        {
            const int computeInputPhase = (int)BindingPhase.ComputeInput;
            _imageCandidates = ResolveCandidates("mImages", computeInputPhase);
            _formXCandidates = ResolveCandidates("mFormX", computeInputPhase);
            _formYCandidates = ResolveCandidates("mFormY", computeInputPhase);
            _formRCandidates = ResolveCandidates("mFormR", computeInputPhase);
            _toXCandidates = ResolveCandidates("mToX", computeInputPhase);
            _toYCandidates = ResolveCandidates("mToY", computeInputPhase);
            _toRCandidates = ResolveCandidates("mToR", computeInputPhase);
            _mapPointXCandidates = ResolveCandidates("mMapPointX", computeInputPhase);
            _mapPointYCandidates = ResolveCandidates("mMapPointY", computeInputPhase);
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
                Trace.TraceWarning("解析仿射变换选源候选失败（端口 {0}）：{1}", portKey, ex.Message);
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
            if (_isMatrixMode)
            {
                WriteMatrixIfValid(parameters);
            }
            else
            {
                RemoveKeyIfPresent(parameters, "matrix");
                RemoveKeyIfPresent(parameters, "mMatrix");
                WriteRigidNumberSlot(parameters, "mFormX", _formXMode, _formXLiteral, _formXLink);
                WriteRigidNumberSlot(parameters, "mFormY", _formYMode, _formYLiteral, _formYLink);
                WriteAngleSlot(parameters, "mFormR", _formRSlot);
                WriteRigidNumberSlot(parameters, "mToX", _toXMode, _toXLiteral, _toXLink);
                WriteRigidNumberSlot(parameters, "mToY", _toYMode, _toYLiteral, _toYLink);
                WriteAngleSlot(parameters, "mToR", _toRSlot);
            }

            WriteMapPointSlot(parameters, "mMapPointX", _mapPointXMode, _mapPointXLiteral, _mapPointXLink);
            WriteMapPointSlot(parameters, "mMapPointY", _mapPointYMode, _mapPointYLiteral, _mapPointYLink);
            SetStringIfChanged(parameters, AngleDisplayUnitKey, _angleDisplayUnit);
            OnPropertyChanged(nameof(MatrixPreviewText));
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

        private static void WriteRigidNumberSlot(JObject parameters, string key, ParameterValueMode mode, string literal, string link)
        {
            if (mode == ParameterValueMode.Link)
            {
                string expression = (link ?? string.Empty).Trim();
                SetStringIfChanged(parameters, key, IsUnconfiguredLink(expression) ? string.Empty : expression);
                return;
            }

            string text = (literal ?? string.Empty).Trim();
            double parsed;
            if (TryParseFinite(text, out parsed))
            {
                SetStringIfChanged(parameters, key, text);
            }
        }

        private void WriteAngleSlot(JObject parameters, string key, AngleSlot slot)
        {
            if (slot.Mode == ParameterValueMode.Link)
            {
                string expression = (slot.Link ?? string.Empty).Trim();
                SetStringIfChanged(parameters, key, IsUnconfiguredLink(expression) ? string.Empty : expression);
                return;
            }

            double rad;
            if (TryGetSlotRad(slot, _angleDisplayUnit, out rad))
            {
                // 写回 JSON 恒按处理器约定的 rad 落盘，绝不写入未换算的 deg 文本。
                SetStringIfChanged(parameters, key, FormatDouble(rad));
            }
        }

        private static void WriteMapPointSlot(JObject parameters, string key, ParameterValueMode mode, string literal, string link)
        {
            if (mode == ParameterValueMode.Link)
            {
                string expression = (link ?? string.Empty).Trim();
                SetStringIfChanged(parameters, key, IsUnconfiguredLink(expression) ? UnconfiguredPointSentinel : expression);
                return;
            }

            string text = (literal ?? string.Empty).Trim();
            if (IsUnconfiguredLink(text))
            {
                SetStringIfChanged(parameters, key, UnconfiguredPointSentinel);
                return;
            }

            double parsed;
            if (TryParseFinite(text, out parsed))
            {
                SetStringIfChanged(parameters, key, text);
            }
        }

        private void WriteMatrixIfValid(JObject parameters)
        {
            double[] values;
            if (!TryParseMatrixValues(out values))
            {
                return;
            }

            JToken existing;
            if (HasValueToken(parameters, "matrix", out existing) || HasValueToken(parameters, "mMatrix", out existing))
            {
                if (MatrixTokenMatches(existing, values))
                {
                    return;
                }
            }

            var array = new JArray();
            for (int i = 0; i < values.Length; i++)
            {
                array.Add(values[i]);
            }

            parameters["matrix"] = array;
        }

        private static bool MatrixTokenMatches(JToken token, double[] values)
        {
            var array = token as JArray;
            if (array == null || array.Count != 6)
            {
                return false;
            }

            for (int i = 0; i < 6; i++)
            {
                double existing;
                if (!TryReadFiniteDouble(array[i], out existing) || !existing.Equals(values[i]))
                {
                    return false;
                }
            }

            return true;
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

        private static void RemoveKeyIfPresent(JObject parameters, string key)
        {
            JToken ignored;
            if (parameters.TryGetValue(key, out ignored))
            {
                parameters.Remove(key);
            }
        }

        private void ValidateMatrix(List<OperatorEditorValidationIssue> issues)
        {
            double[] values;
            int invalidIndex;
            if (!TryParseMatrixValues(out values, out invalidIndex))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "matrix",
                    TransformTabKey,
                    "AFFINE_MATRIX_INVALID",
                    "显式矩阵模式必须填写 6 个有限数值（matrix 2×3），当前第 " + (invalidIndex + 1).ToString(CultureInfo.InvariantCulture)
                        + " 个元素无效。"));
            }
        }

        private void ValidateRigidNumberSlot(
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
                        TransformTabKey,
                        "AFFINE_RIGID_LINK_MISSING",
                        label + "（" + fieldKey + "）已切换为引用链接，请选择上游数值链接或切回直接值。"));
                }

                return;
            }

            double parsed;
            if (!TryParseFinite(literal, out parsed))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey,
                    TransformTabKey,
                    "AFFINE_RIGID_VALUE_INVALID",
                    label + "（" + fieldKey + "）直接值必须为有限数值（单位 px）。"));
            }
        }

        private void ValidateAngleSlot(
            List<OperatorEditorValidationIssue> issues,
            string fieldKey,
            string label,
            AngleSlot slot)
        {
            if (slot.Mode == ParameterValueMode.Link)
            {
                if (IsUnconfiguredLink(slot.Link))
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        fieldKey,
                        TransformTabKey,
                        "AFFINE_ANGLE_LINK_MISSING",
                        label + "（" + fieldKey + "）已切换为引用链接，请选择上游数值链接（引用值按 rad 解析）或切回直接值。"));
                }

                return;
            }

            double rad;
            if (!TryGetSlotRad(slot, _angleDisplayUnit, out rad))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey,
                    TransformTabKey,
                    "AFFINE_ANGLE_INVALID",
                    label + "（" + fieldKey + "）直接值必须为有限数值（当前输入单位 " + _angleDisplayUnit + "，写回时恒换算为 rad）。"));
            }
        }

        private void ValidateMapPoint(List<OperatorEditorValidationIssue> issues)
        {
            bool xInvalid;
            bool xConfigured = ClassifyMapPointSlot(
                "mMapPointX", "待变换点 X", _mapPointXMode, _mapPointXLiteral, _mapPointXLink, issues, out xInvalid);
            bool yInvalid;
            bool yConfigured = ClassifyMapPointSlot(
                "mMapPointY", "待变换点 Y", _mapPointYMode, _mapPointYLiteral, _mapPointYLink, issues, out yInvalid);
            if (xInvalid || yInvalid || xConfigured == yConfigured)
            {
                return;
            }

            if (xConfigured)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mMapPointY",
                    PointTabKey,
                    "AFFINE_MAPPOINT_PAIR_REQUIRED",
                    "待变换点 X / Y（mMapPointX / mMapPointY）必须同时配置或同时留空；当前仅配置了 X，请同时配置 Y 或清空 X。"));
            }
            else
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mMapPointX",
                    PointTabKey,
                    "AFFINE_MAPPOINT_PAIR_REQUIRED",
                    "待变换点 X / Y（mMapPointX / mMapPointY）必须同时配置或同时留空；当前仅配置了 Y，请同时配置 X 或清空 Y。"));
            }
        }

        private static bool ClassifyMapPointSlot(
            string fieldKey,
            string label,
            ParameterValueMode mode,
            string literal,
            string link,
            List<OperatorEditorValidationIssue> issues,
            out bool invalid)
        {
            invalid = false;
            if (mode == ParameterValueMode.Link)
            {
                return !IsUnconfiguredLink(link);
            }

            string text = (literal ?? string.Empty).Trim();
            if (IsUnconfiguredLink(text))
            {
                return false;
            }

            double parsed;
            if (TryParseFinite(text, out parsed))
            {
                return true;
            }

            invalid = true;
            issues.Add(OperatorEditorValidationIssue.Error(
                fieldKey,
                PointTabKey,
                "AFFINE_MAPPOINT_INVALID",
                label + "（" + fieldKey + "）直接值必须为有限数值（单位 px）。"));
            return false;
        }

        private bool TryParseMatrixValues(out double[] values)
        {
            int invalidIndex;
            return TryParseMatrixValues(out values, out invalidIndex);
        }

        private bool TryParseMatrixValues(out double[] values, out int invalidIndex)
        {
            values = new double[6];
            string[] texts = { _matrixM00, _matrixM01, _matrixM02, _matrixM10, _matrixM11, _matrixM12 };
            for (int i = 0; i < texts.Length; i++)
            {
                double parsed;
                if (!TryParseFinite(texts[i], out parsed))
                {
                    invalidIndex = i;
                    return false;
                }

                values[i] = parsed;
            }

            invalidIndex = -1;
            return true;
        }

        private bool TryBuildPreviewMatrix(out double[] values)
        {
            if (_isMatrixMode)
            {
                return TryParseMatrixValues(out values);
            }

            values = null;
            if (_formXMode != ParameterValueMode.Literal || _formYMode != ParameterValueMode.Literal
                || _toXMode != ParameterValueMode.Literal || _toYMode != ParameterValueMode.Literal
                || _formRSlot.Mode != ParameterValueMode.Literal || _toRSlot.Mode != ParameterValueMode.Literal)
            {
                return false;
            }

            double fromX;
            double fromY;
            double toX;
            double toY;
            double fromR;
            double toR;
            if (!TryParseFinite(_formXLiteral, out fromX) || !TryParseFinite(_formYLiteral, out fromY)
                || !TryParseFinite(_toXLiteral, out toX) || !TryParseFinite(_toYLiteral, out toY)
                || !TryGetSlotRad(_formRSlot, _angleDisplayUnit, out fromR)
                || !TryGetSlotRad(_toRSlot, _angleDisplayUnit, out toR))
            {
                return false;
            }

            double delta = toR - fromR;
            double cos = Math.Cos(delta);
            double sin = Math.Sin(delta);
            values = new[]
            {
                cos,
                -sin,
                toX - (cos * fromX - sin * fromY),
                sin,
                cos,
                toY - (sin * fromX + cos * fromY)
            };
            return true;
        }

        private static bool TryGetSlotRad(AngleSlot slot, string displayUnit, out double rad)
        {
            rad = 0.0;
            if (slot == null)
            {
                return false;
            }

            if (slot.CachedRad.HasValue
                && string.Equals(slot.Literal, slot.CachedText, StringComparison.Ordinal)
                && string.Equals(slot.CachedUnit, displayUnit, StringComparison.Ordinal))
            {
                rad = slot.CachedRad.Value;
                return true;
            }

            double parsed;
            if (!TryParseFinite(slot.Literal, out parsed))
            {
                return false;
            }

            rad = string.Equals(displayUnit, DegreesUnitText, StringComparison.Ordinal)
                ? parsed * RadiansPerDegree
                : parsed;
            return true;
        }

        private static void ConvertAngleSlotForUnitChange(AngleSlot slot, string oldUnit, string newUnit)
        {
            if (slot == null)
            {
                return;
            }

            double rad;
            if (!TryGetSlotRad(slot, oldUnit, out rad))
            {
                ClearAngleCache(slot);
                return;
            }

            slot.Literal = FormatDouble(FromRadians(rad, newUnit));
            slot.CachedRad = rad;
            slot.CachedText = slot.Literal;
            slot.CachedUnit = newUnit;
        }

        private static void ClearAngleCache(AngleSlot slot)
        {
            if (slot == null)
            {
                return;
            }

            slot.CachedRad = null;
            slot.CachedText = string.Empty;
            slot.CachedUnit = string.Empty;
        }

        private static double FromRadians(double rad, string unit)
        {
            return string.Equals(unit, DegreesUnitText, StringComparison.Ordinal) ? rad * DegreesPerRadian : rad;
        }

        private static string NormalizeAngleUnit(string raw)
        {
            string trimmed = (raw ?? string.Empty).Trim();
            return string.Equals(trimmed, DegreesUnitText, StringComparison.OrdinalIgnoreCase)
                ? DegreesUnitText
                : RadiansUnitText;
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
            OnPropertyChanged(nameof(FormXErrorMessage));
            OnPropertyChanged(nameof(FormXHasError));
            OnPropertyChanged(nameof(FormYErrorMessage));
            OnPropertyChanged(nameof(FormYHasError));
            OnPropertyChanged(nameof(FormRErrorMessage));
            OnPropertyChanged(nameof(FormRHasError));
            OnPropertyChanged(nameof(ToXErrorMessage));
            OnPropertyChanged(nameof(ToXHasError));
            OnPropertyChanged(nameof(ToYErrorMessage));
            OnPropertyChanged(nameof(ToYHasError));
            OnPropertyChanged(nameof(ToRErrorMessage));
            OnPropertyChanged(nameof(ToRHasError));
            OnPropertyChanged(nameof(MatrixErrorMessage));
            OnPropertyChanged(nameof(MatrixHasError));
            OnPropertyChanged(nameof(MapPointXErrorMessage));
            OnPropertyChanged(nameof(MapPointXHasError));
            OnPropertyChanged(nameof(MapPointYErrorMessage));
            OnPropertyChanged(nameof(MapPointYHasError));
        }

        private void RaiseModeDerivedProperties()
        {
            OnPropertyChanged(nameof(IsRigidMode));
            OnPropertyChanged(nameof(TransformMode));
            OnPropertyChanged(nameof(SelectedTransformModeDisplay));
            OnPropertyChanged(nameof(MatrixPreviewText));
        }

        private static bool HasValueToken(JObject parameters, string key, out JToken token)
        {
            token = null;
            if (parameters == null)
            {
                return false;
            }

            if (!parameters.TryGetValue(key, out token) || token == null
                || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                token = null;
                return false;
            }

            return true;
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

        private static string ReadTokenText(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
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
                return ((string)value.Value ?? string.Empty).Trim();
            }

            var formattable = value.Value as IFormattable;
            return formattable != null
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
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
            return string.Equals(trimmed, UnconfiguredPointSentinel, StringComparison.Ordinal)
                || string.Equals(trimmed, "链接数据", StringComparison.Ordinal);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static string FormatDouble(double value)
        {
            if (value == 0.0)
            {
                return "0";
            }

            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string FormatMatrixValues(double[] values)
        {
            if (values == null || values.Length != 6)
            {
                return EmptyDisplayText;
            }

            var parts = new string[6];
            for (int i = 0; i < 6; i++)
            {
                parts[i] = FormatDouble(values[i]);
            }

            return "[" + string.Join(", ", parts) + "]";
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

        private static string FormatMatrixPortValue(IReadOnlyDictionary<string, object> portValues, string key)
        {
            if (portValues == null || string.IsNullOrEmpty(key))
            {
                return null;
            }

            object raw;
            if (!portValues.TryGetValue(key, out raw) || raw == null)
            {
                return null;
            }

            if (raw is AffineMatrix2D)
            {
                var matrix = (AffineMatrix2D)raw;
                return FormatMatrixValues(new[] { matrix.M00, matrix.M01, matrix.M02, matrix.M10, matrix.M11, matrix.M12 });
            }

            var doubleArray = raw as double[];
            if (doubleArray != null && doubleArray.Length == 6)
            {
                return FormatMatrixValues(doubleArray);
            }

            var formattable = raw as IFormattable;
            return formattable != null
                ? formattable.ToString(null, CultureInfo.InvariantCulture)
                : Convert.ToString(raw, CultureInfo.InvariantCulture);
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
                throw new ObjectDisposedException(nameof(AffineTransformOperatorEditorViewModel));
            }
        }

        /// <summary>角度参数槽位状态（含无损单位换算缓存）。</summary>
        private sealed class AngleSlot
        {
            public ParameterValueMode Mode = ParameterValueMode.Literal;
            public string Literal = string.Empty;
            public string Link = string.Empty;
            public double? CachedRad;
            public string CachedText = string.Empty;
            public string CachedUnit = string.Empty;
        }
    }
}
