using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

using CommunityToolkit.Mvvm.Input;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Editing.Links;
using Veyora.Studio.Wpf.Editing.Nodes;
using Veyora.Studio.Wpf.Services;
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
        private readonly IStudioDialogService _dialogs;
        private readonly Dictionary<string, VisionToolDescriptor> _descriptors;
        private readonly List<string> _logHistory = new List<string>();
        private readonly ObservableCollection<FlowNodeViewModel> _emptyNodes = new ObservableCollection<FlowNodeViewModel>();
        private readonly NodeEditService _nodeEditService;
        private readonly NodeEditMenuBuilder _nodeEditMenuBuilder;
        private readonly IStudioLinkEditService _linkEditService;
        private NodeParameterClipboard _parameterClipboard = NodeParameterClipboard.Empty;

        private StudioProjectSessionData _session;
        private StudioFlowTabViewModel _selectedFlow;
        private FlowNodeViewModel _selectedNode;
        private bool _isDirty;
        private string _logText = string.Empty;
        private string _lastDirectory;
        private string _lastLinkPreviewFailure;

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
        public StudioWindowViewModel(
            IStudioProjectGateway gateway,
            IStudioDialogService dialogs,
            IEnumerable<VisionToolDescriptor> toolDescriptors)
        {
            _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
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

            ToolCategories = StudioToolCatalog.BuildCategories(ordered);
            ToolCountNumber = ordered.Count.ToString(CultureInfo.InvariantCulture);
            ToolCountText = "首期范围：档位 1 · " + ordered.Count + " 个内置工具";

            Flows = new ObservableCollection<StudioFlowTabViewModel>();
            SelectedNodeOutputRows = new ObservableCollection<PortRowViewModel>();
            ParameterPopupRows = new ObservableCollection<ParameterRowViewModel>();
            ParameterPopupPortRows = new ObservableCollection<PortRowViewModel>();

            NewProjectCommand = new RelayCommand(NewProject);
            OpenProjectCommand = new RelayCommand(OpenProject);
            ImportLegacyProjectCommand = new RelayCommand(ImportLegacyProject);
            SaveCommand = new RelayCommand(Save, () => CanSave);
            SaveAsCommand = new RelayCommand(SaveAs, () => CanSave);
            SetBalancedLayoutCommand = new RelayCommand(() => SetLayoutMode(StudioLayoutMode.Balanced));
            SetDebugLayoutCommand = new RelayCommand(() => SetLayoutMode(StudioLayoutMode.Debug));
            ResetSplitCommand = new RelayCommand(ResetSplitRatio);
            AddFlowCommand = new RelayCommand(AddFlow, () => CanEdit);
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

            StatusMessage = "就绪";
            AppendLog("工作台已启动（未打开工程，未连接设备）");
        }

        #region 固定标识与命令

        /// <summary>品牌名。</summary>
        public string BrandName => BrandText;

        /// <summary>品牌副标题。</summary>
        public string BrandSubtitle => BrandWorkbenchText;

        /// <summary>新建工程命令。</summary>
        public IRelayCommand NewProjectCommand { get; }

        /// <summary>打开 .VY 工程命令。</summary>
        public IRelayCommand OpenProjectCommand { get; }

        /// <summary>导入旧版 *.rvproj.json 工程命令（只读原件，内存升级）。</summary>
        public IRelayCommand ImportLegacyProjectCommand { get; }

        /// <summary>保存命令（无原生路径时自动进入另存为）。</summary>
        public IRelayCommand SaveCommand { get; }

        /// <summary>另存为 .VY 命令。</summary>
        public IRelayCommand SaveAsCommand { get; }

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

        #region 参数浮窗（只读）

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
            if (!ConfirmAbandonCurrentChanges("新建工程"))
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

        /// <summary>打开 .VY 工程。</summary>
        public void OpenProject()
        {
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

        /// <summary>导入旧版 *.rvproj.json 工程（原件只读，不写回原文件）。</summary>
        public void ImportLegacyProject()
        {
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

        /// <summary>保存当前工程（无原生 .VY 路径时转入另存为）。</summary>
        public void Save()
        {
            if (!CanSave)
            {
                return;
            }

            SaveCore(forceSaveAs: false);
        }

        /// <summary>另存当前工程为新的 .VY 单文件。</summary>
        public void SaveAs()
        {
            if (!CanSave)
            {
                return;
            }

            SaveCore(forceSaveAs: true);
        }

        /// <summary>窗口关闭前调用：有未保存改动时提示保存/不保存/取消，取消或保存失败返回 false。</summary>
        public bool TryClose()
        {
            if (_session == null || !_isDirty || _session.IsReadOnlyProtected)
            {
                return true;
            }

            StudioSaveChangesChoice choice = _dialogs.ConfirmSaveChanges(ProjectChipName);
            if (choice == StudioSaveChangesChoice.Cancel)
            {
                StatusMessage = "已取消关闭，当前工程保持不变";
                AppendLog("已取消关闭，窗口保持打开");
                return false;
            }

            if (choice == StudioSaveChangesChoice.DontSave)
            {
                return true;
            }

            return SaveCore(forceSaveAs: false) == SaveOutcome.Saved;
        }

        private enum SaveOutcome
        {
            Saved,
            Cancelled,
            Failed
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
                StudioProjectSessionData saved = _gateway.Save(_session, targetPath);
                _session = saved;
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

        private void LoadFromPicker(string path, Func<string, StudioProjectSessionData> loader, string actionName)
        {
            try
            {
                StudioProjectSessionData loaded = loader(path);
                ApplySession(loaded);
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
            catch (Exception ex) when (IsRecoverable(ex))
            {
                ReportFailure(actionName + "失败", ex);
            }
        }

        private void ApplySession(StudioProjectSessionData data)
        {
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

        /// <summary>切换流程页签。</summary>
        public void SelectFlowTab(StudioFlowTabViewModel tab)
        {
            if (tab == null || !Flows.Contains(tab))
            {
                return;
            }

            SelectFlowInternal(tab);
        }

        /// <summary>新增一个空流程并切换到新页签。</summary>
        public void AddFlow()
        {
            if (!CanEdit || _session == null || _session.Document.Flows == null)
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
        }

        /// <summary>选择节点（null 表示取消选择）。</summary>
        public void SelectNode(FlowNodeViewModel node)
        {
            if (node != null && (_selectedFlow == null || !_selectedFlow.Nodes.Contains(node)))
            {
                return;
            }

            SelectNodeInternal(node);
            if (node == null)
            {
                CloseParameterPopupInternal();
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
                foreach (PortDescriptor port in node.Outputs)
                {
                    SelectedNodeOutputRows.Add(new PortRowViewModel(port, "—"));
                }
            }

            OnPropertyChanged(nameof(HasSelectedNodeOutputRows));
            OnPropertyChanged(nameof(SelectedNodeOutputsEmptyText));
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

        #region 参数浮窗

        /// <summary>双击节点：选中并打开只读参数浮窗（显示真实节点参数与输出端口，不含 B-2 编辑器）。</summary>
        public void OpenParameterPopup(FlowNodeViewModel node)
        {
            if (node == null || _selectedFlow == null || !_selectedFlow.Nodes.Contains(node))
            {
                return;
            }

            SelectNodeInternal(node);
            _parameterPopupNode = node;
            RebuildParameterPopupContent(node);
            _parameterPopupX = node.X * _viewportZoom + _viewportOffsetX + StudioCanvasMetrics.NodeWidth + 16.0;
            _parameterPopupY = node.Y * _viewportZoom + _viewportOffsetY;
            _isParameterPopupVisible = true;
            OnPropertyChanged(nameof(ParameterPopupX));
            OnPropertyChanged(nameof(ParameterPopupY));
            RaiseParameterPopupProperties();
            AppendLog("打开参数浮窗：" + node.Name + "（" + node.NodeIdDisplay + "，只读）");
        }

        /// <summary>关闭参数浮窗。</summary>
        public void CloseParameterPopup()
        {
            if (!_isParameterPopupVisible)
            {
                return;
            }

            CloseParameterPopupInternal();
            AppendLog("已关闭参数浮窗");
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

                foreach (PortDescriptor port in node.Outputs)
                {
                    ParameterPopupPortRows.Add(new PortRowViewModel(port, "—"));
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
            OnPropertyChanged(nameof(IsReadOnlyProtected));
            OnPropertyChanged(nameof(ProtectionNotice));
            OnPropertyChanged(nameof(WindowTitle));
        }

        private void RefreshCommandStates()
        {
            SaveCommand.NotifyCanExecuteChanged();
            SaveAsCommand.NotifyCanExecuteChanged();
            AddFlowCommand.NotifyCanExecuteChanged();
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
