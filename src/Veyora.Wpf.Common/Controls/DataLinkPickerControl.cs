using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Veyora.Wpf.Common.Models;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>左侧节点分组行。</summary>
    public sealed class DataLinkNodeGroup
    {
        /// <summary>创建节点分组行。</summary>
        public DataLinkNodeGroup(string nodeName, string displayName, IReadOnlyList<DataLinkCandidate> candidates, int compatibleCount, bool isAllGroup)
        {
            NodeName = nodeName;
            DisplayName = displayName ?? string.Empty;
            Candidates = candidates ?? new List<DataLinkCandidate>();
            CompatibleCount = compatibleCount;
            IsAllGroup = isAllGroup;
        }

        /// <summary>节点名；"全部节点" 行为 null。</summary>
        public string NodeName { get; }

        /// <summary>显示名。</summary>
        public string DisplayName { get; }

        /// <summary>分组内候选项（已按搜索词过滤）。</summary>
        public IReadOnlyList<DataLinkCandidate> Candidates { get; }

        /// <summary>分组内与期望类型兼容的候选项数量。</summary>
        public int CompatibleCount { get; }

        /// <summary>是否为 "全部节点" 聚合行。</summary>
        public bool IsAllGroup { get; }
    }

    /// <summary>右侧端口列表行（带兼容标记）。</summary>
    public sealed class DataLinkCandidateEntry
    {
        /// <summary>创建端口列表行。</summary>
        public DataLinkCandidateEntry(DataLinkCandidate candidate, bool isCompatible)
        {
            Candidate = candidate;
            IsCompatible = isCompatible;
        }

        /// <summary>候选项。</summary>
        public DataLinkCandidate Candidate { get; }

        /// <summary>是否与期望类型兼容；不兼容项灰显不可选。</summary>
        public bool IsCompatible { get; }

        /// <summary>上游节点输出的可达性级别。</summary>
        public DataLinkReachability Reachability
        {
            get { return Candidate.Reachability; }
        }

        /// <summary>可达性徽章文本：条件分支 / 自身输出 / 不可达；必然可达为空串。</summary>
        public string ReachabilityBadgeText
        {
            get { return DataLinkCandidate.GetReachabilityBadgeText(Candidate.Reachability); }
        }

        /// <summary>是否存在需要显示的可达性徽章。</summary>
        public bool HasReachabilityBadge
        {
            get { return ReachabilityBadgeText.Length > 0; }
        }

        /// <summary>可达性中文说明（用于禁用项悬浮提示）；无说明为空串。</summary>
        public string ReachabilityNote
        {
            get { return Candidate.ReachabilityNote ?? string.Empty; }
        }

        /// <summary>是否存在可达性说明文本。</summary>
        public bool HasReachabilityNote
        {
            get { return ReachabilityNote.Length > 0; }
        }

        /// <summary>是否可被选中：类型兼容且不是不可达引用；不可达项灰显禁止选中。</summary>
        public bool IsSelectable
        {
            get { return IsCompatible && Candidate.Reachability != DataLinkReachability.Unreachable; }
        }

        /// <summary>端口显示名（优先使用端口友好显示名；变量带前导 '$'）。</summary>
        public string PortDisplay
        {
            get
            {
                if (Candidate.IsVariable)
                {
                    return "$" + Candidate.PortName;
                }

                return string.IsNullOrEmpty(Candidate.PortDisplayName) ? Candidate.PortName : Candidate.PortDisplayName;
            }
        }

        /// <summary>标准表达式。</summary>
        public string Expression
        {
            get { return Candidate.Expression; }
        }

        /// <summary>类型与单位显示文本。</summary>
        public string TypeAndUnit
        {
            get
            {
                return string.IsNullOrEmpty(Candidate.Unit)
                    ? Candidate.TypeDisplayName
                    : Candidate.TypeDisplayName + " (" + Candidate.Unit + ")";
            }
        }

        /// <summary>最近一次运行预览值；缺失显示 "—"。</summary>
        public string PreviewText
        {
            get { return string.IsNullOrEmpty(Candidate.CurrentPreviewValue) ? "—" : Candidate.CurrentPreviewValue; }
        }
    }

    /// <summary>
    /// 强类型数据链接选择器：左侧节点分组 + 右侧端口列表 + 实时搜索 + 强类型过滤。
    /// 表达式格式强对齐 TypedDataBus.TryResolveLink："节点名:端口名" 或 "$变量名"。
    /// 模板位于 Themes/Controls/DataLinkPicker.xaml。
    /// </summary>
    public class DataLinkPickerControl : Control
    {
        /// <summary>候选项集合依赖属性。</summary>
        public static readonly DependencyProperty CandidatesProperty = DependencyProperty.Register(
            nameof(Candidates),
            typeof(IEnumerable<DataLinkCandidate>),
            typeof(DataLinkPickerControl),
            new PropertyMetadata(null, OnFilterInputChanged));

        /// <summary>期望的强类型值种类集合依赖属性。</summary>
        public static readonly DependencyProperty ExpectedKindsProperty = DependencyProperty.Register(
            nameof(ExpectedKinds),
            typeof(IReadOnlyCollection<DataLinkValueKind>),
            typeof(DataLinkPickerControl),
            new PropertyMetadata(null, OnFilterInputChanged));

        /// <summary>当前选中表达式依赖属性（双向绑定）。</summary>
        public static readonly DependencyProperty SelectedExpressionProperty = DependencyProperty.Register(
            nameof(SelectedExpression),
            typeof(string),
            typeof(DataLinkPickerControl),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSelectedExpressionChanged));

        /// <summary>当前选中候选项依赖属性（双向绑定）。</summary>
        public static readonly DependencyProperty SelectedCandidateProperty = DependencyProperty.Register(
            nameof(SelectedCandidate),
            typeof(DataLinkCandidate),
            typeof(DataLinkPickerControl),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSelectedCandidateChanged));

        /// <summary>左侧选中节点名依赖属性；null 表示全部节点。</summary>
        public static readonly DependencyProperty SelectedNodeNameProperty = DependencyProperty.Register(
            nameof(SelectedNodeName),
            typeof(string),
            typeof(DataLinkPickerControl),
            new PropertyMetadata(null, OnFilterInputChanged));

        /// <summary>是否显示不兼容端口（灰显不可选）依赖属性。</summary>
        public static readonly DependencyProperty ShowIncompatibleProperty = DependencyProperty.Register(
            nameof(ShowIncompatible),
            typeof(bool),
            typeof(DataLinkPickerControl),
            new PropertyMetadata(false, OnFilterInputChanged));

        /// <summary>实时搜索文本依赖属性。</summary>
        public static readonly DependencyProperty SearchTextProperty = DependencyProperty.Register(
            nameof(SearchText),
            typeof(string),
            typeof(DataLinkPickerControl),
            new PropertyMetadata(string.Empty, OnFilterInputChanged));

        private readonly RelayCommand _clearSelectionCommand;
        private TextBox _searchBox;
        private CheckBox _showIncompatibleBox;
        private ListBox _nodeList;
        private ListBox _candidateList;
        private TextBlock _emptyText;
        private TextBlock _selectedText;
        private bool _isUpdatingTemplate;
        private bool _isSyncingSelection;

        static DataLinkPickerControl()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(DataLinkPickerControl),
                new FrameworkPropertyMetadata(typeof(DataLinkPickerControl)));
        }

        /// <summary>初始化数据链接选择器与清除命令。</summary>
        public DataLinkPickerControl()
        {
            _clearSelectionCommand = new RelayCommand(ClearSelection, CanClearSelection);
        }

        /// <summary>候选项集合。</summary>
        public IEnumerable<DataLinkCandidate> Candidates
        {
            get { return (IEnumerable<DataLinkCandidate>)GetValue(CandidatesProperty); }
            set { SetValue(CandidatesProperty, value); }
        }

        /// <summary>期望的强类型值种类集合。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedKinds
        {
            get { return (IReadOnlyCollection<DataLinkValueKind>)GetValue(ExpectedKindsProperty); }
            set { SetValue(ExpectedKindsProperty, value); }
        }

        /// <summary>当前选中表达式（双向绑定）。</summary>
        public string SelectedExpression
        {
            get { return (string)GetValue(SelectedExpressionProperty); }
            set { SetValue(SelectedExpressionProperty, value); }
        }

        /// <summary>当前选中候选项（双向绑定）。</summary>
        public DataLinkCandidate SelectedCandidate
        {
            get { return (DataLinkCandidate)GetValue(SelectedCandidateProperty); }
            set { SetValue(SelectedCandidateProperty, value); }
        }

        /// <summary>左侧选中节点名；null 表示全部节点。</summary>
        public string SelectedNodeName
        {
            get { return (string)GetValue(SelectedNodeNameProperty); }
            set { SetValue(SelectedNodeNameProperty, value); }
        }

        /// <summary>是否显示不兼容端口（灰显不可选）。</summary>
        public bool ShowIncompatible
        {
            get { return (bool)GetValue(ShowIncompatibleProperty); }
            set { SetValue(ShowIncompatibleProperty, value); }
        }

        /// <summary>实时搜索文本。</summary>
        public string SearchText
        {
            get { return (string)GetValue(SearchTextProperty); }
            set { SetValue(SearchTextProperty, value); }
        }

        /// <summary>清除当前选择命令。</summary>
        public ICommand ClearSelectionCommand
        {
            get { return _clearSelectionCommand; }
        }

        /// <summary>双击（或键盘激活）兼容候选项时触发，供对话框直接确认。</summary>
        public event EventHandler<DataLinkCandidate> CandidateActivated;

        /// <summary>判断候选项是否满足期望类型。</summary>
        public bool IsCandidateCompatible(DataLinkCandidate candidate)
        {
            return candidate != null && DataLinkCandidate.IsKindCompatible(ExpectedKinds, candidate.ValueKind);
        }

        /// <summary>
        /// 获取当前过滤后的列表行（搜索 + 节点分组 + 类型过滤；ShowIncompatible=true 时保留不兼容行并标记）。
        /// </summary>
        public IReadOnlyList<DataLinkCandidateEntry> GetFilteredEntries()
        {
            List<DataLinkCandidateEntry> result = new List<DataLinkCandidateEntry>();
            IEnumerable<DataLinkCandidate> source = Candidates;
            if (source == null)
            {
                return result;
            }

            string nodeFilter = string.IsNullOrWhiteSpace(SelectedNodeName) ? null : SelectedNodeName.Trim();
            string search = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();
            foreach (DataLinkCandidate candidate in source)
            {
                if (candidate == null)
                {
                    continue;
                }

                if (nodeFilter != null && !string.Equals(candidate.SourceNodeName, nodeFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (search != null && !MatchesSearch(candidate, search))
                {
                    continue;
                }

                bool compatible = IsCandidateCompatible(candidate);
                if (!compatible && !ShowIncompatible)
                {
                    continue;
                }

                result.Add(new DataLinkCandidateEntry(candidate, compatible));
            }

            return result;
        }

        /// <summary>获取当前过滤后的候选项列表。</summary>
        public IReadOnlyList<DataLinkCandidate> GetFilteredCandidates()
        {
            IReadOnlyList<DataLinkCandidateEntry> entries = GetFilteredEntries();
            List<DataLinkCandidate> result = new List<DataLinkCandidate>(entries.Count);
            foreach (DataLinkCandidateEntry entry in entries)
            {
                result.Add(entry.Candidate);
            }

            return result;
        }

        /// <summary>获取左侧节点分组（首行为 "全部节点"，变量组固定为 "$Variables" 并排在最后）。</summary>
        public IReadOnlyList<DataLinkNodeGroup> GetNodeGroups()
        {
            List<DataLinkNodeGroup> groups = new List<DataLinkNodeGroup>();
            IEnumerable<DataLinkCandidate> source = Candidates;
            if (source == null)
            {
                return groups;
            }

            string search = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();
            List<string> nodeOrder = new List<string>();
            Dictionary<string, List<DataLinkCandidate>> nodeMap = new Dictionary<string, List<DataLinkCandidate>>(StringComparer.OrdinalIgnoreCase);
            List<DataLinkCandidate> all = new List<DataLinkCandidate>();
            int allCompatible = 0;

            foreach (DataLinkCandidate candidate in source)
            {
                if (candidate == null)
                {
                    continue;
                }

                if (search != null && !MatchesSearch(candidate, search))
                {
                    continue;
                }

                all.Add(candidate);
                if (IsCandidateCompatible(candidate))
                {
                    allCompatible++;
                }

                string nodeName = candidate.SourceNodeName ?? string.Empty;
                List<DataLinkCandidate> list;
                if (!nodeMap.TryGetValue(nodeName, out list))
                {
                    list = new List<DataLinkCandidate>();
                    nodeMap[nodeName] = list;
                    nodeOrder.Add(nodeName);
                }

                list.Add(candidate);
            }

            groups.Add(new DataLinkNodeGroup(null, "全部节点", all, allCompatible, true));

            List<string> sortedNodes = new List<string>();
            string variableNode = null;
            foreach (string nodeName in nodeOrder)
            {
                if (string.Equals(nodeName, DataLinkCandidate.VariablesNodeName, StringComparison.OrdinalIgnoreCase))
                {
                    variableNode = nodeName;
                }
                else
                {
                    sortedNodes.Add(nodeName);
                }
            }

            sortedNodes.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string nodeName in sortedNodes)
            {
                List<DataLinkCandidate> list = nodeMap[nodeName];
                groups.Add(new DataLinkNodeGroup(nodeName, nodeName, list, CountCompatible(list), false));
            }

            if (variableNode != null)
            {
                List<DataLinkCandidate> list = nodeMap[variableNode];
                groups.Add(new DataLinkNodeGroup(variableNode, "流程变量 ($Variables)", list, CountCompatible(list), false));
            }

            return groups;
        }

        /// <summary>
        /// 判断候选项是否可被选中：必须存在于 <see cref="Candidates"/>、与 <see cref="ExpectedKinds"/> 类型兼容，
        /// 且可达性不是 <see cref="DataLinkReachability.Unreachable"/>（不可达项灰显禁止选中）。
        /// </summary>
        public bool IsSelectableCandidate(DataLinkCandidate candidate)
        {
            return candidate != null
                && ContainsCandidate(candidate)
                && IsCandidateCompatible(candidate)
                && candidate.Reachability != DataLinkReachability.Unreachable;
        }

        /// <summary>
        /// 选中候选项：不存在或不兼容的候选项返回 false 且不改变当前选择；传入 null 等价于清除选择。
        /// </summary>
        public bool SelectCandidate(DataLinkCandidate candidate)
        {
            if (candidate == null)
            {
                ClearSelection();
                return true;
            }

            if (!IsSelectableCandidate(candidate))
            {
                return false;
            }

            SetSelection(candidate, candidate.Expression);
            return true;
        }

        /// <summary>清除当前选择（SelectedExpression 置 null）。</summary>
        public void ClearSelection()
        {
            SetSelection(null, null);
        }

        /// <inheritdoc />
        public override void OnApplyTemplate()
        {
            DetachTemplateHandlers();
            base.OnApplyTemplate();

            _searchBox = GetTemplateChild("PART_SearchBox") as TextBox;
            _showIncompatibleBox = GetTemplateChild("PART_ShowIncompatibleBox") as CheckBox;
            _nodeList = GetTemplateChild("PART_NodeList") as ListBox;
            _candidateList = GetTemplateChild("PART_CandidateList") as ListBox;
            _emptyText = GetTemplateChild("PART_EmptyText") as TextBlock;
            _selectedText = GetTemplateChild("PART_SelectedExpressionText") as TextBlock;

            if (_searchBox != null)
            {
                _searchBox.TextChanged += OnSearchBoxTextChanged;
            }

            if (_showIncompatibleBox != null)
            {
                _showIncompatibleBox.Checked += OnShowIncompatibleChanged;
                _showIncompatibleBox.Unchecked += OnShowIncompatibleChanged;
            }

            if (_nodeList != null)
            {
                _nodeList.SelectionChanged += OnNodeListSelectionChanged;
            }

            if (_candidateList != null)
            {
                _candidateList.SelectionChanged += OnCandidateListSelectionChanged;
                _candidateList.MouseDoubleClick += OnCandidateListMouseDoubleClick;
            }

            RefreshLists();
        }

        private static void OnFilterInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            DataLinkPickerControl control = (DataLinkPickerControl)d;
            control.NormalizeSelectedNode();
            if (e.Property == CandidatesProperty || e.Property == ExpectedKindsProperty)
            {
                control.ReconcileSelectionWithCandidates();
            }

            control.RefreshLists();
        }

        private static void OnSelectedExpressionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            DataLinkPickerControl control = (DataLinkPickerControl)d;
            control._clearSelectionCommand.NotifyCanExecuteChanged();
            if (control._isSyncingSelection)
            {
                return;
            }

            control.ApplyExpressionSelection(e.NewValue as string);
            control.RefreshLists();
        }

        private static void OnSelectedCandidateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            DataLinkPickerControl control = (DataLinkPickerControl)d;
            if (control._isSyncingSelection)
            {
                return;
            }

            DataLinkCandidate candidate = e.NewValue as DataLinkCandidate;
            bool valid = candidate == null || control.IsSelectableCandidate(candidate);
            control._isSyncingSelection = true;
            try
            {
                if (!valid)
                {
                    // 不存在或不兼容的候选项不得成为有效链接，连同表达式一并清空。
                    control.SetCurrentValue(SelectedCandidateProperty, null);
                    control.SetCurrentValue(SelectedExpressionProperty, null);
                }
                else
                {
                    string expression = candidate != null ? candidate.Expression : null;
                    if (!string.Equals(control.SelectedExpression, expression, StringComparison.Ordinal))
                    {
                        control.SetCurrentValue(SelectedExpressionProperty, expression);
                    }
                }
            }
            finally
            {
                control._isSyncingSelection = false;
            }

            control._clearSelectionCommand.NotifyCanExecuteChanged();
            control.RefreshLists();
        }

        private void DetachTemplateHandlers()
        {
            if (_searchBox != null)
            {
                _searchBox.TextChanged -= OnSearchBoxTextChanged;
            }

            if (_showIncompatibleBox != null)
            {
                _showIncompatibleBox.Checked -= OnShowIncompatibleChanged;
                _showIncompatibleBox.Unchecked -= OnShowIncompatibleChanged;
            }

            if (_nodeList != null)
            {
                _nodeList.SelectionChanged -= OnNodeListSelectionChanged;
            }

            if (_candidateList != null)
            {
                _candidateList.SelectionChanged -= OnCandidateListSelectionChanged;
                _candidateList.MouseDoubleClick -= OnCandidateListMouseDoubleClick;
            }
        }

        private bool CanClearSelection()
        {
            return !string.IsNullOrEmpty(SelectedExpression);
        }

        private static bool MatchesSearch(DataLinkCandidate candidate, string search)
        {
            if (!string.IsNullOrEmpty(candidate.SourceNodeName)
                && candidate.SourceNodeName.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (!string.IsNullOrEmpty(candidate.PortName)
                && candidate.PortName.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (!string.IsNullOrEmpty(candidate.Expression)
                && candidate.Expression.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (!string.IsNullOrEmpty(candidate.SourceNodeId)
                && candidate.SourceNodeId.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (!string.IsNullOrEmpty(candidate.DisplayLabel)
                && candidate.DisplayLabel.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return !string.IsNullOrEmpty(candidate.PortDisplayName)
                && candidate.PortDisplayName.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private int CountCompatible(List<DataLinkCandidate> list)
        {
            int count = 0;
            foreach (DataLinkCandidate candidate in list)
            {
                if (IsCandidateCompatible(candidate))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// 搜索 / 候选项 / 期望类型变化后，若当前选中的节点分组已不存在则清空失效节点过滤，避免列表永久为空。
        /// </summary>
        private void NormalizeSelectedNode()
        {
            if (string.IsNullOrWhiteSpace(SelectedNodeName))
            {
                return;
            }

            string target = SelectedNodeName.Trim();
            foreach (DataLinkNodeGroup group in GetNodeGroups())
            {
                if (!group.IsAllGroup && string.Equals(group.NodeName, target, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            SetCurrentValue(SelectedNodeNameProperty, null);
        }

        /// <summary>
        /// 回填外部表达式：仅当候选项存在且类型兼容时才接受，否则清空失效表达式与选中项。
        /// </summary>
        private void ApplyExpressionSelection(string expression)
        {
            DataLinkCandidate match = FindCompatibleCandidateByExpression(expression);
            bool hasExpression = !string.IsNullOrWhiteSpace(expression);
            _isSyncingSelection = true;
            try
            {
                if (!ReferenceEquals(SelectedCandidate, match))
                {
                    SetCurrentValue(SelectedCandidateProperty, match);
                }

                if (hasExpression && match == null)
                {
                    SetCurrentValue(SelectedExpressionProperty, null);
                }
                else if (match != null && !string.Equals(SelectedExpression, match.Expression, StringComparison.Ordinal))
                {
                    SetCurrentValue(SelectedExpressionProperty, match.Expression);
                }
            }
            finally
            {
                _isSyncingSelection = false;
            }

            _clearSelectionCommand.NotifyCanExecuteChanged();
        }

        private void ReconcileSelectionWithCandidates()
        {
            string expression = SelectedExpression;
            DataLinkCandidate match = FindCompatibleCandidateByExpression(expression);
            bool invalidExpression = !string.IsNullOrWhiteSpace(expression) && match == null;
            if (ReferenceEquals(SelectedCandidate, match) && !invalidExpression)
            {
                return;
            }

            _isSyncingSelection = true;
            try
            {
                if (!ReferenceEquals(SelectedCandidate, match))
                {
                    SetCurrentValue(SelectedCandidateProperty, match);
                }

                if (invalidExpression)
                {
                    SetCurrentValue(SelectedExpressionProperty, null);
                }
            }
            finally
            {
                _isSyncingSelection = false;
            }

            _clearSelectionCommand.NotifyCanExecuteChanged();
        }

        private bool ContainsCandidate(DataLinkCandidate candidate)
        {
            if (candidate == null)
            {
                return false;
            }

            IEnumerable<DataLinkCandidate> source = Candidates;
            if (source == null)
            {
                return false;
            }

            foreach (DataLinkCandidate item in source)
            {
                if (ReferenceEquals(item, candidate))
                {
                    return true;
                }
            }

            return false;
        }

        private DataLinkCandidate FindCompatibleCandidateByExpression(string expression)
        {
            if (string.IsNullOrWhiteSpace(expression))
            {
                return null;
            }

            string trimmed = expression.Trim();
            IEnumerable<DataLinkCandidate> source = Candidates;
            if (source == null)
            {
                return null;
            }

            foreach (DataLinkCandidate candidate in source)
            {
                if (candidate != null
                    && string.Equals(candidate.Expression, trimmed, StringComparison.Ordinal)
                    && IsCandidateCompatible(candidate)
                    && candidate.Reachability != DataLinkReachability.Unreachable)
                {
                    return candidate;
                }
            }

            return null;
        }

        private void SetSelection(DataLinkCandidate candidate, string expression)
        {
            _isSyncingSelection = true;
            try
            {
                if (!ReferenceEquals(SelectedCandidate, candidate))
                {
                    SetCurrentValue(SelectedCandidateProperty, candidate);
                }

                if (!string.Equals(SelectedExpression, expression, StringComparison.Ordinal))
                {
                    SetCurrentValue(SelectedExpressionProperty, expression);
                }
            }
            finally
            {
                _isSyncingSelection = false;
            }

            _clearSelectionCommand.NotifyCanExecuteChanged();
            RefreshLists();
        }

        private void RefreshLists()
        {
            if (_nodeList == null && _candidateList == null)
            {
                return;
            }

            _isUpdatingTemplate = true;
            try
            {
                string searchText = SearchText ?? string.Empty;
                if (_searchBox != null && !string.Equals(_searchBox.Text, searchText, StringComparison.Ordinal))
                {
                    _searchBox.Text = searchText;
                }

                if (_showIncompatibleBox != null && _showIncompatibleBox.IsChecked != ShowIncompatible)
                {
                    _showIncompatibleBox.IsChecked = ShowIncompatible;
                }

                if (_nodeList != null)
                {
                    IReadOnlyList<DataLinkNodeGroup> groups = GetNodeGroups();
                    _nodeList.ItemsSource = groups;
                    DataLinkNodeGroup selectedGroup = null;
                    foreach (DataLinkNodeGroup group in groups)
                    {
                        if (string.IsNullOrWhiteSpace(SelectedNodeName))
                        {
                            if (group.IsAllGroup)
                            {
                                selectedGroup = group;
                                break;
                            }
                        }
                        else if (!group.IsAllGroup && string.Equals(group.NodeName, SelectedNodeName.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            selectedGroup = group;
                            break;
                        }
                    }

                    if (selectedGroup == null && groups.Count > 0)
                    {
                        selectedGroup = groups[0];
                    }

                    _nodeList.SelectedItem = selectedGroup;
                }

                IReadOnlyList<DataLinkCandidateEntry> entries = GetFilteredEntries();
                if (_candidateList != null)
                {
                    _candidateList.ItemsSource = entries;
                    DataLinkCandidateEntry selectedEntry = null;
                    if (!string.IsNullOrEmpty(SelectedExpression))
                    {
                        foreach (DataLinkCandidateEntry entry in entries)
                        {
                            if (string.Equals(entry.Candidate.Expression, SelectedExpression, StringComparison.Ordinal))
                            {
                                selectedEntry = entry;
                                break;
                            }
                        }
                    }

                    _candidateList.SelectedItem = selectedEntry;
                }

                if (_emptyText != null)
                {
                    _emptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                }

                if (_selectedText != null)
                {
                    _selectedText.Text = string.IsNullOrEmpty(SelectedExpression)
                        ? "未选择链接"
                        : DataLinkCandidate.FormatDisplayText(SelectedExpression, SelectedCandidate);
                }
            }
            finally
            {
                _isUpdatingTemplate = false;
            }
        }

        private void OnSearchBoxTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isUpdatingTemplate)
            {
                return;
            }

            SetCurrentValue(SearchTextProperty, _searchBox.Text ?? string.Empty);
        }

        private void OnShowIncompatibleChanged(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingTemplate)
            {
                return;
            }

            SetCurrentValue(ShowIncompatibleProperty, _showIncompatibleBox.IsChecked == true);
        }

        private void OnNodeListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingTemplate)
            {
                return;
            }

            DataLinkNodeGroup group = _nodeList.SelectedItem as DataLinkNodeGroup;
            SetCurrentValue(SelectedNodeNameProperty, group == null || group.IsAllGroup ? null : group.NodeName);
        }

        private void OnCandidateListSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingTemplate || _isSyncingSelection)
            {
                return;
            }

            DataLinkCandidateEntry entry = _candidateList.SelectedItem as DataLinkCandidateEntry;
            if (entry == null)
            {
                return;
            }

            if (!entry.IsSelectable)
            {
                // 灰显的不兼容 / 不可达端口不可选，恢复为当前已选表达式对应项。
                RefreshLists();
                return;
            }

            SetSelection(entry.Candidate, entry.Candidate.Expression);
        }

        private void OnCandidateListMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            DataLinkCandidateEntry entry = _candidateList.SelectedItem as DataLinkCandidateEntry;
            if (entry == null || !entry.IsSelectable)
            {
                return;
            }

            SetSelection(entry.Candidate, entry.Candidate.Expression);
            EventHandler<DataLinkCandidate> handler = CandidateActivated;
            if (handler != null)
            {
                handler(this, entry.Candidate);
            }
        }
    }
}
