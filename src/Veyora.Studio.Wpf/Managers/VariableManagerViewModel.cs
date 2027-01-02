using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Managers
{
    /// <summary>
    /// 变量管理弹窗视图模型：统一展示并编辑当前流程变量表的 4 类变量（Number / Integer / Flag / Text），
    /// 打开时深拷贝草稿；校验变量名合法性与跨 4 类型全局唯一性、按类型校验默认值；
    /// 删除已被引用的变量前，通过 <see cref="StudioVariableReferenceScanner"/> 列出全部受影响节点与字段路径并要求显式确认，
    /// 确认后仅删除变量表定义，绝不静默改写任何节点参数；只读保护时禁用全部编辑与保存。
    /// </summary>
    public sealed class VariableManagerViewModel : ObservableObject
    {
        /// <summary>只读保护提示文案。</summary>
        public const string ReadOnlyNotice = "当前工程处于只读保护状态：仅可查看变量表与引用情况，新增、编辑、删除与保存均已禁用。";

        /// <summary>只读状态下尝试保存时的拒绝提示。</summary>
        public const string ReadOnlyRejectedMessage = "当前为只读保护视图，禁止保存变量表。";

        /// <summary>待确认删除期间尝试保存时的阻断提示。</summary>
        public const string PendingDeleteBlockMessage = "请先处理待确认的变量删除操作（确认删除或取消保留）。";

        private readonly List<ProjectNode> _nodes = new List<ProjectNode>();
        private readonly IReadOnlyList<VariableReferenceUsage> _allUsages;
        private readonly ObservableCollection<VariableRowViewModel> _variables = new ObservableCollection<VariableRowViewModel>();
        private readonly RelayCommand _addVariableCommand;
        private readonly RelayCommand _removeVariableCommand;
        private readonly RelayCommand _confirmPendingDeleteCommand;
        private readonly RelayCommand _cancelPendingDeleteCommand;
        private VariableRowViewModel _selectedVariable;
        private VariableRowViewModel _pendingDeleteRow;
        private IReadOnlyList<string> _pendingDeleteLines = new ReadOnlyCollection<string>(new List<string>());
        private bool _isDeleteConfirmVisible;
        private string _errorMessage = string.Empty;

        /// <summary>按请求深拷贝变量表并扫描当前流程节点引用影响。</summary>
        public VariableManagerViewModel(VariableManagerRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            IsReadOnly = request.IsReadOnly;
            FlowName = string.IsNullOrWhiteSpace(request.FlowName) ? "未命名流程" : request.FlowName.Trim();
            foreach (ProjectNode node in request.Nodes)
            {
                if (node != null)
                {
                    _nodes.Add(node);
                }
            }

            _allUsages = StudioVariableReferenceScanner.Scan(_nodes);
            NoticeText = IsReadOnly
                ? ReadOnlyNotice
                : "流程「" + FlowName + "」变量表：跨 Number / Integer / Flag / Text 四种类型全局唯一；删除已被引用的变量前会列出全部受影响节点，且不会自动改写节点参数。";
            _addVariableCommand = new RelayCommand(ExecuteAddVariable, CanModify);
            _removeVariableCommand = new RelayCommand(ExecuteRemoveVariable, CanRemoveVariable);
            _confirmPendingDeleteCommand = new RelayCommand(ExecuteConfirmPendingDelete, CanConfirmPendingDelete);
            _cancelPendingDeleteCommand = new RelayCommand(ExecuteCancelPendingDelete, CanCancelPendingDelete);

            LoadVariables(request.Variables);
            _variables.CollectionChanged += OnVariablesCollectionChanged;
            if (_variables.Count > 0)
            {
                SelectedVariable = _variables[0];
            }
        }

        /// <summary>当前流程名称（界面提示用）。</summary>
        public string FlowName { get; }

        /// <summary>是否只读保护（true 时禁止新增/编辑/删除与保存）。</summary>
        public bool IsReadOnly { get; }

        /// <summary>是否允许编辑（非只读）。</summary>
        public bool IsEditable
        {
            get { return !IsReadOnly; }
        }

        /// <summary>右侧编辑表单是否可编辑（非只读、已选中变量且无待确认删除面板）。</summary>
        public bool IsEditorEnabled
        {
            get { return IsEditable && SelectedVariable != null && !_isDeleteConfirmVisible; }
        }

        /// <summary>顶部提示文案（只读保护或变量表规则说明）。</summary>
        public string NoticeText { get; }

        /// <summary>草稿变量列表（独立于宿主变量表与节点树）。</summary>
        public ObservableCollection<VariableRowViewModel> Variables
        {
            get { return _variables; }
        }

        /// <summary>变量类型下拉选项。</summary>
        public IReadOnlyList<VariableTypeOption> TypeOptions
        {
            get { return VariableTypeOption.All; }
        }

        /// <summary>新增变量命令（只读或待确认删除时不可执行）。</summary>
        public RelayCommand AddVariableCommand
        {
            get { return _addVariableCommand; }
        }

        /// <summary>删除选中变量命令（只读、未选中或待确认删除时不可执行）。</summary>
        public RelayCommand RemoveVariableCommand
        {
            get { return _removeVariableCommand; }
        }

        /// <summary>确认删除待确认变量命令（仅删除变量表定义，不改写节点）。</summary>
        public RelayCommand ConfirmPendingDeleteCommand
        {
            get { return _confirmPendingDeleteCommand; }
        }

        /// <summary>取消删除待确认变量命令（保留变量）。</summary>
        public RelayCommand CancelPendingDeleteCommand
        {
            get { return _cancelPendingDeleteCommand; }
        }

        /// <summary>当前选中的变量行。</summary>
        public VariableRowViewModel SelectedVariable
        {
            get { return _selectedVariable; }
            set
            {
                if (ReferenceEquals(_selectedVariable, value))
                {
                    return;
                }

                _selectedVariable = value;
                OnPropertyChanged("SelectedVariable");
                OnPropertyChanged("IsEditorEnabled");
            }
        }

        /// <summary>当前校验/保存错误提示（空串表示无错误）。</summary>
        public string ErrorMessage
        {
            get { return _errorMessage; }
            set
            {
                string next = value ?? string.Empty;
                if (SetProperty(ref _errorMessage, next))
                {
                    OnPropertyChanged("HasError");
                }
            }
        }

        /// <summary>是否存在错误提示。</summary>
        public bool HasError
        {
            get { return !string.IsNullOrEmpty(_errorMessage); }
        }

        /// <summary>左侧列表摘要文案。</summary>
        public string ListSummaryText
        {
            get
            {
                int referenced = 0;
                foreach (VariableRowViewModel row in _variables)
                {
                    if (row.ReferenceCount > 0)
                    {
                        referenced++;
                    }
                }

                return "共 " + _variables.Count.ToString(CultureInfo.InvariantCulture)
                    + " 个变量 · 被引用 " + referenced.ToString(CultureInfo.InvariantCulture) + " 个";
            }
        }

        /// <summary>是否正在展示删除引用影响确认面板。</summary>
        public bool IsDeleteConfirmVisible
        {
            get { return _isDeleteConfirmVisible; }
            private set
            {
                if (SetProperty(ref _isDeleteConfirmVisible, value))
                {
                    OnPropertyChanged("IsEditorEnabled");
                    OnPropertyChanged("PendingDeleteTitle");
                    OnPropertyChanged("PendingDeleteMessage");
                    OnPropertyChanged("PendingDeleteLines");
                }
            }
        }

        /// <summary>待确认删除变量的确认标题。</summary>
        public string PendingDeleteTitle
        {
            get
            {
                VariableRowViewModel row = _pendingDeleteRow;
                if (row == null)
                {
                    return string.Empty;
                }

                return "变量「" + row.DisplayName + "」正被 "
                    + row.ReferenceCount.ToString(CultureInfo.InvariantCulture) + " 处引用，确认删除？";
            }
        }

        /// <summary>待确认删除说明文案（确认后不改写节点参数）。</summary>
        public string PendingDeleteMessage
        {
            get { return "确认后仅删除变量表定义，不会改写任何节点参数；取消则保留该变量。受影响引用如下："; }
        }

        /// <summary>待确认删除的受影响节点与字段路径清单。</summary>
        public IReadOnlyList<string> PendingDeleteLines
        {
            get { return _pendingDeleteLines; }
        }

        /// <summary>新增一个默认数值变量并选中它；只读或待确认删除时返回 null。</summary>
        public VariableRowViewModel AddVariable()
        {
            if (IsReadOnly)
            {
                ErrorMessage = ReadOnlyRejectedMessage;
                return null;
            }

            if (_isDeleteConfirmVisible)
            {
                ErrorMessage = PendingDeleteBlockMessage;
                return null;
            }

            var row = new VariableRowViewModel(GenerateUniqueVariableName(), VariableValueKind.Number, "0", OnVariableRowNameChanged);
            RefreshRowReferences(row);
            _variables.Add(row);
            SelectedVariable = row;
            ErrorMessage = string.Empty;
            return row;
        }

        /// <summary>
        /// 尝试删除当前选中变量：未被引用时立即移除；已被引用时进入待确认面板（不修改任何节点参数），返回 false。
        /// </summary>
        public bool RequestRemoveSelectedVariable()
        {
            VariableRowViewModel row = SelectedVariable;
            if (row == null || IsReadOnly || _isDeleteConfirmVisible)
            {
                return false;
            }

            ErrorMessage = string.Empty;
            if (row.ReferenceCount > 0)
            {
                _pendingDeleteRow = row;
                _pendingDeleteLines = StudioVariableReferenceScanner.DescribeUsages(row.References);
                IsDeleteConfirmVisible = true;
                OnPropertyChanged("PendingDeleteLines");
                return false;
            }

            RemoveRow(row);
            return true;
        }

        /// <summary>确认删除待确认变量（仅删除变量表定义，绝不修改节点参数）。</summary>
        public void ConfirmPendingDelete()
        {
            VariableRowViewModel row = _pendingDeleteRow;
            _pendingDeleteRow = null;
            _pendingDeleteLines = new ReadOnlyCollection<string>(new List<string>());
            IsDeleteConfirmVisible = false;
            if (row != null)
            {
                RemoveRow(row);
            }
        }

        /// <summary>取消删除待确认变量（保留该变量）。</summary>
        public void CancelPendingDelete()
        {
            _pendingDeleteRow = null;
            _pendingDeleteLines = new ReadOnlyCollection<string>(new List<string>());
            IsDeleteConfirmVisible = false;
        }

        /// <summary>
        /// 全量校验变量名（合法且跨 4 类型全局唯一）与按类型校验默认值，成功则生成全新 <see cref="VariableTableSnapshot"/>；
        /// 失败时定位首个出错变量行并写入 <see cref="ErrorMessage"/>。
        /// </summary>
        public bool TryBuildResult(out VariableTableSnapshot snapshot)
        {
            snapshot = null;
            if (IsReadOnly)
            {
                ErrorMessage = ReadOnlyRejectedMessage;
                return false;
            }

            if (_isDeleteConfirmVisible)
            {
                ErrorMessage = PendingDeleteBlockMessage;
                return false;
            }

            foreach (VariableRowViewModel row in _variables)
            {
                row.ClearError();
            }

            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            VariableRowViewModel firstInvalid = null;
            string firstMessage = string.Empty;
            for (int i = 0; i < _variables.Count; i++)
            {
                VariableRowViewModel row = _variables[i];
                string name = row.Name ?? string.Empty;
                string error;
                if (!StudioVariableNameRules.TryValidate(name, out error))
                {
                    MarkInvalid(row, i, error, ref firstInvalid, ref firstMessage);
                    continue;
                }

                if (!seenNames.Add(name))
                {
                    MarkInvalid(row, i, "变量名重复：" + name + "（跨 4 种类型全局唯一，且区分大小写）。", ref firstInvalid, ref firstMessage);
                    continue;
                }

                error = ValidateDefaultValue(row.Kind, row.DefaultValueText);
                if (error != null)
                {
                    MarkInvalid(row, i, error, ref firstInvalid, ref firstMessage);
                }
            }

            if (firstInvalid != null)
            {
                ErrorMessage = "无法保存变量表：" + firstMessage;
                SelectedVariable = firstInvalid;
                return false;
            }

            var result = new VariableTableSnapshot();
            foreach (VariableRowViewModel row in _variables)
            {
                string name = row.Name;
                string text = (row.DefaultValueText ?? string.Empty).Trim();
                switch (row.Kind)
                {
                    case VariableValueKind.Integer:
                        long integerValue;
                        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out integerValue);
                        result.Integers[name] = integerValue;
                        break;
                    case VariableValueKind.Flag:
                        result.Flags[name] = string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
                        break;
                    case VariableValueKind.Text:
                        result.Text[name] = row.DefaultValueText ?? string.Empty;
                        break;
                    default:
                        double numberValue;
                        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out numberValue);
                        result.Numbers[name] = numberValue;
                        break;
                }
            }

            ErrorMessage = string.Empty;
            snapshot = result;
            return true;
        }

        private static void MarkInvalid(
            VariableRowViewModel row,
            int index,
            string error,
            ref VariableRowViewModel firstInvalid,
            ref string firstMessage)
        {
            row.SetError(error);
            if (firstInvalid == null)
            {
                firstInvalid = row;
                firstMessage = "第 " + (index + 1).ToString(CultureInfo.InvariantCulture) + " 个变量「" + row.DisplayName + "」：" + error;
            }
        }

        private static string ValidateDefaultValue(VariableValueKind kind, string rawText)
        {
            string text = (rawText ?? string.Empty).Trim();
            switch (kind)
            {
                case VariableValueKind.Number:
                    double number;
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                        || double.IsNaN(number) || double.IsInfinity(number))
                    {
                        return "数值 (Number) 默认值必须为有限浮点数，例如 1.5。";
                    }

                    return null;
                case VariableValueKind.Integer:
                    long integer;
                    if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out integer))
                    {
                        return "整数 (Integer) 默认值必须为 64 位整数（Int64），例如 100。";
                    }

                    return null;
                case VariableValueKind.Flag:
                    if (!string.Equals(text, "true", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
                    {
                        return "布尔 (Flag) 默认值必须为 true 或 false。";
                    }

                    return null;
                default:
                    return null;
            }
        }

        private void LoadVariables(VariableTable table)
        {
            var seeds = new List<VariableSeed>();
            if (table != null)
            {
                if (table.Numbers != null)
                {
                    foreach (KeyValuePair<string, double> pair in table.Numbers)
                    {
                        seeds.Add(new VariableSeed(pair.Key, VariableValueKind.Number, pair.Value.ToString("R", CultureInfo.InvariantCulture)));
                    }
                }

                if (table.Integers != null)
                {
                    foreach (KeyValuePair<string, long> pair in table.Integers)
                    {
                        seeds.Add(new VariableSeed(pair.Key, VariableValueKind.Integer, pair.Value.ToString(CultureInfo.InvariantCulture)));
                    }
                }

                if (table.Flags != null)
                {
                    foreach (KeyValuePair<string, bool> pair in table.Flags)
                    {
                        seeds.Add(new VariableSeed(pair.Key, VariableValueKind.Flag, pair.Value ? "true" : "false"));
                    }
                }

                if (table.Text != null)
                {
                    foreach (KeyValuePair<string, string> pair in table.Text)
                    {
                        seeds.Add(new VariableSeed(pair.Key, VariableValueKind.Text, pair.Value ?? string.Empty));
                    }
                }
            }

            seeds.Sort(delegate (VariableSeed left, VariableSeed right)
            {
                int byName = string.CompareOrdinal(left.Name, right.Name);
                return byName != 0 ? byName : left.Kind.CompareTo(right.Kind);
            });

            foreach (VariableSeed seed in seeds)
            {
                var row = new VariableRowViewModel(seed.Name, seed.Kind, seed.DefaultValueText, OnVariableRowNameChanged);
                RefreshRowReferences(row);
                _variables.Add(row);
            }
        }

        private void OnVariableRowNameChanged(VariableRowViewModel row)
        {
            RefreshRowReferences(row);
        }

        private void RefreshRowReferences(VariableRowViewModel row)
        {
            string name = (row.Name ?? string.Empty).Trim();
            var matched = new List<VariableReferenceUsage>();
            if (name.Length > 0)
            {
                foreach (VariableReferenceUsage usage in _allUsages)
                {
                    if (string.Equals(usage.VariableName, name, StringComparison.Ordinal))
                    {
                        matched.Add(usage);
                    }
                }
            }

            row.ApplyReferences(new ReadOnlyCollection<VariableReferenceUsage>(matched));
            OnPropertyChanged("ListSummaryText");
        }

        private void RemoveRow(VariableRowViewModel row)
        {
            int index = _variables.IndexOf(row);
            if (index < 0)
            {
                return;
            }

            _variables.RemoveAt(index);
            SelectedVariable = _variables.Count == 0 ? null : _variables[Math.Min(index, _variables.Count - 1)];
            OnPropertyChanged("ListSummaryText");
            ErrorMessage = string.Empty;
        }

        private bool CanModify()
        {
            return IsEditable && !_isDeleteConfirmVisible;
        }

        private bool CanRemoveVariable()
        {
            return IsEditable && SelectedVariable != null && !_isDeleteConfirmVisible;
        }

        private bool CanConfirmPendingDelete()
        {
            return _isDeleteConfirmVisible;
        }

        private bool CanCancelPendingDelete()
        {
            return _isDeleteConfirmVisible;
        }

        private void ExecuteAddVariable()
        {
            AddVariable();
        }

        private void ExecuteRemoveVariable()
        {
            RequestRemoveSelectedVariable();
        }

        private void ExecuteConfirmPendingDelete()
        {
            ConfirmPendingDelete();
        }

        private void ExecuteCancelPendingDelete()
        {
            CancelPendingDelete();
        }

        private void OnVariablesCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged("ListSummaryText");
        }

        private string GenerateUniqueVariableName()
        {
            int suffix = _variables.Count + 1;
            while (true)
            {
                string candidate = "var_" + suffix.ToString(CultureInfo.InvariantCulture);
                bool exists = false;
                foreach (VariableRowViewModel row in _variables)
                {
                    if (string.Equals(row.Name, candidate, StringComparison.Ordinal))
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                {
                    return candidate;
                }

                suffix++;
            }
        }

        private sealed class VariableSeed
        {
            internal VariableSeed(string name, VariableValueKind kind, string defaultValueText)
            {
                Name = name ?? string.Empty;
                Kind = kind;
                DefaultValueText = defaultValueText ?? string.Empty;
            }

            internal string Name { get; }

            internal VariableValueKind Kind { get; }

            internal string DefaultValueText { get; }
        }
    }

    /// <summary>变量管理单行草稿：名称、类型、默认值文本与实时引用影响摘要；仅存在于内存草稿。</summary>
    public sealed class VariableRowViewModel : ObservableObject
    {
        private static readonly IReadOnlyList<VariableReferenceUsage> EmptyUsages =
            new ReadOnlyCollection<VariableReferenceUsage>(new List<VariableReferenceUsage>());

        private readonly Action<VariableRowViewModel> _onNameChanged;
        private string _name;
        private VariableTypeOption _selectedType;
        private string _defaultValueText;
        private int _referenceCount;
        private IReadOnlyList<VariableReferenceUsage> _references = EmptyUsages;
        private IReadOnlyList<string> _referenceLines = new ReadOnlyCollection<string>(new List<string>());
        private bool _hasError;
        private string _errorText = string.Empty;

        internal VariableRowViewModel(string name, VariableValueKind kind, string defaultValueText, Action<VariableRowViewModel> onNameChanged)
        {
            _onNameChanged = onNameChanged;
            _name = name ?? string.Empty;
            _selectedType = VariableTypeOption.FromKind(kind);
            _defaultValueText = defaultValueText ?? string.Empty;
        }

        /// <summary>变量名（合法性与全局唯一性在提交时统一校验）。</summary>
        public string Name
        {
            get { return _name; }
            set
            {
                string next = value ?? string.Empty;
                if (string.Equals(_name, next, StringComparison.Ordinal))
                {
                    return;
                }

                _name = next;
                OnPropertyChanged("Name");
                OnPropertyChanged("DisplayName");
                if (_onNameChanged != null)
                {
                    _onNameChanged(this);
                }
            }
        }

        /// <summary>变量类型选项（Number / Integer / Flag / Text）。</summary>
        public VariableTypeOption SelectedType
        {
            get { return _selectedType; }
            set
            {
                if (value == null || ReferenceEquals(_selectedType, value))
                {
                    return;
                }

                _selectedType = value;
                OnPropertyChanged("SelectedType");
                OnPropertyChanged("Kind");
                OnPropertyChanged("TypeBadgeText");
                OnPropertyChanged("DefaultValueHint");
            }
        }

        /// <summary>当前变量类型枚举。</summary>
        public VariableValueKind Kind
        {
            get { return _selectedType.Kind; }
        }

        /// <summary>默认值输入文本（按类型校验）。</summary>
        public string DefaultValueText
        {
            get { return _defaultValueText; }
            set { SetProperty(ref _defaultValueText, value ?? string.Empty); }
        }

        /// <summary>引用次数（当前流程节点中的引用总数）。</summary>
        public int ReferenceCount
        {
            get { return _referenceCount; }
            private set
            {
                if (SetProperty(ref _referenceCount, value))
                {
                    OnPropertyChanged("IsReferenced");
                    OnPropertyChanged("ReferenceBadgeText");
                    OnPropertyChanged("ReferenceSummary");
                }
            }
        }

        /// <summary>引用明细记录。</summary>
        public IReadOnlyList<VariableReferenceUsage> References
        {
            get { return _references; }
        }

        /// <summary>引用明细逐行描述文本。</summary>
        public IReadOnlyList<string> ReferenceLines
        {
            get { return _referenceLines; }
        }

        /// <summary>是否被当前流程节点引用。</summary>
        public bool IsReferenced
        {
            get { return _referenceCount > 0; }
        }

        /// <summary>列表引用次数徽标文案。</summary>
        public string ReferenceBadgeText
        {
            get
            {
                return _referenceCount > 0
                    ? "引用 " + _referenceCount.ToString(CultureInfo.InvariantCulture) + " 处"
                    : "未引用";
            }
        }

        /// <summary>选中变量后的引用情况摘要文案。</summary>
        public string ReferenceSummary
        {
            get
            {
                if (_referenceCount == 0)
                {
                    return "当前流程节点未引用此变量。";
                }

                return "该变量正被当前流程节点引用 " + _referenceCount.ToString(CultureInfo.InvariantCulture) + " 处（删除前需确认）：";
            }
        }

        /// <summary>类型标准名徽标（Number / Integer / Flag / Text）。</summary>
        public string TypeBadgeText
        {
            get { return _selectedType.TypeName; }
        }

        /// <summary>当前类型对应的默认值输入提示。</summary>
        public string DefaultValueHint
        {
            get { return _selectedType.DefaultValueHint; }
        }

        /// <summary>该行是否存在校验错误。</summary>
        public bool HasError
        {
            get { return _hasError; }
            private set { SetProperty(ref _hasError, value); }
        }

        /// <summary>该行校验错误说明。</summary>
        public string ErrorText
        {
            get { return _errorText; }
            private set { SetProperty(ref _errorText, value ?? string.Empty); }
        }

        /// <summary>列表显示名（空名时占位）。</summary>
        public string DisplayName
        {
            get { return _name.Length == 0 ? "(未命名变量)" : _name; }
        }

        internal void ApplyReferences(IReadOnlyList<VariableReferenceUsage> usages)
        {
            _references = usages ?? EmptyUsages;
            _referenceLines = StudioVariableReferenceScanner.DescribeUsages(_references);
            ReferenceCount = _references.Count;
            OnPropertyChanged("References");
            OnPropertyChanged("ReferenceLines");
            OnPropertyChanged("ReferenceSummary");
        }

        internal void SetError(string message)
        {
            ErrorText = message ?? string.Empty;
            HasError = ErrorText.Length > 0;
        }

        internal void ClearError()
        {
            SetError(string.Empty);
        }
    }
}
