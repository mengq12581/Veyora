using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

using CommunityToolkit.Mvvm.Input;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Platform.FlowAdapters;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.Wpf.Editors.Camera
{
    /// <summary>
    /// Camera 节点参数编辑器（2 页签：basic 采集源与路径 / device 相机参数与标定链接）：
    /// 只读绑定 <see cref="NodeParameterBinder"/> 规范键（mImageSource、mImagePath、mFilePath、mCameraNo、mForRead、
    /// index、mScreen、mShowHText、mLikeDistCal、mLikeMeasCal，以及可选硬件扩展键 mExposureUs/mGainDb）；
    /// 未展示的历史键原位保留；可选硬件键仅在原节点已存在或用户改动后才写入草稿。
    /// 编辑器仅在独立草稿上读写，绝不直接接触磁盘工程或主文档。
    /// </summary>
    public sealed class CameraOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        /// <summary>默认图像来源值。</summary>
        public const string DefaultImageSource = "指定图像";

        /// <summary>指定图像（离线单图）来源值。</summary>
        public const string ImageSourceSpecifiedImage = "指定图像";

        /// <summary>文件目录（离线目录）来源值。</summary>
        public const string ImageSourceDirectory = "文件目录";

        /// <summary>旧工程“未配置链接”占位文本。</summary>
        public const string LinkSentinel = "数据链接";

        private const string LinkSentinelAlternate = "链接数据";
        private const string DefaultCameraNo = "None";
        private const string DefaultExposureUsText = "10000";
        private const string DefaultGainDbText = "0";

        private static readonly IReadOnlyList<DataLinkCandidate> EmptyCandidates =
            new ReadOnlyCollection<DataLinkCandidate>(new List<DataLinkCandidate>());

        private readonly OperatorEditorContext _context;
        private readonly Func<string, string> _pickImageFile;
        private readonly Func<string, string> _pickFolder;
        private readonly ObservableCollection<string> _imageSourceOptions;
        private readonly IReadOnlyList<DataLinkCandidate> _distCalCandidates;
        private readonly IReadOnlyList<DataLinkCandidate> _measCalCandidates;
        private readonly Dictionary<string, OperatorEditorValidationIssue> _fieldErrors =
            new Dictionary<string, OperatorEditorValidationIssue>(StringComparer.Ordinal);
        private readonly RelayCommand _pickImageFileCommand;
        private readonly RelayCommand _pickFolderCommand;
        private readonly CameraOperatorEditorView _basicView;
        private readonly CameraOperatorEditorView _deviceView;
        private readonly IReadOnlyList<OperatorEditorTabDescriptor> _tabs;

        private bool _loading;
        private bool _disposed;

        private string _imageSource = DefaultImageSource;
        private string _imagePath = string.Empty;
        private string _filePath = string.Empty;
        private string _cameraNo = DefaultCameraNo;
        private bool _forRead = true;
        private string _indexText = "0";
        private string _screenText = "0";
        private bool _showHText;
        private ParameterValueMode _distCalMode = ParameterValueMode.Literal;
        private string _distCalLiteralText = string.Empty;
        private string _distCalLinkExpression = string.Empty;
        private string _distCalUnconfigured = LinkSentinel;
        private ParameterValueMode _measCalMode = ParameterValueMode.Literal;
        private string _measCalLiteralText = string.Empty;
        private string _measCalLinkExpression = string.Empty;
        private string _measCalUnconfigured = LinkSentinel;
        private string _exposureUsText = DefaultExposureUsText;
        private string _gainDbText = DefaultGainDbText;
        private bool _exposurePresent;
        private bool _gainPresent;
        private bool _exposureTouched;
        private bool _gainTouched;
        private long _lastTrialGenerationId;
        private StudioNodeRunState _lastTrialNodeState = StudioNodeRunState.NotRun;
        private string _lastTrialMessage = string.Empty;
        private string _trialStatusText = "尚未试算";

        /// <summary>初始化 Camera 编辑器视图模型并按上下文草稿加载参数。</summary>
        public CameraOperatorEditorViewModel(
            OperatorEditorContext context,
            Func<string, string> pickImageFile = null,
            Func<string, string> pickFolder = null)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _pickImageFile = pickImageFile;
            _pickFolder = pickFolder;

            _imageSourceOptions = new ObservableCollection<string>
            {
                ImageSourceSpecifiedImage,
                ImageSourceDirectory,
                "离线占位",
                "相机"
            };
            _distCalCandidates = ResolveCandidates("mLikeDistCal");
            _measCalCandidates = ResolveCandidates("mLikeMeasCal");
            _pickImageFileCommand = new RelayCommand(ExecutePickImageFile, CanPickImageFile);
            _pickFolderCommand = new RelayCommand(ExecutePickFolder, CanPickFolder);

            LoadFromDraft(_context.DraftNode);

            _basicView = new CameraOperatorEditorView();
            _basicView.Initialize(this, "basic");
            _deviceView = new CameraOperatorEditorView();
            _deviceView.Initialize(this, "device");
            _tabs = new ReadOnlyCollection<OperatorEditorTabDescriptor>(new List<OperatorEditorTabDescriptor>
            {
                new OperatorEditorTabDescriptor("basic", "基本参数", _basicView),
                new OperatorEditorTabDescriptor("device", "设备与标定", _deviceView)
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

        /// <summary>可选的图像来源候选项（保留草稿中已有但未登记的自定义来源值）。</summary>
        public ObservableCollection<string> ImageSourceOptions
        {
            get { return _imageSourceOptions; }
        }

        /// <summary>图像来源（mImageSource）。</summary>
        public string ImageSource
        {
            get { return _imageSource; }
            set
            {
                string normalized = (value ?? string.Empty).Trim();
                if (string.Equals(_imageSource, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _imageSource = normalized;
                OnPropertyChanged(nameof(ImageSource));
                OnPropertyChanged(nameof(IsImagePathEditable));
                OnPropertyChanged(nameof(IsFilePathEditable));
                _pickImageFileCommand.NotifyCanExecuteChanged();
                _pickFolderCommand.NotifyCanExecuteChanged();
                OnFieldEdited("mImageSource");
            }
        }

        /// <summary>离线图像路径（mImagePath，指定图像模式下必填）。</summary>
        public string ImagePath
        {
            get { return _imagePath; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_imagePath, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _imagePath = normalized;
                OnPropertyChanged(nameof(ImagePath));
                OnFieldEdited("mImagePath");
            }
        }

        /// <summary>离线文件目录路径（mFilePath，文件目录模式下必填）。</summary>
        public string FilePath
        {
            get { return _filePath; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_filePath, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _filePath = normalized;
                OnPropertyChanged(nameof(FilePath));
                OnFieldEdited("mFilePath");
            }
        }

        /// <summary>相机编号/标识（mCameraNo）。</summary>
        public string CameraNo
        {
            get { return _cameraNo; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_cameraNo, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _cameraNo = normalized;
                OnPropertyChanged(nameof(CameraNo));
                OnFieldEdited("mCameraNo");
            }
        }

        /// <summary>文件目录模式下是否循环读图（mForRead）。</summary>
        public bool ForRead
        {
            get { return _forRead; }
            set
            {
                if (_forRead == value)
                {
                    return;
                }

                _forRead = value;
                OnPropertyChanged(nameof(ForRead));
                OnFieldEdited("mForRead");
            }
        }

        /// <summary>相机/序列索引文本（index，范围 &gt;= 0）。</summary>
        public string IndexText
        {
            get { return _indexText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_indexText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _indexText = normalized;
                OnPropertyChanged(nameof(IndexText));
                OnFieldEdited("index");
            }
        }

        /// <summary>显示窗口槽位文本（mScreen，范围 &gt;= 0）。</summary>
        public string ScreenText
        {
            get { return _screenText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_screenText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _screenText = normalized;
                OnPropertyChanged(nameof(ScreenText));
                OnFieldEdited("mScreen");
            }
        }

        /// <summary>是否显示叠加文字（mShowHText）。</summary>
        public bool ShowHText
        {
            get { return _showHText; }
            set
            {
                if (_showHText == value)
                {
                    return;
                }

                _showHText = value;
                OnPropertyChanged(nameof(ShowHText));
                OnFieldEdited("mShowHText");
            }
        }

        /// <summary>畸变标定链接模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode DistCalMode
        {
            get { return _distCalMode; }
            set
            {
                if (_distCalMode == value)
                {
                    return;
                }

                _distCalMode = value;
                OnPropertyChanged(nameof(DistCalMode));
                OnFieldEdited("mLikeDistCal");
            }
        }

        /// <summary>畸变标定链接直接值槽位文本。</summary>
        public string DistCalLiteralText
        {
            get { return _distCalLiteralText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_distCalLiteralText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _distCalLiteralText = normalized;
                OnPropertyChanged(nameof(DistCalLiteralText));
                OnFieldEdited("mLikeDistCal");
            }
        }

        /// <summary>畸变标定引用链接表达式（mLikeDistCal）。</summary>
        public string DistCalLinkExpression
        {
            get { return _distCalLinkExpression; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_distCalLinkExpression, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _distCalLinkExpression = normalized;
                OnPropertyChanged(nameof(DistCalLinkExpression));
                OnFieldEdited("mLikeDistCal");
            }
        }

        /// <summary>畸变标定链接候选项。</summary>
        public IReadOnlyList<DataLinkCandidate> DistCalCandidates
        {
            get { return _distCalCandidates; }
        }

        /// <summary>测量标定链接模式（直接值 / 引用链接）。</summary>
        public ParameterValueMode MeasCalMode
        {
            get { return _measCalMode; }
            set
            {
                if (_measCalMode == value)
                {
                    return;
                }

                _measCalMode = value;
                OnPropertyChanged(nameof(MeasCalMode));
                OnFieldEdited("mLikeMeasCal");
            }
        }

        /// <summary>测量标定链接直接值槽位文本。</summary>
        public string MeasCalLiteralText
        {
            get { return _measCalLiteralText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_measCalLiteralText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _measCalLiteralText = normalized;
                OnPropertyChanged(nameof(MeasCalLiteralText));
                OnFieldEdited("mLikeMeasCal");
            }
        }

        /// <summary>测量标定引用链接表达式（mLikeMeasCal）。</summary>
        public string MeasCalLinkExpression
        {
            get { return _measCalLinkExpression; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_measCalLinkExpression, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _measCalLinkExpression = normalized;
                OnPropertyChanged(nameof(MeasCalLinkExpression));
                OnFieldEdited("mLikeMeasCal");
            }
        }

        /// <summary>测量标定链接候选项。</summary>
        public IReadOnlyList<DataLinkCandidate> MeasCalCandidates
        {
            get { return _measCalCandidates; }
        }

        /// <summary>可选曝光时间文本（mExposureUs，单位 us，&gt; 0）。</summary>
        public string ExposureUsText
        {
            get { return _exposureUsText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_exposureUsText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _exposureUsText = normalized;
                _exposureTouched = true;
                OnPropertyChanged(nameof(ExposureUsText));
                OnFieldEdited("mExposureUs");
            }
        }

        /// <summary>可选增益文本（mGainDb，单位 dB，&gt;= 0）。</summary>
        public string GainDbText
        {
            get { return _gainDbText; }
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_gainDbText, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                _gainDbText = normalized;
                _gainTouched = true;
                OnPropertyChanged(nameof(GainDbText));
                OnFieldEdited("mGainDb");
            }
        }

        /// <summary>图像路径输入是否可编辑：仅“指定图像”来源且非只读时启用。</summary>
        public bool IsImagePathEditable
        {
            get { return IsEditable && string.Equals(_imageSource, ImageSourceSpecifiedImage, StringComparison.Ordinal); }
        }

        /// <summary>文件目录输入是否可编辑：仅“文件目录”来源且非只读时启用。</summary>
        public bool IsFilePathEditable
        {
            get { return IsEditable && string.Equals(_imageSource, ImageSourceDirectory, StringComparison.Ordinal); }
        }

        /// <summary>选择离线图像文件命令（只读、无注入委托或来源不匹配时不可用）。</summary>
        public RelayCommand PickImageFileCommand
        {
            get { return _pickImageFileCommand; }
        }

        /// <summary>选择离线文件目录命令（只读、无注入委托或来源不匹配时不可用）。</summary>
        public RelayCommand PickFolderCommand
        {
            get { return _pickFolderCommand; }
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

        /// <inheritdoc />
        public OperatorEditorValidationSummary ValidateAndSyncToDraft(ProjectNode draftNode)
        {
            ThrowIfDisposed();
            if (draftNode == null)
            {
                throw new ArgumentNullException(nameof(draftNode));
            }

            var issues = new List<OperatorEditorValidationIssue>();
            string source = (_imageSource ?? string.Empty).Trim();
            if (source.Length == 0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mImageSource", "basic", "CAMERA_SOURCE_REQUIRED", "图像来源不能为空。"));
            }
            else if (string.Equals(source, ImageSourceSpecifiedImage, StringComparison.Ordinal))
            {
                string imagePath = (_imagePath ?? string.Empty).Trim();
                if (imagePath.Length == 0)
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        "mImagePath", "basic", "CAMERA_IMAGE_PATH_REQUIRED", "指定图像模式下必须填写图像路径。"));
                }
                else
                {
                    string pathError = ValidatePath(imagePath, "图像路径");
                    if (pathError != null)
                    {
                        issues.Add(OperatorEditorValidationIssue.Error(
                            "mImagePath", "basic", "CAMERA_IMAGE_PATH_INVALID", pathError));
                    }
                }
            }
            else if (string.Equals(source, ImageSourceDirectory, StringComparison.Ordinal))
            {
                string directory = (_filePath ?? string.Empty).Trim();
                if (directory.Length == 0)
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        "mFilePath", "basic", "CAMERA_DIRECTORY_REQUIRED", "文件目录模式下必须填写目录路径。"));
                }
                else
                {
                    string pathError = ValidatePath(directory, "目录路径");
                    if (pathError != null)
                    {
                        issues.Add(OperatorEditorValidationIssue.Error(
                            "mFilePath", "basic", "CAMERA_DIRECTORY_INVALID", pathError));
                    }
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(_imagePath))
                {
                    string pathError = ValidatePath(_imagePath.Trim(), "图像路径");
                    if (pathError != null)
                    {
                        issues.Add(OperatorEditorValidationIssue.Error(
                            "mImagePath", "basic", "CAMERA_IMAGE_PATH_INVALID", pathError));
                    }
                }

                if (!string.IsNullOrWhiteSpace(_filePath))
                {
                    string pathError = ValidatePath(_filePath.Trim(), "目录路径");
                    if (pathError != null)
                    {
                        issues.Add(OperatorEditorValidationIssue.Error(
                            "mFilePath", "basic", "CAMERA_DIRECTORY_INVALID", pathError));
                    }
                }
            }

            int index;
            if (!TryParseNonNegativeInt(_indexText, out index))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "index", "device", "CAMERA_INDEX_INVALID", "相机索引必须为大于等于 0 的整数。"));
            }

            int screen;
            if (!TryParseNonNegativeInt(_screenText, out screen))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    "mScreen", "device", "CAMERA_SCREEN_INVALID", "显示窗口槽位必须为大于等于 0 的整数。"));
            }

            if (_exposurePresent || _exposureTouched)
            {
                double exposure;
                if (!TryParseDouble(_exposureUsText, out exposure) || !IsFinite(exposure) || exposure <= 0.0)
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        "mExposureUs", "device", "CAMERA_EXPOSURE_INVALID", "曝光时间必须为大于 0 的有限数值（us）。"));
                }
            }

            if (_gainPresent || _gainTouched)
            {
                double gain;
                if (!TryParseDouble(_gainDbText, out gain) || !IsFinite(gain) || gain < 0.0)
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        "mGainDb", "device", "CAMERA_GAIN_INVALID", "增益必须为大于等于 0 的有限数值（dB）。"));
                }
            }

            ValidateLinkField(
                _distCalMode, _distCalLinkExpression, "mLikeDistCal", "CAMERA_DIST_CAL_LINK_INVALID", "畸变标定链接", issues);
            ValidateLinkField(
                _measCalMode, _measCalLinkExpression, "mLikeMeasCal", "CAMERA_MEAS_CAL_LINK_INVALID", "测量标定链接", issues);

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
                SyncToDraft(draftNode);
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
            _trialStatusText = DescribeTrialState(trialSnapshot.NodeState, _lastTrialMessage);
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

            if (string.Equals(tabKey, "device", StringComparison.Ordinal))
            {
                return _deviceView.TryFocusField(fieldKey);
            }

            return _basicView.TryFocusField(fieldKey) || _deviceView.TryFocusField(fieldKey);
        }

        /// <summary>释放编辑器；重复调用幂等安全。</summary>
        public void Dispose()
        {
            _disposed = true;
            _fieldErrors.Clear();
        }

        private void ExecutePickImageFile()
        {
            if (!CanPickImageFile())
            {
                return;
            }

            string picked = _pickImageFile(_imagePath);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                ImagePath = picked.Trim();
            }
        }

        private bool CanPickImageFile()
        {
            return IsEditable
                && _pickImageFile != null
                && string.Equals(_imageSource, ImageSourceSpecifiedImage, StringComparison.Ordinal);
        }

        private void ExecutePickFolder()
        {
            if (!CanPickFolder())
            {
                return;
            }

            string picked = _pickFolder(_filePath);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                FilePath = picked.Trim();
            }
        }

        private bool CanPickFolder()
        {
            return IsEditable
                && _pickFolder != null
                && string.Equals(_imageSource, ImageSourceDirectory, StringComparison.Ordinal);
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
                Trace.TraceWarning("解析 Camera 编辑器选源候选失败：{0}", ex.Message);
                return EmptyCandidates;
            }
        }

        private void LoadFromDraft(ProjectNode draftNode)
        {
            _loading = true;
            try
            {
                JObject parameters = draftNode != null ? draftNode.Parameters : null;

                string source = ReadString(parameters, "mImageSource", DefaultImageSource) ?? DefaultImageSource;
                source = source.Trim();
                if (source.Length > 0 && !_imageSourceOptions.Contains(source))
                {
                    _imageSourceOptions.Add(source);
                }

                _imageSource = source;
                _imagePath = ReadString(parameters, "mImagePath", string.Empty) ?? string.Empty;
                _filePath = ReadString(parameters, "mFilePath", string.Empty) ?? string.Empty;
                _cameraNo = ReadString(parameters, "mCameraNo", DefaultCameraNo) ?? DefaultCameraNo;
                _forRead = ReadBool(parameters, "mForRead", true);
                _indexText = ReadNumberText(parameters, "index", "0");
                _screenText = ReadNumberText(parameters, "mScreen", "0");
                _showHText = ReadBool(parameters, "mShowHText", false);

                string distRaw = ReadString(parameters, "mLikeDistCal", LinkSentinel) ?? LinkSentinel;
                LoadLinkField(
                    distRaw,
                    out _distCalMode,
                    out _distCalLiteralText,
                    out _distCalLinkExpression,
                    out _distCalUnconfigured);
                string measRaw = ReadString(parameters, "mLikeMeasCal", LinkSentinel) ?? LinkSentinel;
                LoadLinkField(
                    measRaw,
                    out _measCalMode,
                    out _measCalLiteralText,
                    out _measCalLinkExpression,
                    out _measCalUnconfigured);

                _exposurePresent = HasValue(parameters, "mExposureUs");
                _exposureTouched = false;
                _exposureUsText = _exposurePresent
                    ? ReadNumberText(parameters, "mExposureUs", DefaultExposureUsText)
                    : DefaultExposureUsText;
                _gainPresent = HasValue(parameters, "mGainDb");
                _gainTouched = false;
                _gainDbText = _gainPresent
                    ? ReadNumberText(parameters, "mGainDb", DefaultGainDbText)
                    : DefaultGainDbText;
            }
            finally
            {
                _loading = false;
            }
        }

        private void OnFieldEdited(string fieldKey)
        {
            if (_loading || _disposed)
            {
                return;
            }

            if (_fieldErrors.Remove(fieldKey))
            {
                ApplyErrorsToViews();
            }

            if (_context.DraftNode != null)
            {
                SyncToDraft(_context.DraftNode);
            }

            _context.NotifyDraftMutated();
        }

        private void SyncToDraft(ProjectNode draftNode)
        {
            if (draftNode == null)
            {
                return;
            }

            JObject parameters = draftNode.Parameters;
            if (parameters == null)
            {
                parameters = new JObject();
                draftNode.Parameters = parameters;
            }

            parameters["mImageSource"] = _imageSource ?? string.Empty;
            parameters["mImagePath"] = _imagePath ?? string.Empty;
            parameters["mFilePath"] = _filePath ?? string.Empty;
            parameters["mCameraNo"] = _cameraNo ?? string.Empty;
            parameters["mForRead"] = _forRead;
            int index;
            if (TryParseInt(_indexText, out index))
            {
                parameters["index"] = index;
            }

            int screen;
            if (TryParseInt(_screenText, out screen))
            {
                parameters["mScreen"] = screen;
            }

            parameters["mShowHText"] = _showHText;
            parameters["mLikeDistCal"] = EffectiveLinkValue(
                _distCalMode, _distCalLiteralText, _distCalLinkExpression, _distCalUnconfigured);
            parameters["mLikeMeasCal"] = EffectiveLinkValue(
                _measCalMode, _measCalLiteralText, _measCalLinkExpression, _measCalUnconfigured);

            double exposure;
            if ((_exposurePresent || _exposureTouched) && TryParseDouble(_exposureUsText, out exposure))
            {
                parameters["mExposureUs"] = exposure;
            }

            double gain;
            if ((_gainPresent || _gainTouched) && TryParseDouble(_gainDbText, out gain))
            {
                parameters["mGainDb"] = gain;
            }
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
            _deviceView.ApplyValidation(messages);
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
                throw new ObjectDisposedException(nameof(CameraOperatorEditorViewModel));
            }
        }

        private static void ValidateLinkField(
            ParameterValueMode mode,
            string linkExpression,
            string fieldKey,
            string errorCode,
            string label,
            List<OperatorEditorValidationIssue> issues)
        {
            if (mode != ParameterValueMode.Link)
            {
                return;
            }

            string expression = (linkExpression ?? string.Empty).Trim();
            if (expression.Length == 0 || IsLinkSentinel(expression))
            {
                return;
            }

            string nodeName;
            string portName;
            bool isVariable;
            if (!DataLinkCandidate.TryParseExpression(expression, out nodeName, out portName, out isVariable))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    fieldKey, "device", errorCode, label + "格式无效（应为 节点:端口、@节点ID:端口 或 $变量）。"));
            }
        }

        private static string ValidatePath(string path, string label)
        {
            string resolved;
            string error;
            if (PlatformFlowHelpers.TryResolvePath(path, null, out resolved, out error))
            {
                return null;
            }

            return label + "格式无效：" + (string.IsNullOrWhiteSpace(error) ? path : error);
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

        private static void LoadLinkField(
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

            string nodeName;
            string portName;
            bool isVariable;
            if (DataLinkCandidate.TryParseExpression(text, out nodeName, out portName, out isVariable))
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

        private static string DescribeTrialState(StudioNodeRunState state, string message)
        {
            switch (state)
            {
                case StudioNodeRunState.Ok:
                    return "试算成功：图像采集正常。";
                case StudioNodeRunState.Canceled:
                    return "试算已取消。";
                case StudioNodeRunState.Skipped:
                    return "试算未执行：节点已跳过。";
                case StudioNodeRunState.Disabled:
                    return "试算未执行：节点已禁用。";
                default:
                    return string.IsNullOrWhiteSpace(message) ? "试算失败。" : "试算失败：" + message;
            }
        }

        private static bool IsLinkSentinel(string text)
        {
            string trimmed = (text ?? string.Empty).Trim();
            return string.Equals(trimmed, LinkSentinel, StringComparison.Ordinal)
                || string.Equals(trimmed, LinkSentinelAlternate, StringComparison.Ordinal);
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
            JToken token;
            if (!HasValue(parameters, key))
            {
                return fallback;
            }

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

        private static string ReadNumberText(JObject parameters, string key, string fallback)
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

        private static bool TryParseInt(string text, out int value)
        {
            return int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseNonNegativeInt(string text, out int value)
        {
            return TryParseInt(text, out value) && value >= 0;
        }

        private static bool TryParseDouble(string text, out double value)
        {
            return double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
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
