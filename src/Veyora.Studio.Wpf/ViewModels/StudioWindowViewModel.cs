using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.Input;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;
using Veyora.Platform.FlowAdapters;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Editing.Flows;
using Veyora.Studio.Wpf.Editing.Links;
using Veyora.Studio.Wpf.Editing.Nodes;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.CreateRoi;
using Veyora.Studio.Wpf.Editors.Matching;
using Veyora.Studio.Wpf.Editors.MeasureCircle;
using Veyora.Studio.Wpf.Managers;
using Veyora.Studio.Wpf.Media;
using Veyora.Studio.Wpf.Services;
using Veyora.Wpf.Common.Canvas;
using Veyora.Wpf.Common.ViewModels;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>
    /// Veyora Vision Studio 工作台主视图模型：编排工程新建/打开/导入/保存/另存与脏状态提示，
    /// 维护流程页签、节点选择、只读参数浮窗、只读图像结果区与双区布局模式。
    /// 所有工程持久化动作经 <see cref="IStudioProjectGateway"/> 进入内核；所有用户询问经
    /// <see cref="IStudioDialogService"/>，界面层不直接接触窗口、文件对话框或内核类型。
    /// </summary>
    public sealed class StudioWindowViewModel : ViewModelBase
    {
        private const string BrandText = "Veyora Vision";
        private const string BrandWorkbenchText = "视觉工作台";

        private readonly IStudioProjectGateway _gateway;
        private readonly IStudioAsyncProjectGateway _asyncGateway;
        private readonly IStudioDialogService _dialogs;
        private readonly Dictionary<string, VisionToolDescriptor> _descriptors;
        private readonly List<string> _logHistory = new List<string>();
        private readonly ObservableCollection<FlowNodeViewModel> _emptyNodes = new ObservableCollection<FlowNodeViewModel>();
        private readonly NodeEditService _nodeEditService;
        private readonly NodeEditMenuBuilder _nodeEditMenuBuilder;
        private readonly IStudioLinkEditService _linkEditService;
        private readonly StudioFlowManagementService _flowManagement;
        private readonly IStudioDebugSession _debugSession;
        private readonly Func<StudioProjectSessionData, StudioDebugRunOptions> _debugRunOptionsFactory;
        private readonly StudioRunHistoryStore _runHistoryStore;
        private readonly StudioImageSourceSelectionController _imageSelection;
        private readonly StudioPortResultProjector _portProjector;
        private readonly OperatorDraftTrialService _trialService;
        private readonly IStudioDebugSession _trialDebugSession;
        private readonly OperatorEditorCoordinator _editorCoordinator;
        private readonly Dictionary<string, string> _stagedModelRegistrations =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _pendingStagedModelMappings =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _pendingModelInvalidationPaths = new List<string>();
        private StudioRawRunOutputs _lastRawRunOutputs;
        private string _lastRawRunOutputsFlowName = string.Empty;
        private CanvasOverlayRenderOptions _overlayRenderOptions = CanvasOverlayRenderOptions.Default;
        private RoiShape _activeRoiShape;
        private CircleCaliperHandleModel _activeCircleCaliper;
        private NodeParameterClipboard _parameterClipboard = NodeParameterClipboard.Empty;
        private StudioOperatorEditorHostViewModel _editorHost;
        private ProjectFlow<JObject> _pendingEditorFlow;
        private string _pendingEditorNodeId = string.Empty;

        private StudioProjectSessionData _session;
        private StudioFlowTabViewModel _selectedFlow;
        private FlowNodeViewModel _selectedNode;
        private bool _isDirty;
        private string _logText = string.Empty;
        private string _lastDirectory;
        private string _lastLinkPreviewFailure;

        private bool _isProjectBusy;
        private string _busyMessage = string.Empty;
        private CancellationTokenSource _projectIoCts;
        private Task _activeProjectIoTask;
        private bool _lastProjectIoCanceled;
        private bool _isClosing;
        private StudioCloseApprovalSnapshot _closeApprovalSnapshot;

        private bool _isRunning;
        private bool _isDisposed;
        private IReadOnlyDictionary<string, StudioNodeRunSnapshot> _lastNodeSnapshots;
        private StudioFirstIssueInfo _firstIssue;
        private StudioNodeRunState _lastRunOverallState = StudioNodeRunState.NotRun;
        private bool _hasRunResult;
        private string _runElapsedText = "—";
        private string _firstIssueBannerText = string.Empty;
        private int _lastRunBusGuardCount;
        private long _displayFrameVersion;
        private StudioImageSourceItem _selectedImageSource;
        private bool _isSyncingImageSelection;

        private StudioLayoutMode _layoutMode = StudioLayoutMode.Balanced;
        private double _splitRatio = StudioCanvasMetrics.BalancedSplitRatio;

        private StudioRightPaneTab _rightPaneTab = StudioRightPaneTab.Image;
        private StudioResultTab _resultTab = StudioResultTab.Current;

        private double _viewportZoom = 1.0;
        private double _viewportOffsetX;
        private double _viewportOffsetY;

        private ToolCategoryViewModel _activeToolCategory;
        private bool _isToolFlyoutOpen;

        private bool _isParameterPopupVisible;
        private FlowNodeViewModel _parameterPopupNode;
        private double _parameterPopupX;
        private double _parameterPopupY;
        private string _parameterRowsEmptyText = "该节点没有参数记录。";

        /// <summary>创建主视图模型并绑定命令与工具目录分类。</summary>
        /// <param name="gateway">工程访问网关（实现 <see cref="IStudioAsyncProjectGateway"/> 时启用异步可取消 I/O；否则自动回退兼容同步）。</param>
        /// <param name="dialogs">界面交互边界（对话框与文件选择器）。</param>
        /// <param name="toolDescriptors">真实平台工具描述目录。</param>
        /// <param name="debugSession">可选调试运行会话；为 null 时自动创建并由视图模型释放。</param>
        /// <param name="debugRunOptionsFactory">可选调试运行选项工厂（集成测试可注入基线目录/平台依赖）；为 null 时使用会话资源根与默认策略。</param>
        /// <param name="editorFactories">可选算子编辑器工厂注册表；为 null 时等价于空注册表（全部工具优雅降级只读兜底）。</param>
        /// <param name="trialDebugSession">可选草稿试算隔离调试会话（与主流程运行会话完全隔离）；为 null 时自动创建并由视图模型统一释放。</param>
        public StudioWindowViewModel(
            IStudioProjectGateway gateway,
            IStudioDialogService dialogs,
            IEnumerable<VisionToolDescriptor> toolDescriptors,
            IStudioDebugSession debugSession = null,
            Func<StudioProjectSessionData, StudioDebugRunOptions> debugRunOptionsFactory = null,
            OperatorEditorFactoryRegistry editorFactories = null,
            IStudioDebugSession trialDebugSession = null)
        {
            _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
            _asyncGateway = gateway as IStudioAsyncProjectGateway;
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            if (toolDescriptors == null)
            {
                throw new ArgumentNullException(nameof(toolDescriptors));
            }

            var ordered = new List<VisionToolDescriptor>();
            _descriptors = new Dictionary<string, VisionToolDescriptor>(StringComparer.Ordinal);
            foreach (VisionToolDescriptor descriptor in toolDescriptors)
            {
                if (descriptor == null)
                {
                    continue;
                }

                ordered.Add(descriptor);
                _descriptors[descriptor.ToolTypeId] = descriptor;
            }

            _nodeEditService = new NodeEditService();
            _nodeEditMenuBuilder = new NodeEditMenuBuilder(_nodeEditService);
            _linkEditService = new StudioLinkEditService();
            _flowManagement = new StudioFlowManagementService();
            _debugSession = debugSession ?? new StudioDebugSession();
            _debugRunOptionsFactory = debugRunOptionsFactory;
            _runHistoryStore = new StudioRunHistoryStore();
            _imageSelection = new StudioImageSourceSelectionController();
            _portProjector = new StudioPortResultProjector();
            _trialDebugSession = trialDebugSession ?? new StudioDebugSession();
            _trialService = new OperatorDraftTrialService(_trialDebugSession);
            _editorCoordinator = new OperatorEditorCoordinator(
                editorFactories,
                ordered,
                _trialService,
                ConfirmDiscardEditorDraft,
                ResolveEditorLinkCandidates);

            ToolCategories = StudioToolCatalog.BuildCategories(ordered);
            ToolCountNumber = ordered.Count.ToString(CultureInfo.InvariantCulture);
            ToolCountText = "首期范围：档位 1 · " + ordered.Count + " 个内置工具";

            Flows = new ObservableCollection<StudioFlowTabViewModel>();
            SelectedNodeOutputRows = new ObservableCollection<PortRowViewModel>();
            ParameterPopupRows = new ObservableCollection<ParameterRowViewModel>();
            ParameterPopupPortRows = new ObservableCollection<PortRowViewModel>();
            ImageSources = new ObservableCollection<StudioImageSourceItem>();
            RunHistory = new ObservableCollection<StudioRunHistoryEntry>();

            NewProjectCommand = new StudioProjectIoCommand(NewProject, NewProjectAsync, () => !IsProjectBusy && !IsRunning && !_isClosing);
            OpenProjectCommand = new StudioProjectIoCommand(OpenProject, OpenProjectAsync, () => !IsProjectBusy && !IsRunning && !_isClosing);
            ImportLegacyProjectCommand = new StudioProjectIoCommand(ImportLegacyProject, ImportLegacyProjectAsync, () => !IsProjectBusy && !IsRunning && !_isClosing);
            SaveCommand = new StudioProjectIoCommand(Save, () => SaveCommandAsync(false), () => CanSave && !IsProjectBusy && !IsRunning && !_isClosing);
            SaveAsCommand = new StudioProjectIoCommand(SaveAs, () => SaveCommandAsync(true), () => CanSave && !IsProjectBusy && !IsRunning && !_isClosing);
            CancelProjectIoCommand = new RelayCommand(CancelProjectIo, () => IsProjectBusy);
            RenameFlowCommand = new RelayCommand<StudioFlowTabViewModel>(RenameFlow, CanRenameFlow);
            DeleteFlowCommand = new RelayCommand<StudioFlowTabViewModel>(DeleteFlow, CanDeleteFlow);
            RunFlowCommand = new RelayCommand(RunFlow, () => CanRunFlow);
            StopFlowCommand = new RelayCommand(StopFlow, () => IsRunning);
            JumpToFirstIssueCommand = new RelayCommand(JumpToFirstIssue, () => _firstIssue != null);
            JumpToHistoryIssueCommand = new RelayCommand<StudioRunHistoryEntry>(JumpToHistoryIssue, entry => entry != null && entry.FirstIssue != null);
            SetBalancedLayoutCommand = new RelayCommand(() => SetLayoutMode(StudioLayoutMode.Balanced));
            SetDebugLayoutCommand = new RelayCommand(() => SetLayoutMode(StudioLayoutMode.Debug));
            ResetSplitCommand = new RelayCommand(ResetSplitRatio);
            AddFlowCommand = new RelayCommand(AddFlow, () => CanEdit && !IsProjectBusy && !IsRunning);
            SelectFlowCommand = new RelayCommand<StudioFlowTabViewModel>(SelectFlowTab);
            SelectNodeCommand = new RelayCommand<FlowNodeViewModel>(SelectNode);
            ClearSelectionCommand = new RelayCommand(() => SelectNode(null));
            OpenNodeParametersCommand = new RelayCommand<FlowNodeViewModel>(OpenParameterPopup);
            CloseParameterPopupCommand = new RelayCommand(CloseParameterPopup);
            ShowImageTabCommand = new RelayCommand(() => RightPaneTab = StudioRightPaneTab.Image);
            ShowModuleResultsTabCommand = new RelayCommand(() => RightPaneTab = StudioRightPaneTab.ModuleResults);
            ShowCurrentResultCommand = new RelayCommand(() => ResultTab = StudioResultTab.Current);
            ShowHistoryResultCommand = new RelayCommand(() => ResultTab = StudioResultTab.History);
            ShowHelpResultCommand = new RelayCommand(() => ResultTab = StudioResultTab.Help);
            OpenToolFlyoutCommand = new RelayCommand<ToolCategoryViewModel>(OpenToolFlyout);
            CloseToolFlyoutCommand = new RelayCommand(CloseToolFlyout);
            OpenCameraManagerCommand = new RelayCommand(OpenCameraManager, () => CanOpenProjectManager);
            OpenCommsManagerCommand = new RelayCommand(OpenCommsManager, () => CanOpenProjectManager);
            OpenVariableManagerCommand = new RelayCommand(OpenVariableManager, () => CanOpenProjectManager && _selectedFlow != null);

            StatusMessage = "就绪";
            AppendLog("工作台已启动（未打开工程，未连接设备）");
        }

        #region 固定标识与命令

        /// <summary>品牌名。</summary>
        public string BrandName => BrandText;

        /// <summary>品牌副标题。</summary>
        public string BrandSubtitle => BrandWorkbenchText;

        /// <summary>新建工程命令。</summary>
        public StudioProjectIoCommand NewProjectCommand { get; }

        /// <summary>打开 .VY 工程命令。</summary>
        public StudioProjectIoCommand OpenProjectCommand { get; }

        /// <summary>导入旧版 *.rvproj.json 工程命令（只读原件，内存升级）。</summary>
        public StudioProjectIoCommand ImportLegacyProjectCommand { get; }

        /// <summary>保存命令（无原生路径时自动进入另存为）。</summary>
        public StudioProjectIoCommand SaveCommand { get; }

        /// <summary>另存为 .VY 命令。</summary>
        public StudioProjectIoCommand SaveAsCommand { get; }

        /// <summary>取消当前在途工程 I/O 命令。</summary>
        public IRelayCommand CancelProjectIoCommand { get; }

        /// <summary>重命名流程页签命令（参数为目标页签；为 null 时作用于当前选中流程）。</summary>
        public IRelayCommand<StudioFlowTabViewModel> RenameFlowCommand { get; }

        /// <summary>删除流程页签命令（参数为目标页签；为 null 时作用于当前选中流程）。</summary>
        public IRelayCommand<StudioFlowTabViewModel> DeleteFlowCommand { get; }

        /// <summary>运行当前流程命令（离线调试运行引擎）。</summary>
        public IRelayCommand RunFlowCommand { get; }

        /// <summary>请求停止当前在途运行命令。</summary>
        public IRelayCommand StopFlowCommand { get; }

        /// <summary>跳转并选中本轮首错顶层节点命令。</summary>
        public IRelayCommand JumpToFirstIssueCommand { get; }

        /// <summary>跳转历史记录首错节点命令。</summary>
        public IRelayCommand<StudioRunHistoryEntry> JumpToHistoryIssueCommand { get; }

        /// <summary>切到均衡编辑布局。</summary>
        public IRelayCommand SetBalancedLayoutCommand { get; }

        /// <summary>切到大图调试布局。</summary>
        public IRelayCommand SetDebugLayoutCommand { get; }

        /// <summary>复位分隔比例到当前布局模式默认值。</summary>
        public IRelayCommand ResetSplitCommand { get; }

        /// <summary>在当前流程后新增一个空流程。</summary>
        public IRelayCommand AddFlowCommand { get; }

        /// <summary>切换流程页签。</summary>
        public IRelayCommand<StudioFlowTabViewModel> SelectFlowCommand { get; }

        /// <summary>选择流程节点。</summary>
        public IRelayCommand<FlowNodeViewModel> SelectNodeCommand { get; }

        /// <summary>取消节点选择（画布空白单击）。</summary>
        public IRelayCommand ClearSelectionCommand { get; }

        /// <summary>双击节点打开只读参数浮窗。</summary>
        public IRelayCommand<FlowNodeViewModel> OpenNodeParametersCommand { get; }

        /// <summary>关闭参数浮窗。</summary>
        public IRelayCommand CloseParameterPopupCommand { get; }

        /// <summary>切到右侧“图像”页签。</summary>
        public IRelayCommand ShowImageTabCommand { get; }

        /// <summary>切到右侧“模块结果”页签。</summary>
        public IRelayCommand ShowModuleResultsTabCommand { get; }

        /// <summary>切到结果区“当前结果”页签。</summary>
        public IRelayCommand ShowCurrentResultCommand { get; }

        /// <summary>切到结果区“历史结果”页签。</summary>
        public IRelayCommand ShowHistoryResultCommand { get; }

        /// <summary>切到结果区“帮助”页签。</summary>
        public IRelayCommand ShowHelpResultCommand { get; }

        /// <summary>展开某分类的三列工具卡浮层。</summary>
        public IRelayCommand<ToolCategoryViewModel> OpenToolFlyoutCommand { get; }

        /// <summary>收起工具卡浮层。</summary>
        public IRelayCommand CloseToolFlyoutCommand { get; }

        /// <summary>打开相机管理弹窗（编辑工程级相机配置；只读保护工程以只读查看模式打开）。</summary>
        public IRelayCommand OpenCameraManagerCommand { get; }

        /// <summary>打开通信配置（离线）弹窗（编辑工程扩展 studio.comms；只读保护工程以只读查看模式打开）。</summary>
        public IRelayCommand OpenCommsManagerCommand { get; }

        /// <summary>打开变量管理弹窗（编辑当前流程变量表；只读保护工程以只读查看模式打开）。</summary>
        public IRelayCommand OpenVariableManagerCommand { get; }

        #endregion

        #region 工程会话状态

        /// <summary>当前会话数据（只读访问，供测试核对底层文档；未打开工程为 null）。</summary>
        public StudioProjectSessionData Session => _session;

        /// <summary>是否已打开（或新建）工程。</summary>
        public bool HasProject => _session != null;

        /// <summary>是否显示“尚未打开工程”画布空态。</summary>
        public bool ShowNoProjectHint => _session == null;

        /// <summary>是否显示“空流程”画布空态（已打开工程但当前流程无顶层节点）。</summary>
        public bool ShowEmptyFlowHint => _session != null && _selectedFlow != null && _selectedFlow.Nodes.Count == 0;

        /// <summary>是否存在未保存改动（由内核会话基线比较得出）。</summary>
        public bool IsDirty => _isDirty;

        /// <summary>工程是否处于只读保护（含未安装扩展的工站/工具数据，禁止升级、编辑与保存）。</summary>
        public bool IsReadOnlyProtected => _session != null && _session.IsReadOnlyProtected;

        /// <summary>只读保护原因说明。</summary>
        public string ProtectionNotice => _session != null ? _session.ProtectionReason : string.Empty;

        /// <summary>是否允许编辑当前工程（已打开且非只读保护）。</summary>
        public bool CanEdit => _session != null && !_session.IsReadOnlyProtected;

        /// <summary>是否允许保存当前工程。</summary>
        public bool CanSave => CanEdit;

        /// <summary>标题栏工程芯片名称。</summary>
        public string ProjectChipName
        {
            get
            {
                if (_session == null)
                {
                    return "未打开工程";
                }

                if (!string.IsNullOrEmpty(_session.NativePath))
                {
                    return Path.GetFileName(_session.NativePath);
                }

                if (!string.IsNullOrEmpty(_session.SourcePath))
                {
                    return Path.GetFileName(_session.SourcePath);
                }

                return "未命名工程";
            }
        }

        /// <summary>工程路径提示（未保存时给出说明）。</summary>
        public string ProjectPathTooltip
        {
            get
            {
                if (_session == null)
                {
                    return "当前未打开工程";
                }

                if (!string.IsNullOrEmpty(_session.NativePath))
                {
                    return _session.NativePath;
                }

                if (!string.IsNullOrEmpty(_session.SourcePath))
                {
                    return "来源（只读）：" + _session.SourcePath;
                }

                return "新建工程尚未保存为 .VY 单文件";
            }
        }

        /// <summary>版本徽标文本（v3 · 节点 ID；只读保护的旧工程明确标注旧版只读）。</summary>
        public string SchemaBadgeText
        {
            get
            {
                if (_session == null)
                {
                    return string.Empty;
                }

                if (_session.IsReadOnlyProtected && _session.Document.SchemaVersion != ProjectJson.NodeIdentitySchemaVersion)
                {
                    return "v" + _session.Document.SchemaVersion.ToString(CultureInfo.InvariantCulture) + " · 旧版只读";
                }

                return "v3 · 节点 ID";
            }
        }

        /// <summary>来源徽标文本。</summary>
        public string SourceBadgeText
        {
            get
            {
                if (_session == null)
                {
                    return string.Empty;
                }

                if (_session.IsReadOnlyProtected)
                {
                    return "只读保护";
                }

                switch (_session.Origin)
                {
                    case StudioProjectOrigin.LegacyJsonImport:
                        return "源 v" + _session.SourceSchemaVersion.ToString(CultureInfo.InvariantCulture) + " → v3";
                    case StudioProjectOrigin.NativePackage:
                        return ".VY 单文件";
                    default:
                        return _session.NativePath == null ? "新建" : "新建 · .VY";
                }
            }
        }

        /// <summary>窗口标题（品牌 + 工程名 + 未保存星号）。</summary>
        public string WindowTitle
        {
            get
            {
                if (_session == null)
                {
                    return BrandText + " — " + BrandWorkbenchText;
                }

                return BrandText + " — " + ProjectChipName + (_isDirty ? " *" : string.Empty);
            }
        }

        /// <summary>最近日志行（状态栏展示）。</summary>
        public string LogText
        {
            get => _logText;
            private set => SetProperty(ref _logText, value ?? string.Empty);
        }

        /// <summary>本次会话日志历史（只读快照）。</summary>
        public IReadOnlyList<string> LogHistory => _logHistory;

        #endregion

        #region 流程页签与节点

        /// <summary>工程流程页签集合。</summary>
        public ObservableCollection<StudioFlowTabViewModel> Flows { get; }

        /// <summary>是否至少存在一个流程页签。</summary>
        public bool HasFlows => Flows.Count > 0;

        /// <summary>当前选中流程页签。</summary>
        public StudioFlowTabViewModel SelectedFlow => _selectedFlow;

        /// <summary>当前流程名称。</summary>
        public string SelectedFlowName => _selectedFlow != null ? _selectedFlow.Name : string.Empty;

        /// <summary>当前流程的节点集合（绑定到画布）。</summary>
        public ObservableCollection<FlowNodeViewModel> Nodes => _selectedFlow != null ? _selectedFlow.Nodes : _emptyNodes;

        /// <summary>流程页签条右侧元信息。</summary>
        public string FlowMetaText
        {
            get
            {
                if (_selectedFlow == null)
                {
                    return "无流程";
                }

                return "共 " + _selectedFlow.Nodes.Count.ToString(CultureInfo.InvariantCulture) + " 个节点";
            }
        }

        /// <summary>当前选中节点（未选中为 null）。</summary>
        public FlowNodeViewModel SelectedNode => _selectedNode;

        /// <summary>是否存在选中节点。</summary>
        public bool HasSelectedNode => _selectedNode != null;

        /// <summary>面包屑：当前流程名。</summary>
        public string BreadcrumbFlowName => _selectedFlow != null ? _selectedFlow.Name : string.Empty;

        /// <summary>面包屑：当前节点名（未选中为空）。</summary>
        public string BreadcrumbNodeName => _selectedNode != null ? _selectedNode.Name : string.Empty;

        /// <summary>面包屑：当前节点永久 ID 文本。</summary>
        public string BreadcrumbNodeId => _selectedNode != null ? _selectedNode.NodeIdDisplay : string.Empty;

        /// <summary>面包屑：当前节点启用状态文本。</summary>
        public string BreadcrumbNodeStatus => _selectedNode != null ? _selectedNode.StatusText : string.Empty;

        /// <summary>选中节点显示名（结果区标题）。</summary>
        public string SelectedNodeName => _selectedNode != null ? _selectedNode.Name : string.Empty;

        /// <summary>选中节点 ID 文本。</summary>
        public string SelectedNodeIdText => _selectedNode != null ? _selectedNode.NodeIdDisplay : string.Empty;

        /// <summary>选中节点工具显示名。</summary>
        public string SelectedNodeToolDisplayName => _selectedNode != null ? _selectedNode.ToolDisplayName : string.Empty;

        /// <summary>选中节点启用状态文本。</summary>
        public string SelectedNodeStatusText => _selectedNode != null ? _selectedNode.StatusText : string.Empty;

        /// <summary>选中节点分类图标键。</summary>
        public string SelectedNodeIconKey => _selectedNode != null ? _selectedNode.IconKey : "Unknown";

        /// <summary>选中节点分类键。</summary>
        public string SelectedNodeCategoryKey => _selectedNode != null ? _selectedNode.CategoryKey : "unknown";

        /// <summary>选中节点输出端口只读行（无真实结果，值恒为“—”）。</summary>
        public ObservableCollection<PortRowViewModel> SelectedNodeOutputRows { get; }

        /// <summary>选中节点是否有可展示的输出端口定义。</summary>
        public bool HasSelectedNodeOutputRows => SelectedNodeOutputRows.Count > 0;

        /// <summary>选中节点无输出端口时的说明文本。</summary>
        public string SelectedNodeOutputsEmptyText
        {
            get
            {
                if (_selectedNode == null)
                {
                    return "未选择节点";
                }

                if (!_selectedNode.IsKnownTool)
                {
                    return "未识别工具：未注册描述，无法列出输出端口";
                }

                return "该工具未定义输出端口";
            }
        }

        /// <summary>是否正在执行工程新建/打开/导入/保存（忙碌期间禁用重入与运行/编辑命令）。</summary>
        public bool IsProjectBusy
        {
            get => _isProjectBusy;
            private set => _isProjectBusy = value;
        }

        /// <summary>当前工程 I/O 忙碌说明（空闲时为空字符串）。</summary>
        public string BusyMessage
        {
            get => _busyMessage;
            private set => _busyMessage = value ?? string.Empty;
        }

        private bool CanRunProjectIo => !IsProjectBusy;

        #endregion

        #region 离线调试运行、独立图像选源与历史状态

        private static readonly IReadOnlyDictionary<string, StudioNodeRunSnapshot> EmptyNodeSnapshots =
            new ReadOnlyDictionary<string, StudioNodeRunSnapshot>(
                new Dictionary<string, StudioNodeRunSnapshot>(StringComparer.Ordinal));

        /// <summary>是否正在后台运行当前流程（含停止排空中）。</summary>
        public bool IsRunning
        {
            get => _isRunning;
            private set => _isRunning = value;
        }

        /// <summary>是否存在在途运行、工程 I/O 或草稿试算（供主窗口关闭前决定是否先异步取消并排空）。</summary>
        public bool HasPendingWork => _isRunning
            || _isProjectBusy
            || (_debugSession != null && _debugSession.IsRunning)
            || (_trialService != null && _trialService.IsTrialRunning);

        /// <summary>
        /// 是否处于关闭排空/放行流程中：置位期间冻结外部新运行与新工程 I/O（关闭流程内部的未保存确认保存不受影响），
        /// 取消关闭、排空超时或主窗口撤销放行后复位；确认放行关闭时保持置位直至窗口实际关闭。
        /// </summary>
        public bool IsClosing => _isClosing;

        /// <summary>视图模型是否已释放（主窗口关闭后为 true）。</summary>
        public bool IsDisposed => _isDisposed;

        /// <summary>是否允许发起当前流程的运行（需已打开可编辑工程且无运行/I/O 在途、未处于关闭冻结）。</summary>
        public bool CanRunFlow => _session != null && _selectedFlow != null && !_session.IsReadOnlyProtected && !IsProjectBusy && !IsRunning && !_isClosing;

        /// <summary>是否已产生至少一轮运行结果（含取消/失败）。</summary>
        public bool HasRunResult => _hasRunResult;

        /// <summary>本轮或最近一轮是否存在首错/首异常定位信息。</summary>
        public bool HasFirstIssue => _firstIssue != null;

        /// <summary>最近一轮运行的首错定位信息（全部通过或流程级取消无具体节点时为 null）。</summary>
        public StudioFirstIssueInfo FirstIssue => _firstIssue;

        /// <summary>最近一轮运行的整流程汇总状态。</summary>
        public StudioNodeRunState LastRunOverallState => _lastRunOverallState;

        /// <summary>最近一轮运行捕获并清空数据总线后仍存活的 HALCON 图像守卫数量（健康状态恒为 0）。</summary>
        public int LastRunBusGuardCount => _lastRunBusGuardCount;

        /// <summary>最近一轮运行的节点不可变运行态快照（重置后为空字典）。</summary>
        public IReadOnlyDictionary<string, StudioNodeRunSnapshot> LastNodeSnapshots => _lastNodeSnapshots ?? EmptyNodeSnapshots;

        /// <summary>最近一轮运行的流程总耗时文本（尚未运行时为“—”）。</summary>
        public string RunElapsedText => _runElapsedText;

        /// <summary>画布顶部首错/结果定位条文案（尚未运行时为空字符串）。</summary>
        public string FirstIssueBannerText => _firstIssueBannerText;

        /// <summary>结果区头部运行状态徽标文案。</summary>
        public string ResultSummaryBadgeText
        {
            get
            {
                if (!_hasRunResult)
                {
                    return "空态 · 尚无运行结果";
                }

                return "最近运行 · " + StudioRunStateFormat.ToText(_lastRunOverallState);
            }
        }

        /// <summary>当前工程的不可变运行历史列表（最新在前；切工程时重置）。</summary>
        public ObservableCollection<StudioRunHistoryEntry> RunHistory { get; }

        /// <summary>是否存在运行历史。</summary>
        public bool HasRunHistory => RunHistory.Count > 0;

        /// <summary>当前运行媒体快照提供的图像源下拉项（独立于节点选择）。</summary>
        public ObservableCollection<StudioImageSourceItem> ImageSources { get; }

        /// <summary>是否有可展示的图像源。</summary>
        public bool HasImageSources => ImageSources.Count > 0;

        /// <summary>
        /// 右侧当前选中的图像源（与节点选择完全独立：点选画布节点绝不改变本属性）。
        /// 赋值仅接受当前快照中存在的图像源键；未命中时保持原选源不变。
        /// </summary>
        public StudioImageSourceItem SelectedImageSource
        {
            get => _selectedImageSource;
            set
            {
                if (ReferenceEquals(_selectedImageSource, value))
                {
                    return;
                }

                if (_isSyncingImageSelection)
                {
                    _selectedImageSource = value;
                    OnPropertyChanged(nameof(SelectedImageSource));
                    return;
                }

                if (value == null || _imageSelection.IsDisposed)
                {
                    // 空列表同步过程中 ComboBox 可能回写 null：不将有效选源清空，清空统一由控制器/重置路径驱动。
                    return;
                }

                if (!_imageSelection.SelectSource(value.Key))
                {
                    return;
                }

                _selectedImageSource = _imageSelection.SelectedItem ?? value;
                OnPropertyChanged(nameof(SelectedImageSource));
                RaiseSelectedImageProperties();
                BumpDisplayFrameVersion();
            }
        }

        /// <summary>是否存在选中的图像源。</summary>
        public bool HasSelectedImageSource => _selectedImageSource != null;

        /// <summary>当前选中图像源的来源摘要（如 “图像采集0.图像”）；未选中时为空字符串。</summary>
        public string SelectedImageSourceSummary
        {
            get
            {
                StudioImageSourceItem item = _selectedImageSource;
                if (item == null)
                {
                    return string.Empty;
                }

                return item.NodeName + "." + item.PortDisplayName;
            }
        }

        /// <summary>图像区右下角状态胶囊文本（真实分辨率或空态说明）。</summary>
        public string ImageStatusText
        {
            get
            {
                StudioImageSourceItem item = _selectedImageSource;
                if (item == null)
                {
                    return "无图像 · 尚未执行";
                }

                return item.WidthPx.ToString(CultureInfo.InvariantCulture) + " × "
                    + item.HeightPx.ToString(CultureInfo.InvariantCulture) + " · "
                    + item.ChannelCount.ToString(CultureInfo.InvariantCulture) + "ch";
            }
        }

        /// <summary>显示帧版本号：每次应用新运行快照、切换选源或清空时递增，供右侧图像控件同步副本帧。</summary>
        public long DisplayFrameVersion => _displayFrameVersion;

        /// <summary>
        /// 为右侧图像控件生成当前选中图像源的独立显示副本（调用方移交 <c>VisionCanvasControl.SetFrame(copy, takeOwnership: true)</c>）；
        /// 无选中或复制失败时返回 false 且 <paramref name="displayCopy"/> 为 null。
        /// </summary>
        public bool TryCreateDisplayFrameCopy(out VisionFrameSnapshot displayCopy)
        {
            displayCopy = null;
            if (_isDisposed || _imageSelection.IsDisposed)
            {
                return false;
            }

            return _imageSelection.CreateOwnedDisplayFrameCopy(out displayCopy);
        }

        #endregion

        #region 布局模式与右侧页签

        /// <summary>当前工作区布局模式。</summary>
        public StudioLayoutMode LayoutMode => _layoutMode;

        /// <summary>是否均衡编辑。</summary>
        public bool IsBalancedMode => _layoutMode == StudioLayoutMode.Balanced;

        /// <summary>是否大图调试。</summary>
        public bool IsDebugMode => _layoutMode == StudioLayoutMode.Debug;

        /// <summary>左侧流程区占工作区（不含工具栏与分隔条）的比例。</summary>
        public double SplitRatio => _splitRatio;

        /// <summary>右侧图像/结果区当前页签。</summary>
        public StudioRightPaneTab RightPaneTab
        {
            get => _rightPaneTab;
            set
            {
                if (SetProperty(ref _rightPaneTab, value))
                {
                    OnPropertyChanged(nameof(IsImageTab));
                    OnPropertyChanged(nameof(IsModuleResultsTab));
                }
            }
        }

        /// <summary>是否图像页签。</summary>
        public bool IsImageTab => _rightPaneTab == StudioRightPaneTab.Image;

        /// <summary>是否模块结果页签。</summary>
        public bool IsModuleResultsTab => _rightPaneTab == StudioRightPaneTab.ModuleResults;

        /// <summary>右下结果区当前页签。</summary>
        public StudioResultTab ResultTab
        {
            get => _resultTab;
            set
            {
                if (SetProperty(ref _resultTab, value))
                {
                    OnPropertyChanged(nameof(IsCurrentResultTab));
                    OnPropertyChanged(nameof(IsHistoryResultTab));
                    OnPropertyChanged(nameof(IsHelpResultTab));
                }
            }
        }

        /// <summary>是否当前结果页签。</summary>
        public bool IsCurrentResultTab => _resultTab == StudioResultTab.Current;

        /// <summary>是否历史结果页签。</summary>
        public bool IsHistoryResultTab => _resultTab == StudioResultTab.History;

        /// <summary>是否帮助页签。</summary>
        public bool IsHelpResultTab => _resultTab == StudioResultTab.Help;

        #endregion

        #region 画布视口

        /// <summary>流程画布缩放倍率。</summary>
        public double ViewportZoom => _viewportZoom;

        /// <summary>流程画布水平平移（DIP）。</summary>
        public double ViewportOffsetX => _viewportOffsetX;

        /// <summary>流程画布垂直平移（DIP）。</summary>
        public double ViewportOffsetY => _viewportOffsetY;

        /// <summary>状态栏缩放文本。</summary>
        public string ZoomText => Math.Round(_viewportZoom * 100.0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "%";

        #endregion

        #region 工具目录浮层

        /// <summary>工具箱分类（来自平台工具注册表描述）。</summary>
        public ObservableCollection<ToolCategoryViewModel> ToolCategories { get; }

        /// <summary>工具数量说明文本。</summary>
        public string ToolCountText { get; }

        /// <summary>工具目录数量（左侧栏底部徽标）。</summary>
        public string ToolCountNumber { get; }

        /// <summary>是否展开分类工具卡浮层。</summary>
        public bool IsToolFlyoutOpen
        {
            get => _isToolFlyoutOpen;
            private set => SetProperty(ref _isToolFlyoutOpen, value);
        }

        /// <summary>当前展开浮层的分类。</summary>
        public ToolCategoryViewModel ActiveToolCategory
        {
            get => _activeToolCategory;
            private set
            {
                if (SetProperty(ref _activeToolCategory, value))
                {
                    OnPropertyChanged(nameof(ActiveToolCategoryTitle));
                    OnPropertyChanged(nameof(ActiveToolCategoryDescription));
                    OnPropertyChanged(nameof(ActiveToolCategoryCountText));
                    OnPropertyChanged(nameof(ActiveToolCategoryIconKey));
                }
            }
        }

        /// <summary>浮层标题（分类名）。</summary>
        public string ActiveToolCategoryTitle => _activeToolCategory != null ? _activeToolCategory.Name : string.Empty;

        /// <summary>浮层副标题（分类说明）。</summary>
        public string ActiveToolCategoryDescription => _activeToolCategory != null ? _activeToolCategory.Description : string.Empty;

        /// <summary>浮层工具数量文本。</summary>
        public string ActiveToolCategoryCountText => _activeToolCategory != null ? _activeToolCategory.CountText : string.Empty;

        /// <summary>浮层分类图标键。</summary>
        public string ActiveToolCategoryIconKey => _activeToolCategory != null ? _activeToolCategory.IconKey : "Unknown";

        #endregion

        #region B-2a 算子编辑器宿主接线（画布同步、显示配置重绘、模板暂存与缓存失效、上游位姿捕获）

        /// <summary>
        /// 当前右侧画布叠加层渲染配置：显示配置变更仅更新本属性并触发画布重绘，
        /// 绝不触发算子运行或写入运行历史。
        /// </summary>
        public CanvasOverlayRenderOptions OverlayRenderOptions => _overlayRenderOptions;

        /// <summary>当前活跃编辑器推送到右侧画布的临时 ROI 编辑几何；非 CreateROI 编辑器时为 null。</summary>
        public RoiShape ActiveRoiShape => _activeRoiShape;

        /// <summary>当前活跃测圆编辑器推送到右侧画布的圆卡尺手柄模型；非 MeasureCircle 编辑器时为 null。</summary>
        public CircleCaliperHandleModel ActiveCircleCaliper => _activeCircleCaliper;

        /// <summary>模板暂存资源根（工程资源解压根目录）；未打开工程或无资源根时为 null。</summary>
        public string ResolveMatchingStagingRoot()
        {
            return _session != null ? _session.ResourceRoot : null;
        }

        /// <summary>返回当前选中流程全部已定义变量名（按 Ordinal 升序去重，供算子编辑器候选列表使用）。</summary>
        public IReadOnlyList<string> GetCurrentFlowVariableNames()
        {
            VariableTable table = _selectedFlow != null && _selectedFlow.Flow != null ? _selectedFlow.Flow.Variables : null;
            if (table == null)
            {
                return Array.Empty<string>();
            }

            var names = new SortedSet<string>(StringComparer.Ordinal);
            if (table.Numbers != null)
            {
                foreach (string key in table.Numbers.Keys)
                {
                    if (!string.IsNullOrEmpty(key))
                    {
                        names.Add(key);
                    }
                }
            }

            if (table.Integers != null)
            {
                foreach (string key in table.Integers.Keys)
                {
                    if (!string.IsNullOrEmpty(key))
                    {
                        names.Add(key);
                    }
                }
            }

            if (table.Flags != null)
            {
                foreach (string key in table.Flags.Keys)
                {
                    if (!string.IsNullOrEmpty(key))
                    {
                        names.Add(key);
                    }
                }
            }

            if (table.Text != null)
            {
                foreach (string key in table.Text.Keys)
                {
                    if (!string.IsNullOrEmpty(key))
                    {
                        names.Add(key);
                    }
                }
            }

            return new List<string>(names);
        }

        private bool CanOpenProjectManager => HasProject && !IsProjectBusy && !IsRunning && !_isClosing;

        private void OpenCameraManager()
        {
            if (!CanOpenProjectManager)
            {
                return;
            }

            bool isReadOnly = IsReadOnlyProtected;
            var request = new CameraManagerRequest(_session.Document.Cameras, isReadOnly);
            IReadOnlyList<ProjectCameraConfig> updatedCameras;
            if (!_dialogs.ShowCameraManager(request, out updatedCameras) || isReadOnly || updatedCameras == null)
            {
                return;
            }

            var replaced = new List<ProjectCameraConfig>(updatedCameras.Count);
            foreach (ProjectCameraConfig camera in updatedCameras)
            {
                if (camera != null)
                {
                    replaced.Add(CloneCameraConfig(camera));
                }
            }

            _session.Document.Cameras = replaced;
            RefreshDirtyState();
            StatusMessage = "已更新相机配置（共 " + replaced.Count.ToString(CultureInfo.InvariantCulture) + " 台）";
            AppendLog(StatusMessage);
        }

        private void OpenCommsManager()
        {
            if (!CanOpenProjectManager)
            {
                return;
            }

            bool isReadOnly = IsReadOnlyProtected;
            JObject currentExtension = null;
            JToken existingToken;
            if (_session.Document.Extensions != null
                && _session.Document.Extensions.TryGetValue(StudioCommsConfigService.ExtensionKey, out existingToken))
            {
                currentExtension = existingToken as JObject;
            }

            var request = new CommsManagerRequest(currentExtension, isReadOnly);
            JObject updatedCommsExtension;
            if (!_dialogs.ShowCommsManager(request, out updatedCommsExtension) || isReadOnly || updatedCommsExtension == null)
            {
                return;
            }

            if (_session.Document.Extensions == null)
            {
                _session.Document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal);
            }

            _session.Document.Extensions[StudioCommsConfigService.ExtensionKey] = (JObject)updatedCommsExtension.DeepClone();
            RefreshDirtyState();
            JArray channels = updatedCommsExtension["channels"] as JArray;
            int count = channels != null ? channels.Count : 0;
            StatusMessage = "已更新通信配置（离线，共 " + count.ToString(CultureInfo.InvariantCulture) + " 个通道）";
            AppendLog(StatusMessage);
        }

        private void OpenVariableManager()
        {
            if (!CanOpenProjectManager || _selectedFlow == null || _selectedFlow.Flow == null)
            {
                return;
            }

            bool isReadOnly = IsReadOnlyProtected;
            ProjectFlow<JObject> flow = _selectedFlow.Flow;
            var request = new VariableManagerRequest(flow.Name, flow.Variables, flow.Nodes, isReadOnly);
            VariableTableSnapshot updatedVariables;
            if (!_dialogs.ShowVariableManager(request, out updatedVariables) || isReadOnly || updatedVariables == null)
            {
                return;
            }

            flow.Variables = updatedVariables.ToVariableTable();
            RefreshDirtyState();
            StatusMessage = "已更新流程「" + flow.Name + "」变量表（共 " + updatedVariables.Count.ToString(CultureInfo.InvariantCulture) + " 项）";
            AppendLog(StatusMessage);
        }

        private static ProjectCameraConfig CloneCameraConfig(ProjectCameraConfig source)
        {
            return new ProjectCameraConfig
            {
                Id = source.Id,
                Kind = source.Kind,
                Settings = source.Settings != null ? (JObject)source.Settings.DeepClone() : null
            };
        }

        /// <summary>
        /// 登记三级模板确认后待落盘的暂存映射（按目标相对路径覆盖式登记）：
        /// 此时仅登记不覆盖现网模型文件，待工程保存时原子替换；二级编辑器取消或工程放弃时清理。
        /// </summary>
        public void RegisterStagedModel(string stagedFilePath, string targetRelativeModelPath)
        {
            if (string.IsNullOrWhiteSpace(stagedFilePath) || string.IsNullOrWhiteSpace(targetRelativeModelPath))
            {
                return;
            }

            string normalizedTarget;
            try
            {
                normalizedTarget = MatchingTemplateStagingStore.NormalizeTargetRelativePath(targetRelativeModelPath);
            }
            catch (ArgumentException ex)
            {
                System.Diagnostics.Trace.TraceWarning("忽略非法的模板暂存目标相对路径：{0}", ex.Message);
                return;
            }

            string stagedFullPath;
            try
            {
                stagedFullPath = Path.GetFullPath(stagedFilePath.Trim());
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("忽略非法的模板暂存文件路径：{0}", ex.Message);
                return;
            }

            string previous;
            if (_stagedModelRegistrations.TryGetValue(normalizedTarget, out previous)
                && !string.Equals(previous, stagedFullPath, StringComparison.OrdinalIgnoreCase))
            {
                DeleteStagedFileUnderCurrentRoot(previous);
            }

            _stagedModelRegistrations[normalizedTarget] = stagedFullPath;
        }

        /// <summary>
        /// 模板匹配显示配置变更回调：仅由草稿 mDisplayOverlay 快照更新画布叠加层渲染配置，
        /// 仅触发画布重绘，绝不运行算子、绝不写运行历史。
        /// </summary>
        public void ApplyMatchingDisplayConfig(JObject overlay)
        {
            if (overlay == null)
            {
                return;
            }

            try
            {
                var visibility = new Dictionary<OverlayLayer, bool>();
                JObject layers = overlay["Layers"] as JObject;
                ApplyLayerVisibility(layers, "SearchRoi", OverlayLayer.SearchRoi, visibility);
                ApplyLayerVisibility(layers, "Caliper", OverlayLayer.Caliper, visibility);
                ApplyLayerVisibility(layers, "FeaturePoint", OverlayLayer.FeaturePoint, visibility);
                ApplyLayerVisibility(layers, "ResultContour", OverlayLayer.ResultContour, visibility);
                ApplyLayerVisibility(layers, "ReferenceDatum", OverlayLayer.ReferenceDatum, visibility);
                ApplyLayerVisibility(layers, "Annotation", OverlayLayer.Annotation, visibility);

                JObject style = overlay["Style"] as JObject ?? overlay;
                string okColor = ReadOptionalString(style, "OkColorHex") ?? CanvasOverlayRenderOptions.DefaultOkColorHex;
                string ngColor = ReadOptionalString(style, "NgColorHex") ?? CanvasOverlayRenderOptions.DefaultNgColorHex;
                double? lineWidth = ReadOptionalPositiveDouble(style, "LineWidthPx");
                double? fontSize = ReadOptionalPositiveDouble(style, "FontSizePt");
                SetOverlayRenderOptions(BuildOverlayRenderOptions(visibility, okColor, ngColor, lineWidth, fontSize));
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("应用模板匹配显示配置失败，保留原渲染配置：{0}", ex.Message);
            }
        }

        /// <summary>
        /// 测圆显示配置变更回调：仅更新画布叠加层渲染配置并重绘，绝不运行算子、绝不写运行历史。
        /// </summary>
        public void ApplyMeasureCircleDisplayConfig(MeasureCircleDisplayConfig config)
        {
            if (config == null)
            {
                return;
            }

            try
            {
                var visibility = new Dictionary<OverlayLayer, bool>
                {
                    [OverlayLayer.SearchRoi] = config.ShowSearchRoi,
                    [OverlayLayer.Caliper] = config.ShowCaliper,
                    [OverlayLayer.FeaturePoint] = config.ShowFeaturePoint,
                    [OverlayLayer.ResultContour] = config.ShowResultContour,
                    [OverlayLayer.ReferenceDatum] = config.ShowReferenceDatum,
                    [OverlayLayer.Annotation] = config.ShowAnnotation
                };
                double? lineWidth = config.LineWidthPx > 0.0 ? (double?)config.LineWidthPx : null;
                double? fontSize = config.FontSizePt > 0.0 ? (double?)config.FontSizePt : null;
                SetOverlayRenderOptions(BuildOverlayRenderOptions(visibility, config.OkColorHex, config.NgColorHex, lineWidth, fontSize));
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("应用测圆显示配置失败，保留原渲染配置：{0}", ex.Message);
            }
        }

        /// <summary>测圆草稿圆卡尺几何变更回调：把 DTO 转为画布圆卡尺手柄模型并推送到右侧画布。</summary>
        public void ApplyMeasureCircleDraftCaliper(CircleCaliperGeometryDto geometry)
        {
            if (geometry == null)
            {
                return;
            }

            SetActiveCircleCaliper(CreateCaliperHandleModel("measure-circle-caliper", geometry));
        }

        /// <summary>创建 ROI 草稿几何变更回调：把当前草稿 ROI 几何推送到右侧画布编辑层。</summary>
        public void ApplyCreateRoiDraftRoi(RoiShape shape)
        {
            if (shape == null)
            {
                return;
            }

            SetActiveRoiShape(shape);
        }

        /// <summary>
        /// 画布 ROI 拖动/缩放后的回写入口：仅当活跃编辑器为 CreateROI 编辑器时把画布几何回填到草稿与界面。
        /// </summary>
        public void NotifyCanvasRoiChanged(RoiShape shape)
        {
            if (shape == null || _editorCoordinator == null)
            {
                return;
            }

            OperatorEditorSession session = _editorCoordinator.ActiveSession;
            if (session == null || session.IsReadOnly)
            {
                return;
            }

            var roiEditor = session.Editor as CreateRoiOperatorEditorViewModel;
            if (roiEditor == null)
            {
                return;
            }

            try
            {
                roiEditor.ApplyRoiFromCanvas(shape);
                SetActiveRoiShape(shape);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("画布 ROI 几何回填编辑器失败：{0}", ex.Message);
            }
        }

        /// <summary>
        /// 画布圆卡尺手柄拖动后的回写入口：仅当活跃编辑器为测圆编辑器时把几何回填到草稿与界面。
        /// </summary>
        public void NotifyCanvasCircleCaliperChanged(CircleCaliperHandleModel caliper)
        {
            if (caliper == null || _editorCoordinator == null)
            {
                return;
            }

            OperatorEditorSession session = _editorCoordinator.ActiveSession;
            if (session == null || session.IsReadOnly)
            {
                return;
            }

            var circleEditor = session.Editor as MeasureCircleOperatorEditorViewModel;
            if (circleEditor == null)
            {
                return;
            }

            try
            {
                CircleCaliperGeometryDto current = circleEditor.BuildCaliperGeometry();
                double spacing = current != null ? current.CaliperSpacingPx : 0.0;
                var geometry = new CircleCaliperGeometryDto(
                    caliper.CenterColumnPx,
                    caliper.CenterRowPx,
                    caliper.RadiusPx,
                    caliper.HalfLength1Px,
                    caliper.HalfLength2Px,
                    caliper.StartPhiRad,
                    caliper.EndPhiRad,
                    spacing);
                if (circleEditor.ApplyCaliperFromCanvas(geometry))
                {
                    SetActiveCircleCaliper(caliper);
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("画布圆卡尺几何回填编辑器失败：{0}", ex.Message);
            }
        }

        /// <summary>
        /// 捕获当前活跃位置修正编辑器的上游位姿：优先读取最近一次主流程运行的原始端口值，
        /// 缺失时以后缀试算隔离会话运行前缀流程提取上游 ImagePosePx（绝不污染主流程运行历史）。
        /// </summary>
        public async Task<ImagePosePx?> CaptureUpstreamPoseForActiveEditorAsync(CancellationToken cancellationToken)
        {
            OperatorEditorSession session = _editorCoordinator != null ? _editorCoordinator.ActiveSession : null;
            if (session == null || !string.Equals(session.ToolTypeId, ToolTypeIds.PositionCorrection, StringComparison.Ordinal))
            {
                return null;
            }

            ProjectNode draftNode = session.DraftNode;
            ProjectFlow<JObject> flow = ResolveActiveEditorFlow(session.FlowName);
            ImagePosePx pose;
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> lastPorts =
                _lastRawRunOutputs != null ? _lastRawRunOutputs.PortValues : null;
            if (lastPorts != null
                && flow != null
                && string.Equals(_lastRawRunOutputsFlowName, flow.Name ?? string.Empty, StringComparison.Ordinal)
                && TryExtractUpstreamPose(lastPorts, flow, draftNode, session.NodeId, out pose))
            {
                return pose;
            }

            if (flow == null || _trialService == null)
            {
                return null;
            }

            StudioDebugRunOptions options = BuildDebugRunOptions(_session);
            OperatorEditorTrialSnapshot snapshot = await _trialService
                .RunDraftTrialAsync(flow, session.NodeId, draftNode, options, cancellationToken)
                .ConfigureAwait(true);
            if (snapshot == null)
            {
                return null;
            }

            try
            {
                StudioDebugRunResult runResult = snapshot.RunResult;
                IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> ports =
                    runResult != null && runResult.RawOutputs != null ? runResult.RawOutputs.PortValues : null;
                if (TryExtractUpstreamPose(ports, flow, draftNode, session.NodeId, out pose))
                {
                    return pose;
                }

                return null;
            }
            finally
            {
                snapshot.Dispose();
            }
        }

        private void SetOverlayRenderOptions(CanvasOverlayRenderOptions options)
        {
            CanvasOverlayRenderOptions next = options ?? CanvasOverlayRenderOptions.Default;
            if (next.Equals(_overlayRenderOptions))
            {
                return;
            }

            _overlayRenderOptions = next;
            OnPropertyChanged(nameof(OverlayRenderOptions));
        }

        private void SetActiveRoiShape(RoiShape shape)
        {
            if (ReferenceEquals(_activeRoiShape, shape))
            {
                return;
            }

            _activeRoiShape = shape;
            OnPropertyChanged(nameof(ActiveRoiShape));
        }

        private void SetActiveCircleCaliper(CircleCaliperHandleModel caliper)
        {
            if (Equals(_activeCircleCaliper, caliper))
            {
                return;
            }

            _activeCircleCaliper = caliper;
            OnPropertyChanged(nameof(ActiveCircleCaliper));
        }

        private void SyncCanvasEditingStateFromSession(OperatorEditorSession session)
        {
            IStudioOperatorEditor editor = session != null ? session.Editor : null;
            var roiEditor = editor as CreateRoiOperatorEditorViewModel;
            if (roiEditor != null)
            {
                RoiShape shape = null;
                try
                {
                    shape = roiEditor.BuildCurrentRoiShape();
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    System.Diagnostics.Trace.TraceWarning("读取 CreateROI 草稿几何推送到画布失败：{0}", ex.Message);
                }

                SetActiveCircleCaliper(null);
                SetActiveRoiShape(shape);
                return;
            }

            var circleEditor = editor as MeasureCircleOperatorEditorViewModel;
            if (circleEditor != null)
            {
                SetActiveRoiShape(null);
                if (_activeCircleCaliper == null)
                {
                    CircleCaliperGeometryDto geometry = null;
                    try
                    {
                        geometry = circleEditor.BuildCaliperGeometry();
                    }
                    catch (Exception ex) when (IsRecoverable(ex))
                    {
                        System.Diagnostics.Trace.TraceWarning("读取测圆草稿圆卡尺推送到画布失败：{0}", ex.Message);
                    }

                    SetActiveCircleCaliper(CreateCaliperHandleModel("measure-circle-caliper", geometry));
                }

                return;
            }

            SetActiveRoiShape(null);
            SetActiveCircleCaliper(null);
        }

        private void ClearCanvasEditingState()
        {
            SetActiveRoiShape(null);
            SetActiveCircleCaliper(null);
            SetOverlayRenderOptions(CanvasOverlayRenderOptions.Default);
        }

        private void PromoteCommittedTemplateArtifacts(OperatorEditorSession session)
        {
            if (_stagedModelRegistrations.Count > 0)
            {
                foreach (KeyValuePair<string, string> pair in _stagedModelRegistrations)
                {
                    _pendingStagedModelMappings[pair.Key] = pair.Value;
                }

                _stagedModelRegistrations.Clear();
            }

            if (session != null)
            {
                IReadOnlyList<string> pendingPaths = session.PendingModelInvalidationPaths;
                for (int i = 0; i < pendingPaths.Count; i++)
                {
                    string relativePath = pendingPaths[i];
                    if (string.IsNullOrWhiteSpace(relativePath))
                    {
                        continue;
                    }

                    try
                    {
                        AddUniqueOrdinalIgnoreCase(_pendingModelInvalidationPaths,
                            MatchingTemplateStagingStore.NormalizeTargetRelativePath(relativePath));
                    }
                    catch (ArgumentException ex)
                    {
                        System.Diagnostics.Trace.TraceWarning("忽略非法的待失效模型相对路径：{0}", ex.Message);
                    }
                }
            }
        }

        private void DiscardTentativeStagedRegistrations()
        {
            if (_stagedModelRegistrations.Count == 0)
            {
                return;
            }

            var snapshot = new List<string>(_stagedModelRegistrations.Values);
            _stagedModelRegistrations.Clear();
            for (int i = 0; i < snapshot.Count; i++)
            {
                DeleteStagedFileUnderCurrentRoot(snapshot[i]);
            }
        }

        private void DiscardPendingStagingArtifacts()
        {
            DiscardTentativeStagedRegistrations();
            if (_pendingStagedModelMappings.Count > 0)
            {
                var snapshot = new List<string>(_pendingStagedModelMappings.Values);
                _pendingStagedModelMappings.Clear();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    DeleteStagedFileUnderCurrentRoot(snapshot[i]);
                }
            }

            _pendingModelInvalidationPaths.Clear();
        }

        private void DeleteStagedFileUnderCurrentRoot(string stagedFilePath)
        {
            if (string.IsNullOrWhiteSpace(stagedFilePath))
            {
                return;
            }

            string root = _session != null ? _session.ResourceRoot : null;
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            try
            {
                var store = new MatchingTemplateStagingStore(root);
                store.DeleteStagedFile(stagedFilePath);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("清理隔离暂存模型文件失败：{0}", ex.Message);
            }
        }

        private IReadOnlyList<string> CommitPendingTemplateModelsBeforeSave()
        {
            var invalidationPaths = new List<string>();
            string root = _session != null ? _session.ResourceRoot : null;
            MatchingTemplateStagingStore store = null;
            if (_pendingStagedModelMappings.Count > 0)
            {
                if (string.IsNullOrWhiteSpace(root))
                {
                    throw new InvalidOperationException("当前工程缺少资源根目录，无法提交模板暂存模型。");
                }

                store = new MatchingTemplateStagingStore(root);
                var mappings = new List<StagedModelMapping>();
                foreach (KeyValuePair<string, string> pair in _pendingStagedModelMappings)
                {
                    mappings.Add(new StagedModelMapping(pair.Value, pair.Key));
                }

                IReadOnlyList<string> committed = store.CommitStagedModels(mappings);
                for (int i = 0; i < committed.Count; i++)
                {
                    AddUniqueOrdinalIgnoreCase(invalidationPaths, committed[i]);
                }
            }

            if (_pendingModelInvalidationPaths.Count > 0 && !string.IsNullOrWhiteSpace(root))
            {
                if (store == null)
                {
                    store = new MatchingTemplateStagingStore(root);
                }

                for (int i = 0; i < _pendingModelInvalidationPaths.Count; i++)
                {
                    string relativePath = _pendingModelInvalidationPaths[i];
                    try
                    {
                        AddUniqueOrdinalIgnoreCase(invalidationPaths, store.ResolveTargetFullPath(relativePath));
                    }
                    catch (Exception ex) when (IsRecoverable(ex))
                    {
                        System.Diagnostics.Trace.TraceWarning("解析待失效模型最终路径失败（{0}）：{1}", relativePath, ex.Message);
                    }
                }
            }

            return invalidationPaths;
        }

        private void CompletePendingTemplateSaveAfterSuccess(IReadOnlyList<string> invalidationPaths)
        {
            if (invalidationPaths == null || invalidationPaths.Count == 0)
            {
                _pendingStagedModelMappings.Clear();
                _pendingModelInvalidationPaths.Clear();
                return;
            }

            for (int i = 0; i < invalidationPaths.Count; i++)
            {
                string fullPath = invalidationPaths[i];
                InvalidateSessionModelCache(_debugSession, fullPath);
                InvalidateSessionModelCache(_trialDebugSession, fullPath);
            }

            if (_pendingStagedModelMappings.Count > 0)
            {
                var stagedFiles = new List<string>(_pendingStagedModelMappings.Values);
                for (int i = 0; i < stagedFiles.Count; i++)
                {
                    DeleteStagedFileUnderCurrentRoot(stagedFiles[i]);
                }
            }

            _pendingStagedModelMappings.Clear();
            _pendingModelInvalidationPaths.Clear();
        }

        private static void InvalidateSessionModelCache(IStudioDebugSession session, string fullPath)
        {
            if (session == null || string.IsNullOrWhiteSpace(fullPath))
            {
                return;
            }

            try
            {
                session.InvalidateModelCache(fullPath);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException))
            {
                System.Diagnostics.Trace.TraceWarning("保存后刷新模型缓存失败（{0}）：{1}", fullPath, ex.Message);
            }
        }

        private ProjectFlow<JObject> ResolveActiveEditorFlow(string flowName)
        {
            if (_selectedFlow != null && string.Equals(_selectedFlow.Name, flowName ?? string.Empty, StringComparison.Ordinal))
            {
                return _selectedFlow.Flow;
            }

            if (_session != null && _session.Document != null && _session.Document.Flows != null)
            {
                for (int i = 0; i < _session.Document.Flows.Count; i++)
                {
                    ProjectFlow<JObject> flow = _session.Document.Flows[i];
                    if (flow != null && string.Equals(flow.Name, flowName ?? string.Empty, StringComparison.Ordinal))
                    {
                        return flow;
                    }
                }
            }

            return _selectedFlow != null ? _selectedFlow.Flow : null;
        }

        private static bool TryExtractUpstreamPose(
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> portValues,
            ProjectFlow<JObject> flow,
            ProjectNode draftNode,
            string targetNodeId,
            out ImagePosePx pose)
        {
            pose = default(ImagePosePx);
            if (portValues == null || portValues.Count == 0)
            {
                return false;
            }

            string coordLink = ReadStringParameter(draftNode, new[] { "mCoordName", "coord", "coordName" });
            string linkNode;
            string linkPort;
            if (PlatformFlowHelpers.TrySplitLink(coordLink, out linkNode, out linkPort)
                && TryReadPoseFromNodePorts(portValues, linkNode, linkPort, out pose))
            {
                return true;
            }

            List<string> upstreamKeys = CollectUpstreamNodeKeys(flow, targetNodeId);
            for (int i = upstreamKeys.Count - 1; i >= 0; i--)
            {
                if (TryReadPoseFromNodePorts(portValues, upstreamKeys[i], null, out pose))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryReadPoseFromNodePorts(
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> portValues,
            string nodeKey,
            string preferredPort,
            out ImagePosePx pose)
        {
            pose = default(ImagePosePx);
            if (string.IsNullOrEmpty(nodeKey) || portValues == null)
            {
                return false;
            }

            IReadOnlyDictionary<string, object> ports;
            if (!portValues.TryGetValue(nodeKey, out ports) || ports == null)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(preferredPort))
            {
                object direct;
                if (ports.TryGetValue(preferredPort, out direct) && direct is ImagePosePx)
                {
                    pose = (ImagePosePx)direct;
                    return true;
                }
            }

            object coord;
            if (ports.TryGetValue(PlatformFlowPorts.Coord, out coord) && coord is ImagePosePx)
            {
                pose = (ImagePosePx)coord;
                return true;
            }

            object xValue;
            object yValue;
            object phiValue;
            if (ports.TryGetValue(PlatformFlowPorts.X, out xValue)
                && ports.TryGetValue(PlatformFlowPorts.Y, out yValue)
                && ports.TryGetValue(PlatformFlowPorts.Phi, out phiValue)
                && TryConvertDouble(xValue, out double x)
                && TryConvertDouble(yValue, out double y)
                && TryConvertDouble(phiValue, out double phi))
            {
                pose = new ImagePosePx(y, x, phi);
                return true;
            }

            return false;
        }

        private static List<string> CollectUpstreamNodeKeys(ProjectFlow<JObject> flow, string targetNodeId)
        {
            var keys = new List<string>();
            if (flow == null || flow.Nodes == null)
            {
                return keys;
            }

            IReadOnlyList<ProjectNode> nodes = FlowNodeIdentity.WalkNodes(flow.Nodes);
            for (int i = 0; i < nodes.Count; i++)
            {
                ProjectNode node = nodes[i];
                if (node == null)
                {
                    continue;
                }

                string key = FlowNodeIdentity.GetRuntimeKey(node);
                if (string.Equals(key, targetNodeId, StringComparison.Ordinal))
                {
                    break;
                }

                if (!string.IsNullOrEmpty(key))
                {
                    keys.Add(key);
                }
            }

            return keys;
        }

        private static string ReadStringParameter(ProjectNode node, string[] keys)
        {
            JObject parameters = node != null ? node.Parameters : null;
            if (parameters == null || keys == null)
            {
                return null;
            }

            for (int i = 0; i < keys.Length; i++)
            {
                JToken token;
                if (parameters.TryGetValue(keys[i], out token) && token != null && token.Type == JTokenType.String)
                {
                    return (string)token;
                }
            }

            return null;
        }

        private static bool TryConvertDouble(object value, out double result)
        {
            result = 0.0;
            if (value == null)
            {
                return false;
            }

            if (value is double)
            {
                result = (double)value;
            }
            else if (value is float)
            {
                result = (float)value;
            }
            else if (value is decimal)
            {
                result = (double)(decimal)value;
            }
            else if (value is int || value is long || value is short || value is byte)
            {
                result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            else
            {
                return false;
            }

            return IsFinite(result);
        }

        private static void ApplyLayerVisibility(
            JObject layers,
            string key,
            OverlayLayer layer,
            Dictionary<OverlayLayer, bool> visibility)
        {
            if (layers == null || visibility == null)
            {
                return;
            }

            JToken token;
            if (layers.TryGetValue(key, out token) && token != null && token.Type == JTokenType.Boolean)
            {
                visibility[layer] = (bool)token;
            }
        }

        private static string ReadOptionalString(JObject obj, string key)
        {
            JToken token;
            if (obj != null && obj.TryGetValue(key, out token) && token != null && token.Type == JTokenType.String)
            {
                string text = ((string)token).Trim();
                return text.Length > 0 ? text : null;
            }

            return null;
        }

        private static double? ReadOptionalPositiveDouble(JObject obj, string key)
        {
            JToken token;
            if (obj != null && obj.TryGetValue(key, out token) && token != null
                && (token.Type == JTokenType.Float || token.Type == JTokenType.Integer))
            {
                double value = (double)token;
                return IsFinite(value) && value > 0.0 ? (double?)value : null;
            }

            return null;
        }

        private static CanvasOverlayRenderOptions BuildOverlayRenderOptions(
            IReadOnlyDictionary<OverlayLayer, bool> visibility,
            string okColorHex,
            string ngColorHex,
            double? lineWidthPx,
            double? fontSizePt)
        {
            Dictionary<OverlayLayer, OverlayLayerStyleOverride> styles = null;
            if ((lineWidthPx.HasValue && lineWidthPx.Value > 0.0) || (fontSizePt.HasValue && fontSizePt.Value > 0.0))
            {
                styles = new Dictionary<OverlayLayer, OverlayLayerStyleOverride>();
                var style = new OverlayLayerStyleOverride(null, lineWidthPx, fontSizePt);
                styles[OverlayLayer.SearchRoi] = style;
                styles[OverlayLayer.Caliper] = style;
                styles[OverlayLayer.FeaturePoint] = style;
                styles[OverlayLayer.ResultContour] = style;
                styles[OverlayLayer.ReferenceDatum] = style;
                styles[OverlayLayer.Annotation] = style;
            }

            return new CanvasOverlayRenderOptions(visibility, styles, okColorHex, ngColorHex);
        }

        private static CircleCaliperHandleModel CreateCaliperHandleModel(string id, CircleCaliperGeometryDto geometry)
        {
            if (geometry == null || !geometry.IsFinite)
            {
                return null;
            }

            if (geometry.RadiusPx <= 0.0 || geometry.HalfLength1Px <= 0.0 || geometry.HalfLength2Px <= 0.0)
            {
                return null;
            }

            int caliperCount = 0;
            double sweep = Math.Abs(geometry.EndPhiRad - geometry.StartPhiRad);
            if (geometry.CaliperSpacingPx > 0.0 && sweep > 0.0 && geometry.RadiusPx > 0.0)
            {
                double arcLength = sweep * geometry.RadiusPx;
                double estimated = Math.Round(arcLength / geometry.CaliperSpacingPx, MidpointRounding.AwayFromZero);
                caliperCount = (int)Math.Max(1.0, Math.Min(360.0, estimated));
            }

            return new CircleCaliperHandleModel(
                id,
                geometry.CenterYPx,
                geometry.CenterXPx,
                geometry.RadiusPx,
                geometry.HalfLength1Px,
                geometry.HalfLength2Px,
                geometry.StartPhiRad,
                geometry.EndPhiRad,
                caliperCount);
        }

        private static void AddUniqueOrdinalIgnoreCase(List<string> list, string value)
        {
            if (list == null || string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            list.Add(value);
        }

        #endregion

        #region 参数编辑器浮窗（B-2.0 事务宿主 + 旧只读预览数据兼容）

        /// <summary>当前活跃的二级算子编辑器宿主视图模型（供 OperatorEditorHostControl 绑定）；未打开时为 null。</summary>
        public IOperatorEditorHostViewModel ActiveEditorHost => _editorHost;

        /// <summary>是否存在活跃的算子编辑器会话。</summary>
        public bool HasActiveEditor => _editorHost != null;

        /// <summary>参数浮窗是否可见。</summary>
        public bool IsParameterPopupVisible => _isParameterPopupVisible;

        /// <summary>参数浮窗当前节点。</summary>
        public FlowNodeViewModel ParameterPopupNode => _parameterPopupNode;

        /// <summary>参数浮窗标题（节点显示名）。</summary>
        public string ParameterPopupTitle => _parameterPopupNode != null ? _parameterPopupNode.Name : string.Empty;

        /// <summary>参数浮窗节点 ID 文本。</summary>
        public string ParameterPopupIdText => _parameterPopupNode != null ? _parameterPopupNode.NodeIdDisplay : string.Empty;

        /// <summary>参数浮窗工具显示名。</summary>
        public string ParameterPopupToolName => _parameterPopupNode != null ? _parameterPopupNode.ToolDisplayName : string.Empty;

        /// <summary>参数浮窗状态文本。</summary>
        public string ParameterPopupStatusText => _parameterPopupNode != null ? _parameterPopupNode.StatusText : string.Empty;

        /// <summary>参数浮窗横向位置（画布宿主内 DIP）。</summary>
        public double ParameterPopupX => _parameterPopupX;

        /// <summary>参数浮窗纵向位置（画布宿主内 DIP）。</summary>
        public double ParameterPopupY => _parameterPopupY;

        /// <summary>节点真实参数只读键值行。</summary>
        public ObservableCollection<ParameterRowViewModel> ParameterPopupRows { get; }

        /// <summary>节点输出端口只读行（参数浮窗内展示）。</summary>
        public ObservableCollection<PortRowViewModel> ParameterPopupPortRows { get; }

        /// <summary>是否有关键参数行。</summary>
        public bool HasParameterPopupRows => ParameterPopupRows.Count > 0;

        /// <summary>无参数行时的说明文本。</summary>
        public string ParameterRowsEmptyText => _parameterRowsEmptyText;

        /// <summary>是否有可展示输出端口。</summary>
        public bool HasParameterPopupPortRows => ParameterPopupPortRows.Count > 0;

        /// <summary>参数浮窗端口区空态文本。</summary>
        public string ParameterPopupPortsEmptyText
        {
            get
            {
                if (_parameterPopupNode == null)
                {
                    return string.Empty;
                }

                return _parameterPopupNode.IsKnownTool ? "该工具未定义输出端口" : "未识别工具：无法列出输出端口";
            }
        }

        #endregion

        #region 工程命令

        /// <summary>新建 v3 工程（有未保存改动时先提示保存/不保存/取消）。</summary>
        public void NewProject()
        {
            if (_isClosing)
            {
                StatusMessage = "窗口正在关闭，已忽略新建工程请求";
                AppendLog("已取消新建工程：窗口正在关闭");
                return;
            }

            if (IsRunning)
            {
                StatusMessage = "流程正在运行中，无法新建工程，请先停止运行";
                AppendLog("已取消新建工程：流程运行中");
                return;
            }

            if (!TryCloseActiveEditorSync("新建工程"))
            {
                return;
            }

            if (!ConfirmAbandonCurrentChanges("新建工程"))
            {
                return;
            }

            if (!StopDebugRunBeforeProjectSwitch("新建工程"))
            {
                return;
            }

            try
            {
                StudioProjectSessionData created = _gateway.CreateNew();
                ApplySession(created);
                StatusMessage = "已新建工程";
                AppendLog("已新建工程（v3 · 节点 ID 模式，尚未保存）");
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("新建工程失败", ex);
            }
        }

        /// <summary>可取消异步新建 v3 工程（忙碌防重入，取消/失败保持当前现场零污染）。</summary>
        public async Task NewProjectAsync()
        {
            if (IsProjectBusy || IsRunning || _isClosing)
            {
                return;
            }

            if (!await TryCloseActiveEditorAsync("新建工程").ConfigureAwait(true))
            {
                return;
            }

            // 等待编辑器关闭期间可能让出 UI 线程并置位关闭冻结或启动其它工程 I/O：恢复后复查状态，绝不启动新工程操作。
            if (_isDisposed || _isClosing || IsProjectBusy || IsRunning)
            {
                return;
            }

            if (!await ConfirmAbandonCurrentChangesAsync("新建工程"))
            {
                return;
            }

            await ExecuteProjectIoAsync("新建工程", "正在新建工程…", async ct =>
            {
                // 必须先取消并排空旧运行，再经网关创建新会话（网关会在成功提交时释放旧会话的 ResourceRoot）。
                if (!await StopDebugRunBeforeProjectSwitchAsync("新建工程"))
                {
                    return;
                }

                ct.ThrowIfCancellationRequested();
                StudioProjectSessionData created = _asyncGateway != null
                    ? await _asyncGateway.CreateNewAsync(ct)
                    : await Task.Run(() => { ct.ThrowIfCancellationRequested(); return _gateway.CreateNew(); }, ct);
                if (_isDisposed)
                {
                    return;
                }

                ApplySession(created);
                StatusMessage = "已新建工程";
                AppendLog("已新建工程（v3 · 节点 ID 模式，尚未保存）");
            });
        }

        /// <summary>打开 .VY 工程。</summary>
        public void OpenProject()
        {
            if (_isClosing)
            {
                StatusMessage = "窗口正在关闭，已忽略打开工程请求";
                AppendLog("已取消打开工程：窗口正在关闭");
                return;
            }

            if (IsRunning)
            {
                StatusMessage = "流程正在运行中，无法打开工程，请先停止运行";
                AppendLog("已取消打开工程：流程运行中");
                return;
            }

            if (!TryCloseActiveEditorSync("打开工程"))
            {
                return;
            }

            if (!ConfirmAbandonCurrentChanges("打开工程"))
            {
                return;
            }

            string path = _dialogs.ShowOpenProjectDialog(_lastDirectory, _gateway.NativeExtension);
            if (string.IsNullOrWhiteSpace(path))
            {
                StatusMessage = "已取消打开工程";
                AppendLog("已取消打开工程，保留当前现场");
                return;
            }

            RememberDirectory(path);
            LoadFromPicker(path, _gateway.Open, "打开工程");
        }

        /// <summary>可取消异步打开 .VY / 旧工程（后台解包校验，取消/失败保持当前现场零污染）。</summary>
        public async Task OpenProjectAsync()
        {
            if (IsProjectBusy || IsRunning || _isClosing)
            {
                return;
            }

            if (!await TryCloseActiveEditorAsync("打开工程").ConfigureAwait(true))
            {
                return;
            }

            // 等待编辑器关闭期间可能让出 UI 线程并置位关闭冻结或启动其它工程 I/O：恢复后复查状态，绝不启动新工程操作。
            if (_isDisposed || _isClosing || IsProjectBusy || IsRunning)
            {
                return;
            }

            if (!await ConfirmAbandonCurrentChangesAsync("打开工程"))
            {
                return;
            }

            string path = _dialogs.ShowOpenProjectDialog(_lastDirectory, _gateway.NativeExtension);
            if (string.IsNullOrWhiteSpace(path))
            {
                StatusMessage = "已取消打开工程";
                AppendLog("已取消打开工程，保留当前现场");
                return;
            }

            RememberDirectory(path);
            await ExecuteProjectIoAsync("打开工程", "正在打开工程…", async ct =>
            {
                // 必须先取消并排空旧运行，再经网关切换会话（网关 SwapTo 会释放旧会话的 ResourceRoot）。
                if (!await StopDebugRunBeforeProjectSwitchAsync("打开工程"))
                {
                    return;
                }

                ct.ThrowIfCancellationRequested();
                StudioProjectSessionData loaded = _asyncGateway != null
                    ? await _asyncGateway.OpenAsync(path, ct)
                    : await Task.Run(() => { ct.ThrowIfCancellationRequested(); return _gateway.Open(path); }, ct);
                if (_isDisposed)
                {
                    return;
                }

                ApplySession(loaded);
                AnnounceLoadedSession(loaded, path, "打开工程");
            });
        }

        /// <summary>导入旧版 *.rvproj.json 工程（原件只读，不写回原文件）。</summary>
        public void ImportLegacyProject()
        {
            if (_isClosing)
            {
                StatusMessage = "窗口正在关闭，已忽略导入旧工程请求";
                AppendLog("已取消导入旧工程：窗口正在关闭");
                return;
            }

            if (IsRunning)
            {
                StatusMessage = "流程正在运行中，无法导入旧工程，请先停止运行";
                AppendLog("已取消导入旧工程：流程运行中");
                return;
            }

            if (!TryCloseActiveEditorSync("导入旧工程"))
            {
                return;
            }

            if (!ConfirmAbandonCurrentChanges("导入旧工程"))
            {
                return;
            }

            string path = _dialogs.ShowImportLegacyDialog(_lastDirectory);
            if (string.IsNullOrWhiteSpace(path))
            {
                StatusMessage = "已取消导入旧工程";
                AppendLog("已取消导入旧工程，保留当前现场");
                return;
            }

            RememberDirectory(path);
            LoadFromPicker(path, _gateway.ImportLegacyJson, "导入旧工程");
        }

        /// <summary>可取消异步导入旧版 *.rvproj.json 工程（原件只读不改写，取消/失败保持现场零污染）。</summary>
        public async Task ImportLegacyProjectAsync()
        {
            if (IsProjectBusy || IsRunning || _isClosing)
            {
                return;
            }

            if (!await TryCloseActiveEditorAsync("导入旧工程").ConfigureAwait(true))
            {
                return;
            }

            // 等待编辑器关闭期间可能让出 UI 线程并置位关闭冻结或启动其它工程 I/O：恢复后复查状态，绝不启动新工程操作。
            if (_isDisposed || _isClosing || IsProjectBusy || IsRunning)
            {
                return;
            }

            if (!await ConfirmAbandonCurrentChangesAsync("导入旧工程"))
            {
                return;
            }

            string path = _dialogs.ShowImportLegacyDialog(_lastDirectory);
            if (string.IsNullOrWhiteSpace(path))
            {
                StatusMessage = "已取消导入旧工程";
                AppendLog("已取消导入旧工程，保留当前现场");
                return;
            }

            RememberDirectory(path);
            await ExecuteProjectIoAsync("导入旧工程", "正在导入旧工程…", async ct =>
            {
                // 必须先取消并排空旧运行，再经网关切换会话（网关 SwapTo 会释放旧会话的 ResourceRoot）。
                if (!await StopDebugRunBeforeProjectSwitchAsync("导入旧工程"))
                {
                    return;
                }

                ct.ThrowIfCancellationRequested();
                StudioProjectSessionData loaded = _asyncGateway != null
                    ? await _asyncGateway.ImportLegacyJsonAsync(path, ct)
                    : await Task.Run(() => { ct.ThrowIfCancellationRequested(); return _gateway.ImportLegacyJson(path); }, ct);
                if (_isDisposed)
                {
                    return;
                }

                ApplySession(loaded);
                AnnounceLoadedSession(loaded, path, "导入旧工程");
            });
        }

        /// <summary>保存当前工程（无原生 .VY 路径时转入另存为）。</summary>
        public void Save()
        {
            if (!CanSave || IsRunning || _isClosing)
            {
                return;
            }

            SaveCore(forceSaveAs: false);
        }

        /// <summary>另存当前工程为新的 .VY 单文件。</summary>
        public void SaveAs()
        {
            if (!CanSave || IsRunning || _isClosing)
            {
                return;
            }

            SaveCore(forceSaveAs: true);
        }

        /// <summary>可取消异步保存命令入口（无原生路径时进入另存为）。</summary>
        public Task<SaveOutcome> SaveAsync()
        {
            return CanSave && !IsProjectBusy && !IsRunning && !_isClosing ? SaveCoreAsync(false) : Task.FromResult(SaveOutcome.Failed);
        }

        /// <summary>可取消异步另存为命令入口。</summary>
        public Task<SaveOutcome> SaveAsAsync()
        {
            return CanSave && !IsProjectBusy && !IsRunning && !_isClosing ? SaveCoreAsync(true) : Task.FromResult(SaveOutcome.Failed);
        }

        private Task<SaveOutcome> SaveCommandAsync(bool forceSaveAs)
        {
            return CanSave && !IsProjectBusy && !IsRunning && !_isClosing ? SaveCoreAsync(forceSaveAs) : Task.FromResult(SaveOutcome.Failed);
        }

        /// <summary>窗口关闭前调用（同步兼容路径）：有未保存改动时提示保存/不保存/取消，取消或保存失败返回 false。</summary>
        public bool TryClose()
        {
            if (_isClosing)
            {
                return false;
            }

            // 同步路径在确认保存期间也可能抽送消息循环：先置位关闭冻结，避免期间插入新运行或新工程 I/O。
            _isClosing = true;
            OnPropertyChanged(nameof(IsClosing));
            RefreshCommandStates();
            try
            {
                // 关窗前统一执行「脏草稿确认 + 试算有界排空」：用户选择继续编辑时中止关闭并保持窗口打开。
                if (!TryCloseActiveEditorSync("关闭窗口"))
                {
                    return false;
                }

                if (_debugSession != null && _debugSession.IsRunning)
                {
                    RequestCancelRunForContextChange();
                    WaitDebugSessionDrainSync();
                }

                bool allow;
                if (_session == null || !_isDirty || _session.IsReadOnlyProtected)
                {
                    allow = true;
                }
                else
                {
                    StudioSaveChangesChoice choice = _dialogs.ConfirmSaveChanges(ProjectChipName);
                    if (choice == StudioSaveChangesChoice.Cancel)
                    {
                        StatusMessage = "已取消关闭，当前工程保持不变";
                        AppendLog("已取消关闭，窗口保持打开");
                        return false;
                    }

                    allow = choice == StudioSaveChangesChoice.DontSave
                        || SaveCore(forceSaveAs: false) == SaveOutcome.Saved;
                }

                if (allow)
                {
                    ReleaseRunFramesForClose();
                }

                return allow;
            }
            finally
            {
                // 同步路径返回后窗口随即在同一调用栈内关闭（放行）或保持打开（取消），故此处统一复位关闭冻结，
                // 避免直接调用本方法（测试/宿主）后视图模型被永久冻结。
                ResetClosingState();
            }
        }

        /// <summary>
        /// 异步有界关窗协议（供主窗口 <c>Closing</c> 调用）：进入时置位关闭冻结以拦截外部新运行与新工程 I/O，
        /// 随后先取消并排空在途运行/工程 I/O，再按未保存改动提示保存/不保存/取消（关闭流程内部的确认保存不受冻结影响）；
        /// 允许关闭时释放全部帧快照与运行展示状态并记录复查快照，取消关闭、排空超时或异常时在 finally 复位冻结标记。
        /// </summary>
        public async Task<bool> TryCloseAsync()
        {
            if (_isClosing)
            {
                return false;
            }

            _isClosing = true;
            _closeApprovalSnapshot = null;
            OnPropertyChanged(nameof(IsClosing));
            RefreshCommandStates();
            bool closingApproved = false;
            try
            {
                // 关窗前统一执行「脏草稿确认 + 试算有界排空」：继续编辑则取消关闭，finally 复位关闭冻结。
                if (!await TryCloseActiveEditorAsync("关闭窗口").ConfigureAwait(true))
                {
                    return false;
                }

                // 超时未排空时暂不放行关闭：保留窗口与当前现场，避免在途运行/工程 I/O 被强行关闭破坏。
                if (!await DrainPendingWorkForCloseAsync())
                {
                    return false;
                }

                bool allow;
                if (_session == null || !_isDirty || _session.IsReadOnlyProtected)
                {
                    allow = true;
                }
                else
                {
                    StudioSaveChangesChoice choice = _dialogs.ConfirmSaveChanges(ProjectChipName);
                    if (choice == StudioSaveChangesChoice.Cancel)
                    {
                        StatusMessage = "已取消关闭，当前工程保持不变";
                        AppendLog("已取消关闭，窗口保持打开");
                        return false;
                    }

                    if (choice == StudioSaveChangesChoice.DontSave)
                    {
                        allow = true;
                    }
                    else
                    {
                        allow = await SaveCoreAsync(forceSaveAs: false) == SaveOutcome.Saved;
                    }
                }

                if (allow)
                {
                    ReleaseRunFramesForClose();
                    // 记录放行瞬间的状态快照：主窗口在延后的二次关闭回调中据此复查是否出现新的在途任务或工程变更。
                    _closeApprovalSnapshot = new StudioCloseApprovalSnapshot(HasPendingWork, _session, _isDirty, ComputeDocumentFingerprint());
                    closingApproved = true;
                }

                return allow;
            }
            finally
            {
                if (!closingApproved)
                {
                    // 取消关闭、排空超时、保存未完成或异常：复位关闭冻结并允许重新发起关闭。
                    ResetClosingState();
                }
            }
        }

        /// <summary>
        /// 主窗口在延后的二次关闭回调中复查：在途工作、工程会话引用、未保存状态与文档内容
        /// 均与关闭放行时保持一致返回 true；任一发生变化返回 false，调用方必须撤销放行并重走安全排空。
        /// </summary>
        public bool IsCloseApprovalStillValid()
        {
            StudioCloseApprovalSnapshot snapshot = _closeApprovalSnapshot;
            if (!_isClosing || snapshot == null)
            {
                return false;
            }

            // 显式要求在途工作为空：绝不以“快照为 true 且当前仍为 true”放行仍有在途任务（含草稿试算）的关闭。
            if (HasPendingWork
                || HasPendingWork != snapshot.HasPendingWork
                || !ReferenceEquals(_session, snapshot.Session)
                || _isDirty != snapshot.IsDirty)
            {
                return false;
            }

            return string.Equals(ComputeDocumentFingerprint(), snapshot.DocumentFingerprint, StringComparison.Ordinal);
        }

        /// <summary>
        /// 撤销关闭放行并复位关闭冻结标记与放行快照：由主窗口在二次关闭复查发现状态变化、窗口已不可见、
        /// 调度失败或二次关闭失败时调用；调用后视图模型恢复接单并可重新发起安全排空。
        /// </summary>
        public void ResetClosingState()
        {
            _closeApprovalSnapshot = null;
            if (!_isClosing)
            {
                return;
            }

            _isClosing = false;
            OnPropertyChanged(nameof(IsClosing));
            RefreshCommandStates();
        }

        private string ComputeDocumentFingerprint()
        {
            StudioProjectSessionData session = _session;
            if (session == null || session.Document == null)
            {
                return string.Empty;
            }

            try
            {
                return ProjectJson.Write(session.Document);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("计算关闭复查文档指纹失败：{0}", ex.Message);
                return string.Empty;
            }
        }

        /// <summary>释放视图模型持有的调试会话、帧快照与工程 I/O 令牌；重复调用幂等安全（不释放注入的工程网关）。</summary>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            try
            {
                // 关闭/放弃工程时清理未落盘的隔离暂存模型与待失效队列。
                DiscardPendingStagingArtifacts();
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("清理未落盘模板暂存失败：{0}", ex.Message);
            }

            try
            {
                CancellationTokenSource cts = _projectIoCts;
                if (cts != null)
                {
                    cts.Cancel();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning("释放工程 I/O 取消令牌失败：{0}", ex.Message);
            }

            try
            {
                if (_debugSession != null)
                {
                    _debugSession.RequestCancelCurrent();
                    _debugSession.StopAndDrainAsync(3000).GetAwaiter().GetResult();
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("释放调试会话失败：{0}", ex.Message);
            }

            try
            {
                DetachEditorHost();
                if (_editorCoordinator != null)
                {
                    // 释放活跃编辑器会话、试算服务及其隔离试算调试会话。
                    _editorCoordinator.Dispose();
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("释放算子编辑器协调器失败：{0}", ex.Message);
            }

            try
            {
                _imageSelection.Dispose();
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("释放图像选源控制器失败：{0}", ex.Message);
            }

            try
            {
                if (_debugSession != null)
                {
                    _debugSession.Dispose();
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("释放调试运行引擎失败：{0}", ex.Message);
            }
        }

        /// <summary>保存命令结果（供异步保存与关窗前保存复用）。</summary>
        public enum SaveOutcome
        {
            /// <summary>已成功保存。</summary>
            Saved,

            /// <summary>用户取消另存为或保存被取消。</summary>
            Cancelled,

            /// <summary>保存失败。</summary>
            Failed,

            /// <summary>当前路径不可覆盖，需转另存为。</summary>
            RequiresSaveAs
        }

        /// <summary>
        /// 关闭放行时记录的状态快照：供主窗口在延后的二次关闭回调中复查是否出现新的在途任务或工程变更，
        /// 防止排空获准与窗口真正关闭之间插入的新工作被一并带走。
        /// </summary>
        public sealed class StudioCloseApprovalSnapshot
        {
            internal StudioCloseApprovalSnapshot(bool hasPendingWork, StudioProjectSessionData session, bool isDirty, string documentFingerprint)
            {
                HasPendingWork = hasPendingWork;
                Session = session;
                IsDirty = isDirty;
                DocumentFingerprint = documentFingerprint ?? string.Empty;
            }

            /// <summary>放行时是否仍存在在途运行或工程 I/O（供二次关闭复查比较是否出现新在途工作）。</summary>
            public bool HasPendingWork { get; }

            /// <summary>放行时绑定的工程会话引用（未打开工程为 null）。</summary>
            public StudioProjectSessionData Session { get; }

            /// <summary>放行时的未保存状态。</summary>
            public bool IsDirty { get; }

            /// <summary>放行时的工程文档文本指纹（用于探测“原本已脏”状态下继续编辑产生的静默变更）。</summary>
            public string DocumentFingerprint { get; }
        }


        private SaveOutcome SaveCore(bool forceSaveAs)
        {
            if (_session == null || _session.IsReadOnlyProtected)
            {
                return SaveOutcome.Failed;
            }

            string targetPath = forceSaveAs ? null : _session.NativePath;
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                targetPath = _dialogs.ShowSaveAsDialog(SuggestedFileName(), _lastDirectory, _gateway.NativeExtension);
                if (string.IsNullOrWhiteSpace(targetPath))
                {
                    StatusMessage = "已取消另存为";
                    AppendLog("已取消另存为，当前工程保持不变");
                    return SaveOutcome.Cancelled;
                }

                RememberDirectory(targetPath);
            }

            try
            {
                IReadOnlyList<string> invalidationPaths = CommitPendingTemplateModelsBeforeSave();
                StudioProjectSessionData saved = _gateway.Save(_session, targetPath);
                _session = saved;
                CompletePendingTemplateSaveAfterSuccess(invalidationPaths);
                RefreshDirtyState();
                RaiseSessionStateProperties();
                StatusMessage = "已保存：" + saved.NativePath;
                AppendLog("已保存工程：" + Path.GetFileName(saved.NativePath ?? targetPath));
                return SaveOutcome.Saved;
            }
            catch (StudioProjectSaveRequiresSaveAsException ex)
            {
                AppendLog("当前路径不可覆盖，转另存为：" + ex.Message);
                return SaveCore(forceSaveAs: true);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("保存工程失败", ex);
                return SaveOutcome.Failed;
            }
        }

        private bool ConfirmAbandonCurrentChanges(string actionName)
        {
            if (_session == null || !_isDirty || _session.IsReadOnlyProtected)
            {
                return true;
            }

            StudioSaveChangesChoice choice = _dialogs.ConfirmSaveChanges(ProjectChipName);
            if (choice == StudioSaveChangesChoice.Cancel)
            {
                StatusMessage = "已取消" + actionName + "，当前工程保持不变";
                AppendLog("已取消" + actionName + "，保留当前现场");
                return false;
            }

            if (choice == StudioSaveChangesChoice.DontSave)
            {
                return true;
            }

            return SaveCore(forceSaveAs: false) == SaveOutcome.Saved;
        }

        private async Task<bool> ConfirmAbandonCurrentChangesAsync(string actionName)
        {
            if (_session == null || !_isDirty || _session.IsReadOnlyProtected)
            {
                return true;
            }

            StudioSaveChangesChoice choice = _dialogs.ConfirmSaveChanges(ProjectChipName);
            if (choice == StudioSaveChangesChoice.Cancel)
            {
                StatusMessage = "已取消" + actionName + "，当前工程保持不变";
                AppendLog("已取消" + actionName + "，保留当前现场");
                return false;
            }

            if (choice == StudioSaveChangesChoice.DontSave)
            {
                return true;
            }

            return await SaveCoreAsync(forceSaveAs: false) == SaveOutcome.Saved;
        }

        private async Task<SaveOutcome> SaveCoreAsync(bool forceSaveAs)
        {
            if (_session == null || _session.IsReadOnlyProtected || IsProjectBusy)
            {
                return SaveOutcome.Failed;
            }

            StudioProjectSessionData sessionForSave = _session;
            string targetPath = forceSaveAs ? null : sessionForSave.NativePath;
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                targetPath = _dialogs.ShowSaveAsDialog(SuggestedFileName(), _lastDirectory, _gateway.NativeExtension);
                if (string.IsNullOrWhiteSpace(targetPath))
                {
                    StatusMessage = "已取消另存为";
                    AppendLog("已取消另存为，当前工程保持不变");
                    return SaveOutcome.Cancelled;
                }

                RememberDirectory(targetPath);
            }

            SaveOutcome outcome = SaveOutcome.Failed;
            await ExecuteProjectIoAsync("保存工程", "正在保存工程…", async ct =>
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    IReadOnlyList<string> invalidationPaths = CommitPendingTemplateModelsBeforeSave();
                    StudioProjectSessionData saved = _asyncGateway != null
                        ? await _asyncGateway.SaveAsync(sessionForSave, targetPath, ct)
                        : await Task.Run(() => { ct.ThrowIfCancellationRequested(); return _gateway.Save(sessionForSave, targetPath); }, ct);
                    if (_isDisposed || !ReferenceEquals(_session, sessionForSave))
                    {
                        return;
                    }

                    _session = saved;
                    CompletePendingTemplateSaveAfterSuccess(invalidationPaths);
                    RefreshDirtyState();
                    RaiseSessionStateProperties();
                    StatusMessage = "已保存：" + saved.NativePath;
                    AppendLog("已保存工程：" + Path.GetFileName(saved.NativePath ?? targetPath));
                    outcome = SaveOutcome.Saved;
                }
                catch (StudioProjectSaveRequiresSaveAsException ex)
                {
                    AppendLog("当前路径不可覆盖，转另存为：" + ex.Message);
                    outcome = SaveOutcome.RequiresSaveAs;
                }
            }, allowWhileClosing: true);

            if (outcome == SaveOutcome.RequiresSaveAs)
            {
                return await SaveCoreAsync(forceSaveAs: true);
            }

            if (outcome == SaveOutcome.Failed && _lastProjectIoCanceled)
            {
                return SaveOutcome.Cancelled;
            }

            return outcome;
        }

        /// <summary>
        /// 统一工程 I/O 异步执行包装：置位忙碌态防重入并暴露取消令牌；取消静默回退，可恢复失败显式报告；
        /// 无论成功/取消/失败均在 finally 恢复空闲并刷新命令可用态。
        /// 关闭冻结期间默认拒绝新工程 I/O；仅关闭流程内部未保存确认保存传 <paramref name="allowWhileClosing"/> 放行。
        /// </summary>
        private async Task ExecuteProjectIoAsync(
            string context,
            string busyMessage,
            Func<CancellationToken, Task> operation,
            bool allowWhileClosing = false)
        {
            if (IsProjectBusy || _isDisposed || (_isClosing && !allowWhileClosing))
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _projectIoCts = cts;
            _lastProjectIoCanceled = false;
            BusyMessage = busyMessage;
            IsProjectBusy = true;
            RaiseBusyStateProperties();
            try
            {
                Task task = operation(cts.Token);
                _activeProjectIoTask = task;
                await task;
            }
            catch (OperationCanceledException)
            {
                _lastProjectIoCanceled = true;
                StatusMessage = "已取消" + context + "，当前工程保持不变";
                AppendLog("已取消" + context + "，保留当前现场");
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure(context + "失败", ex);
            }
            finally
            {
                if (ReferenceEquals(_projectIoCts, cts))
                {
                    _projectIoCts = null;
                }

                _activeProjectIoTask = null;
                cts.Dispose();
                BusyMessage = string.Empty;
                IsProjectBusy = false;
                RaiseBusyStateProperties();
            }
        }

        private void RaiseBusyStateProperties()
        {
            OnPropertyChanged(nameof(IsProjectBusy));
            OnPropertyChanged(nameof(BusyMessage));
            RefreshCommandStates();
        }

        private void CancelProjectIo()
        {
            CancellationTokenSource cts = _projectIoCts;
            if (cts == null || !IsProjectBusy)
            {
                return;
            }

            // 先更新状态与日志再触发取消：取消回调可能同步内联完成并写入“已取消…”终态文案，不能被这里覆盖。
            StatusMessage = "正在取消工程操作…";
            AppendLog("用户请求取消在途工程操作");
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                System.Diagnostics.Trace.TraceWarning("取消工程操作时取消令牌已释放，忽略本次取消请求：{0}", ex.Message);
            }
        }

        private void LoadFromPicker(string path, Func<string, StudioProjectSessionData> loader, string actionName)
        {
            // 同步切工程同样必须在调用网关加载器（会释放旧会话 ResourceRoot）之前先排空旧运行。
            if (!StopDebugRunBeforeProjectSwitch(actionName))
            {
                return;
            }

            try
            {
                StudioProjectSessionData loaded = loader(path);
                ApplySession(loaded);
                AnnounceLoadedSession(loaded, path, actionName);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure(actionName + "失败", ex);
            }
        }

        private void AnnounceLoadedSession(StudioProjectSessionData loaded, string path, string actionName)
        {
            if (loaded.IsReadOnlyProtected)
            {
                StatusMessage = actionName + "完成（只读保护）：" + Path.GetFileName(path);
                AppendLog(actionName + "：" + Path.GetFileName(path) + "（含未安装扩展的数据，仅只读查看）");
            }
            else if (loaded.Origin == StudioProjectOrigin.LegacyJsonImport)
            {
                StatusMessage = "已导入旧工程：" + Path.GetFileName(path) + "（原件只读未改动）";
                AppendLog("已导入旧工程 " + Path.GetFileName(path) + " → 内存升级 v3，原件只读未改动");
            }
            else
            {
                StatusMessage = "已打开工程：" + Path.GetFileName(path);
                AppendLog("已打开工程：" + Path.GetFileName(path));
            }
        }

        private void ApplySession(StudioProjectSessionData data)
        {
            // 兜底：所有切工程公开入口此前已完成脏草稿确认与试算排空；若仍残留活跃会话则同步收口，避免跨工程悬空草稿。
            if (_editorCoordinator != null && _editorCoordinator.HasActiveSession)
            {
                TryCloseActiveEditorSync("切换工程");
            }

            // 工程切换/放弃旧工程时清理其未落盘的隔离暂存模型与待失效队列。
            DiscardPendingStagingArtifacts();
            ResetRuntimeForContextChange();
            _runHistoryStore.ResetForProject(ResolveProjectHistoryKey(data));
            RebuildRunHistory();
            _session = data;
            _selectedNode = null;
            _selectedFlow = null;
            // 参数剪贴板绑定来源文档与流程：切换工程后必须清空，避免把旧工程参数粘贴到新工程。
            _parameterClipboard = NodeParameterClipboard.Empty;
            // 会话切换必须走统一关闭路径：它会在浮窗原本可见时通知 IsParameterPopupVisible 等属性，
            // 否则切换/新建后界面仍显示旧工程的参数浮窗与标题内容。
            CloseParameterPopupInternal();
            SelectedNodeOutputRows.Clear();

            Flows.Clear();
            if (data.Document.Flows != null)
            {
                for (int flowIndex = 0; flowIndex < data.Document.Flows.Count; flowIndex++)
                {
                    ProjectFlow<JObject> flow = data.Document.Flows[flowIndex];
                    if (flow == null)
                    {
                        continue;
                    }

                    var tab = new StudioFlowTabViewModel(flow, flowIndex);
                    BuildNodesForFlow(data, flow, tab);
                    Flows.Add(tab);
                }
            }

            OnPropertyChanged(nameof(Flows));
            OnPropertyChanged(nameof(HasFlows));
            OnPropertyChanged(nameof(HasProject));
            OnPropertyChanged(nameof(ShowNoProjectHint));
            OnPropertyChanged(nameof(IsReadOnlyProtected));
            OnPropertyChanged(nameof(ProtectionNotice));
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(ProjectChipName));
            OnPropertyChanged(nameof(ProjectPathTooltip));
            OnPropertyChanged(nameof(SchemaBadgeText));
            OnPropertyChanged(nameof(SourceBadgeText));

            if (Flows.Count > 0)
            {
                SelectFlowInternal(Flows[0]);
            }
            else
            {
                _selectedFlow = null;
                OnPropertyChanged(nameof(SelectedFlow));
                OnPropertyChanged(nameof(Nodes));
                OnPropertyChanged(nameof(FlowMetaText));
                OnPropertyChanged(nameof(SelectedFlowName));
                OnPropertyChanged(nameof(ShowEmptyFlowHint));
                SelectNodeInternal(null);
                LoadViewportForCurrentFlow();
            }

            RefreshDirtyState();
            // WindowTitle 同时依赖工程名与脏状态：新旧会话同为干净（如空态→新建、甲→乙工程）时
            // RefreshDirtyState 不会通知，因此这里必须显式刷新标题。
            OnPropertyChanged(nameof(WindowTitle));
            RaiseSelectionProperties();
            RefreshCommandStates();
        }

        private void BuildNodesForFlow(StudioProjectSessionData data, ProjectFlow<JObject> flow, StudioFlowTabViewModel tab)
        {
            if (flow.Nodes == null)
            {
                return;
            }

            int ordinal = 0;
            foreach (ProjectNode node in flow.Nodes)
            {
                if (node == null)
                {
                    continue;
                }

                tab.Nodes.Add(CreateNodeViewModel(data, tab, node, ordinal));
                ordinal++;
            }
        }

        private bool TryReadNodeLayout(ProjectDocument<JObject> document, string flowName, string nodeId, out NodeLayoutEntry entry)
        {
            try
            {
                return StudioLayoutService.TryGetNodeLayout(document, flowName, nodeId, out entry);
            }
            catch (InvalidDataException ex)
            {
                AppendLog("节点 " + nodeId + " 布局无效，使用缺省位置：" + ex.Message);
                entry = null;
                return false;
            }
        }

        #endregion

        #region 流程与节点操作

        /// <summary>切换流程页签（切换流程时有界停止并排空在途运行并释放全部帧快照与运行展示状态）。</summary>
        public void SelectFlowTab(StudioFlowTabViewModel tab)
        {
            if (tab == null || !Flows.Contains(tab))
            {
                return;
            }

            bool isSwitch = !ReferenceEquals(tab, _selectedFlow);
            if (isSwitch && (_isParameterPopupVisible || HasActiveEditor))
            {
                // 切流程前统一执行「脏草稿确认 + 试算有界排空」：用户选择继续编辑时中止切换并保留草稿。
                if (!TryCloseActiveEditorSync("切换流程"))
                {
                    return;
                }
            }

            if (isSwitch)
            {
                ResetRuntimeForContextChange();
            }

            SelectFlowInternal(tab);
        }

        /// <summary>新增一个空流程并切换到新页签。</summary>
        public void AddFlow()
        {
            if (!CanEdit || IsProjectBusy || IsRunning || _session == null || _session.Document.Flows == null)
            {
                return;
            }

            if ((_isParameterPopupVisible || HasActiveEditor) && !TryCloseActiveEditorSync("新增流程"))
            {
                return;
            }

            string name = AllocateFlowName();
            var flow = new ProjectFlow<JObject>
            {
                Name = name,
                Nodes = new List<ProjectNode>()
            };
            _session.Document.Flows.Add(flow);
            var tab = new StudioFlowTabViewModel(flow, _session.Document.Flows.Count - 1);
            Flows.Add(tab);
            OnPropertyChanged(nameof(Flows));
            OnPropertyChanged(nameof(HasFlows));
            ResetRuntimeForContextChange();
            RefreshDirtyState();
            RefreshCommandStates();
            SelectFlowInternal(tab);
            StatusMessage = "已新增流程：" + name + "（尚未保存）";
            AppendLog("新增空流程：" + name);
        }

        private string AllocateFlowName()
        {
            int index = Flows.Count + 1;
            while (true)
            {
                string candidate = "流程" + index.ToString(CultureInfo.InvariantCulture);
                bool exists = Flows.Any(item => string.Equals(item.Name, candidate, StringComparison.Ordinal));
                if (!exists)
                {
                    return candidate;
                }

                index++;
            }
        }

        private void SelectFlowInternal(StudioFlowTabViewModel tab)
        {
            foreach (StudioFlowTabViewModel flowTab in Flows)
            {
                flowTab.IsSelected = ReferenceEquals(flowTab, tab);
            }

            _selectedFlow = tab;
            SelectNodeInternal(null);
            CloseParameterPopupInternal();
            LoadViewportForCurrentFlow();
            OnPropertyChanged(nameof(SelectedFlow));
            OnPropertyChanged(nameof(SelectedFlowName));
            OnPropertyChanged(nameof(Nodes));
            OnPropertyChanged(nameof(FlowMetaText));
            OnPropertyChanged(nameof(ShowEmptyFlowHint));
            RefreshCommandStates();
        }

        /// <summary>
        /// 选择节点（null 表示取消选择）。参数编辑器浮窗打开时：
        /// 切到另一节点经协调器关闭原会话（脏草稿先确认）并打开新节点编辑器，用户选择继续编辑则保留原节点选中与草稿；
        /// 清空选择时先走同一关闭流程（脏草稿先确认），拒绝则不取消选中。
        /// </summary>
        public void SelectNode(FlowNodeViewModel node)
        {
            if (node != null && (_selectedFlow == null || !_selectedFlow.Nodes.Contains(node)))
            {
                return;
            }

            if (node == null)
            {
                if ((_isParameterPopupVisible || HasActiveEditor) && !TryCloseActiveEditorSync("取消选择"))
                {
                    return;
                }

                SelectNodeInternal(null);
                CloseParameterPopupInternal();
                return;
            }

            bool samePopupNode = _isParameterPopupVisible && _parameterPopupNode != null && ReferenceEquals(_parameterPopupNode, node);
            SelectNodeInternal(node);
            if (samePopupNode)
            {
                return;
            }

            if (HasActiveEditor)
            {
                StartOpenEditor(node);
            }
            else if (_isParameterPopupVisible)
            {
                _parameterPopupNode = node;
                RebuildParameterPopupContent(node);
                RaiseParameterPopupProperties();
            }
        }

        private void SelectNodeInternal(FlowNodeViewModel node)
        {
            if (_selectedFlow != null)
            {
                foreach (FlowNodeViewModel candidate in _selectedFlow.Nodes)
                {
                    candidate.IsSelected = ReferenceEquals(candidate, node);
                }
            }

            _selectedNode = node;
            RebuildSelectedNodePanels(node);
            OnPropertyChanged(nameof(SelectedNode));
            RaiseSelectionProperties();
        }

        private void RebuildSelectedNodePanels(FlowNodeViewModel node)
        {
            SelectedNodeOutputRows.Clear();
            if (node != null)
            {
                string nodeKey = ResolveNodeRuntimeKey(node);
                StudioNodeRunSnapshot snapshot = null;
                if (_lastNodeSnapshots != null && !string.IsNullOrEmpty(nodeKey))
                {
                    _lastNodeSnapshots.TryGetValue(nodeKey, out snapshot);
                }

                bool wasExecuted = ResolveNodeWasExecuted(node, snapshot);
                StudioRunMediaSnapshot media = _imageSelection.IsDisposed ? null : _imageSelection.CurrentSnapshot;
                IReadOnlyList<PortRowViewModel> rows = _portProjector.Project(node.Outputs, nodeKey, wasExecuted, media);
                for (int i = 0; i < rows.Count; i++)
                {
                    SelectedNodeOutputRows.Add(rows[i]);
                }
            }

            OnPropertyChanged(nameof(HasSelectedNodeOutputRows));
            OnPropertyChanged(nameof(SelectedNodeOutputsEmptyText));
        }

        /// <summary>只有当前为正常产出态（OK/业务 NG）且本轮确实执行的节点才回填真实输出值；禁用/未运行/跳过/算法失败/已取消一律空态“—”。</summary>
        private static bool ResolveNodeWasExecuted(FlowNodeViewModel node, StudioNodeRunSnapshot snapshot)
        {
            if (node == null || snapshot == null || !snapshot.WasExecuted)
            {
                return false;
            }

            StudioNodeRunState state = node.RunState;
            return state == StudioNodeRunState.Ok
                || state == StudioNodeRunState.BusinessNg;
        }

        private static string ResolveNodeRuntimeKey(FlowNodeViewModel node)
        {
            if (node == null || node.Node == null)
            {
                return string.Empty;
            }

            string key = FlowNodeIdentity.GetRuntimeKey(node.Node);
            if (!string.IsNullOrEmpty(key))
            {
                return key;
            }

            return node.NodeId.Length > 0 ? node.NodeId : node.Name;
        }

        private void RaiseSelectionProperties()
        {
            OnPropertyChanged(nameof(HasSelectedNode));
            OnPropertyChanged(nameof(BreadcrumbFlowName));
            OnPropertyChanged(nameof(BreadcrumbNodeName));
            OnPropertyChanged(nameof(BreadcrumbNodeId));
            OnPropertyChanged(nameof(BreadcrumbNodeStatus));
            OnPropertyChanged(nameof(SelectedNodeName));
            OnPropertyChanged(nameof(SelectedNodeIdText));
            OnPropertyChanged(nameof(SelectedNodeToolDisplayName));
            OnPropertyChanged(nameof(SelectedNodeStatusText));
            OnPropertyChanged(nameof(SelectedNodeIconKey));
            OnPropertyChanged(nameof(SelectedNodeCategoryKey));
            OnPropertyChanged(nameof(HasSelectedNodeOutputRows));
            OnPropertyChanged(nameof(SelectedNodeOutputsEmptyText));
        }

        #endregion

        #region 画布布局与视口（供画布 Code-behind 调用）

        /// <summary>拖动节点时实时更新节点位置（不写文档、不标脏）；只读保护时忽略。</summary>
        public void DragNode(FlowNodeViewModel node, double x, double y)
        {
            if (!CanEdit || node == null || _selectedFlow == null || !_selectedFlow.Nodes.Contains(node))
            {
                return;
            }

            if (!IsFinite(x) || !IsFinite(y))
            {
                return;
            }

            node.X = Math.Max(0.0, x);
            node.Y = Math.Max(0.0, y);
        }

        /// <summary>拖动结束提交节点位置到 studio.layout（保留既有 collapsed 标记）；成功返回 true。</summary>
        public bool CommitNodePosition(FlowNodeViewModel node)
        {
            if (!CanEdit || node == null || _selectedFlow == null || !_selectedFlow.Nodes.Contains(node))
            {
                return false;
            }

            if (string.IsNullOrEmpty(node.NodeId))
            {
                return false;
            }

            try
            {
                bool collapsed = false;
                NodeLayoutEntry existing;
                if (StudioLayoutService.TryGetNodeLayout(_session.Document, _selectedFlow.Flow.Name, node.NodeId, out existing))
                {
                    collapsed = existing.Collapsed;
                }

                StudioLayoutService.SetNodeLayout(_session.Document, _selectedFlow.Flow, node.NodeId, node.X, node.Y, collapsed);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is ArgumentOutOfRangeException)
            {
                ReportFailure("更新节点布局失败", ex);
                return false;
            }

            RefreshDirtyState();
            AppendLog("节点 " + node.Name + "（" + node.NodeId + "）布局已更新：X="
                + node.X.ToString("0.#", CultureInfo.InvariantCulture) + "，Y=" + node.Y.ToString("0.#", CultureInfo.InvariantCulture));
            return true;
        }

        /// <summary>直接移动并提交节点布局（等价于拖动结束）。</summary>
        public bool MoveNodeTo(FlowNodeViewModel node, double x, double y)
        {
            DragNode(node, x, y);
            return CommitNodePosition(node);
        }

        /// <summary>实时设置视口（不写文档、不标脏）。</summary>
        public void SetViewportLive(double offsetX, double offsetY, double zoom)
        {
            if (!IsFinite(offsetX) || !IsFinite(offsetY) || !IsFinite(zoom))
            {
                return;
            }

            double clampedZoom = Math.Max(StudioCanvasMetrics.MinZoom, Math.Min(StudioCanvasMetrics.MaxZoom, zoom));
            if (Math.Abs(_viewportZoom - clampedZoom) > 1e-9)
            {
                _viewportZoom = clampedZoom;
                OnPropertyChanged(nameof(ViewportZoom));
                OnPropertyChanged(nameof(ZoomText));
            }

            if (Math.Abs(_viewportOffsetX - offsetX) > 1e-9)
            {
                _viewportOffsetX = offsetX;
                OnPropertyChanged(nameof(ViewportOffsetX));
            }

            if (Math.Abs(_viewportOffsetY - offsetY) > 1e-9)
            {
                _viewportOffsetY = offsetY;
                OnPropertyChanged(nameof(ViewportOffsetY));
            }
        }

        /// <summary>提交当前流程视口到 studio.layout 并标脏；只读保护或无工程时仅更新界面视口。</summary>
        public bool CommitViewport(double offsetX, double offsetY, double zoom)
        {
            SetViewportLive(offsetX, offsetY, zoom);
            if (!CanEdit || _selectedFlow == null || _session == null)
            {
                return false;
            }

            try
            {
                StudioLayoutService.SetViewport(_session.Document, _selectedFlow.Flow, _viewportOffsetX, _viewportOffsetY, _viewportZoom);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentOutOfRangeException || ex is ArgumentException)
            {
                ReportFailure("保存视口布局失败", ex);
                return false;
            }

            RefreshDirtyState();
            AppendLog("流程「" + _selectedFlow.Name + "」视口已保存：缩放 " + ZoomText);
            return true;
        }

        private void LoadViewportForCurrentFlow()
        {
            double offsetX = 0.0;
            double offsetY = 0.0;
            double zoom = 1.0;
            if (_session != null && _selectedFlow != null)
            {
                try
                {
                    ViewportLayoutEntry viewport;
                    if (StudioLayoutService.TryGetViewport(_session.Document, _selectedFlow.Flow.Name, out viewport))
                    {
                        offsetX = viewport.OffsetX;
                        offsetY = viewport.OffsetY;
                        zoom = viewport.Zoom;
                    }
                }
                catch (InvalidDataException ex)
                {
                    AppendLog("读取流程视口失败，使用默认视口：" + ex.Message);
                }
            }

            SetViewportLive(offsetX, offsetY, zoom);
        }

        #endregion

        #region 布局模式与页签

        /// <summary>切换工作区布局模式（同步更新默认分区比例）。</summary>
        public void SetLayoutMode(StudioLayoutMode mode)
        {
            if (_layoutMode != mode)
            {
                _layoutMode = mode;
                OnPropertyChanged(nameof(LayoutMode));
                OnPropertyChanged(nameof(IsBalancedMode));
                OnPropertyChanged(nameof(IsDebugMode));
            }

            double defaultRatio = mode == StudioLayoutMode.Debug
                ? StudioCanvasMetrics.DebugSplitRatio
                : StudioCanvasMetrics.BalancedSplitRatio;
            if (Math.Abs(_splitRatio - defaultRatio) > 1e-9)
            {
                _splitRatio = defaultRatio;
                OnPropertyChanged(nameof(SplitRatio));
            }
        }

        /// <summary>拖动分隔条后同步比例（自动夹取到允许区间）。</summary>
        public void SetSplitRatio(double ratio)
        {
            if (!IsFinite(ratio))
            {
                return;
            }

            double clamped = Math.Max(StudioCanvasMetrics.MinSplitRatio, Math.Min(StudioCanvasMetrics.MaxSplitRatio, ratio));
            if (Math.Abs(_splitRatio - clamped) > 1e-9)
            {
                _splitRatio = clamped;
                OnPropertyChanged(nameof(SplitRatio));
            }
        }

        /// <summary>复位分隔比例到当前布局模式默认值（双击分隔条）。</summary>
        public void ResetSplitRatio()
        {
            double defaultRatio = _layoutMode == StudioLayoutMode.Debug
                ? StudioCanvasMetrics.DebugSplitRatio
                : StudioCanvasMetrics.BalancedSplitRatio;
            _splitRatio = defaultRatio;
            OnPropertyChanged(nameof(SplitRatio));
        }

        #endregion

        #region 工具目录浮层

        /// <summary>展开指定分类的三列工具卡浮层。</summary>
        public void OpenToolFlyout(ToolCategoryViewModel category)
        {
            if (category == null || !ToolCategories.Contains(category))
            {
                return;
            }

            ActiveToolCategory = category;
            IsToolFlyoutOpen = true;
        }

        /// <summary>收起工具卡浮层。</summary>
        public void CloseToolFlyout()
        {
            IsToolFlyoutOpen = false;
        }

        #endregion

        #region 参数编辑器浮窗（B-2.0 事务会话、草稿试算与旧只读数据兼容）

        /// <summary>双击节点：选中并经协调器打开（或复用）二级算子参数编辑器浮窗。</summary>
        public void OpenParameterPopup(FlowNodeViewModel node)
        {
            if (node == null || _selectedFlow == null || !_selectedFlow.Nodes.Contains(node))
            {
                return;
            }

            SelectNodeInternal(node);
            StartOpenEditor(node);
        }

        /// <summary>关闭参数编辑器浮窗（等价于“取消 / X”）：脏草稿经协调器弹窗询问，默认继续编辑保留草稿。</summary>
        public void CloseParameterPopup()
        {
            RequestCloseActiveEditor();
        }

        /// <summary>
        /// 请求关闭活跃参数编辑器（Esc / 取消 / X 统一入口）：
        /// 先取消并有界排空在途试算，再经协调器执行脏草稿确认；选择继续编辑返回 false 并保留草稿，放弃则零脏写关闭。
        /// </summary>
        public bool RequestCloseActiveEditor()
        {
            if (!_isParameterPopupVisible && !HasActiveEditor)
            {
                return true;
            }

            bool closed = TryCloseActiveEditorSync("关闭参数编辑器");
            if (closed)
            {
                AppendLog("已关闭参数编辑器");
            }

            return closed;
        }

        /// <summary>拖动参数浮窗时调用：把位置限制在画布宿主可见范围内。</summary>
        public void MoveParameterPopup(double x, double y, double hostWidth, double hostHeight, double popupWidth, double popupHeight)
        {
            if (!IsFinite(x) || !IsFinite(y) || !IsFinite(hostWidth) || !IsFinite(hostHeight))
            {
                return;
            }

            double maxX = Math.Max(4.0, hostWidth - Math.Max(0.0, popupWidth) - 4.0);
            double maxY = Math.Max(4.0, hostHeight - Math.Max(0.0, popupHeight) - 4.0);
            double clampedX = Math.Min(Math.Max(4.0, x), maxX);
            double clampedY = Math.Min(Math.Max(4.0, y), maxY);
            if (Math.Abs(_parameterPopupX - clampedX) > 1e-9)
            {
                _parameterPopupX = clampedX;
                OnPropertyChanged(nameof(ParameterPopupX));
            }

            if (Math.Abs(_parameterPopupY - clampedY) > 1e-9)
            {
                _parameterPopupY = clampedY;
                OnPropertyChanged(nameof(ParameterPopupY));
            }
        }

        private void CloseParameterPopupInternal()
        {
            DetachEditorHost();
            ClearCanvasEditingState();
            DiscardTentativeStagedRegistrations();
            bool wasVisible = _isParameterPopupVisible;
            _isParameterPopupVisible = false;
            _parameterPopupNode = null;
            ParameterPopupRows.Clear();
            ParameterPopupPortRows.Clear();
            if (wasVisible)
            {
                OnPropertyChanged(nameof(IsParameterPopupVisible));
                RaiseParameterPopupProperties();
            }
        }

        private bool ConfirmDiscardEditorDraft(string nodeDisplayName)
        {
            return _dialogs.ConfirmDiscardEditorDraft(nodeDisplayName);
        }

        private IReadOnlyList<object> ResolveEditorLinkCandidates(string portKey, int bindingPhase)
        {
            ProjectFlow<JObject> flow = _pendingEditorFlow ?? (_selectedFlow != null ? _selectedFlow.Flow : null);
            string targetNodeId = ResolveEditorLinkTargetNodeId();
            if (flow == null || string.IsNullOrEmpty(targetNodeId))
            {
                return new List<object>();
            }

            return StudioFlowReferenceAdapter.ResolveLinkCandidates(flow, targetNodeId, bindingPhase, _descriptors);
        }

        /// <summary>
        /// 解析选源候选的目标节点标识，按优先级回退：打开构造期临时节点 → 活跃编辑器会话节点 → 参数浮窗当前节点运行时键。
        /// 编辑器打开完成后的任意时刻调用 <see cref="OperatorEditorContext.ResolveLinkCandidates"/> 均能定位到目标节点。
        /// </summary>
        private string ResolveEditorLinkTargetNodeId()
        {
            if (!string.IsNullOrEmpty(_pendingEditorNodeId))
            {
                return _pendingEditorNodeId;
            }

            OperatorEditorCoordinator coordinator = _editorCoordinator;
            OperatorEditorSession activeSession = coordinator != null ? coordinator.ActiveSession : null;
            if (activeSession != null && !string.IsNullOrEmpty(activeSession.NodeId))
            {
                return activeSession.NodeId;
            }

            FlowNodeViewModel popupNode = _parameterPopupNode;
            if (popupNode == null)
            {
                return string.Empty;
            }

            return FlowNodeIdentity.GetRuntimeKey(popupNode.Node);
        }

        private void StartOpenEditor(FlowNodeViewModel node)
        {
            Task<bool> task = OpenEditorForNodeAsync(node);
            if (!task.IsCompleted)
            {
                _ = ObserveEditorOpenAsync(task);
                return;
            }

            if (task.IsFaulted)
            {
                Exception error = task.Exception != null ? task.Exception.GetBaseException() : null;
                if (error != null)
                {
                    ReportFailure("打开参数编辑器失败", error);
                }
            }
        }

        private async Task ObserveEditorOpenAsync(Task<bool> task)
        {
            try
            {
                await task.ConfigureAwait(true);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("打开参数编辑器失败", ex);
            }
        }

        private async Task<bool> OpenEditorForNodeAsync(FlowNodeViewModel node)
        {
            if (_isDisposed || node == null || _selectedFlow == null || !_selectedFlow.Nodes.Contains(node))
            {
                return false;
            }

            StudioFlowTabViewModel flowTab = _selectedFlow;
            ProjectNode targetNode = node.Node;
            _pendingEditorFlow = flowTab.Flow;
            _pendingEditorNodeId = FlowNodeIdentity.GetRuntimeKey(targetNode);
            bool projectReadOnly = IsReadOnlyProtected;
            string readOnlyReason = projectReadOnly ? ProtectionNotice : null;
            OperatorEditorSession session;
            try
            {
                session = await _editorCoordinator
                    .OpenAsync(flowTab.Name, targetNode, projectReadOnly, readOnlyReason)
                    .ConfigureAwait(true);
            }
            finally
            {
                _pendingEditorFlow = null;
                _pendingEditorNodeId = string.Empty;
            }

            if (session == null)
            {
                // 脏草稿弹窗中选择继续编辑：保留原编辑器会话与草稿，并恢复原节点选中态。
                StatusMessage = "已保留未提交的参数修改，继续编辑";
                AppendLog("已取消切换编辑器节点：参数草稿存在未提交修改，用户选择继续编辑");
                if (_isParameterPopupVisible && _parameterPopupNode != null
                    && _selectedFlow != null && _selectedFlow.Nodes.Contains(_parameterPopupNode))
                {
                    SelectNodeInternal(_parameterPopupNode);
                }

                return false;
            }

            if (_isDisposed || !ReferenceEquals(_selectedFlow, flowTab) || !flowTab.Nodes.Contains(node))
            {
                // 等待排空期间上下文已切换：关闭刚打开的会话，不污染新现场。
                if (ReferenceEquals(_editorCoordinator.ActiveSession, session))
                {
                    await _editorCoordinator.CloseAsync().ConfigureAwait(true);
                }

                return false;
            }

            ApplyOpenedEditor(node, session);
            return true;
        }

        private void ApplyOpenedEditor(FlowNodeViewModel node, OperatorEditorSession session)
        {
            if (node == null || session == null)
            {
                return;
            }

            _parameterPopupNode = node;
            if (!_isParameterPopupVisible)
            {
                _parameterPopupX = node.X * _viewportZoom + _viewportOffsetX + StudioCanvasMetrics.NodeWidth + 16.0;
                _parameterPopupY = node.Y * _viewportZoom + _viewportOffsetY;
                OnPropertyChanged(nameof(ParameterPopupX));
                OnPropertyChanged(nameof(ParameterPopupY));
            }

            BuildEditorHost(session);
            RebuildParameterPopupContent(node);
            _isParameterPopupVisible = true;
            SyncCanvasEditingStateFromSession(session);
            RaiseParameterPopupProperties();
            string modeText = session.IsReadOnly
                ? "只读"
                : (session.Editor != null && session.Editor.IsReadOnlyFallback ? "只读降级" : "可编辑");
            AppendLog("打开参数编辑器：" + node.Name + "（" + node.NodeIdDisplay + "，" + modeText + "）");
        }

        private void BuildEditorHost(OperatorEditorSession session)
        {
            DetachEditorHost();
            var host = new StudioOperatorEditorHostViewModel(
                _editorCoordinator,
                session,
                _trialService,
                () => _selectedFlow != null ? _selectedFlow.Flow : null,
                () => BuildDebugRunOptions(_session),
                () => _parameterPopupNode != null ? _parameterPopupNode.Node : null,
                message => AppendLog(message));
            host.Committed += OnEditorHostCommitted;
            host.Closed += OnEditorHostClosed;
            _editorHost = host;
            OnPropertyChanged(nameof(ActiveEditorHost));
            OnPropertyChanged(nameof(HasActiveEditor));
        }

        private void DetachEditorHost()
        {
            StudioOperatorEditorHostViewModel host = _editorHost;
            if (host == null)
            {
                return;
            }

            _editorHost = null;
            host.Committed -= OnEditorHostCommitted;
            host.Closed -= OnEditorHostClosed;
            host.Dispose();
            OnPropertyChanged(nameof(ActiveEditorHost));
            OnPropertyChanged(nameof(HasActiveEditor));
        }

        private void OnEditorHostCommitted(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _editorHost))
            {
                return;
            }

            // 二级「确定」成功提交草稿后立即收集待落盘模板暂存映射与待失效模型路径（在随后关闭编辑器释放暂存会话之前）。
            OperatorEditorSession committedSession = _editorHost.Session
                ?? (_editorCoordinator != null ? _editorCoordinator.ActiveSession : null);
            PromoteCommittedTemplateArtifacts(committedSession);

            FlowNodeViewModel node = _parameterPopupNode;
            if (node != null)
            {
                // 原节点已被原子写回：同步刷新节点显示、右侧端口投影、旧只读参数行与工程脏状态。
                node.RefreshFromNode();
                RebuildSelectedNodePanels(node);
                RebuildParameterPopupContent(node);
            }

            RefreshDirtyState();
            if (node != null)
            {
                StatusMessage = "已提交参数修改：" + node.Name + "（尚未保存工程）";
                AppendLog("已提交参数修改：" + node.Name + "（" + node.NodeIdDisplay + "），工程已标脏待保存");
            }

            CloseEditorAfterCommit();
        }

        private void CloseEditorAfterCommit()
        {
            Task<bool> closeTask;
            try
            {
                closeTask = _editorCoordinator.CloseAsync();
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                AppendLog("提交后关闭参数编辑器失败：" + ex.Message);
                return;
            }

            if (!closeTask.IsCompleted)
            {
                _ = ObserveEditorCloseAsync(closeTask);
                return;
            }

            try
            {
                if (closeTask.GetAwaiter().GetResult())
                {
                    CloseParameterPopupInternal();
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                AppendLog("提交后关闭参数编辑器失败：" + ex.Message);
            }
        }

        private void OnEditorHostClosed(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, _editorHost))
            {
                return;
            }

            CloseParameterPopupInternal();
            AppendLog("已关闭参数编辑器");
        }

        private bool TryCloseActiveEditorSync(string actionName)
        {
            if (_editorCoordinator == null || !_editorCoordinator.HasActiveSession)
            {
                if (_isParameterPopupVisible || _editorHost != null)
                {
                    CloseParameterPopupInternal();
                }

                return true;
            }

            // 先同步有界排空在途试算（内部全部 ConfigureAwait(false)，不依赖 UI 续体），使随后协调器关闭同步完成。
            if (_trialService != null && _trialService.IsTrialRunning)
            {
                try
                {
                    if (!_trialService.CancelAndDrainAsync(3000).GetAwaiter().GetResult())
                    {
                        StatusMessage = "草稿试算未能在 3000 ms 内排空，已取消" + actionName;
                        AppendLog("已取消" + actionName + "：草稿试算排空超时");
                        return false;
                    }
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    StatusMessage = "停止草稿试算失败，已取消" + actionName;
                    AppendLog("已取消" + actionName + "：停止草稿试算失败：" + ex.Message);
                    return false;
                }
            }

            Task<bool> closeTask;
            try
            {
                closeTask = _editorCoordinator.CloseAsync();
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                StatusMessage = "关闭参数编辑器失败，已取消" + actionName;
                AppendLog("已取消" + actionName + "：关闭参数编辑器失败：" + ex.Message);
                return false;
            }

            if (!closeTask.IsCompleted)
            {
                _ = ObserveEditorCloseAsync(closeTask);
                StatusMessage = "正在关闭参数编辑器，请稍后重试，已取消" + actionName;
                return false;
            }

            if (closeTask.IsFaulted)
            {
                Exception error = closeTask.Exception != null ? closeTask.Exception.GetBaseException() : null;
                string reason = error != null ? error.Message : "未知错误";
                StatusMessage = "关闭参数编辑器失败，已取消" + actionName;
                AppendLog("已取消" + actionName + "：关闭参数编辑器失败：" + reason);
                return false;
            }

            bool closed = closeTask.GetAwaiter().GetResult();
            if (!closed)
            {
                StatusMessage = "已保留未提交的参数修改，已取消" + actionName;
                AppendLog("已取消" + actionName + "：参数草稿存在未提交修改，用户选择继续编辑");
                return false;
            }

            CloseParameterPopupInternal();
            return true;
        }

        private async Task<bool> TryCloseActiveEditorAsync(string actionName)
        {
            if (_editorCoordinator == null || !_editorCoordinator.HasActiveSession)
            {
                if (_isParameterPopupVisible || _editorHost != null)
                {
                    CloseParameterPopupInternal();
                }

                return true;
            }

            bool closed;
            try
            {
                closed = await _editorCoordinator.CloseAsync().ConfigureAwait(true);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                StatusMessage = "关闭参数编辑器失败，已取消" + actionName;
                AppendLog("已取消" + actionName + "：关闭参数编辑器失败：" + ex.Message);
                return false;
            }

            if (!closed)
            {
                StatusMessage = "已保留未提交的参数修改，已取消" + actionName;
                AppendLog("已取消" + actionName + "：参数草稿存在未提交修改，用户选择继续编辑");
                return false;
            }

            CloseParameterPopupInternal();
            return true;
        }

        private async Task ObserveEditorCloseAsync(Task<bool> closeTask)
        {
            try
            {
                bool closed = await closeTask.ConfigureAwait(true);
                if (closed && _editorCoordinator != null && !_editorCoordinator.HasActiveSession)
                {
                    CloseParameterPopupInternal();
                }
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                AppendLog("关闭参数编辑器失败：" + ex.Message);
            }
        }

        private void RebaseActiveEditorIfClean(FlowNodeViewModel node)
        {
            if (_editorCoordinator == null || !_editorCoordinator.HasActiveSession || _editorHost == null || node == null)
            {
                return;
            }

            if (!ReferenceEquals(_parameterPopupNode, node))
            {
                return;
            }

            OperatorEditorSession session = _editorCoordinator.ActiveSession;
            if (session == null || session.IsDirty || (_trialService != null && _trialService.IsTrialRunning))
            {
                return;
            }

            if (!TryCloseActiveEditorSync("刷新节点参数"))
            {
                return;
            }

            StartOpenEditor(node);
        }

        private void RebuildParameterPopupContent(FlowNodeViewModel node)
        {
            ParameterPopupRows.Clear();
            ParameterPopupPortRows.Clear();
            if (node != null)
            {
                foreach (JProperty property in node.Parameters.Properties())
                {
                    ParameterPopupRows.Add(new ParameterRowViewModel(property.Name, FormatParameterValue(property.Value)));
                }

                string nodeKey = ResolveNodeRuntimeKey(node);
                StudioNodeRunSnapshot snapshot = null;
                if (_lastNodeSnapshots != null && !string.IsNullOrEmpty(nodeKey))
                {
                    _lastNodeSnapshots.TryGetValue(nodeKey, out snapshot);
                }

                bool wasExecuted = ResolveNodeWasExecuted(node, snapshot);
                StudioRunMediaSnapshot media = _imageSelection.IsDisposed ? null : _imageSelection.CurrentSnapshot;
                IReadOnlyList<PortRowViewModel> portRows = _portProjector.Project(node.Outputs, nodeKey, wasExecuted, media);
                for (int i = 0; i < portRows.Count; i++)
                {
                    ParameterPopupPortRows.Add(portRows[i]);
                }
            }

            _parameterRowsEmptyText = node != null && node.IsKnownTool
                ? "该节点尚未配置参数（Parameters 为空）。"
                : "未识别工具：参数按原始节点数据展示（可能为空）。";
            OnPropertyChanged(nameof(HasParameterPopupRows));
            OnPropertyChanged(nameof(ParameterRowsEmptyText));
            OnPropertyChanged(nameof(HasParameterPopupPortRows));
            OnPropertyChanged(nameof(ParameterPopupPortsEmptyText));
        }

        private void RaiseParameterPopupProperties()
        {
            OnPropertyChanged(nameof(IsParameterPopupVisible));
            OnPropertyChanged(nameof(ParameterPopupNode));
            OnPropertyChanged(nameof(ParameterPopupTitle));
            OnPropertyChanged(nameof(ParameterPopupIdText));
            OnPropertyChanged(nameof(ParameterPopupToolName));
            OnPropertyChanged(nameof(ParameterPopupStatusText));
            OnPropertyChanged(nameof(HasParameterPopupRows));
            OnPropertyChanged(nameof(ParameterRowsEmptyText));
            OnPropertyChanged(nameof(HasParameterPopupPortRows));
            OnPropertyChanged(nameof(ParameterPopupPortsEmptyText));
        }

        private static string FormatParameterValue(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null || value.Type == JTokenType.Undefined)
            {
                return "—";
            }

            if (value is JValue)
            {
                var scalar = (JValue)value;
                switch (scalar.Type)
                {
                    case JTokenType.String:
                        return scalar.Value<string>() ?? string.Empty;
                    case JTokenType.Boolean:
                        return (bool)scalar.Value ? "true" : "false";
                    case JTokenType.Float:
                    case JTokenType.Integer:
                        return Convert.ToString(scalar.Value, CultureInfo.InvariantCulture);
                    default:
                        return scalar.ToString();
                }
            }

            string compact = value.ToString(Formatting.None);
            return compact.Length > 180 ? compact.Substring(0, 177) + "…" : compact;
        }

        #endregion

        #region 节点编辑、手动连线与拖入同步（B-1c 集成）

        /// <summary>当前参数剪贴板（同一工程/流程/工具类型之间粘贴参数；切换/新建/打开工程后清空）。</summary>
        public NodeParameterClipboard ParameterClipboard => _parameterClipboard;

        /// <summary>
        /// 为当前流程节点构建右键菜单模型（顺序同 B1-09：断开连接、删除、复制、复制参数、粘贴参数、重命名、禁用/启用）：
        /// 只读分析，不修改文档。只读保护、非节点 ID 模式、非顶层节点等由编辑服务统一评估为不可用并给出原因；
        /// 节点不属于当前流程、未打开工程或旧版节点无永久 ID 时返回 null。
        /// </summary>
        public NodeEditMenu BuildNodeContextMenu(FlowNodeViewModel node)
        {
            if (node == null || _session == null || _selectedFlow == null || !_selectedFlow.Nodes.Contains(node))
            {
                return null;
            }

            if (string.IsNullOrEmpty(node.NodeId))
            {
                return null;
            }

            try
            {
                return _nodeEditMenuBuilder.Build(
                    _session.Document,
                    _selectedFlow.Flow,
                    node.NodeId,
                    _parameterClipboard,
                    _session.IsReadOnlyProtected,
                    _session.ProtectionReason);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("构建节点右键菜单失败", ex);
                return null;
            }
        }

        /// <summary>
        /// 交互式执行右键菜单动作：不可用项只提示原因；重命名先询问新名称；删除存在引用影响时先展示影响清单并确认。
        /// 用户取消、被拒绝或失败时文档与界面现场保持不变并返回 null；成功返回强类型结果。
        /// </summary>
        public NodeEditResult RequestNodeEdit(FlowNodeViewModel node, NodeEditMenuItem item)
        {
            if (item == null)
            {
                return null;
            }

            if (!item.IsAvailable)
            {
                string reason = string.IsNullOrWhiteSpace(item.UnavailableReason) ? item.Label + "当前不可用" : item.UnavailableReason;
                StatusMessage = "操作不可用：" + reason;
                AppendLog("节点操作不可用 [" + item.UnavailableCode + "]：" + reason);
                return null;
            }

            if (!IsEditableNode(node))
            {
                StatusMessage = "当前工程不可编辑或节点不在当前流程，未执行操作";
                AppendLog("节点操作被拒绝：" + item.Label + "（当前工程不可编辑或节点已失效）");
                return null;
            }

            NodeEditRequest request = item.Request;
            if (request == null)
            {
                // 断开连接没有真实能力时不提供伪请求，不模拟断线。
                StatusMessage = "该操作当前不可用：" + item.Label;
                AppendLog("节点操作不可用：" + item.Label + "（无可用请求）");
                return null;
            }

            if (request.Action != item.Action)
            {
                // 菜单动作与强类型请求不一致时显式拒绝，既避免错误执行成另一动作，也避免强转异常击穿右键菜单输入事件。
                return RejectMismatchedNodeEditRequest(item, request, "动作与请求类型不一致");
            }

            if (item.Action == NodeEditAction.Rename)
            {
                var renameRequest = request as RenameNodeEditRequest;
                if (renameRequest == null)
                {
                    return RejectMismatchedNodeEditRequest(item, request, "重命名需要 RenameNodeEditRequest");
                }

                string newName;
                try
                {
                    newName = _dialogs.PromptNodeRename(node.Name);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    ReportFailure("重命名输入失败", ex);
                    return null;
                }

                if (newName == null)
                {
                    StatusMessage = "已取消重命名";
                    AppendLog("已取消重命名节点：" + node.Name);
                    return null;
                }

                request = renameRequest.WithNewName(newName);
            }
            else if (item.Action == NodeEditAction.Delete)
            {
                var deleteRequest = request as DeleteNodeEditRequest;
                if (deleteRequest == null)
                {
                    return RejectMismatchedNodeEditRequest(item, request, "删除需要 DeleteNodeEditRequest");
                }

                NodeDeletePreview preview;
                try
                {
                    preview = _nodeEditService.PreviewDelete(_session.Document, _selectedFlow.Flow, node.NodeId);
                }
                catch (NodeEditException ex)
                {
                    ReportNodeEditFailure(ex);
                    RefreshDirtyState();
                    return null;
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    ReportFailure("删除预览失败", ex);
                    return null;
                }

                if (preview.HasImpact)
                {
                    bool confirmed;
                    try
                    {
                        confirmed = _dialogs.ConfirmNodeDeleteImpact(BuildDeleteImpactPrompt(preview));
                    }
                    catch (Exception ex) when (IsRecoverable(ex))
                    {
                        ReportFailure("删除确认提示失败", ex);
                        return null;
                    }

                    if (!confirmed)
                    {
                        StatusMessage = "已取消删除节点：" + node.Name;
                        AppendLog("已取消删除节点：" + node.Name + "（存在 " + preview.AffectedReferences.Count + " 处引用影响未确认）");
                        return null;
                    }

                    request = deleteRequest.WithImpactAcknowledged();
                }
            }

            return ExecuteNodeEdit(node, request);
        }

        private NodeEditResult RejectMismatchedNodeEditRequest(NodeEditMenuItem item, NodeEditRequest request, string detail)
        {
            string message = "节点操作请求类型与菜单动作不一致：" + detail + "（动作 " + item.Action + "，请求类型 "
                + (request != null ? request.GetType().Name : "null") + "）";
            StatusMessage = "节点操作失败：" + message;
            AppendLog("节点操作被拒绝 [" + NodeEditErrorCodes.UnsupportedRequest + "]：" + item.Label + "：" + message);
            return null;
        }

        /// <summary>
        /// 非交互执行强类型节点编辑请求并统一刷新画布、选中、参数浮窗与脏状态：服务保证失败零修改；
        /// 成功返回强类型结果，失败/被拒绝返回 null（不抛出业务异常，错误以对话框与日志显式反馈）。
        /// </summary>
        public NodeEditResult ExecuteNodeEdit(FlowNodeViewModel node, NodeEditRequest request)
        {
            if (request == null)
            {
                return null;
            }

            if (!IsEditableNode(node))
            {
                StatusMessage = "当前工程不可编辑，未执行节点操作";
                AppendLog("节点操作被拒绝：当前工程不可编辑或节点不在当前流程");
                return null;
            }

            var deleteRequest = request as DeleteNodeEditRequest;
            if (deleteRequest != null && HasActiveEditor && _parameterPopupNode != null
                && string.Equals(_parameterPopupNode.NodeId, node.NodeId, StringComparison.Ordinal))
            {
                // 删除被编辑器正在编辑的节点前先走脏草稿确认与试算排空：用户选择继续编辑则中止删除。
                if (!TryCloseActiveEditorSync("删除节点"))
                {
                    return null;
                }
            }

            try
            {
                NodeEditResult result = _nodeEditService.Execute(_session.Document, _selectedFlow.Flow, request);
                ApplyNodeEditResult(node, result);
                return result;
            }
            catch (NodeEditException ex)
            {
                ReportNodeEditFailure(ex);
                RefreshDirtyState();
                return null;
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("节点操作失败", ex);
                return null;
            }
        }

        /// <summary>
        /// 把真实工作台工具卡拖入结果同步到视图模型：仅在当前流程已成功创建节点（Created）时追加节点视图模型，
        /// 并统一刷新画布顺序、选中、参数浮窗、节点计数、脏状态与命令状态；未创建时返回 false 且不改变界面。
        /// Created 结果表示创建服务已真实修改工程文档：即使流程不匹配或界面同步被跳过/中途异常，也会在 finally 刷新脏状态，
        /// 绝不把已变更的文档误报为“未改”。
        /// </summary>
        public bool ApplyDroppedNode(ToolDropResult result)
        {
            if (result == null || !result.IsCreated || result.Node == null || result.Flow == null)
            {
                return false;
            }

            bool targetsCurrentSessionDocument = BelongsToCurrentDocument(result.Flow);
            try
            {
                if (_session == null || _selectedFlow == null || !ReferenceEquals(_selectedFlow.Flow, result.Flow))
                {
                    return false;
                }

                if (_selectedFlow.Flow.Nodes == null || !_selectedFlow.Flow.Nodes.Contains(result.Node))
                {
                    return false;
                }

                if (_selectedFlow.Nodes.Any(item => ReferenceEquals(item.Node, result.Node)))
                {
                    return false;
                }

                VisionToolDescriptor descriptor = result.Descriptor;
                if (descriptor == null)
                {
                    _descriptors.TryGetValue(result.Node.ToolTypeId ?? string.Empty, out descriptor);
                }

                StudioFlowTabViewModel tab = _selectedFlow;
                var nodeViewModel = new FlowNodeViewModel(result.Node, descriptor, tab.Nodes.Count);
                double x = result.NodeX;
                double y = result.NodeY;
                NodeLayoutEntry entry;
                if (!string.IsNullOrEmpty(result.NodeId) && TryReadNodeLayout(_session.Document, tab.Flow.Name, result.NodeId, out entry))
                {
                    x = entry.X;
                    y = entry.Y;
                }

                if (!IsFinite(x) || !IsFinite(y))
                {
                    x = StudioCanvasMetrics.DefaultNodeX;
                    y = StudioCanvasMetrics.DefaultNodeY + nodeViewModel.Ordinal * StudioCanvasMetrics.DefaultNodeStepY;
                }

                nodeViewModel.X = Math.Max(0.0, x);
                nodeViewModel.Y = Math.Max(0.0, y);

                tab.Nodes.Add(nodeViewModel);
                NotifyFlowNodeSetChanged(tab);
                SelectNode(nodeViewModel);
                RefreshDirtyState();
                RefreshCommandStates();
                StatusMessage = "已创建节点：" + nodeViewModel.Name + "（" + nodeViewModel.NodeIdDisplay + "）";
                AppendLog("拖入创建节点：" + nodeViewModel.Name + "（" + nodeViewModel.NodeIdDisplay + "，工具 " + result.ToolTypeId
                    + "）→ 流程「" + tab.Name + "」，位置 X=" + nodeViewModel.X.ToString("0.#", CultureInfo.InvariantCulture)
                    + "，Y=" + nodeViewModel.Y.ToString("0.#", CultureInfo.InvariantCulture));
                return true;
            }
            finally
            {
                if (targetsCurrentSessionDocument)
                {
                    // Created 已写入当前会话文档：无论画布同步成功、跳过还是中途异常，都按内核会话基线刷新脏状态。
                    RefreshDirtyState();
                }
            }
        }

        private bool BelongsToCurrentDocument(ProjectFlow<JObject> flow)
        {
            if (flow == null || _session == null || _session.Document == null || _session.Document.Flows == null)
            {
                return false;
            }

            for (int i = 0; i < _session.Document.Flows.Count; i++)
            {
                if (ReferenceEquals(_session.Document.Flows[i], flow))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 工具卡拖入已创建节点（文档已被修改）但未能同步到当前画布界面（流程不匹配、已同步或同步异常）：
        /// 显式记录失败、提示用户并刷新脏状态，绝不把已修改的文档误报为未修改。
        /// </summary>
        public void ReportDropSyncFailure(ToolDropResult result, Exception ex)
        {
            string nodeName = result != null && !string.IsNullOrWhiteSpace(result.NodeName) ? result.NodeName : "(未知节点)";
            string nodeId = result != null ? result.NodeId : string.Empty;
            string reason = ex != null ? ex.Message : "节点不属于当前选中流程或画布已包含该节点";
            StatusMessage = "节点已创建但界面同步失败：" + nodeName + "（" + reason + "）";
            AppendLog("拖入创建已修改工程文档，但界面同步失败 [" + ToolDropErrorCodes.UiSyncFailed + "]：节点 "
                + nodeName + "（" + nodeId + "），" + reason + "；文档已变更，请以工程脏状态与保存结果为准");
            RefreshDirtyState();
            _dialogs.ShowError(
                "节点已创建，但界面同步失败",
                "节点「" + nodeName + "」（" + nodeId + "）已写入工程文档，但未能同步到当前画布：" + reason
                    + "。文档已修改，请以工程脏状态与保存结果为准。");
        }

        /// <summary>工具卡拖入被校验拒绝（只读保护、未打开工程、非 v3 等）：只写状态栏与日志，绝不修改文档或脏状态。</summary>
        public void ReportDropRejected(ToolDropResult result)
        {
            if (result == null)
            {
                return;
            }

            string message = string.IsNullOrWhiteSpace(result.ErrorMessage) ? "工具卡拖入被拒绝。" : result.ErrorMessage;
            StatusMessage = "未能创建节点：" + message;
            AppendLog("拖入创建被拒绝 [" + result.ErrorCode + "]：" + message);
        }

        /// <summary>工具卡拖拽被取消（Esc、画布外释放、丢失捕获等）：只写状态栏与日志，文档零修改；未超过阈值的点击不记录。</summary>
        public void ReportDropCancelled(ToolDragCancelReason reason, string toolTypeId)
        {
            if (reason == ToolDragCancelReason.BelowThreshold)
            {
                return;
            }

            string reasonText;
            switch (reason)
            {
                case ToolDragCancelReason.Escape:
                    reasonText = "Esc";
                    break;
                case ToolDragCancelReason.OutsideCanvas:
                    reasonText = "画布外释放";
                    break;
                case ToolDragCancelReason.LostMouseCapture:
                    reasonText = "丢失鼠标捕获";
                    break;
                case ToolDragCancelReason.Aborted:
                    reasonText = "拖拽中止";
                    break;
                default:
                    reasonText = reason.ToString();
                    break;
            }

            StatusMessage = "已取消创建节点（" + reasonText + "）";
            AppendLog("已取消工具卡拖入（" + reasonText + "，工具 " + (toolTypeId ?? string.Empty) + "），未修改工程");
        }

        /// <summary>手动连线手势被界面取消（Esc、未落在目标节点等）：只写状态栏与日志，文档零修改。</summary>
        public void ReportLinkCancelled(string reason)
        {
            string text = string.IsNullOrWhiteSpace(reason) ? "已取消手动连线" : reason;
            StatusMessage = text;
            AppendLog(text);
        }

        /// <summary>
        /// 手动连线只读预检（供拖拽悬停/预览提示调用）：不修改文档、不弹窗；
        /// 当前工程不可编辑（未打开或只读保护）或节点不属于当前流程时返回 null（界面按不可编辑/不可预检提示）；
        /// 预检服务抛出异常或未返回结果时不再静默返回 null 伪装成只读保护，而是显式记录状态栏/日志并返回
        /// <see cref="StudioLinkErrorCodes.PrecheckFailed"/> 拒绝结果，让画布显示“预检失败：…”。高频拖拽移动按失败内容节流记录。
        /// </summary>
        public StudioLinkPrecheckResult PreviewLinkNodes(FlowNodeViewModel fromNode, FlowNodeViewModel toNode)
        {
            if (!IsEditableNode(fromNode) || toNode == null || _selectedFlow == null || !_selectedFlow.Nodes.Contains(toNode))
            {
                _lastLinkPreviewFailure = null;
                return null;
            }

            StudioLinkPrecheckResult precheck;
            try
            {
                precheck = _linkEditService.Precheck(_session.Document, _selectedFlow.Flow, fromNode.NodeId, toNode.NodeId);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                string failure = "手动连线预检失败：" + ex.GetType().Name + "：" + ex.Message;
                ReportLinkPreviewFailure(failure);
                return StudioLinkPrecheckResult.Rejected(StudioLinkErrorCodes.PrecheckFailed, failure);
            }

            if (precheck == null)
            {
                string failure = "手动连线预检失败：预检服务未返回结果";
                ReportLinkPreviewFailure(failure);
                return StudioLinkPrecheckResult.Rejected(StudioLinkErrorCodes.PrecheckFailed, failure);
            }

            _lastLinkPreviewFailure = null;
            return precheck;
        }

        private void ReportLinkPreviewFailure(string failure)
        {
            // 拖拽悬停 MouseMove 高频调用预检：相同失败只写一次状态栏/日志避免刷屏；失败内容变化或恢复后再次记录。
            if (string.Equals(_lastLinkPreviewFailure, failure, StringComparison.Ordinal))
            {
                return;
            }

            _lastLinkPreviewFailure = failure;
            StatusMessage = failure;
            AppendLog(failure);
        }

        /// <summary>
        /// 交互式手动连线（源节点 → 目标节点）：只读预检 → 目标已相邻则无操作返回 → 若会改变执行顺序则明确提示变化并允许取消
        /// → 用户确认后原子应用并按新顺序刷新画布/选中/浮窗/脏状态。拒绝、取消或失败均不修改文档；不自动绑定参数、不模拟断线。
        /// </summary>
        public StudioLinkRequestOutcome RequestLinkNodes(FlowNodeViewModel fromNode, FlowNodeViewModel toNode)
        {
            if (_selectedFlow == null || fromNode == null || toNode == null
                || !_selectedFlow.Nodes.Contains(fromNode) || !_selectedFlow.Nodes.Contains(toNode))
            {
                return StudioLinkRequestOutcome.Blocked;
            }

            if (!CanEdit || _session == null)
            {
                StatusMessage = IsReadOnlyProtected ? "当前工程处于只读保护，无法建立连线" : "当前未打开可编辑工程，无法建立连线";
                AppendLog("手动连线被拒绝：" + StatusMessage);
                return StudioLinkRequestOutcome.Blocked;
            }

            StudioLinkPrecheckResult precheck;
            try
            {
                precheck = _linkEditService.Precheck(_session.Document, _selectedFlow.Flow, fromNode.NodeId, toNode.NodeId);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("手动连线预检失败", ex);
                return StudioLinkRequestOutcome.Failed;
            }

            if (precheck == null)
            {
                StatusMessage = "手动连线预检未返回结果";
                AppendLog("手动连线预检失败：服务未返回结果");
                return StudioLinkRequestOutcome.Failed;
            }

            if (!precheck.CanApply)
            {
                string detail = BuildLinkRejectedMessage(precheck);
                StatusMessage = "无法连线：" + precheck.ErrorMessage;
                AppendLog("手动连线被拒绝 [" + precheck.ErrorCode + "]：" + precheck.ErrorMessage);
                _dialogs.ShowError("无法建立连线", detail);
                return StudioLinkRequestOutcome.Rejected;
            }

            StudioLinkPlan plan = precheck.Plan;
            if (plan == null)
            {
                StatusMessage = "手动连线预检未返回计划";
                AppendLog("手动连线预检失败：允许但缺少计划");
                return StudioLinkRequestOutcome.Failed;
            }

            if (plan.IsNoOp)
            {
                StatusMessage = "「" + plan.FromNodeName + "」与「" + plan.ToNodeName + "」已相邻，无需调整执行顺序";
                AppendLog("手动连线无需调整：" + plan.FromNodeName + "（" + plan.FromNodeId + "）→ " + plan.ToNodeName + "（" + plan.ToNodeId + "）已相邻");
                return StudioLinkRequestOutcome.NoOp;
            }

            if (!_dialogs.ConfirmLinkOrderChange(BuildLinkOrderChangePrompt(_selectedFlow.Flow, plan)))
            {
                StatusMessage = "已取消手动连线，执行顺序保持不变";
                AppendLog("已取消手动连线：" + plan.FromNodeName + " → " + plan.ToNodeName + "（用户取消顺序调整，流程保持不变）");
                return StudioLinkRequestOutcome.Cancelled;
            }

            StudioLinkPlan applied;
            try
            {
                applied = _linkEditService.Apply(_session.Document, _selectedFlow.Flow, fromNode.NodeId, toNode.NodeId);
            }
            catch (StudioLinkEditException ex)
            {
                string detail = ex.Message + (string.IsNullOrEmpty(ex.ErrorCode) ? string.Empty : "\n错误码：" + ex.ErrorCode);
                StatusMessage = "应用连线顺序调整失败：" + ex.Message;
                AppendLog("手动连线应用失败 [" + ex.ErrorCode + "]：" + ex.Message);
                _dialogs.ShowError("手动连线失败", detail);
                RefreshDirtyState();
                return StudioLinkRequestOutcome.Failed;
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("应用手动连线失败", ex);
                return StudioLinkRequestOutcome.Failed;
            }

            if (applied == null)
            {
                StatusMessage = "手动连线未返回应用结果";
                AppendLog("手动连线应用失败：服务未返回计划");
                RefreshDirtyState();
                return StudioLinkRequestOutcome.Failed;
            }

            SyncCanvasNodeOrder(_selectedFlow);
            RefreshDirtyState();
            RefreshCommandStates();
            RaiseSelectionProperties();
            string afterText = FormatSiblingNames(_selectedFlow.Flow, applied.SiblingIdsAfter);
            StatusMessage = "已调整执行顺序：" + afterText;
            AppendLog("手动连线调整执行顺序：" + applied.FromNodeName + " → " + applied.ToNodeName + "（新顺序：" + afterText + "）");
            return StudioLinkRequestOutcome.Applied;
        }

        private bool IsEditableNode(FlowNodeViewModel node)
        {
            return CanEdit && node != null && _selectedFlow != null && _selectedFlow.Nodes.Contains(node);
        }

        private FlowNodeViewModel CreateNodeViewModel(StudioProjectSessionData data, StudioFlowTabViewModel tab, ProjectNode node, int ordinal)
        {
            VisionToolDescriptor descriptor;
            _descriptors.TryGetValue(node.ToolTypeId ?? string.Empty, out descriptor);
            var nodeViewModel = new FlowNodeViewModel(node, descriptor, ordinal);
            double x = StudioCanvasMetrics.DefaultNodeX;
            double y = StudioCanvasMetrics.DefaultNodeY + ordinal * StudioCanvasMetrics.DefaultNodeStepY;
            NodeLayoutEntry entry;
            if (!string.IsNullOrEmpty(node.Id) && TryReadNodeLayout(data.Document, tab.Flow.Name, node.Id, out entry))
            {
                x = entry.X;
                y = entry.Y;
            }

            nodeViewModel.X = x;
            nodeViewModel.Y = y;
            return nodeViewModel;
        }

        private static FlowNodeViewModel ResolveNodeViewModel(StudioFlowTabViewModel tab, string nodeId)
        {
            if (tab == null || string.IsNullOrEmpty(nodeId))
            {
                return null;
            }

            for (int i = 0; i < tab.Nodes.Count; i++)
            {
                if (string.Equals(tab.Nodes[i].NodeId, nodeId, StringComparison.Ordinal))
                {
                    return tab.Nodes[i];
                }
            }

            return null;
        }

        private void NotifyFlowNodeSetChanged(StudioFlowTabViewModel tab)
        {
            if (tab != null)
            {
                for (int i = 0; i < tab.Nodes.Count; i++)
                {
                    tab.Nodes[i].SetOrdinal(i);
                }

                tab.NotifyNodeCountChanged();
            }

            OnPropertyChanged(nameof(FlowMetaText));
            OnPropertyChanged(nameof(ShowEmptyFlowHint));
        }

        private void RefreshParameterPopupForNode(FlowNodeViewModel node, bool rebuildContent)
        {
            if (!_isParameterPopupVisible || _parameterPopupNode == null || node == null || !ReferenceEquals(_parameterPopupNode, node))
            {
                return;
            }

            if (rebuildContent)
            {
                RebuildParameterPopupContent(node);
            }

            // 重命名 / 启用状态 / 粘贴参数后原节点基线已变：若编辑器草稿仍干净且无在途试算，静默重开会话对齐新基线。
            RebaseActiveEditorIfClean(node);
            RaiseParameterPopupProperties();
        }

        private void ApplyNodeEditResult(FlowNodeViewModel node, NodeEditResult result)
        {
            StudioFlowTabViewModel tab = _selectedFlow;
            if (result == null || tab == null)
            {
                return;
            }

            switch (result.Action)
            {
                case NodeEditAction.Copy:
                {
                    var copy = (NodeCopyEditResult)result;
                    if (copy.Node != null && tab.Flow.Nodes != null && tab.Flow.Nodes.Contains(copy.Node)
                        && !tab.Nodes.Any(item => ReferenceEquals(item.Node, copy.Node)))
                    {
                        FlowNodeViewModel added = CreateNodeViewModel(_session, tab, copy.Node, tab.Nodes.Count);
                        tab.Nodes.Add(added);
                        NotifyFlowNodeSetChanged(tab);
                        SelectNode(added);
                    }

                    StatusMessage = "已复制节点：" + copy.NodeName + " → " + copy.NewNodeName + "（" + copy.NewNodeId + "）";
                    AppendLog("已复制节点：" + copy.NodeName + "（" + copy.NodeId + "）→ " + copy.NewNodeName + "（" + copy.NewNodeId + "）");
                    break;
                }

                case NodeEditAction.Rename:
                {
                    var rename = (NodeRenameEditResult)result;
                    FlowNodeViewModel target = ResolveNodeViewModel(tab, rename.NodeId) ?? node;
                    target.RefreshFromNode();
                    RefreshParameterPopupForNode(target, false);
                    StatusMessage = rename.Changed ? "已重命名节点：" + rename.OldName + " → " + rename.NewName : "节点显示名未变化：" + rename.NewName;
                    AppendLog(rename.Changed
                        ? "已重命名节点：" + rename.OldName + " → " + rename.NewName + "（ID 保持 " + rename.NodeId + "）"
                        : "重命名未产生变化：" + rename.NewName);
                    break;
                }

                case NodeEditAction.SetEnabled:
                {
                    var enabled = (NodeEnabledEditResult)result;
                    FlowNodeViewModel target = ResolveNodeViewModel(tab, enabled.NodeId) ?? node;
                    target.RefreshFromNode();
                    RefreshParameterPopupForNode(target, false);
                    string actionText = enabled.IsEnabled ? "已启用节点：" : "已禁用节点：";
                    StatusMessage = enabled.Changed ? actionText + enabled.NodeName : "节点启用状态未变化：" + enabled.NodeName + "（" + enabled.StatusText + "）";
                    AppendLog(enabled.Changed ? actionText + enabled.NodeName + "（" + enabled.NodeId + "）" : "节点启用状态未变化：" + enabled.NodeName);
                    break;
                }

                case NodeEditAction.CopyParameters:
                {
                    var copyParameters = (NodeCopyParametersEditResult)result;
                    _parameterClipboard = copyParameters.Clipboard ?? NodeParameterClipboard.Empty;
                    StatusMessage = "已复制参数：" + copyParameters.NodeName;
                    AppendLog("已复制节点参数：" + copyParameters.NodeName + "（" + copyParameters.NodeId + "，工具 " + _parameterClipboard.ToolTypeId + "）");
                    break;
                }

                case NodeEditAction.PasteParameters:
                {
                    var paste = (NodePasteParametersEditResult)result;
                    FlowNodeViewModel target = ResolveNodeViewModel(tab, paste.NodeId) ?? node;
                    target.RefreshFromNode();
                    RefreshParameterPopupForNode(target, true);
                    StatusMessage = paste.Changed ? "已粘贴参数：" + paste.SourceNodeName + " → " + paste.NodeName : "参数与来源一致，未产生变化：" + paste.NodeName;
                    AppendLog(paste.Changed
                        ? "已粘贴节点参数：" + paste.SourceNodeName + " → " + paste.NodeName + "（工具 " + paste.ToolTypeId + "）"
                        : "粘贴参数未产生变化：" + paste.NodeName);
                    break;
                }

                case NodeEditAction.Delete:
                {
                    var delete = (NodeDeleteEditResult)result;
                    FlowNodeViewModel target = ResolveNodeViewModel(tab, delete.NodeId) ?? node;
                    bool wasSelected = ReferenceEquals(_selectedNode, target);
                    bool popupTargetsDeleted = _isParameterPopupVisible && _parameterPopupNode != null && ReferenceEquals(_parameterPopupNode, target);
                    if (popupTargetsDeleted)
                    {
                        CloseParameterPopupInternal();
                    }

                    if (tab.Nodes.Remove(target))
                    {
                        NotifyFlowNodeSetChanged(tab);
                    }

                    if (wasSelected || _selectedNode == null)
                    {
                        SelectNodeInternal(null);
                    }

                    StatusMessage = "已删除节点：" + delete.NodeName + "（移除 " + delete.RemovedNodeIds.Count + " 个节点，清理布局 " + delete.RemovedLayoutNodes.Count + " 项）";
                    AppendLog("已删除节点：" + delete.NodeName + "（" + delete.NodeId + "），移除 " + delete.RemovedNodeIds.Count
                        + " 个节点 ID，清理布局 " + delete.RemovedLayoutNodes.Count + " 项"
                        + (delete.AffectedReferences.Count > 0 ? "；仍有 " + delete.AffectedReferences.Count + " 处引用保持原样（悬空引用将显式失败）" : string.Empty));
                    break;
                }
            }

            RefreshDirtyState();
            RefreshCommandStates();
            OnPropertyChanged(nameof(FlowMetaText));
            OnPropertyChanged(nameof(ShowEmptyFlowHint));
            RaiseSelectionProperties();
            if (_selectedNode != null)
            {
                RebuildSelectedNodePanels(_selectedNode);
            }
        }

        private void ReportNodeEditFailure(NodeEditException ex)
        {
            string detail = ex.Message + (string.IsNullOrEmpty(ex.ErrorCode) ? string.Empty : "\n错误码：" + ex.ErrorCode);
            StatusMessage = "节点操作失败：" + ex.Message;
            AppendLog("节点操作失败 [" + ex.ErrorCode + "]：" + ex.Message);
            _dialogs.ShowError("节点操作失败", detail);
        }

        private void SyncCanvasNodeOrder(StudioFlowTabViewModel tab)
        {
            if (tab == null || _session == null)
            {
                return;
            }

            List<ProjectNode> flowNodes = tab.Flow.Nodes ?? new List<ProjectNode>();
            var desired = new List<FlowNodeViewModel>();
            for (int i = 0; i < flowNodes.Count; i++)
            {
                for (int j = 0; j < tab.Nodes.Count; j++)
                {
                    if (ReferenceEquals(tab.Nodes[j].Node, flowNodes[i]))
                    {
                        desired.Add(tab.Nodes[j]);
                        break;
                    }
                }
            }

            // 仅原位移动既有视图模型实例（不替换集合、不重建对象），确保画布绑定与 FlowEdgeLayer 订阅保持有效。
            for (int i = 0; i < desired.Count; i++)
            {
                int currentIndex = tab.Nodes.IndexOf(desired[i]);
                if (currentIndex >= 0 && currentIndex != i)
                {
                    tab.Nodes.Move(currentIndex, i);
                }
            }

            NotifyFlowNodeSetChanged(tab);
        }

        private static string FormatSiblingNames(ProjectFlow<JObject> flow, IReadOnlyList<string> siblingIds)
        {
            if (siblingIds == null || siblingIds.Count == 0)
            {
                return "（无）";
            }

            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            if (flow != null && flow.Nodes != null)
            {
                foreach (ProjectNode item in FlowNodeIdentity.WalkNodes(flow.Nodes))
                {
                    if (item != null && !string.IsNullOrEmpty(item.Id))
                    {
                        names[item.Id] = string.IsNullOrEmpty(item.Name) ? item.Id : item.Name;
                    }
                }
            }

            var parts = new List<string>(siblingIds.Count);
            for (int i = 0; i < siblingIds.Count; i++)
            {
                string id = siblingIds[i] ?? string.Empty;
                string name;
                parts.Add(names.TryGetValue(id, out name) ? name : id);
            }

            return string.Join(" → ", parts);
        }

        private static string BuildLinkOrderChangePrompt(ProjectFlow<JObject> flow, StudioLinkPlan plan)
        {
            var builder = new StringBuilder();
            builder.Append("手动连线「").Append(plan.FromNodeName).Append(" → ").Append(plan.ToNodeName).Append("」会改变流程的执行顺序。");
            builder.AppendLine();
            builder.Append("当前顺序：").Append(FormatSiblingNames(flow, plan.SiblingIdsBefore));
            builder.AppendLine();
            builder.Append("调整后顺序：").Append(FormatSiblingNames(flow, plan.SiblingIdsAfter));
            builder.AppendLine();
            builder.Append("说明：目标节点「").Append(plan.ToNodeName).Append("」将移动到源节点「").Append(plan.FromNodeName)
                .Append("」正后方，两节点之间原有相邻节点的执行次序随之改变；仅调整执行顺序，不修改任何节点参数，也不会自动绑定数据链接。");
            builder.AppendLine();
            builder.Append("是否应用此次顺序调整？（选择“取消”保持原顺序不变）");
            return builder.ToString();
        }

        private static string BuildLinkRejectedMessage(StudioLinkPrecheckResult precheck)
        {
            var builder = new StringBuilder();
            builder.Append(string.IsNullOrWhiteSpace(precheck.ErrorMessage) ? "该连线不被允许。" : precheck.ErrorMessage);
            for (int i = 0; i < precheck.Conflicts.Count; i++)
            {
                StudioLinkDependencyConflict conflict = precheck.Conflicts[i];
                builder.AppendLine();
                builder.Append("· 消费节点「").Append(conflict.ConsumerNodeName).Append("」（").Append(conflict.ConsumerNodeId)
                    .Append("）在 ").Append(conflict.ParameterPath).Append(" 中引用生产者「").Append(conflict.ProducerNodeName)
                    .Append("」（").Append(conflict.ProducerNodeId).Append("），调整后会先于生产者执行。");
            }

            return builder.ToString();
        }

        private static string BuildDeleteImpactPrompt(NodeDeletePreview preview)
        {
            var builder = new StringBuilder();
            builder.Append("删除节点「").Append(preview.NodeName).Append("」（").Append(preview.NodeId).Append("）将移除 ")
                .Append(preview.RemovedNodeIds.Count).Append(" 个节点（含嵌套子树）并清理 ")
                .Append(preview.RemovedLayoutNodeIds.Count).Append(" 个布局条目。");
            builder.AppendLine();
            builder.Append("以下 ").Append(preview.AffectedReferences.Count)
                .Append(" 处引用仍指向被删节点，删除后保持原样（悬空引用会在绑定/运行时显式失败，不会静默改写）：");
            int maxLines = Math.Min(preview.AffectedReferences.Count, 8);
            for (int i = 0; i < maxLines; i++)
            {
                NodeReferenceOccurrence item = preview.AffectedReferences[i];
                builder.AppendLine();
                builder.Append("· 「").Append(item.SourceNodeName).Append("」（").Append(item.SourceNodeId).Append("）")
                    .Append(item.ParameterPath).Append("：").Append(item.RawReference);
            }

            if (preview.AffectedReferences.Count > maxLines)
            {
                builder.AppendLine();
                builder.Append("…另有 ").Append(preview.AffectedReferences.Count - maxLines).Append(" 处引用未逐条列出。");
            }

            builder.AppendLine();
            builder.Append("确认删除？");
            return builder.ToString();
        }

        #endregion

        #region 流程页签管理（重命名 / 删除）

        private bool CanManageFlow(StudioFlowTabViewModel tab)
        {
            StudioFlowTabViewModel target = tab ?? _selectedFlow;
            return CanEdit && !IsProjectBusy && !IsRunning && target != null && Flows.Contains(target);
        }

        private bool CanRenameFlow(StudioFlowTabViewModel tab)
        {
            return CanManageFlow(tab);
        }

        private bool CanDeleteFlow(StudioFlowTabViewModel tab)
        {
            return CanManageFlow(tab) && Flows.Count > 1;
        }

        /// <summary>
        /// 交互式重命名指定流程页签（为 null 时作用于当前选中流程）：询问新名称 → 流程管理服务校验并迁移 studio.layout 流程键；
        /// 取消/拒绝/失败均保持文档与界面零变化。
        /// </summary>
        public void RenameFlow(StudioFlowTabViewModel tab)
        {
            StudioFlowTabViewModel target = tab ?? _selectedFlow;
            if (!CanManageFlow(target))
            {
                StatusMessage = IsRunning || IsProjectBusy
                    ? "当前正在运行或执行工程操作，暂不能重命名流程"
                    : "当前工程不可编辑或流程已失效，未重命名流程";
                return;
            }

            string newName;
            try
            {
                newName = _dialogs.PromptFlowRename(target.Name);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("重命名流程输入失败", ex);
                return;
            }

            if (newName == null)
            {
                StatusMessage = "已取消重命名流程";
                AppendLog("已取消重命名流程：" + target.Name);
                return;
            }

            if (ReferenceEquals(target, _selectedFlow) && HasActiveEditor && !TryCloseActiveEditorSync("重命名流程"))
            {
                return;
            }

            StudioFlowEditResult result = _flowManagement.RenameFlow(_session, target.Flow, newName);
            if (!result.IsSuccess)
            {
                ReportFlowEditFailure("重命名流程", result);
                return;
            }

            if (result.IsNoOp)
            {
                StatusMessage = result.Message;
                AppendLog("重命名流程未产生变化：" + result.OldFlowName);
                return;
            }

            target.NotifyFlowRenamed();
            OnPropertyChanged(nameof(Flows));
            OnPropertyChanged(nameof(SelectedFlowName));
            OnPropertyChanged(nameof(BreadcrumbFlowName));
            RefreshDirtyState();
            RefreshCommandStates();
            StatusMessage = result.Message;
            AppendLog("已重命名流程：" + result.OldFlowName + " → " + result.NewFlowName + "（已同步迁移 studio.layout 流程键）");
        }

        /// <summary>
        /// 交互式删除指定流程页签（为 null 时作用于当前选中流程）：唯一流程保护（至少保留一个流程）→ 删除前确认框
        /// （展示流程名与节点数，取消零修改）→ 流程管理服务移除流程并清理 studio.layout 流程键；失败完整回滚。
        /// </summary>
        public void DeleteFlow(StudioFlowTabViewModel tab)
        {
            StudioFlowTabViewModel target = tab ?? _selectedFlow;
            if (!CanEdit || IsProjectBusy || IsRunning || _session == null || target == null || !Flows.Contains(target))
            {
                StatusMessage = IsRunning || IsProjectBusy
                    ? "当前正在运行或执行工程操作，暂不能删除流程"
                    : "当前工程不可编辑或流程已失效，未删除流程";
                return;
            }

            if (Flows.Count <= 1)
            {
                // 走流程管理服务取得统一稳定错误码与文案（服务保证零修改）。
                ReportFlowEditFailure("删除流程", _flowManagement.DeleteFlow(_session, target.Flow));
                return;
            }

            bool confirmed;
            try
            {
                confirmed = _dialogs.ConfirmFlowDelete(target.Name, CountTopLevelNodes(target.Flow));
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("删除流程确认失败", ex);
                return;
            }

            if (!confirmed)
            {
                StatusMessage = "已取消删除流程：" + target.Name;
                AppendLog("已取消删除流程：" + target.Name + "（用户未确认，流程保持不变）");
                return;
            }

            if (ReferenceEquals(target, _selectedFlow) && HasActiveEditor && !TryCloseActiveEditorSync("删除流程"))
            {
                return;
            }

            StudioFlowEditResult result = _flowManagement.DeleteFlow(_session, target.Flow);
            if (!result.IsSuccess)
            {
                ReportFlowEditFailure("删除流程", result);
                return;
            }

            bool wasSelected = ReferenceEquals(_selectedFlow, target);
            if (wasSelected)
            {
                ResetRuntimeForContextChange();
            }

            Flows.Remove(target);
            for (int i = 0; i < Flows.Count; i++)
            {
                Flows[i].SetIndex(i);
            }

            OnPropertyChanged(nameof(Flows));
            OnPropertyChanged(nameof(HasFlows));
            OnPropertyChanged(nameof(FlowMetaText));
            OnPropertyChanged(nameof(ShowEmptyFlowHint));
            if (wasSelected && Flows.Count > 0)
            {
                int suggested = Math.Max(0, Math.Min(result.SuggestedSelectedIndex, Flows.Count - 1));
                SelectFlowInternal(Flows[suggested]);
            }
            else
            {
                OnPropertyChanged(nameof(SelectedFlow));
                OnPropertyChanged(nameof(SelectedFlowName));
            }

            RefreshDirtyState();
            RefreshCommandStates();
            StatusMessage = result.Message;
            AppendLog("已删除流程：" + result.OldFlowName + "（清理 studio.layout 流程键）");
        }

        private static int CountTopLevelNodes(ProjectFlow<JObject> flow)
        {
            return flow != null && flow.Nodes != null ? flow.Nodes.Count : 0;
        }

        private void ReportFlowEditFailure(string actionName, StudioFlowEditResult result)
        {
            string message = result != null && !string.IsNullOrWhiteSpace(result.Message) ? result.Message : actionName + "被拒绝。";
            string code = result != null ? result.ErrorCode : string.Empty;
            StatusMessage = actionName + "失败：" + message;
            AppendLog(actionName + "被拒绝 [" + code + "]：" + message);
            _dialogs.ShowError(actionName + "失败", message + (string.IsNullOrEmpty(code) ? string.Empty : "\n错误码：" + code));
        }

        #endregion

        #region 离线调试运行与首错定位

        /// <summary>发起当前流程异步运行（命令入口，不阻塞调用线程；结果在迟到/过期时自动释放丢弃）。</summary>
        public void RunFlow()
        {
            _ = RunFlowAsync();
        }

        /// <summary>
        /// 异步运行当前流程并返回不可变历史摘要（被拒绝或结果过期时返回 null）。
        /// 迟到/过期结果（会话或流程已切换、代际号不匹配、窗口已关闭）立即 <see cref="IDisposable.Dispose"/> 丢弃，绝不污染新现场。
        /// </summary>
        public async Task<StudioRunHistoryEntry> RunFlowAsync()
        {
            if (!CanRunFlow)
            {
                if (_session == null || _selectedFlow == null)
                {
                    StatusMessage = "当前未打开可运行工程，无法运行流程";
                }
                else if (_session.IsReadOnlyProtected)
                {
                    StatusMessage = "当前工程处于只读保护，无法运行流程";
                }
                else if (IsProjectBusy)
                {
                    StatusMessage = "当前正在执行工程操作，请稍候再运行";
                }
                else if (_isClosing)
                {
                    StatusMessage = "窗口正在关闭，已忽略运行请求";
                    AppendLog("已取消运行流程：窗口正在关闭");
                }
                else
                {
                    StatusMessage = "流程正在运行中，请等待或先停止";
                }

                return null;
            }

            // 启动主流程运行前统一执行「脏草稿确认 + 试算有界排空」：继续编辑或排空失败则中止本次运行。
            if (!await TryCloseActiveEditorAsync("运行流程").ConfigureAwait(true))
            {
                return null;
            }

            // 等待编辑器关闭期间可能让出 UI 线程并置位关闭冻结或启动其它运行：恢复后必须复查状态，绝不启动新主流程运行。
            if (_isDisposed || _isClosing || IsRunning || IsProjectBusy || !CanRunFlow)
            {
                return null;
            }

            StudioProjectSessionData expectedSession = _session;
            StudioFlowTabViewModel expectedFlow = _selectedFlow;
            long expectedGeneration = _debugSession.CurrentGenerationId + 1;
            IsRunning = true;
            RaiseRunningStateProperties();
            StatusMessage = "正在运行流程：「" + expectedFlow.Name + "」…";
            AppendLog("开始运行流程：" + expectedFlow.Name);
            StudioRunHistoryEntry entry = null;
            try
            {
                StudioDebugRunOptions options = BuildDebugRunOptions(expectedSession);
                StudioDebugRunResult result = await _debugSession.RunOnceAsync(expectedFlow.Flow, options, CancellationToken.None);
                if (result == null)
                {
                    return null;
                }

                // 非空结果的整个消费过程（过期判断、状态投影、媒体适配与异常路径）统一放入 using，
                // 确保无论正常、过期还是适配器抛异常，原始结果与其持有的帧副本均确定性释放。
                using (result)
                {
                    if (_isDisposed
                        || !ReferenceEquals(_session, expectedSession)
                        || !ReferenceEquals(_selectedFlow, expectedFlow)
                        || result.GenerationId != expectedGeneration)
                    {
                        AppendLog("已丢弃过期运行结果（代际 " + result.GenerationId + "），不污染当前现场");
                        return null;
                    }

                    entry = result.HistoryEntry;
                    ApplyRunResult(result, expectedFlow);
                }
            }
            catch (InvalidOperationException ex) when (string.Equals(ex.Message, StudioDebugErrorCodes.AlreadyRunning, StringComparison.Ordinal))
            {
                StatusMessage = "已有流程在运行，请等待完成或先停止";
                AppendLog("运行请求被拒绝 [" + StudioDebugErrorCodes.AlreadyRunning + "]：当前会话已有流程在执行");
            }
            catch (ObjectDisposedException ex)
            {
                StatusMessage = "调试运行会话已关闭，无法运行流程";
                AppendLog("运行请求被拒绝：调试会话已释放（" + ex.ObjectName + "）");
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure("运行流程失败", ex);
            }
            finally
            {
                IsRunning = false;
                RaiseRunningStateProperties();
            }

            return entry;
        }

        /// <summary>请求停止当前在途运行（节点将在取消返回后标记为已取消，下游保持已跳过）。</summary>
        public void StopFlow()
        {
            if (!IsRunning && (_debugSession == null || !_debugSession.IsRunning))
            {
                return;
            }

            try
            {
                _debugSession.RequestCancelCurrent();
                StatusMessage = "正在停止当前流程运行…";
                AppendLog("已请求停止当前流程运行");
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                AppendLog("请求停止流程运行失败：" + ex.Message);
            }

            RefreshCommandStates();
        }

        /// <summary>跳转并选中当前首错对应的顶层画布节点。</summary>
        public void JumpToFirstIssue()
        {
            JumpToIssue(_firstIssue);
        }

        /// <summary>跳转历史记录中的首错节点（如历史属于其他流程，先切换到该流程再选中对应顶层节点）。</summary>
        public void JumpToHistoryIssue(StudioRunHistoryEntry entry)
        {
            if (entry == null || entry.FirstIssue == null)
            {
                return;
            }

            StudioFirstIssueInfo issue = entry.FirstIssue;
            if (FindTopLevelNodeByKey(_selectedFlow, issue.TopLevelNodeId) == null && !string.IsNullOrEmpty(entry.FlowName))
            {
                StudioFlowTabViewModel targetTab = null;
                for (int i = 0; i < Flows.Count; i++)
                {
                    if (Flows[i] != null && string.Equals(Flows[i].Name, entry.FlowName, StringComparison.Ordinal))
                    {
                        targetTab = Flows[i];
                        break;
                    }
                }

                if (targetTab != null && !ReferenceEquals(targetTab, _selectedFlow))
                {
                    SelectFlowTab(targetTab);
                }
            }

            JumpToIssue(issue);
        }

        private StudioDebugRunOptions BuildDebugRunOptions(StudioProjectSessionData session)
        {
            if (_debugRunOptionsFactory != null)
            {
                return _debugRunOptionsFactory(session) ?? StudioDebugRunOptions.Default;
            }

            string baseDirectory = session != null ? session.ResourceRoot : null;
            return new StudioDebugRunOptions(baseDirectory, NodeFailurePolicy.StopOnFailure);
        }

        private void ApplyRunResult(StudioDebugRunResult result, StudioFlowTabViewModel flowTab)
        {
            StudioRunHistoryEntry entry = result.HistoryEntry;
            // 原始结果的生命周期由调用方 RunFlowAsync 的 using(result) 统一管理，此处只负责把原始帧转换为独立媒体快照。
            StudioRunMediaSnapshot media = StudioRunMediaAdapter.Convert(result.RawOutputs);
            try
            {
                if (_imageSelection.IsDisposed)
                {
                    media.Dispose();
                    return;
                }

                _imageSelection.ApplySnapshot(media);
            }
            catch
            {
                media.Dispose();
                throw;
            }

            SyncImageSourcesFromController();
            _runHistoryStore.Add(entry);
            RebuildRunHistory();

            _lastNodeSnapshots = result.NodeSnapshots;
            _firstIssue = result.FirstIssue;
            _lastRunOverallState = result.OverallState;
            _hasRunResult = true;
            _runElapsedText = FormatElapsedMs(result.TotalElapsedMs);
            _lastRunBusGuardCount = result.RemainingBusGuardCount;
            _lastRawRunOutputs = result.RawOutputs;
            _lastRawRunOutputsFlowName = result.FlowName ?? string.Empty;
            _firstIssueBannerText = BuildFirstIssueBannerText(result.FirstIssue, result.OverallState);

            ApplyNodeSnapshots(flowTab, result.NodeSnapshots, result.FirstIssue);

            OnPropertyChanged(nameof(HasRunResult));
            OnPropertyChanged(nameof(HasFirstIssue));
            OnPropertyChanged(nameof(FirstIssue));
            OnPropertyChanged(nameof(LastRunOverallState));
            OnPropertyChanged(nameof(LastNodeSnapshots));
            OnPropertyChanged(nameof(LastRunBusGuardCount));
            OnPropertyChanged(nameof(RunElapsedText));
            OnPropertyChanged(nameof(FirstIssueBannerText));
            OnPropertyChanged(nameof(ResultSummaryBadgeText));
            if (_selectedNode != null)
            {
                RebuildSelectedNodePanels(_selectedNode);
            }

            if (_isParameterPopupVisible && _parameterPopupNode != null)
            {
                RebuildParameterPopupContent(_parameterPopupNode);
                RaiseParameterPopupProperties();
            }

            RefreshCommandStates();
            StatusMessage = BuildRunStatusMessage(result);
            AppendLog("运行流程完成：「" + result.FlowName + "」 状态=" + StudioRunStateFormat.ToText(result.OverallState)
                + "，耗时 " + _runElapsedText + "，执行 " + entry.ExecutedNodeCount.ToString(CultureInfo.InvariantCulture)
                + "/" + entry.TotalNodeCount.ToString(CultureInfo.InvariantCulture) + " 节点；首错=" + entry.FirstIssueSummary
                + "；关键输出=" + entry.KeyMetricsSummary
                + (result.RemainingBusGuardCount > 0 ? "；警告：总线残留守卫 " + result.RemainingBusGuardCount.ToString(CultureInfo.InvariantCulture) : string.Empty));
        }

        private void ApplyNodeSnapshots(
            StudioFlowTabViewModel flowTab,
            IReadOnlyDictionary<string, StudioNodeRunSnapshot> snapshots,
            StudioFirstIssueInfo firstIssue)
        {
            if (flowTab == null)
            {
                return;
            }

            string firstTopLevel = firstIssue != null ? (firstIssue.TopLevelNodeId ?? string.Empty) : string.Empty;
            for (int i = 0; i < flowTab.Nodes.Count; i++)
            {
                FlowNodeViewModel node = flowTab.Nodes[i];
                if (node == null)
                {
                    continue;
                }

                string key = ResolveNodeRuntimeKey(node);
                StudioNodeRunSnapshot snapshot = null;
                if (snapshots != null && !string.IsNullOrEmpty(key))
                {
                    snapshots.TryGetValue(key, out snapshot);
                }

                bool isFirstIssue = firstIssue != null
                    && !string.IsNullOrEmpty(firstTopLevel)
                    && string.Equals(key, firstTopLevel, StringComparison.Ordinal);
                node.ApplyRunSnapshot(snapshot, isFirstIssue);
            }
        }

        private static FlowNodeViewModel FindTopLevelNodeByKey(StudioFlowTabViewModel tab, string key)
        {
            if (tab == null || string.IsNullOrEmpty(key))
            {
                return null;
            }

            for (int i = 0; i < tab.Nodes.Count; i++)
            {
                FlowNodeViewModel node = tab.Nodes[i];
                if (node == null)
                {
                    continue;
                }

                if (string.Equals(ResolveNodeRuntimeKey(node), key, StringComparison.Ordinal)
                    || string.Equals(node.NodeId, key, StringComparison.Ordinal)
                    || string.Equals(node.Name, key, StringComparison.Ordinal))
                {
                    return node;
                }
            }

            return null;
        }

        private bool JumpToIssue(StudioFirstIssueInfo issue)
        {
            if (issue == null)
            {
                return false;
            }

            FlowNodeViewModel target = FindTopLevelNodeByKey(_selectedFlow, issue.TopLevelNodeId)
                ?? FindTopLevelNodeByKey(_selectedFlow, issue.NodeId)
                ?? FindTopLevelNodeByKey(_selectedFlow, issue.NodeName);
            string pathText = string.IsNullOrWhiteSpace(issue.NodePathText) ? (issue.NodeName ?? string.Empty) : issue.NodePathText;
            if (target == null)
            {
                StatusMessage = "未在当前流程找到首错节点：" + pathText;
                AppendLog("首错跳转失败：当前流程缺少顶层节点 " + issue.TopLevelNodeId + "（" + pathText + "）");
                return false;
            }

            SelectNode(target);
            StatusMessage = "已定位首错节点：" + pathText;
            AppendLog("跳转首错节点：" + pathText
                + (string.IsNullOrEmpty(issue.ErrorCode) ? string.Empty : " [" + issue.ErrorCode + "]"));
            return true;
        }

        private static string BuildFirstIssueBannerText(StudioFirstIssueInfo firstIssue, StudioNodeRunState overallState)
        {
            if (firstIssue == null)
            {
                if (overallState == StudioNodeRunState.Ok)
                {
                    return "全部通过";
                }

                if (overallState == StudioNodeRunState.Canceled)
                {
                    return "运行已取消";
                }

                return "运行完成 · " + StudioRunStateFormat.ToText(overallState);
            }

            string path = string.IsNullOrWhiteSpace(firstIssue.NodePathText) ? (firstIssue.NodeName ?? string.Empty) : firstIssue.NodePathText;
            var builder = new StringBuilder();
            builder.Append(StudioRunStateFormat.ToText(firstIssue.State)).Append("：").Append(path);
            if (!string.IsNullOrEmpty(firstIssue.ErrorCode))
            {
                builder.Append(" [").Append(firstIssue.ErrorCode).Append("]");
            }

            if (!string.IsNullOrWhiteSpace(firstIssue.Message))
            {
                builder.Append(" ").Append(firstIssue.Message);
            }

            return builder.ToString();
        }

        private static string BuildRunStatusMessage(StudioDebugRunResult result)
        {
            string elapsed = FormatElapsedMs(result.TotalElapsedMs);
            if (result.FirstIssue == null)
            {
                return result.OverallState == StudioNodeRunState.Ok
                    ? "运行完成：全部通过（耗时 " + elapsed + "）"
                    : "运行已结束：" + StudioRunStateFormat.ToText(result.OverallState) + "（耗时 " + elapsed + "）";
            }

            string path = string.IsNullOrWhiteSpace(result.FirstIssue.NodePathText) ? result.FirstIssue.NodeName : result.FirstIssue.NodePathText;
            return "运行完成：" + StudioRunStateFormat.ToText(result.FirstIssue.State) + " · " + path
                + (string.IsNullOrEmpty(result.FirstIssue.ErrorCode) ? string.Empty : " [" + result.FirstIssue.ErrorCode + "]")
                + "（耗时 " + elapsed + "）";
        }

        private static string FormatElapsedMs(double elapsedMs)
        {
            if (double.IsNaN(elapsedMs) || double.IsInfinity(elapsedMs) || elapsedMs < 0.0)
            {
                return "—";
            }

            return Math.Round(elapsedMs, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture) + " ms";
        }

        private void RaiseRunningStateProperties()
        {
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(HasPendingWork));
            OnPropertyChanged(nameof(CanRunFlow));
            RefreshCommandStates();
        }

        #endregion

        #region 媒体快照、历史与上下文收敛

        private void SyncImageSourcesFromController()
        {
            IReadOnlyList<StudioImageSourceItem> sources = _imageSelection.IsDisposed
                ? (IReadOnlyList<StudioImageSourceItem>)Array.Empty<StudioImageSourceItem>()
                : _imageSelection.ImageSources;
            ImageSources.Clear();
            for (int i = 0; i < sources.Count; i++)
            {
                ImageSources.Add(sources[i]);
            }

            OnPropertyChanged(nameof(HasImageSources));
            _isSyncingImageSelection = true;
            try
            {
                _selectedImageSource = _imageSelection.IsDisposed ? null : _imageSelection.SelectedItem;
                OnPropertyChanged(nameof(SelectedImageSource));
            }
            finally
            {
                _isSyncingImageSelection = false;
            }

            RaiseSelectedImageProperties();
            BumpDisplayFrameVersion();
        }

        private void RaiseSelectedImageProperties()
        {
            OnPropertyChanged(nameof(HasSelectedImageSource));
            OnPropertyChanged(nameof(SelectedImageSourceSummary));
            OnPropertyChanged(nameof(ImageStatusText));
        }

        private void BumpDisplayFrameVersion()
        {
            _displayFrameVersion++;
            OnPropertyChanged(nameof(DisplayFrameVersion));
        }

        private void RebuildRunHistory()
        {
            RunHistory.Clear();
            IReadOnlyList<StudioRunHistoryEntry> entries = _runHistoryStore.Entries;
            for (int i = 0; i < entries.Count; i++)
            {
                RunHistory.Add(entries[i]);
            }

            OnPropertyChanged(nameof(HasRunHistory));
        }

        private static string ResolveProjectHistoryKey(StudioProjectSessionData data)
        {
            if (data == null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(data.NativePath))
            {
                return data.NativePath;
            }

            if (!string.IsNullOrEmpty(data.SourcePath))
            {
                return data.SourcePath;
            }

            return "新建工程";
        }

        /// <summary>
        /// 切工程前异步取消并排空旧运行；返回 false 表示超时或失败，调用方必须中止切换并保留旧会话与资源根。
        /// </summary>
        private async Task<bool> StopDebugRunBeforeProjectSwitchAsync(string actionName)
        {
            if (_debugSession == null)
            {
                return true;
            }

            try
            {
                _debugSession.RequestCancelCurrent();
                bool drained = await _debugSession.StopAndDrainAsync(3000);
                if (!drained)
                {
                    StatusMessage = "在途流程运行未能在 3000 ms 内停止，已取消" + actionName + "，当前工程保持不变";
                    AppendLog("已取消" + actionName + "：在途调试运行排空超时，保留当前会话与资源根");
                    return false;
                }

                return true;
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                StatusMessage = "停止在途流程运行失败，已取消" + actionName + "，当前工程保持不变";
                AppendLog("已取消" + actionName + "：停止调试运行失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 切工程前同步兼容路径：取消并排空旧运行，超时或失败返回 false 以中止切换。
        /// 内部排空有 3000 ms 上限且会话使用 ConfigureAwait(false)，不会死锁但最长阻塞约 3 秒。
        /// </summary>
        private bool StopDebugRunBeforeProjectSwitch(string actionName)
        {
            if (_debugSession == null)
            {
                return true;
            }

            try
            {
                _debugSession.RequestCancelCurrent();
                bool drained = _debugSession.StopAndDrainAsync(3000).GetAwaiter().GetResult();
                if (!drained)
                {
                    StatusMessage = "在途流程运行未能在 3000 ms 内停止，已取消" + actionName + "，当前工程保持不变";
                    AppendLog("已取消" + actionName + "：在途调试运行排空超时，保留当前会话与资源根");
                    return false;
                }

                return true;
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                StatusMessage = "停止在途流程运行失败，已取消" + actionName + "，当前工程保持不变";
                AppendLog("已取消" + actionName + "：停止调试运行失败：" + ex.Message);
                return false;
            }
        }

        private void RequestCancelRunForContextChange()
        {
            if (_debugSession == null)
            {
                return;
            }

            try
            {
                _debugSession.RequestCancelCurrent();
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                System.Diagnostics.Trace.TraceWarning("请求取消调试运行失败：{0}", ex.Message);
            }
        }

        private void WaitDebugSessionDrainSync()
        {
            if (_debugSession == null)
            {
                return;
            }

            try
            {
                _debugSession.StopAndDrainAsync(3000).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                AppendLog("停止调试运行失败：" + ex.Message);
            }
        }

        private void ResetRuntimeForContextChange()
        {
            if (_debugSession != null && _debugSession.IsRunning)
            {
                RequestCancelRunForContextChange();
                WaitDebugSessionDrainSync();
            }
            else if (_debugSession != null)
            {
                WaitDebugSessionDrainSync();
            }

            ResetMediaAndRunPresentation();
        }

        private void ResetMediaAndRunPresentation()
        {
            if (!_imageSelection.IsDisposed)
            {
                try
                {
                    _imageSelection.Clear();
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    System.Diagnostics.Trace.TraceWarning("清空运行媒体快照失败：{0}", ex.Message);
                }
            }

            SyncImageSourcesFromController();
            ResetRunPresentationState();
        }

        private void ResetRunPresentationState()
        {
            _lastRawRunOutputs = null;
            _lastRawRunOutputsFlowName = string.Empty;
            _lastNodeSnapshots = null;
            _firstIssue = null;
            _lastRunOverallState = StudioNodeRunState.NotRun;
            _hasRunResult = false;
            _runElapsedText = "—";
            _firstIssueBannerText = string.Empty;
            _lastRunBusGuardCount = 0;
            for (int f = 0; f < Flows.Count; f++)
            {
                StudioFlowTabViewModel tab = Flows[f];
                if (tab == null)
                {
                    continue;
                }

                for (int i = 0; i < tab.Nodes.Count; i++)
                {
                    if (tab.Nodes[i] != null)
                    {
                        tab.Nodes[i].ResetRunState();
                    }
                }
            }

            OnPropertyChanged(nameof(HasRunResult));
            OnPropertyChanged(nameof(HasFirstIssue));
            OnPropertyChanged(nameof(FirstIssue));
            OnPropertyChanged(nameof(LastRunOverallState));
            OnPropertyChanged(nameof(LastNodeSnapshots));
            OnPropertyChanged(nameof(LastRunBusGuardCount));
            OnPropertyChanged(nameof(RunElapsedText));
            OnPropertyChanged(nameof(FirstIssueBannerText));
            OnPropertyChanged(nameof(ResultSummaryBadgeText));
            RefreshCommandStates();
        }

        private void ReleaseRunFramesForClose()
        {
            if (_isDisposed)
            {
                return;
            }

            ResetMediaAndRunPresentation();
        }

        /// <summary>
        /// 关窗前取消并排空在途工程 I/O 与调试运行；全部在 3000 ms 内收敛返回 true，
        /// 任一超时或异常返回 false（调用方必须暂不放行关闭并保留当前现场）。
        /// </summary>
        private async Task<bool> DrainPendingWorkForCloseAsync()
        {
            CancellationTokenSource cts = _projectIoCts;
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException ex)
                {
                    System.Diagnostics.Trace.TraceWarning("关窗排空时取消工程 I/O 令牌已释放，忽略本次取消请求：{0}", ex.Message);
                }
            }

            Task ioTask = _activeProjectIoTask;
            if (ioTask != null)
            {
                try
                {
                    Task completed = await Task.WhenAny(ioTask, Task.Delay(3000));
                    if (!ReferenceEquals(completed, ioTask))
                    {
                        StatusMessage = "关闭前等待工程操作收敛超时，暂不关闭，请稍后重试";
                        AppendLog("关闭已暂缓：工程操作未在 3000 ms 内结束，窗口保持打开");
                        return false;
                    }
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    System.Diagnostics.Trace.TraceWarning("关闭前等待工程 I/O 收敛失败：{0}", ex.Message);
                }
            }

            if (_debugSession != null)
            {
                try
                {
                    _debugSession.RequestCancelCurrent();
                    bool drained = await _debugSession.StopAndDrainAsync(3000);
                    if (!drained)
                    {
                        StatusMessage = "关闭前等待在途流程运行停止超时，暂不关闭，请稍后重试";
                        AppendLog("关闭已暂缓：在途流程运行未在 3000 ms 内停止，窗口保持打开");
                        return false;
                    }
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    StatusMessage = "关闭前停止在途流程运行失败，暂不关闭：" + ex.Message;
                    AppendLog("关闭已暂缓：停止调试运行失败：" + ex.Message);
                    return false;
                }
            }

            return true;
        }

        #endregion

        #region 状态刷新与日志

        private void RefreshDirtyState()
        {
            bool dirty = _session != null && _gateway.HasUnsavedChanges(_session);
            if (_isDirty == dirty)
            {
                return;
            }

            _isDirty = dirty;
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(WindowTitle));
            RefreshCommandStates();
        }

        private void RaiseSessionStateProperties()
        {
            OnPropertyChanged(nameof(ProjectChipName));
            OnPropertyChanged(nameof(ProjectPathTooltip));
            OnPropertyChanged(nameof(SchemaBadgeText));
            OnPropertyChanged(nameof(SourceBadgeText));
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(CanRunFlow));
            OnPropertyChanged(nameof(IsReadOnlyProtected));
            OnPropertyChanged(nameof(ProtectionNotice));
            OnPropertyChanged(nameof(WindowTitle));
            RefreshCommandStates();
        }

        private void RefreshCommandStates()
        {
            NewProjectCommand.NotifyCanExecuteChanged();
            OpenProjectCommand.NotifyCanExecuteChanged();
            ImportLegacyProjectCommand.NotifyCanExecuteChanged();
            SaveCommand.NotifyCanExecuteChanged();
            SaveAsCommand.NotifyCanExecuteChanged();
            CancelProjectIoCommand.NotifyCanExecuteChanged();
            AddFlowCommand.NotifyCanExecuteChanged();
            RenameFlowCommand.NotifyCanExecuteChanged();
            DeleteFlowCommand.NotifyCanExecuteChanged();
            RunFlowCommand.NotifyCanExecuteChanged();
            StopFlowCommand.NotifyCanExecuteChanged();
            JumpToFirstIssueCommand.NotifyCanExecuteChanged();
            JumpToHistoryIssueCommand.NotifyCanExecuteChanged();
            OpenCameraManagerCommand.NotifyCanExecuteChanged();
            OpenCommsManagerCommand.NotifyCanExecuteChanged();
            OpenVariableManagerCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanRunFlow));
        }

        /// <summary>把事件写入状态栏日志（带本地时间），并保留历史快照。</summary>
        private void AppendLog(string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + message;
            LogText = line;
            _logHistory.Add(line);
        }

        /// <summary>显式记录失败（状态栏/日志/对话框）并刷新脏状态，供本类与主窗口输入事件入口兜底复用；返回 true 表示已处理。</summary>
        internal bool ReportFailure(string context, Exception ex)
        {
            bool isCancelled = ex is OperationCanceledException;
            string title = isCancelled ? context + "（已取消）" : context;
            string detail = ex is StudioProjectException && !string.IsNullOrWhiteSpace(((StudioProjectException)ex).ErrorCode)
                ? ex.Message + "\n错误码：" + ((StudioProjectException)ex).ErrorCode
                : ex.Message;
            StatusMessage = context + "：" + ex.Message;
            AppendLog(context + "：" + ex.Message);
            if (!isCancelled)
            {
                _dialogs.ShowError(title, detail);
            }

            RefreshDirtyState();
            return true;
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private string SuggestedFileName()
        {
            if (_session != null)
            {
                if (!string.IsNullOrEmpty(_session.NativePath))
                {
                    return Path.GetFileNameWithoutExtension(_session.NativePath);
                }

                if (!string.IsNullOrEmpty(_session.SourcePath))
                {
                    string name = Path.GetFileName(_session.SourcePath);
                    if (name.EndsWith(".rvproj.json", StringComparison.OrdinalIgnoreCase))
                    {
                        return name.Substring(0, name.Length - ".rvproj.json".Length);
                    }

                    return Path.GetFileNameWithoutExtension(name);
                }
            }

            return "未命名工程";
        }

        private void RememberDirectory(string path)
        {
            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(directory))
                {
                    _lastDirectory = directory;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                // 无法解析目录仅影响下次对话框初始位置，不影响本次操作结果。
                AppendLog("记录最近目录失败：" + ex.Message);
            }
        }

        #endregion
    }
}
