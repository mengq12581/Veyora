using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;

using CommunityToolkit.Mvvm.Input;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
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

        private StudioProjectSessionData _session;
        private StudioFlowTabViewModel _selectedFlow;
        private FlowNodeViewModel _selectedNode;
        private bool _isDirty;
        private string _logText = string.Empty;
        private string _lastDirectory;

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

                VisionToolDescriptor descriptor;
                _descriptors.TryGetValue(node.ToolTypeId ?? string.Empty, out descriptor);
                var nodeViewModel = new FlowNodeViewModel(node, descriptor, ordinal);
                double x = StudioCanvasMetrics.DefaultNodeX;
                double y = StudioCanvasMetrics.DefaultNodeY + ordinal * StudioCanvasMetrics.DefaultNodeStepY;
                NodeLayoutEntry entry;
                if (!string.IsNullOrEmpty(node.Id) && TryReadNodeLayout(data.Document, flow.Name, node.Id, out entry))
                {
                    x = entry.X;
                    y = entry.Y;
                }

                nodeViewModel.X = x;
                nodeViewModel.Y = y;
                tab.Nodes.Add(nodeViewModel);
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

        private bool ReportFailure(string context, Exception ex)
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
