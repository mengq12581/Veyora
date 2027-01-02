using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Managers
{
    /// <summary>
    /// 相机管理弹窗视图模型：打开时对 <see cref="ProjectCameraConfig"/> 列表做深拷贝草稿，
    /// 支持新增、编辑、删除与全量校验；「取消 / X / Esc」零脏写原文档；
    /// 只读保护（<see cref="IsReadOnly"/>）时禁用新增/编辑/删除与保存，仅允许查看；
    /// 提交结果通过 <see cref="TryBuildResult"/> 返回全新深拷贝列表，由宿主原子替换 <c>Document.Cameras</c>。
    /// </summary>
    public sealed class CameraManagerViewModel : ObservableObject
    {
        /// <summary>只读保护提示文案。</summary>
        public const string ReadOnlyNotice = "当前工程处于只读保护状态：仅可查看相机配置，新增、编辑、删除与保存均已禁用。";

        /// <summary>可编辑提示文案。</summary>
        public const string EditableNotice = "相机配置保存于工程文档 Cameras 字段；相机 ID 必须非空且区分大小写唯一，Settings 中未展示的历史键将原位保留。";

        /// <summary>只读状态下尝试保存时的拒绝提示。</summary>
        public const string ReadOnlyRejectedMessage = "当前为只读保护视图，禁止保存相机配置。";

        private static readonly IReadOnlyList<string> KindOptionList =
            new ReadOnlyCollection<string>(new[] { "GigE", "USB3", "FileSimulator", "Virtual" });

        private static readonly IReadOnlyList<string> TriggerModeOptionList =
            new ReadOnlyCollection<string>(new[] { "Software", "Hardware", "Continuous" });

        private readonly ObservableCollection<CameraRowViewModel> _cameras = new ObservableCollection<CameraRowViewModel>();
        private readonly RelayCommand _addCameraCommand;
        private readonly RelayCommand _removeCameraCommand;
        private CameraRowViewModel _selectedCamera;
        private string _errorMessage = string.Empty;

        /// <summary>按请求初始化相机管理草稿视图模型；绝不修改请求携带的原始配置。</summary>
        public CameraManagerViewModel(CameraManagerRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            IsReadOnly = request.IsReadOnly;
            foreach (ProjectCameraConfig config in request.Cameras)
            {
                if (config != null)
                {
                    _cameras.Add(new CameraRowViewModel(config, false));
                }
            }

            NoticeText = IsReadOnly ? ReadOnlyNotice : EditableNotice;
            _addCameraCommand = new RelayCommand(ExecuteAddCamera, CanModify);
            _removeCameraCommand = new RelayCommand(ExecuteRemoveCamera, CanRemoveCamera);
            _cameras.CollectionChanged += OnCamerasCollectionChanged;
            if (_cameras.Count > 0)
            {
                SelectedCamera = _cameras[0];
            }
        }

        /// <summary>是否只读保护（true 时禁止新增/编辑/删除与保存）。</summary>
        public bool IsReadOnly { get; }

        /// <summary>是否允许编辑（非只读）。</summary>
        public bool IsEditable
        {
            get { return !IsReadOnly; }
        }

        /// <summary>右侧属性表单是否可编辑（非只读且已选中一台相机）。</summary>
        public bool IsEditorEnabled
        {
            get { return IsEditable && SelectedCamera != null; }
        }

        /// <summary>顶部提示文案（只读保护或编辑说明）。</summary>
        public string NoticeText { get; }

        /// <summary>草稿相机列表（独立于宿主原始列表）。</summary>
        public ObservableCollection<CameraRowViewModel> Cameras
        {
            get { return _cameras; }
        }

        /// <summary>相机类型下拉建议值（可自由输入自定义类型）。</summary>
        public IReadOnlyList<string> KindOptions
        {
            get { return KindOptionList; }
        }

        /// <summary>触发模式下拉建议值（可自由输入自定义值）。</summary>
        public IReadOnlyList<string> TriggerModeOptions
        {
            get { return TriggerModeOptionList; }
        }

        /// <summary>新增相机命令（只读时不可执行）。</summary>
        public RelayCommand AddCameraCommand
        {
            get { return _addCameraCommand; }
        }

        /// <summary>删除选中相机命令（只读或未选中时不可执行）。</summary>
        public RelayCommand RemoveCameraCommand
        {
            get { return _removeCameraCommand; }
        }

        /// <summary>当前选中的相机行（用于右侧编辑表单）。</summary>
        public CameraRowViewModel SelectedCamera
        {
            get { return _selectedCamera; }
            set
            {
                if (ReferenceEquals(_selectedCamera, value))
                {
                    return;
                }

                _selectedCamera = value;
                OnPropertyChanged("SelectedCamera");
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
            get { return "共 " + _cameras.Count.ToString(CultureInfo.InvariantCulture) + " 台相机"; }
        }

        /// <summary>新增一台默认相机并选中它；只读时返回 null 并显示拒绝提示。</summary>
        public CameraRowViewModel AddCamera()
        {
            if (IsReadOnly)
            {
                ErrorMessage = ReadOnlyRejectedMessage;
                return null;
            }

            var row = new CameraRowViewModel(null, true);
            row.Id = GenerateUniqueCameraId();
            row.Kind = "GigE";
            _cameras.Add(row);
            SelectedCamera = row;
            ErrorMessage = string.Empty;
            return row;
        }

        /// <summary>
        /// 全量校验并生成提交结果（深拷贝 <see cref="ProjectCameraConfig"/> 列表）。
        /// 校验失败时定位首个出错行并写入 <see cref="ErrorMessage"/>，返回 false 且输出 null。
        /// </summary>
        public bool TryBuildResult(out IReadOnlyList<ProjectCameraConfig> cameras)
        {
            cameras = null;
            if (IsReadOnly)
            {
                ErrorMessage = ReadOnlyRejectedMessage;
                return false;
            }

            var built = new List<ProjectCameraConfig>();
            string firstMessage;
            CameraRowViewModel firstInvalid = ValidateAll(out firstMessage, built);
            if (firstInvalid != null)
            {
                ErrorMessage = "无法保存相机配置：" + firstMessage;
                SelectedCamera = firstInvalid;
                return false;
            }

            ErrorMessage = string.Empty;
            cameras = new ReadOnlyCollection<ProjectCameraConfig>(built);
            return true;
        }

        private bool CanModify()
        {
            return IsEditable;
        }

        private bool CanRemoveCamera()
        {
            return IsEditable && SelectedCamera != null;
        }

        private void ExecuteAddCamera()
        {
            AddCamera();
        }

        private void ExecuteRemoveCamera()
        {
            CameraRowViewModel row = SelectedCamera;
            if (row == null || IsReadOnly)
            {
                return;
            }

            int index = _cameras.IndexOf(row);
            if (index < 0)
            {
                return;
            }

            _cameras.RemoveAt(index);
            SelectedCamera = _cameras.Count == 0 ? null : _cameras[Math.Min(index, _cameras.Count - 1)];
            ErrorMessage = string.Empty;
        }

        private void OnCamerasCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged("ListSummaryText");
        }

        private string GenerateUniqueCameraId()
        {
            int suffix = _cameras.Count + 1;
            while (true)
            {
                string candidate = "camera_" + suffix.ToString(CultureInfo.InvariantCulture);
                bool exists = false;
                foreach (CameraRowViewModel row in _cameras)
                {
                    if (string.Equals((row.Id ?? string.Empty).Trim(), candidate, StringComparison.Ordinal))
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

        private CameraRowViewModel ValidateAll(out string firstMessage, List<ProjectCameraConfig> built)
        {
            firstMessage = string.Empty;
            foreach (CameraRowViewModel row in _cameras)
            {
                row.ClearError();
            }

            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            CameraRowViewModel firstInvalid = null;
            for (int i = 0; i < _cameras.Count; i++)
            {
                CameraRowViewModel row = _cameras[i];
                string id = (row.Id ?? string.Empty).Trim();
                string error = null;
                if (id.Length == 0)
                {
                    error = "相机 ID 不能为空。";
                }
                else if (!seenIds.Add(id))
                {
                    error = "相机 ID 重复：" + id + "（相机 ID 必须唯一，区分大小写）。";
                }

                if (error == null)
                {
                    int index;
                    if (!int.TryParse((row.IndexText ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out index)
                        || index < 0)
                    {
                        error = "序号 index 必须为不小于 0 的整数。";
                    }
                }

                if (error == null)
                {
                    double exposureUs;
                    if (!double.TryParse((row.ExposureUsText ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out exposureUs)
                        || !IsFinite(exposureUs) || exposureUs <= 0.0)
                    {
                        error = "曝光时间 exposureUs 必须为大于 0 的有限数（单位 us）。";
                    }
                }

                if (error == null)
                {
                    double gainDb;
                    if (!double.TryParse((row.GainDbText ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gainDb)
                        || !IsFinite(gainDb) || gainDb < 0.0)
                    {
                        error = "增益 gainDb 必须为不小于 0 的有限数（单位 dB）。";
                    }
                }

                if (error != null)
                {
                    row.SetError(error);
                    if (firstInvalid == null)
                    {
                        firstInvalid = row;
                        firstMessage = "第 " + (i + 1).ToString(CultureInfo.InvariantCulture) + " 台相机：" + error;
                    }

                    continue;
                }

                built.Add(row.ToConfig());
            }

            return firstInvalid;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    /// <summary>
    /// 相机管理单行草稿：持有原始 Settings 深拷贝（用于未知历史键原位保留）与各字段编辑文本；
    /// 仅反映内存草稿，不触碰原始 <see cref="ProjectCameraConfig"/>。
    /// </summary>
    public sealed class CameraRowViewModel : ObservableObject
    {
        private const string DefaultCameraNo = "";
        private const string DefaultIndexText = "0";
        private const string DefaultExposureUsText = "10000";
        private const string DefaultGainDbText = "0";
        private const string DefaultTriggerMode = "Software";

        private readonly bool _isNew;
        private readonly string _originalKind;
        private readonly JObject _originalSettings;
        private readonly string _initialCameraNo;
        private readonly string _initialIndexText;
        private readonly string _initialExposureUsText;
        private readonly string _initialGainDbText;
        private readonly string _initialTriggerMode;
        private readonly string _initialNote;

        private string _id;
        private string _kind;
        private string _cameraNo;
        private string _indexText;
        private string _exposureUsText;
        private string _gainDbText;
        private string _triggerMode;
        private string _note;
        private bool _hasError;
        private string _errorText = string.Empty;

        internal CameraRowViewModel(ProjectCameraConfig config, bool isNew)
        {
            _isNew = isNew || config == null;
            _originalKind = config == null ? null : config.Kind;
            _originalSettings = config == null || config.Settings == null ? null : (JObject)config.Settings.DeepClone();

            JObject sourceSettings = config == null ? null : config.Settings;
            _id = config == null ? string.Empty : (config.Id ?? string.Empty);
            _kind = config == null ? string.Empty : (config.Kind ?? string.Empty);
            _cameraNo = ReadStringSetting(sourceSettings, "cameraNo", DefaultCameraNo);
            _indexText = ReadScalarText(sourceSettings, "index", DefaultIndexText);
            _exposureUsText = ReadScalarText(sourceSettings, "exposureUs", DefaultExposureUsText);
            _gainDbText = ReadScalarText(sourceSettings, "gainDb", DefaultGainDbText);
            _triggerMode = ReadStringSetting(sourceSettings, "triggerMode", DefaultTriggerMode);
            _note = ReadStringSetting(sourceSettings, "note", string.Empty);

            _initialCameraNo = _cameraNo;
            _initialIndexText = _indexText;
            _initialExposureUsText = _exposureUsText;
            _initialGainDbText = _gainDbText;
            _initialTriggerMode = _triggerMode;
            _initialNote = _note;
        }

        /// <summary>相机唯一逻辑 ID（必填、非空唯一）。</summary>
        public string Id
        {
            get { return _id; }
            set
            {
                if (SetProperty(ref _id, value ?? string.Empty))
                {
                    OnPropertyChanged("DisplayName");
                }
            }
        }

        /// <summary>相机类型（GigE / USB3 / FileSimulator / Virtual 或自定义）。</summary>
        public string Kind
        {
            get { return _kind; }
            set
            {
                if (SetProperty(ref _kind, value ?? string.Empty))
                {
                    OnPropertyChanged("KindText");
                }
            }
        }

        /// <summary>关联 Camera 算子的 mCameraNo。</summary>
        public string CameraNo
        {
            get { return _cameraNo; }
            set { SetProperty(ref _cameraNo, value ?? string.Empty); }
        }

        /// <summary>相机序号（非负整数文本）。</summary>
        public string IndexText
        {
            get { return _indexText; }
            set { SetProperty(ref _indexText, value ?? string.Empty); }
        }

        /// <summary>曝光时间文本（us，须为大于 0 的有限数）。</summary>
        public string ExposureUsText
        {
            get { return _exposureUsText; }
            set { SetProperty(ref _exposureUsText, value ?? string.Empty); }
        }

        /// <summary>增益文本（dB，须为不小于 0 的有限数）。</summary>
        public string GainDbText
        {
            get { return _gainDbText; }
            set { SetProperty(ref _gainDbText, value ?? string.Empty); }
        }

        /// <summary>触发模式：Software / Hardware / Continuous。</summary>
        public string TriggerMode
        {
            get { return _triggerMode; }
            set { SetProperty(ref _triggerMode, value ?? string.Empty); }
        }

        /// <summary>备注。</summary>
        public string Note
        {
            get { return _note; }
            set { SetProperty(ref _note, value ?? string.Empty); }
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

        /// <summary>列表显示名（Id 为空时显示占位文案）。</summary>
        public string DisplayName
        {
            get
            {
                string id = (_id ?? string.Empty).Trim();
                return id.Length == 0 ? "(未命名相机)" : id;
            }
        }

        /// <summary>列表副标题（类型或未指定类型）。</summary>
        public string KindText
        {
            get
            {
                string kind = (_kind ?? string.Empty).Trim();
                return kind.Length == 0 ? "未指定类型" : kind;
            }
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

        /// <summary>生成全新深拷贝 <see cref="ProjectCameraConfig"/> 草稿（未知 Settings 键原位保留）。</summary>
        public ProjectCameraConfig ToConfig()
        {
            string id = (_id ?? string.Empty).Trim();
            string kindText = (_kind ?? string.Empty).Trim();

            JObject settings = null;
            if (_originalSettings != null)
            {
                settings = (JObject)_originalSettings.DeepClone();
            }

            string cameraNo = _cameraNo ?? string.Empty;
            string indexText = (_indexText ?? string.Empty).Trim();
            string exposureText = (_exposureUsText ?? string.Empty).Trim();
            string gainText = (_gainDbText ?? string.Empty).Trim();
            string triggerMode = (_triggerMode ?? string.Empty).Trim();
            string note = _note ?? string.Empty;

            bool hasSettingEdited = !string.Equals(cameraNo, _initialCameraNo, StringComparison.Ordinal)
                || !string.Equals(indexText, _initialIndexText, StringComparison.Ordinal)
                || !string.Equals(exposureText, _initialExposureUsText, StringComparison.Ordinal)
                || !string.Equals(gainText, _initialGainDbText, StringComparison.Ordinal)
                || !string.Equals(triggerMode, _initialTriggerMode, StringComparison.Ordinal)
                || !string.Equals(note, _initialNote, StringComparison.Ordinal);

            if (_isNew || settings != null || hasSettingEdited)
            {
                if (settings == null)
                {
                    settings = new JObject();
                }

                if (_isNew || HasOriginalKey("cameraNo") || !string.Equals(cameraNo, _initialCameraNo, StringComparison.Ordinal))
                {
                    settings["cameraNo"] = cameraNo;
                }

                int index;
                int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
                if (_isNew || HasOriginalKey("index") || !string.Equals(indexText, _initialIndexText, StringComparison.Ordinal))
                {
                    settings["index"] = index;
                }

                double exposureUs;
                double.TryParse(exposureText, NumberStyles.Float, CultureInfo.InvariantCulture, out exposureUs);
                if (_isNew || HasOriginalKey("exposureUs") || !string.Equals(exposureText, _initialExposureUsText, StringComparison.Ordinal))
                {
                    settings["exposureUs"] = exposureUs;
                }

                double gainDb;
                double.TryParse(gainText, NumberStyles.Float, CultureInfo.InvariantCulture, out gainDb);
                if (_isNew || HasOriginalKey("gainDb") || !string.Equals(gainText, _initialGainDbText, StringComparison.Ordinal))
                {
                    settings["gainDb"] = gainDb;
                }

                if (_isNew || HasOriginalKey("triggerMode") || !string.Equals(triggerMode, _initialTriggerMode, StringComparison.Ordinal))
                {
                    settings["triggerMode"] = triggerMode;
                }

                if (_isNew || HasOriginalKey("note") || !string.Equals(note, _initialNote, StringComparison.Ordinal))
                {
                    settings["note"] = note;
                }
            }

            string kind;
            if (_isNew)
            {
                kind = kindText.Length == 0 ? null : kindText;
            }
            else if (!string.Equals(kindText, _originalKind ?? string.Empty, StringComparison.Ordinal))
            {
                kind = kindText;
            }
            else
            {
                kind = _originalKind;
            }

            return new ProjectCameraConfig
            {
                Id = id,
                Kind = kind,
                Settings = settings
            };
        }

        private bool HasOriginalKey(string key)
        {
            JToken token;
            return _originalSettings != null && _originalSettings.TryGetValue(key, out token) && token != null;
        }

        private static string ReadStringSetting(JObject settings, string key, string fallback)
        {
            if (settings == null)
            {
                return fallback;
            }

            JToken token;
            if (!settings.TryGetValue(key, out token))
            {
                return fallback;
            }

            JValue value = token as JValue;
            if (value == null)
            {
                return fallback;
            }

            if (value.Type == JTokenType.String)
            {
                return (string)value.Value ?? string.Empty;
            }

            if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float || value.Type == JTokenType.Boolean)
            {
                return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            return fallback;
        }

        private static string ReadScalarText(JObject settings, string key, string fallback)
        {
            if (settings == null)
            {
                return fallback;
            }

            JToken token;
            if (!settings.TryGetValue(key, out token))
            {
                return fallback;
            }

            JValue value = token as JValue;
            if (value == null)
            {
                return fallback;
            }

            if (value.Type == JTokenType.String)
            {
                return (string)value.Value ?? string.Empty;
            }

            if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float)
            {
                return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? fallback;
            }

            return fallback;
        }
    }
}
