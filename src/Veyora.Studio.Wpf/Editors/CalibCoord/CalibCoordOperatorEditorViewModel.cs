using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Windows.Input;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.Wpf.Editors.CalibCoord
{
    /// <summary>
    /// 九点 / 坐标标定算子二级参数编辑器视图模型（同时实现 <see cref="IStudioOperatorEditor"/>）：
    /// 1. 3 页签：<c>basic</c>（标定模式/类型、输入像素坐标链接、标定资源引用）、
    ///    <c>points</c>（独立标定草稿：对应点表、旋转点表、「计算/验证标定」与有效标定只读保护区）、
    ///    <c>advanced</c>（间距/基准/Mark/旋转中心/防清零等高级参数）；
    /// 2. 严格读写 plan §2.2 全部规范键与 <c>ProjectNode.CalibrationRef</c>，节点 Parameters 内未展示的历史保留键原位保留不删除；
    /// 3. 独立标定草稿硬不变量：编辑点表/旋转点仅改内存草稿与草稿点表键，不覆写 <c>mValidCalibSummary</c>、<c>mRotateCenterX/Y</c>、
    ///    <c>CalibrationRef</c>；点击「计算/验证标定」遇到不足 3 对/非有限/服务失败时显式报错且既有有效标定 100% 保持原值；
    ///    仅计算成功才写入待提交结果，且须点击二级编辑器「确定」才原子提交到目标节点，取消/X/Esc 零脏写；
    /// 4. 页签视图延迟到 <see cref="Tabs"/> 首次访问时创建，纯逻辑测试无需启动 WPF 界面线程。
    /// </summary>
    public sealed class CalibCoordOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>基本参数页签键。</summary>
        public const string BasicTabKey = "basic";

        /// <summary>独立标定草稿与计算页签键。</summary>
        public const string PointsTabKey = "points";

        /// <summary>高级参数页签键。</summary>
        public const string AdvancedTabKey = "advanced";

        /// <summary>旧工程未配置链接时的占位文本。</summary>
        public const string UnconfiguredLinkSentinel = "数据链接";

        /// <summary>无效或缺失时的只读占位文本。</summary>
        public const string EmptyDisplayText = "—";

        /// <summary>尚未有成功计算时的待提交摘要占位文本。</summary>
        public const string PendingSummaryPlaceholder = "尚未计算或尚未得到成功结果（点击「计算/验证标定」成功后将在此显示待提交结果）。";

        /// <summary>节点尚未保存有效标定时的只读保护区占位文本。</summary>
        public const string EffectiveSummaryPlaceholder = "节点尚未保存有效标定结果（只读保护区为空）。";

        private readonly OperatorEditorContext _context;
        private readonly INinePointCalibrationService _calibrationService;
        private readonly CalibCoordCalibrationDraft _calibrationDraft = new CalibCoordCalibrationDraft();
        private readonly IReadOnlyCollection<DataLinkValueKind> _numberKinds;
        private readonly IReadOnlyList<string> _pointTypeOptions;
        private readonly IReadOnlyList<string> _calTypeOptions;
        private readonly IReadOnlyList<string> _cameraTypeOptions;
        private readonly IReadOnlyList<string> _angleTypeOptions;
        private readonly Dictionary<string, string> _fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<CalibCoordOperatorEditorView> _views = new List<CalibCoordOperatorEditorView>();
        private readonly RelayCommand _addPointCommand;
        private readonly RelayCommand _removePointCommand;
        private readonly RelayCommand _addRotationPointCommand;
        private readonly RelayCommand _removeRotationPointCommand;
        private readonly RelayCommand _calculateCalibrationCommand;

        private ProjectNode _draft;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private List<DataLinkCandidate> _inputXCandidates = new List<DataLinkCandidate>();
        private List<DataLinkCandidate> _inputYCandidates = new List<DataLinkCandidate>();

        private string _calibrationRef = string.Empty;
        private ParameterValueMode _inputXMode = ParameterValueMode.Literal;
        private string _inputXLiteral = string.Empty;
        private string _inputXLink = string.Empty;
        private ParameterValueMode _inputYMode = ParameterValueMode.Literal;
        private string _inputYLiteral = string.Empty;
        private string _inputYLink = string.Empty;

        private string _pointType = string.Empty;
        private string _calType = string.Empty;
        private string _cameraType = string.Empty;
        private string _angleType = string.Empty;
        private string _deviceIdText = string.Empty;
        private string _likeQueue = string.Empty;

        private string _spaceXText = "0";
        private string _spaceYText = "0";
        private string _baseXText = "0";
        private string _baseYText = "0";
        private string _baseAngleText = "0";
        private string _markXText = "0";
        private string _markYText = "0";
        private string _rotateAngleText = "0";
        private string _phiSingleText = "0";
        private string _rotateCenterXText = "0";
        private string _rotateCenterYText = "0";
        private bool _angleNot;
        private bool _rotateCentre = true;
        private bool _autoClear;
        private bool _checkCalResult;

        private string _calculationStatusText = "尚未计算标定";
        private bool _hasCalculationError;
        private bool _lastCalculationSucceeded;

        private string _trialStatusText = "尚未试算";
        private string _trialElapsedText = string.Empty;
        private string _trialRmsText = EmptyDisplayText;
        private string _trialScaleXText = EmptyDisplayText;
        private string _trialScaleYText = EmptyDisplayText;
        private string _trialRotationDegText = EmptyDisplayText;
        private string _trialTiltDegText = EmptyDisplayText;
        private string _trialRotationCenterXText = EmptyDisplayText;
        private string _trialRotationCenterYText = EmptyDisplayText;

        private bool _suppressNotifications;
        private int _disposedFlag;

        /// <summary>初始化九点标定编辑器视图模型并从草稿节点加载当前参数。</summary>
        /// <param name="context">编辑器初始化上下文（只操作其深拷贝草稿节点）。</param>
        /// <param name="calibrationService">九点标定服务；为 null 时使用真实服务。</param>
        public CalibCoordOperatorEditorViewModel(
            OperatorEditorContext context,
            INinePointCalibrationService calibrationService = null)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _calibrationService = calibrationService ?? new NinePointCalibrationService();
            _draft = context.DraftNode;
            _numberKinds = new ReadOnlyCollection<DataLinkValueKind>(new[] { DataLinkValueKind.Number });
            _pointTypeOptions = new ReadOnlyCollection<string>(new[] { "九点", "多点" });
            _calTypeOptions = new ReadOnlyCollection<string>(new[] { "平移", "平移+旋转" });
            _cameraTypeOptions = new ReadOnlyCollection<string>(new[] { "固定相机", "手眼相机" });
            _angleTypeOptions = new ReadOnlyCollection<string>(new[] { "度", "弧度" });
            _addPointCommand = new RelayCommand(parameter => AddPoint(), parameter => CanEdit);
            _removePointCommand = new RelayCommand(
                parameter => RemovePoint(parameter as CalibCoordCalibrationPointRow),
                parameter => CanEdit && parameter is CalibCoordCalibrationPointRow);
            _addRotationPointCommand = new RelayCommand(parameter => AddRotationPoint(), parameter => CanEdit);
            _removeRotationPointCommand = new RelayCommand(
                parameter => RemoveRotationPoint(parameter as CalibCoordCalibrationRotationPointRow),
                parameter => CanEdit && parameter is CalibCoordCalibrationRotationPointRow);
            _calculateCalibrationCommand = new RelayCommand(parameter => { CalculateCalibration(); }, parameter => CanEdit);
            LoadFromDraftCore(_draft);
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.CalibCoord; }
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

        /// <summary>独立标定草稿（内存对应点表、旋转点表、既有有效标定快照与待提交结果）。</summary>
        public CalibCoordCalibrationDraft CalibrationDraft
        {
            get { return _calibrationDraft; }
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

        // ===================== 基本页签属性 =====================

        /// <summary>标定资源引用（节点顶层 ProjectNode.CalibrationRef）。</summary>
        public string CalibrationRef
        {
            get { return _calibrationRef; }
            set
            {
                if (SetField(ref _calibrationRef, value ?? string.Empty, nameof(CalibrationRef)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>输入像素 X 坐标输入模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode InputXMode
        {
            get { return _inputXMode; }
            set
            {
                if (SetField(ref _inputXMode, value, nameof(InputXMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>输入像素 X 坐标直接值文本。</summary>
        public string InputXLiteralText
        {
            get { return _inputXLiteral; }
            set
            {
                if (SetField(ref _inputXLiteral, value ?? string.Empty, nameof(InputXLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>输入像素 X 坐标引用链接表达式。</summary>
        public string InputXLinkExpression
        {
            get { return _inputXLink; }
            set
            {
                if (SetField(ref _inputXLink, value ?? string.Empty, nameof(InputXLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>输入像素 Y 坐标输入模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode InputYMode
        {
            get { return _inputYMode; }
            set
            {
                if (SetField(ref _inputYMode, value, nameof(InputYMode)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>输入像素 Y 坐标直接值文本。</summary>
        public string InputYLiteralText
        {
            get { return _inputYLiteral; }
            set
            {
                if (SetField(ref _inputYLiteral, value ?? string.Empty, nameof(InputYLiteralText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>输入像素 Y 坐标引用链接表达式。</summary>
        public string InputYLinkExpression
        {
            get { return _inputYLink; }
            set
            {
                if (SetField(ref _inputYLink, value ?? string.Empty, nameof(InputYLinkExpression)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点类型（mPointType，如 "九点" / "多点"）。</summary>
        public string PointType
        {
            get { return _pointType; }
            set
            {
                if (SetField(ref _pointType, value ?? string.Empty, nameof(PointType)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>标定类型（mCalType，如 "平移" / "平移+旋转"）。</summary>
        public string CalType
        {
            get { return _calType; }
            set
            {
                if (SetField(ref _calType, value ?? string.Empty, nameof(CalType)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>相机安装类型（规范键 mCamerType，如 "固定相机" / "手眼相机"）。</summary>
        public string CameraType
        {
            get { return _cameraType; }
            set
            {
                if (SetField(ref _cameraType, value ?? string.Empty, nameof(CameraType)))
                {
                    OnPropertyChanged(nameof(CamerType));
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>相机安装类型别名（与规范键 mCamerType 拼写一致，转发到 <see cref="CameraType"/>）。</summary>
        public string CamerType
        {
            get { return _cameraType; }
            set { CameraType = value; }
        }

        /// <summary>角度类型（mAngleType，如 "度" / "弧度"）。</summary>
        public string AngleType
        {
            get { return _angleType; }
            set
            {
                if (SetField(ref _angleType, value ?? string.Empty, nameof(AngleType)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>设备编号（mDeviceID）。</summary>
        public string DeviceIdText
        {
            get { return _deviceIdText; }
            set
            {
                if (SetField(ref _deviceIdText, value ?? string.Empty, nameof(DeviceIdText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>队列标识（mLikeQueue）。</summary>
        public string LikeQueue
        {
            get { return _likeQueue; }
            set
            {
                if (SetField(ref _likeQueue, value ?? string.Empty, nameof(LikeQueue)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>点类型候选项。</summary>
        public IReadOnlyList<string> PointTypeOptions
        {
            get { return _pointTypeOptions; }
        }

        /// <summary>标定类型候选项。</summary>
        public IReadOnlyList<string> CalTypeOptions
        {
            get { return _calTypeOptions; }
        }

        /// <summary>相机安装类型候选项。</summary>
        public IReadOnlyList<string> CameraTypeOptions
        {
            get { return _cameraTypeOptions; }
        }

        /// <summary>角度类型候选项。</summary>
        public IReadOnlyList<string> AngleTypeOptions
        {
            get { return _angleTypeOptions; }
        }

        /// <summary>输入 X 像素坐标候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> InputXCandidates
        {
            get { return _inputXCandidates; }
        }

        /// <summary>输入 Y 像素坐标候选项（ComputeInput 阶段）。</summary>
        public IReadOnlyList<DataLinkCandidate> InputYCandidates
        {
            get { return _inputYCandidates; }
        }

        /// <summary>数值链接期望值种类。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedNumberKinds
        {
            get { return _numberKinds; }
        }

        /// <summary>标定资源引用校验错误文案（无错误为空串）。</summary>
        public string CalibrationRefErrorMessage
        {
            get { return GetFieldError("CalibrationRef"); }
        }

        /// <summary>标定资源引用是否存在校验错误。</summary>
        public bool CalibrationRefHasError
        {
            get { return CalibrationRefErrorMessage.Length > 0; }
        }

        /// <summary>输入 X 校验错误文案。</summary>
        public string InputXErrorMessage
        {
            get { return GetFieldError("mInputX"); }
        }

        /// <summary>输入 X 是否存在校验错误。</summary>
        public bool InputXHasError
        {
            get { return InputXErrorMessage.Length > 0; }
        }

        /// <summary>输入 Y 校验错误文案。</summary>
        public string InputYErrorMessage
        {
            get { return GetFieldError("mInputY"); }
        }

        /// <summary>输入 Y 是否存在校验错误。</summary>
        public bool InputYHasError
        {
            get { return InputYErrorMessage.Length > 0; }
        }

        // ===================== 独立标定草稿与计算（points 页签） =====================

        /// <summary>像素↔机械对应点草稿集合（mCalibPoints）。</summary>
        public ObservableCollection<CalibCoordCalibrationPointRow> Points
        {
            get { return _calibrationDraft.Points; }
        }

        /// <summary>可选旋转点草稿集合（mRotationPoints）。</summary>
        public ObservableCollection<CalibCoordCalibrationRotationPointRow> RotationPoints
        {
            get { return _calibrationDraft.RotationPoints; }
        }

        /// <summary>当前对应点行数文本（包含空白行）。</summary>
        public string PointCountText
        {
            get { return _calibrationDraft.Points.Count.ToString(CultureInfo.InvariantCulture); }
        }

        /// <summary>当前旋转点行数文本（包含空白行）。</summary>
        public string RotationPointCountText
        {
            get { return _calibrationDraft.RotationPoints.Count.ToString(CultureInfo.InvariantCulture); }
        }

        /// <summary>最近一次计算/验证标定的状态提示文本。</summary>
        public string CalculationStatusText
        {
            get { return _calculationStatusText; }
        }

        /// <summary>最近一次计算/验证标定是否以错误结束。</summary>
        public bool HasCalculationError
        {
            get { return _hasCalculationError; }
        }

        /// <summary>最近一次计算/验证标定是否成功。</summary>
        public bool LastCalculationSucceeded
        {
            get { return _lastCalculationSucceeded; }
        }

        /// <summary>是否存在待提交的有效标定结果（仅计算成功后为 true）。</summary>
        public bool HasPendingSummary
        {
            get { return _calibrationDraft.HasPendingSummary; }
        }

        /// <summary>是否存在打开时已生效的有效标定结果（只读保护区）。</summary>
        public bool HasEffectiveSummary
        {
            get { return _calibrationDraft.HasEffectiveSummary; }
        }

        /// <summary>待提交有效标定结果摘要文本（无待提交结果时为占位文本）。</summary>
        public string PendingCalibrationSummaryText
        {
            get
            {
                CalibCoordValidCalibrationSummary summary = _calibrationDraft.PendingSummary;
                return summary == null ? PendingSummaryPlaceholder : FormatSummary(summary);
            }
        }

        /// <summary>已生效有效标定结果只读保护区摘要文本（节点原有 mValidCalibSummary；从不被草稿编辑/失败计算覆盖）。</summary>
        public string EffectiveCalibrationSummaryText
        {
            get
            {
                CalibCoordValidCalibrationSummary summary = _calibrationDraft.EffectiveSummary;
                return summary == null ? EffectiveSummaryPlaceholder : FormatSummary(summary);
            }
        }

        /// <summary>点表与旋转点表提交校验错误文案（取首个错误）。</summary>
        public string PointsErrorMessage
        {
            get
            {
                string message = GetFieldError("mCalibPoints");
                return message.Length > 0 ? message : GetFieldError("mRotationPoints");
            }
        }

        /// <summary>点表是否存在校验错误。</summary>
        public bool PointsHasError
        {
            get { return PointsErrorMessage.Length > 0; }
        }

        /// <summary>添加一行空白对应点命令。</summary>
        public ICommand AddPointCommand
        {
            get { return _addPointCommand; }
        }

        /// <summary>删除指定对应点行命令（CommandParameter 为 <see cref="CalibCoordCalibrationPointRow"/>）。</summary>
        public ICommand RemovePointCommand
        {
            get { return _removePointCommand; }
        }

        /// <summary>添加一行空白旋转点命令。</summary>
        public ICommand AddRotationPointCommand
        {
            get { return _addRotationPointCommand; }
        }

        /// <summary>删除指定旋转点行命令（CommandParameter 为 <see cref="CalibCoordCalibrationRotationPointRow"/>）。</summary>
        public ICommand RemoveRotationPointCommand
        {
            get { return _removeRotationPointCommand; }
        }

        /// <summary>计算/验证标定命令（只读模式下不可用）。</summary>
        public ICommand CalculateCalibrationCommand
        {
            get { return _calculateCalibrationCommand; }
        }

        // ===================== 高级页签属性 =====================

        /// <summary>X 方向间距（mSpaceX，单位 mm，大于等于 0）。</summary>
        public string SpaceXText
        {
            get { return _spaceXText; }
            set
            {
                if (SetField(ref _spaceXText, value ?? string.Empty, nameof(SpaceXText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>Y 方向间距（mSpaceY，单位 mm，大于等于 0）。</summary>
        public string SpaceYText
        {
            get { return _spaceYText; }
            set
            {
                if (SetField(ref _spaceYText, value ?? string.Empty, nameof(SpaceYText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>基准点 X（mBaseX，单位 mm）。</summary>
        public string BaseXText
        {
            get { return _baseXText; }
            set
            {
                if (SetField(ref _baseXText, value ?? string.Empty, nameof(BaseXText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>基准点 Y（mBaseY，单位 mm）。</summary>
        public string BaseYText
        {
            get { return _baseYText; }
            set
            {
                if (SetField(ref _baseYText, value ?? string.Empty, nameof(BaseYText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>基准角度（mBaseAngle，单位 deg；处理器内部 DegToRad）。</summary>
        public string BaseAngleText
        {
            get { return _baseAngleText; }
            set
            {
                if (SetField(ref _baseAngleText, value ?? string.Empty, nameof(BaseAngleText)))
                {
                    SyncScalarToDraft();
                    InvalidatePendingOnBaselineEdited();
                }
            }
        }

        /// <summary>标记点 X（mMarkX，单位 px）。</summary>
        public string MarkXText
        {
            get { return _markXText; }
            set
            {
                if (SetField(ref _markXText, value ?? string.Empty, nameof(MarkXText)))
                {
                    SyncScalarToDraft();
                    InvalidatePendingOnBaselineEdited();
                }
            }
        }

        /// <summary>标记点 Y（mMarkY，单位 px）。</summary>
        public string MarkYText
        {
            get { return _markYText; }
            set
            {
                if (SetField(ref _markYText, value ?? string.Empty, nameof(MarkYText)))
                {
                    SyncScalarToDraft();
                    InvalidatePendingOnBaselineEdited();
                }
            }
        }

        /// <summary>旋转角度（mRotateAngle，单位 deg）。</summary>
        public string RotateAngleText
        {
            get { return _rotateAngleText; }
            set
            {
                if (SetField(ref _rotateAngleText, value ?? string.Empty, nameof(RotateAngleText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>单步角度（mPhiSingle，单位 deg）。</summary>
        public string PhiSingleText
        {
            get { return _phiSingleText; }
            set
            {
                if (SetField(ref _phiSingleText, value ?? string.Empty, nameof(PhiSingleText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>旋转中心 X（mRotateCenterX，单位 px；标定成功且存在旋转点时回填）。</summary>
        public string RotateCenterXText
        {
            get { return _rotateCenterXText; }
            set
            {
                if (SetField(ref _rotateCenterXText, value ?? string.Empty, nameof(RotateCenterXText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>旋转中心 Y（mRotateCenterY，单位 mm；标定成功且存在旋转点时回填）。</summary>
        public string RotateCenterYText
        {
            get { return _rotateCenterYText; }
            set
            {
                if (SetField(ref _rotateCenterYText, value ?? string.Empty, nameof(RotateCenterYText)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>角度取反（mAngleNot）。</summary>
        public bool AngleNot
        {
            get { return _angleNot; }
            set
            {
                if (SetField(ref _angleNot, value, nameof(AngleNot)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>启用旋转中心（mRotateCentre，默认 true）。</summary>
        public bool RotateCentre
        {
            get { return _rotateCentre; }
            set
            {
                if (SetField(ref _rotateCentre, value, nameof(RotateCentre)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>自动清空点（mAutoClear）。</summary>
        public bool AutoClear
        {
            get { return _autoClear; }
            set
            {
                if (SetField(ref _autoClear, value, nameof(AutoClear)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>校验标定结果（mCheckCalResult）。</summary>
        public bool CheckCalResult
        {
            get { return _checkCalResult; }
            set
            {
                if (SetField(ref _checkCalResult, value, nameof(CheckCalResult)))
                {
                    SyncScalarToDraft();
                }
            }
        }

        /// <summary>mSpaceX 校验错误文案。</summary>
        public string SpaceXErrorMessage
        {
            get { return GetFieldError("mSpaceX"); }
        }

        /// <summary>mSpaceX 是否存在校验错误。</summary>
        public bool SpaceXHasError
        {
            get { return SpaceXErrorMessage.Length > 0; }
        }

        /// <summary>mSpaceY 校验错误文案。</summary>
        public string SpaceYErrorMessage
        {
            get { return GetFieldError("mSpaceY"); }
        }

        /// <summary>mSpaceY 是否存在校验错误。</summary>
        public bool SpaceYHasError
        {
            get { return SpaceYErrorMessage.Length > 0; }
        }

        /// <summary>mBaseX 校验错误文案。</summary>
        public string BaseXErrorMessage
        {
            get { return GetFieldError("mBaseX"); }
        }

        /// <summary>mBaseX 是否存在校验错误。</summary>
        public bool BaseXHasError
        {
            get { return BaseXErrorMessage.Length > 0; }
        }

        /// <summary>mBaseY 校验错误文案。</summary>
        public string BaseYErrorMessage
        {
            get { return GetFieldError("mBaseY"); }
        }

        /// <summary>mBaseY 是否存在校验错误。</summary>
        public bool BaseYHasError
        {
            get { return BaseYErrorMessage.Length > 0; }
        }

        /// <summary>mBaseAngle 校验错误文案。</summary>
        public string BaseAngleErrorMessage
        {
            get { return GetFieldError("mBaseAngle"); }
        }

        /// <summary>mBaseAngle 是否存在校验错误。</summary>
        public bool BaseAngleHasError
        {
            get { return BaseAngleErrorMessage.Length > 0; }
        }

        /// <summary>mMarkX 校验错误文案。</summary>
        public string MarkXErrorMessage
        {
            get { return GetFieldError("mMarkX"); }
        }

        /// <summary>mMarkX 是否存在校验错误。</summary>
        public bool MarkXHasError
        {
            get { return MarkXErrorMessage.Length > 0; }
        }

        /// <summary>mMarkY 校验错误文案。</summary>
        public string MarkYErrorMessage
        {
            get { return GetFieldError("mMarkY"); }
        }

        /// <summary>mMarkY 是否存在校验错误。</summary>
        public bool MarkYHasError
        {
            get { return MarkYErrorMessage.Length > 0; }
        }

        /// <summary>mRotateAngle 校验错误文案。</summary>
        public string RotateAngleErrorMessage
        {
            get { return GetFieldError("mRotateAngle"); }
        }

        /// <summary>mRotateAngle 是否存在校验错误。</summary>
        public bool RotateAngleHasError
        {
            get { return RotateAngleErrorMessage.Length > 0; }
        }

        /// <summary>mPhiSingle 校验错误文案。</summary>
        public string PhiSingleErrorMessage
        {
            get { return GetFieldError("mPhiSingle"); }
        }

        /// <summary>mPhiSingle 是否存在校验错误。</summary>
        public bool PhiSingleHasError
        {
            get { return PhiSingleErrorMessage.Length > 0; }
        }

        /// <summary>mRotateCenterX 校验错误文案。</summary>
        public string RotateCenterXErrorMessage
        {
            get { return GetFieldError("mRotateCenterX"); }
        }

        /// <summary>mRotateCenterX 是否存在校验错误。</summary>
        public bool RotateCenterXHasError
        {
            get { return RotateCenterXErrorMessage.Length > 0; }
        }

        /// <summary>mRotateCenterY 校验错误文案。</summary>
        public string RotateCenterYErrorMessage
        {
            get { return GetFieldError("mRotateCenterY"); }
        }

        /// <summary>mRotateCenterY 是否存在校验错误。</summary>
        public bool RotateCenterYHasError
        {
            get { return RotateCenterYErrorMessage.Length > 0; }
        }

        // ===================== 试算输出摘要 =====================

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

        /// <summary>试算输出 Rms（px）。</summary>
        public string TrialRmsText
        {
            get { return _trialRmsText; }
            private set { SetField(ref _trialRmsText, value ?? EmptyDisplayText, nameof(TrialRmsText)); }
        }

        /// <summary>试算输出 ScaleX（mm/px）。</summary>
        public string TrialScaleXText
        {
            get { return _trialScaleXText; }
            private set { SetField(ref _trialScaleXText, value ?? EmptyDisplayText, nameof(TrialScaleXText)); }
        }

        /// <summary>试算输出 ScaleY（mm/px）。</summary>
        public string TrialScaleYText
        {
            get { return _trialScaleYText; }
            private set { SetField(ref _trialScaleYText, value ?? EmptyDisplayText, nameof(TrialScaleYText)); }
        }

        /// <summary>试算输出 RotationDeg（deg）。</summary>
        public string TrialRotationDegText
        {
            get { return _trialRotationDegText; }
            private set { SetField(ref _trialRotationDegText, value ?? EmptyDisplayText, nameof(TrialRotationDegText)); }
        }

        /// <summary>试算输出 TiltDeg（deg）。</summary>
        public string TrialTiltDegText
        {
            get { return _trialTiltDegText; }
            private set { SetField(ref _trialTiltDegText, value ?? EmptyDisplayText, nameof(TrialTiltDegText)); }
        }

        /// <summary>试算输出 RotationCenterX。</summary>
        public string TrialRotationCenterXText
        {
            get { return _trialRotationCenterXText; }
            private set { SetField(ref _trialRotationCenterXText, value ?? EmptyDisplayText, nameof(TrialRotationCenterXText)); }
        }

        /// <summary>试算输出 RotationCenterY。</summary>
        public string TrialRotationCenterYText
        {
            get { return _trialRotationCenterYText; }
            private set { SetField(ref _trialRotationCenterYText, value ?? EmptyDisplayText, nameof(TrialRotationCenterYText)); }
        }

        /// <summary>最近一次应用到编辑器的试算代际号。</summary>
        public long LastTrialGenerationId { get; private set; }

        /// <summary>最近一次试算的目标节点运行状态。</summary>
        public StudioNodeRunState LastTrialNodeState { get; private set; }

        // ===================== 独立标定草稿操作 =====================

        /// <summary>添加一行空白对应点草稿行；只读或已释放时返回 null。</summary>
        public CalibCoordCalibrationPointRow AddPoint()
        {
            ThrowIfDisposed();
            if (!CanEdit)
            {
                return null;
            }

            var row = new CalibCoordCalibrationPointRow();
            row.PropertyChanged += OnCalibrationRowPropertyChanged;
            _calibrationDraft.Points.Add(row);
            OnCalibrationDraftEdited();
            return row;
        }

        /// <summary>删除指定对应点草稿行（只改内存草稿与草稿点表键）。</summary>
        public void RemovePoint(CalibCoordCalibrationPointRow row)
        {
            ThrowIfDisposed();
            if (!CanEdit || row == null)
            {
                return;
            }

            if (_calibrationDraft.Points.Remove(row))
            {
                row.PropertyChanged -= OnCalibrationRowPropertyChanged;
                OnCalibrationDraftEdited();
            }
        }

        /// <summary>添加一行空白旋转点草稿行；只读或已释放时返回 null。</summary>
        public CalibCoordCalibrationRotationPointRow AddRotationPoint()
        {
            ThrowIfDisposed();
            if (!CanEdit)
            {
                return null;
            }

            var row = new CalibCoordCalibrationRotationPointRow();
            row.PropertyChanged += OnCalibrationRowPropertyChanged;
            _calibrationDraft.RotationPoints.Add(row);
            OnCalibrationDraftEdited();
            return row;
        }

        /// <summary>删除指定旋转点草稿行（只改内存草稿与草稿点表键）。</summary>
        public void RemoveRotationPoint(CalibCoordCalibrationRotationPointRow row)
        {
            ThrowIfDisposed();
            if (!CanEdit || row == null)
            {
                return;
            }

            if (_calibrationDraft.RotationPoints.Remove(row))
            {
                row.PropertyChanged -= OnCalibrationRowPropertyChanged;
                OnCalibrationDraftEdited();
            }
        }

        /// <summary>
        /// 计算/验证标定（硬不变量核心门禁）：
        /// 1. 对应点不足 3 对、含非有限数、旋转点不足或标定服务失败时，显式设置中文错误并返回 false，
        ///    既有 <c>mValidCalibSummary</c>、<c>mRotateCenterX/Y</c> 与 <c>CalibrationRef</c> 100% 保持原值；
        /// 2. 仅计算成功才把结果写入内存待提交有效标定结果（不写草稿节点文档，须点击「确定」才提交）；
        /// 3. 存在旋转点（至少 3 个）且计算成功时，将旋转中心回填到 mRotateCenterX/Y 界面输入（同一「确定」才落盘）。
        /// </summary>
        public bool CalculateCalibration()
        {
            ThrowIfDisposed();
            if (_context.IsReadOnly)
            {
                SetCalculationStatus(false, true, "当前处于只读模式，无法计算标定；既有有效标定结果保持不变。");
                return false;
            }

            double baseAngle;
            double markX;
            double markY;
            if (!TryParseFinite(_baseAngleText, out baseAngle)
                || !TryParseFinite(_markXText, out markX)
                || !TryParseFinite(_markYText, out markY))
            {
                InvalidatePendingOnFailure();
                SetCalculationStatus(false, true, "基准角度 mBaseAngle 与标记点 mMarkX/mMarkY 必须为有限数值，无法计算标定；既有有效标定结果保持不变。");
                return false;
            }

            NinePointCalibRequest request;
            string error;
            if (!_calibrationDraft.TryBuildCalibrationRequest(baseAngle, markX, markY, out request, out error))
            {
                InvalidatePendingOnFailure();
                SetCalculationStatus(false, true, error + " 既有有效标定结果保持不变。");
                return false;
            }

            OperationResult<NinePointCalibResult> result;
            try
            {
                result = _calibrationService.Calibrate(request);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("九点标定计算发生异常：{0}", ex.Message);
                InvalidatePendingOnFailure();
                SetCalculationStatus(false, true, "计算标定发生异常：" + ex.Message + "；既有有效标定结果保持不变。");
                return false;
            }

            if (result == null || !result.IsSuccess || result.Value == null)
            {
                string reason = result != null && !string.IsNullOrWhiteSpace(result.Message)
                    ? result.Message
                    : "标定服务未返回有效结果。";
                InvalidatePendingOnFailure();
                SetCalculationStatus(false, true, "标定计算失败：" + reason + " 既有有效标定结果保持不变。");
                return false;
            }

            if (!_calibrationDraft.AcceptPendingResult(result.Value, request.Pixels.Count, DateTime.UtcNow))
            {
                InvalidatePendingOnFailure();
                SetCalculationStatus(false, true, "标定服务返回的矩阵或参数包含非有限数值；既有有效标定结果保持不变。");
                return false;
            }

            if (request.RotationPoints.Count >= 3)
            {
                BackfillRotateCenter(result.Value.RotationCenterX, result.Value.RotationCenterY);
            }

            SetCalculationStatus(
                true,
                false,
                "标定计算成功（有效对应点 " + request.Pixels.Count.ToString(CultureInfo.InvariantCulture)
                    + " 对）：结果已进入待提交草稿，点击二级编辑器「确定」后才会提交到目标节点。");
            RaisePendingSummaryProperties();
            return true;
        }

        // ===================== 校验与提交 =====================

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

            ValidateCalibrationRef(issues);
            ValidateInputSlots(issues);
            ValidatePointTables(issues);
            ValidateAdvancedNumerics(issues);
            if (issues.Count == 0)
            {
                SyncEverythingToDraft();
            }
            else
            {
                // 阻断错误时只同步标量字段（不含非法标定引用、点表与待提交有效标定结果），确保既有有效标定数据不被覆盖。
                SyncScalarToDraft();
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
            TrialRmsText = FormatPortValue(trialSnapshot.NodePortValues, "Rms");
            TrialScaleXText = FormatPortValue(trialSnapshot.NodePortValues, "ScaleX");
            TrialScaleYText = FormatPortValue(trialSnapshot.NodePortValues, "ScaleY");
            TrialRotationDegText = FormatPortValue(trialSnapshot.NodePortValues, "RotationDeg");
            TrialTiltDegText = FormatPortValue(trialSnapshot.NodePortValues, "TiltDeg");
            TrialRotationCenterXText = FormatPortValue(trialSnapshot.NodePortValues, "RotationCenterX");
            TrialRotationCenterYText = FormatPortValue(trialSnapshot.NodePortValues, "RotationCenterY");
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
                CalibCoordOperatorEditorView view = _views[i];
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

        /// <summary>释放编辑器：取消行事件订阅、清空视图与错误缓存并抑制后续回调；重复调用幂等安全。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
            {
                return;
            }

            UnsubscribeAllRows();
            _views.Clear();
            _tabs = null;
            _fieldErrors.Clear();
            _addPointCommand.RaiseCanExecuteChanged();
            _removePointCommand.RaiseCanExecuteChanged();
            _addRotationPointCommand.RaiseCanExecuteChanged();
            _removeRotationPointCommand.RaiseCanExecuteChanged();
            _calculateCalibrationCommand.RaiseCanExecuteChanged();
        }

        private IReadOnlyList<OperatorEditorTabDescriptor> BuildTabs()
        {
            var basicView = new CalibCoordOperatorEditorView
            {
                DataContext = this,
                TabKey = BasicTabKey
            };
            var pointsView = new CalibCoordOperatorEditorView
            {
                DataContext = this,
                TabKey = PointsTabKey
            };
            var advancedView = new CalibCoordOperatorEditorView
            {
                DataContext = this,
                TabKey = AdvancedTabKey
            };
            _views.Clear();
            _views.Add(basicView);
            _views.Add(pointsView);
            _views.Add(advancedView);
            return new ReadOnlyCollection<OperatorEditorTabDescriptor>(new List<OperatorEditorTabDescriptor>
            {
                new OperatorEditorTabDescriptor(BasicTabKey, "基本参数", basicView),
                new OperatorEditorTabDescriptor(PointsTabKey, "标定草稿与计算", pointsView),
                new OperatorEditorTabDescriptor(AdvancedTabKey, "高级参数", advancedView)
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
                UnsubscribeAllRows();
                JObject parameters = draftNode.Parameters ?? new JObject();
                _calibrationDraft.LoadFromParameters(parameters);
                SubscribeAllRows();
                _calibrationRef = draftNode.CalibrationRef ?? string.Empty;
                LoadSlot(parameters, "mInputX", out _inputXMode, out _inputXLiteral, out _inputXLink);
                LoadSlot(parameters, "mInputY", out _inputYMode, out _inputYLiteral, out _inputYLink);
                _pointType = ReadString(parameters, "mPointType", string.Empty);
                _calType = ReadString(parameters, "mCalType", string.Empty);
                _cameraType = ReadString(parameters, "mCamerType", string.Empty);
                _angleType = ReadString(parameters, "mAngleType", string.Empty);
                _deviceIdText = ReadString(parameters, "mDeviceID", string.Empty);
                _likeQueue = ReadString(parameters, "mLikeQueue", string.Empty);
                _spaceXText = ReadNumericText(parameters, "mSpaceX", "0");
                _spaceYText = ReadNumericText(parameters, "mSpaceY", "0");
                _baseXText = ReadNumericText(parameters, "mBaseX", "0");
                _baseYText = ReadNumericText(parameters, "mBaseY", "0");
                _baseAngleText = ReadNumericText(parameters, "mBaseAngle", "0");
                _markXText = ReadNumericText(parameters, "mMarkX", "0");
                _markYText = ReadNumericText(parameters, "mMarkY", "0");
                _rotateAngleText = ReadNumericText(parameters, "mRotateAngle", "0");
                _phiSingleText = ReadNumericText(parameters, "mPhiSingle", "0");
                _rotateCenterXText = ReadNumericText(parameters, "mRotateCenterX", "0");
                _rotateCenterYText = ReadNumericText(parameters, "mRotateCenterY", "0");
                _angleNot = ReadBool(parameters, "mAngleNot", false);
                _rotateCentre = ReadBool(parameters, "mRotateCentre", true);
                _autoClear = ReadBool(parameters, "mAutoClear", false);
                _checkCalResult = ReadBool(parameters, "mCheckCalResult", false);
                _calculationStatusText = "尚未计算标定";
                _hasCalculationError = false;
                _lastCalculationSucceeded = false;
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

        private void LoadSlot(JObject parameters, string key, out ParameterValueMode mode, out string literal, out string link)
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
            _trialRmsText = EmptyDisplayText;
            _trialScaleXText = EmptyDisplayText;
            _trialScaleYText = EmptyDisplayText;
            _trialRotationDegText = EmptyDisplayText;
            _trialTiltDegText = EmptyDisplayText;
            _trialRotationCenterXText = EmptyDisplayText;
            _trialRotationCenterYText = EmptyDisplayText;
        }

        private void ResolveCandidateLists()
        {
            _inputXCandidates = ResolveCandidates("mInputX", (int)BindingPhase.ComputeInput);
            _inputYCandidates = ResolveCandidates("mInputY", (int)BindingPhase.ComputeInput);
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
                Trace.TraceWarning("解析九点标定选源候选失败（端口 {0}）：{1}", portKey, ex.Message);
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

        private void SubscribeAllRows()
        {
            for (int i = 0; i < _calibrationDraft.Points.Count; i++)
            {
                _calibrationDraft.Points[i].PropertyChanged += OnCalibrationRowPropertyChanged;
            }

            for (int i = 0; i < _calibrationDraft.RotationPoints.Count; i++)
            {
                _calibrationDraft.RotationPoints[i].PropertyChanged += OnCalibrationRowPropertyChanged;
            }
        }

        private void UnsubscribeAllRows()
        {
            for (int i = 0; i < _calibrationDraft.Points.Count; i++)
            {
                _calibrationDraft.Points[i].PropertyChanged -= OnCalibrationRowPropertyChanged;
            }

            for (int i = 0; i < _calibrationDraft.RotationPoints.Count; i++)
            {
                _calibrationDraft.RotationPoints[i].PropertyChanged -= OnCalibrationRowPropertyChanged;
            }
        }

        private void OnCalibrationRowPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_suppressNotifications || _context.IsReadOnly || IsDisposed)
            {
                return;
            }

            OnCalibrationDraftEdited();
        }

        private void OnCalibrationDraftEdited()
        {
            ThrowIfDisposed();
            bool hadPending = _calibrationDraft.HasPendingSummary;
            _calibrationDraft.ClearPendingSummary();
            if (!_context.IsReadOnly && _draft != null)
            {
                JObject parameters = EnsureDraftParameters();
                if (parameters != null)
                {
                    // 仅更新草稿中的点表键，绝不触碰 mValidCalibSummary、mRotateCenterX/Y 与 CalibrationRef。
                    _calibrationDraft.WritePointTablesToParameters(parameters);
                    _context.NotifyDraftMutated();
                }
            }

            if (hadPending)
            {
                SetCalculationStatus(false, false, "点表已修改，先前的待提交计算结果已失效；请重新点击「计算/验证标定」。");
            }

            OnPropertyChanged(nameof(PointCountText));
            OnPropertyChanged(nameof(RotationPointCountText));
            RaisePendingSummaryProperties();
        }

        private void InvalidatePendingOnBaselineEdited()
        {
            if (_suppressNotifications || _context.IsReadOnly)
            {
                return;
            }

            if (_calibrationDraft.HasPendingSummary)
            {
                _calibrationDraft.ClearPendingSummary();
                SetCalculationStatus(false, false, "基准角度或标记点已修改，先前的待提交计算结果已失效；请重新点击「计算/验证标定」。");
                RaisePendingSummaryProperties();
            }
        }

        private void InvalidatePendingOnFailure()
        {
            _calibrationDraft.ClearPendingSummary();
            RaisePendingSummaryProperties();
        }

        private void BackfillRotateCenter(double centerX, double centerY)
        {
            _suppressNotifications = true;
            try
            {
                _rotateCenterXText = FormatDouble(centerX);
                _rotateCenterYText = FormatDouble(centerY);
            }
            finally
            {
                _suppressNotifications = false;
            }

            OnPropertyChanged(nameof(RotateCenterXText));
            OnPropertyChanged(nameof(RotateCenterYText));
        }

        private void SetCalculationStatus(bool succeeded, bool isError, string text)
        {
            _lastCalculationSucceeded = succeeded;
            _hasCalculationError = isError;
            _calculationStatusText = text ?? string.Empty;
            OnPropertyChanged(nameof(LastCalculationSucceeded));
            OnPropertyChanged(nameof(HasCalculationError));
            OnPropertyChanged(nameof(CalculationStatusText));
        }

        private void RaisePendingSummaryProperties()
        {
            OnPropertyChanged(nameof(HasPendingSummary));
            OnPropertyChanged(nameof(PendingCalibrationSummaryText));
            OnPropertyChanged(nameof(HasEffectiveSummary));
            OnPropertyChanged(nameof(EffectiveCalibrationSummaryText));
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
            SyncCalibrationRefField();
            _context.NotifyDraftMutated();
        }

        private void SyncEverythingToDraft()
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
            SyncCalibrationRefField();
            _calibrationDraft.WritePointTablesToParameters(parameters);
            _calibrationDraft.WritePendingResultToParameters(parameters);
            _context.NotifyDraftMutated();
        }

        private void SyncCalibrationRefField()
        {
            if (_draft == null)
            {
                return;
            }

            string error;
            if (!CalibCoordCalibrationRefValidator.TryValidate(_calibrationRef, out error))
            {
                return;
            }

            _draft.CalibrationRef = string.IsNullOrWhiteSpace(_calibrationRef) ? null : _calibrationRef;
        }

        private void WriteScalarFields(JObject parameters)
        {
            WriteSlot(parameters, "mInputX", _inputXMode, _inputXLiteral, _inputXLink);
            WriteSlot(parameters, "mInputY", _inputYMode, _inputYLiteral, _inputYLink);
            parameters["mPointType"] = (_pointType ?? string.Empty).Trim();
            parameters["mCalType"] = (_calType ?? string.Empty).Trim();
            parameters["mCamerType"] = (_cameraType ?? string.Empty).Trim();
            parameters["mAngleType"] = (_angleType ?? string.Empty).Trim();
            parameters["mDeviceID"] = (_deviceIdText ?? string.Empty).Trim();
            parameters["mLikeQueue"] = (_likeQueue ?? string.Empty).Trim();
            WriteNonNegativeDouble(parameters, "mSpaceX", _spaceXText);
            WriteNonNegativeDouble(parameters, "mSpaceY", _spaceYText);
            WriteFiniteDouble(parameters, "mBaseX", _baseXText);
            WriteFiniteDouble(parameters, "mBaseY", _baseYText);
            WriteFiniteDouble(parameters, "mBaseAngle", _baseAngleText);
            WriteFiniteDouble(parameters, "mMarkX", _markXText);
            WriteFiniteDouble(parameters, "mMarkY", _markYText);
            WriteFiniteDouble(parameters, "mRotateAngle", _rotateAngleText);
            WriteFiniteDouble(parameters, "mPhiSingle", _phiSingleText);
            WriteFiniteDouble(parameters, "mRotateCenterX", _rotateCenterXText);
            WriteFiniteDouble(parameters, "mRotateCenterY", _rotateCenterYText);
            parameters["mAngleNot"] = _angleNot;
            parameters["mRotateCentre"] = _rotateCentre;
            parameters["mAutoClear"] = _autoClear;
            parameters["mCheckCalResult"] = _checkCalResult;
        }

        private static void WriteSlot(JObject parameters, string key, ParameterValueMode mode, string literal, string link)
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

            parameters[key] = (literal ?? string.Empty).Trim();
        }

        private static void WriteFiniteDouble(JObject parameters, string key, string text)
        {
            if (parameters == null)
            {
                return;
            }

            double parsed;
            if (TryParseFinite(text, out parsed))
            {
                parameters[key] = parsed;
            }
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

        private void ValidateCalibrationRef(List<OperatorEditorValidationIssue> issues)
        {
            string error;
            if (!CalibCoordCalibrationRefValidator.TryValidate(_calibrationRef, out error))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "CalibrationRef",
                    BasicTabKey,
                    "CALIBCOORD_REF_INVALID",
                    error));
            }
        }

        private void ValidateInputSlots(List<OperatorEditorValidationIssue> issues)
        {
            ValidateInputSlot(issues, "mInputX", "输入像素 X 坐标", _inputXMode, _inputXLiteral, _inputXLink);
            ValidateInputSlot(issues, "mInputY", "输入像素 Y 坐标", _inputYMode, _inputYLiteral, _inputYLink);
        }

        private static void ValidateInputSlot(
            List<OperatorEditorValidationIssue> issues,
            string keyName,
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
                        keyName,
                        BasicTabKey,
                        "CALIBCOORD_INPUT_LINK_MISSING",
                        label + "（" + keyName + "）已切换为引用链接，请选择上游数值链接或切回直接值。"));
                }

                return;
            }

            string trimmed = (literal ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return;
            }

            double parsed;
            if (!TryParseFinite(trimmed, out parsed))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    keyName,
                    BasicTabKey,
                    "CALIBCOORD_INPUT_INVALID",
                    label + "（" + keyName + "）直接值必须为有限数值（单位 px），或留空表示不配置。"));
            }
        }

        private void ValidatePointTables(List<OperatorEditorValidationIssue> issues)
        {
            string error;
            if (!_calibrationDraft.ValidatePointsTable(out error))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mCalibPoints",
                    PointsTabKey,
                    "CALIBCOORD_POINTS_INVALID",
                    error));
            }

            if (!_calibrationDraft.ValidateRotationPointsTable(out error))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mRotationPoints",
                    PointsTabKey,
                    "CALIBCOORD_ROTATION_POINTS_INVALID",
                    error));
            }
        }

        private void ValidateAdvancedNumerics(List<OperatorEditorValidationIssue> issues)
        {
            ValidateNonNegative(issues, "mSpaceX", "X 方向间距 mSpaceX", "mm");
            ValidateNonNegative(issues, "mSpaceY", "Y 方向间距 mSpaceY", "mm");
            ValidateFinite(issues, "mBaseX", "基准点 mBaseX", "mm");
            ValidateFinite(issues, "mBaseY", "基准点 mBaseY", "mm");
            ValidateFinite(issues, "mBaseAngle", "基准角度 mBaseAngle", "deg");
            ValidateFinite(issues, "mMarkX", "标记点 mMarkX", "px");
            ValidateFinite(issues, "mMarkY", "标记点 mMarkY", "px");
            ValidateFinite(issues, "mRotateAngle", "旋转角度 mRotateAngle", "deg");
            ValidateFinite(issues, "mPhiSingle", "单步角度 mPhiSingle", "deg");
            ValidateFinite(issues, "mRotateCenterX", "旋转中心 mRotateCenterX", "px");
            ValidateFinite(issues, "mRotateCenterY", "旋转中心 mRotateCenterY", "mm");
        }

        private string ReadNumericTextByKey(string fieldKey)
        {
            switch (fieldKey)
            {
                case "mSpaceX":
                    return _spaceXText;
                case "mSpaceY":
                    return _spaceYText;
                case "mBaseX":
                    return _baseXText;
                case "mBaseY":
                    return _baseYText;
                case "mBaseAngle":
                    return _baseAngleText;
                case "mMarkX":
                    return _markXText;
                case "mMarkY":
                    return _markYText;
                case "mRotateAngle":
                    return _rotateAngleText;
                case "mPhiSingle":
                    return _phiSingleText;
                case "mRotateCenterX":
                    return _rotateCenterXText;
                case "mRotateCenterY":
                    return _rotateCenterYText;
                default:
                    return string.Empty;
            }
        }

        private void ValidateNonNegative(
            List<OperatorEditorValidationIssue> issues,
            string fieldKey,
            string label,
            string unit)
        {
            double parsed;
            if (!TryParseFinite(ReadNumericTextByKey(fieldKey), out parsed) || parsed < 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey,
                    AdvancedTabKey,
                    "CALIBCOORD_SPACE_INVALID",
                    label + "（" + fieldKey + "）必须为不小于 0 的有限数值（单位 " + unit + "）。"));
            }
        }

        private void ValidateFinite(
            List<OperatorEditorValidationIssue> issues,
            string fieldKey,
            string label,
            string unit)
        {
            double parsed;
            if (!TryParseFinite(ReadNumericTextByKey(fieldKey), out parsed))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey,
                    AdvancedTabKey,
                    "CALIBCOORD_NUMERIC_INVALID",
                    label + "（" + fieldKey + "）必须为有限数值（单位 " + unit + "）。"));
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

            OnPropertyChanged(nameof(CalibrationRefErrorMessage));
            OnPropertyChanged(nameof(CalibrationRefHasError));
            OnPropertyChanged(nameof(InputXErrorMessage));
            OnPropertyChanged(nameof(InputXHasError));
            OnPropertyChanged(nameof(InputYErrorMessage));
            OnPropertyChanged(nameof(InputYHasError));
            OnPropertyChanged(nameof(SpaceXErrorMessage));
            OnPropertyChanged(nameof(SpaceXHasError));
            OnPropertyChanged(nameof(SpaceYErrorMessage));
            OnPropertyChanged(nameof(SpaceYHasError));
            OnPropertyChanged(nameof(BaseXErrorMessage));
            OnPropertyChanged(nameof(BaseXHasError));
            OnPropertyChanged(nameof(BaseYErrorMessage));
            OnPropertyChanged(nameof(BaseYHasError));
            OnPropertyChanged(nameof(BaseAngleErrorMessage));
            OnPropertyChanged(nameof(BaseAngleHasError));
            OnPropertyChanged(nameof(MarkXErrorMessage));
            OnPropertyChanged(nameof(MarkXHasError));
            OnPropertyChanged(nameof(MarkYErrorMessage));
            OnPropertyChanged(nameof(MarkYHasError));
            OnPropertyChanged(nameof(RotateAngleErrorMessage));
            OnPropertyChanged(nameof(RotateAngleHasError));
            OnPropertyChanged(nameof(PhiSingleErrorMessage));
            OnPropertyChanged(nameof(PhiSingleHasError));
            OnPropertyChanged(nameof(RotateCenterXErrorMessage));
            OnPropertyChanged(nameof(RotateCenterXHasError));
            OnPropertyChanged(nameof(RotateCenterYErrorMessage));
            OnPropertyChanged(nameof(RotateCenterYHasError));
            OnPropertyChanged(nameof(PointsErrorMessage));
            OnPropertyChanged(nameof(PointsHasError));
        }

        private static string FormatSummary(CalibCoordValidCalibrationSummary summary)
        {
            if (summary == null)
            {
                return string.Empty;
            }

            IReadOnlyList<double> matrix = summary.Matrix;
            var builder = new StringBuilder();
            builder.Append("矩阵 Matrix: [")
                .Append(FormatDouble(matrix[0])).Append(", ")
                .Append(FormatDouble(matrix[1])).Append(", ")
                .Append(FormatDouble(matrix[2])).Append("; ")
                .Append(FormatDouble(matrix[3])).Append(", ")
                .Append(FormatDouble(matrix[4])).Append(", ")
                .Append(FormatDouble(matrix[5])).Append("]");
            builder.AppendLine();
            builder.Append("Rms: ").Append(FormatDouble(summary.Rms)).Append(" px")
                .Append("；ScaleX: ").Append(FormatDouble(summary.ScaleX)).Append(" mm/px")
                .Append("；ScaleY: ").Append(FormatDouble(summary.ScaleY)).Append(" mm/px");
            builder.AppendLine();
            builder.Append("RotationDeg: ").Append(FormatDouble(summary.RotationDeg)).Append(" deg")
                .Append("；TiltDeg: ").Append(FormatDouble(summary.TiltDeg)).Append(" deg");
            builder.AppendLine();
            builder.Append("旋转中心: (").Append(FormatDouble(summary.RotationCenterX)).Append(", ")
                .Append(FormatDouble(summary.RotationCenterY)).Append(")")
                .Append("；点数: ").Append(summary.PointCount.ToString(CultureInfo.InvariantCulture))
                .Append("；更新时间(UTC): ").Append(summary.UpdatedUtc ?? string.Empty);
            return builder.ToString();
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
                throw new ObjectDisposedException(nameof(CalibCoordOperatorEditorViewModel));
            }
        }

        /// <summary>编辑器局部中继命令：CanExecute 实时反映只读与在途状态。</summary>
        private sealed class RelayCommand : ICommand
        {
            private readonly Action<object> _execute;
            private readonly Predicate<object> _canExecute;

            public RelayCommand(Action<object> execute, Predicate<object> canExecute = null)
            {
                _execute = execute ?? throw new ArgumentNullException(nameof(execute));
                _canExecute = canExecute;
            }

            public event EventHandler CanExecuteChanged;

            public bool CanExecute(object parameter)
            {
                return _canExecute == null || _canExecute(parameter);
            }

            public void Execute(object parameter)
            {
                if (!CanExecute(parameter))
                {
                    return;
                }

                _execute(parameter);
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
