using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Threading;
using System.Windows.Input;

using Newtonsoft.Json.Linq;

using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform.FlowAdapters;
using Veyora.Studio.Wpf.Debugging;

namespace Veyora.Studio.Wpf.Editors.Matching
{
    /// <summary>
    /// 模板匹配参数键名与 JSON 读写辅助（严格对齐 NodeParameterBinder.BindMatching 与计划 §2.2）。
    /// </summary>
    internal static class MatchingParameterKeys
    {
        internal const string TabBasic = "basic";
        internal const string TabRun = "run";
        internal const string TabDisplay = "display";

        internal const string ModelTypeShape = "形状模板";
        internal const string ModelTypeGray = "灰度模板";

        internal const string KeyImages = "mImages";
        internal const string KeyModelType = "mModelType";
        internal const string KeyModeCoord = "mModeCoord";
        internal const string KeyModeCoordLocked = "mModeCoordLocked";
        internal const string KeyRoiList = "mRoiList";
        internal const string KeyMinScore = "mMinScore";
        internal const string KeyMathNumb = "mMathNumb";
        internal const string KeyMaxOverl = "mMaxOverl";
        internal const string KeyGreedDeg = "mGreedDeg";
        internal const string KeyStarPhi = "mStarPhi";
        internal const string KeyOverPhi = "mOverPhi";
        internal const string KeyMinScale = "mMinScale";
        internal const string KeyMaxScale = "mMaxScale";
        internal const string KeyStarLevels = "mStarLevels";
        internal const string KeyOverLevels = "mOverLevels";
        internal const string KeyMinLenght = "mMinLenght";
        internal const string KeySubPixel = "mSubPixel";
        internal const string KeyThreshold = "mThreshold";
        internal const string KeyDisplayOverlay = "mDisplayOverlay";

        internal const string DefaultSubPixel = "least_squares";
        internal const string DefaultOkColorHex = "#4DB07A";
        internal const string DefaultNgColorHex = "#E0665C";
        internal const double DefaultLineWidthPx = 1.5;
        internal const double DefaultFontSizePt = 10.0;

        internal static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        internal static bool IsSupportedModelType(string modelType)
        {
            string trimmed = (modelType ?? string.Empty).Trim();
            return string.Equals(trimmed, ModelTypeShape, StringComparison.Ordinal)
                || string.Equals(trimmed, ModelTypeGray, StringComparison.Ordinal);
        }

        internal static string NormalizeModelType(string modelType)
        {
            if (string.IsNullOrWhiteSpace(modelType))
            {
                return ModelTypeShape;
            }

            string trimmed = modelType.Trim();
            if (string.Equals(trimmed, ModelTypeGray, StringComparison.Ordinal)
                || string.Equals(trimmed, "NCC", StringComparison.OrdinalIgnoreCase))
            {
                return ModelTypeGray;
            }

            if (string.Equals(trimmed, ModelTypeShape, StringComparison.Ordinal)
                || string.Equals(trimmed, "Shape", StringComparison.OrdinalIgnoreCase))
            {
                return ModelTypeShape;
            }

            return trimmed;
        }

        internal static MatchingModelKind ResolveModelKind(string modelType)
        {
            return string.Equals(NormalizeModelType(modelType), ModelTypeGray, StringComparison.Ordinal)
                ? MatchingModelKind.Ncc
                : MatchingModelKind.Shape;
        }

        internal static string ResolveModelExtension(string modelType)
        {
            return string.Equals(NormalizeModelType(modelType), ModelTypeGray, StringComparison.Ordinal)
                ? ".ncm"
                : ".shm";
        }

        internal static string ReadString(JObject obj, string key, string fallback)
        {
            return ReadStringAny(obj, new[] { key }, fallback);
        }

        internal static string ReadStringAny(JObject obj, string[] keys, string fallback)
        {
            if (obj == null || keys == null)
            {
                return fallback;
            }

            for (int i = 0; i < keys.Length; i++)
            {
                JToken token = obj[keys[i]];
                if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                {
                    continue;
                }

                var value = token as JValue;
                if (value != null)
                {
                    if (value.Value == null)
                    {
                        return fallback;
                    }

                    return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? fallback;
                }

                return token.ToString();
            }

            return fallback;
        }

        internal static double ReadDouble(JObject obj, string key, double fallback)
        {
            return ReadDoubleAny(obj, new[] { key }, fallback);
        }

        internal static double ReadDoubleAny(JObject obj, string[] keys, double fallback)
        {
            if (obj == null || keys == null)
            {
                return fallback;
            }

            for (int i = 0; i < keys.Length; i++)
            {
                JToken token = obj[keys[i]];
                if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                {
                    continue;
                }

                var value = token as JValue;
                if (value == null || value.Value == null)
                {
                    continue;
                }

                try
                {
                    return Convert.ToDouble(value.Value, CultureInfo.InvariantCulture);
                }
                catch (Exception ex) when (ex is FormatException || ex is InvalidCastException || ex is OverflowException)
                {
                    Trace.TraceWarning("读取数值参数 {0} 失败，回退默认值：{1}", keys[i], ex.Message);
                    return fallback;
                }
            }

            return fallback;
        }

        internal static int ReadInt(JObject obj, string key, int fallback)
        {
            return ReadIntAny(obj, new[] { key }, fallback);
        }

        internal static int ReadIntAny(JObject obj, string[] keys, int fallback)
        {
            if (obj == null || keys == null)
            {
                return fallback;
            }

            for (int i = 0; i < keys.Length; i++)
            {
                JToken token = obj[keys[i]];
                if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
                {
                    continue;
                }

                var value = token as JValue;
                if (value == null || value.Value == null)
                {
                    continue;
                }

                try
                {
                    return Convert.ToInt32(value.Value, CultureInfo.InvariantCulture);
                }
                catch (Exception ex) when (ex is FormatException || ex is InvalidCastException || ex is OverflowException)
                {
                    Trace.TraceWarning("读取整数参数 {0} 失败，回退默认值：{1}", keys[i], ex.Message);
                    return fallback;
                }
            }

            return fallback;
        }

        internal static bool ReadBool(JObject obj, string key, bool fallback)
        {
            if (obj == null)
            {
                return fallback;
            }

            JToken token = obj[key];
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return fallback;
            }

            var value = token as JValue;
            if (value != null && value.Value is bool)
            {
                return (bool)value.Value;
            }

            return fallback;
        }

        internal static bool IsValidColorHex(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string trimmed = text.Trim();
            if (!trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                return false;
            }

            int length = trimmed.Length;
            if (length != 7 && length != 9)
            {
                return false;
            }

            for (int i = 1; i < length; i++)
            {
                char c = trimmed[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex)
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool IsUnconfiguredLink(string link)
        {
            if (string.IsNullOrWhiteSpace(link))
            {
                return true;
            }

            string trimmed = link.Trim();
            return string.Equals(trimmed, "数据链接", StringComparison.Ordinal)
                || string.Equals(trimmed, "链接数据", StringComparison.Ordinal);
        }

        internal static JProperty FindSearchRoiProperty(JObject roiList, string nodeName)
        {
            if (roiList == null)
            {
                return null;
            }

            string preferred = (nodeName ?? string.Empty) + "Search";
            JProperty exact = FindRoiPropertyBySuffix(roiList, preferred, true);
            if (exact != null)
            {
                return exact;
            }

            JProperty suffix = FindRoiPropertyBySuffix(roiList, "Search", false);
            if (suffix != null)
            {
                return suffix;
            }

            foreach (JProperty property in roiList.Properties())
            {
                if (property.Value is JObject)
                {
                    return property;
                }
            }

            return null;
        }

        internal static JProperty FindTemplateRoiProperty(JObject roiList, string nodeName)
        {
            if (roiList == null)
            {
                return null;
            }

            string name = nodeName ?? string.Empty;
            JProperty legacy = FindRoiPropertyBySuffix(roiList, name + "Templet", true);
            if (legacy != null)
            {
                return legacy;
            }

            JProperty modern = FindRoiPropertyBySuffix(roiList, name + "Template", true);
            if (modern != null)
            {
                return modern;
            }

            JProperty legacySuffix = FindRoiPropertyBySuffix(roiList, "Templet", false);
            if (legacySuffix != null)
            {
                return legacySuffix;
            }

            JProperty modernSuffix = FindRoiPropertyBySuffix(roiList, "Template", false);
            if (modernSuffix != null)
            {
                return modernSuffix;
            }

            return null;
        }

        private static JProperty FindRoiPropertyBySuffix(JObject roiList, string candidate, bool exactMatch)
        {
            foreach (JProperty property in roiList.Properties())
            {
                if (!(property.Value is JObject))
                {
                    continue;
                }

                bool match = exactMatch
                    ? string.Equals(property.Name, candidate, StringComparison.OrdinalIgnoreCase)
                    : property.Name.EndsWith(candidate, StringComparison.OrdinalIgnoreCase);
                if (match)
                {
                    return property;
                }
            }

            return null;
        }

        internal static string BuildSearchRoiKey(string nodeName)
        {
            return (nodeName ?? string.Empty) + "Search";
        }

        /// <summary>
        /// 规范训练 ROI 键：沿用旧工程与 NodeReferenceService 重命名白名单已确认的 "Templet" 后缀；
        /// 读取时同时兼容 "Template" 后缀。
        /// </summary>
        internal static string BuildTemplateRoiKey(string nodeName)
        {
            return (nodeName ?? string.Empty) + "Templet";
        }

        internal static JObject EnsureParameters(ProjectNode draftNode)
        {
            if (draftNode.Parameters == null)
            {
                draftNode.Parameters = new JObject();
            }

            return draftNode.Parameters;
        }

        internal static JObject EnsureRoiList(JObject parameters)
        {
            JObject roiList = parameters[KeyRoiList] as JObject;
            if (roiList == null)
            {
                roiList = new JObject();
                parameters[KeyRoiList] = roiList;
            }

            return roiList;
        }

        internal static void ApplyRoiEntry(JObject parameters, string roiName, double row1, double col1, double row2, double col2)
        {
            JObject roiList = EnsureRoiList(parameters);
            JObject entry = roiList[roiName] as JObject;
            if (entry == null)
            {
                entry = new JObject
                {
                    ["Type"] = 0,
                    ["Color"] = "cyan"
                };
                roiList[roiName] = entry;
            }

            entry["row1"] = row1;
            entry["col1"] = col1;
            entry["row2"] = row2;
            entry["col2"] = col2;
            entry["midR"] = (row1 + row2) * 0.5;
            entry["midC"] = (col1 + col2) * 0.5;
        }

        internal static void ApplyTemplateDraft(
            ProjectNode draft,
            string modelType,
            int threshold,
            int starLevels,
            int overLevels,
            string templateRoiKey,
            double row1,
            double col1,
            double row2,
            double col2,
            double referenceX,
            double referenceY,
            double referencePhiRad,
            bool referenceStatus,
            bool referenceLocked,
            string modelPathToApply)
        {
            if (draft == null)
            {
                throw new ArgumentNullException(nameof(draft));
            }

            JObject parameters = EnsureParameters(draft);
            parameters[KeyModelType] = modelType ?? ModelTypeShape;
            parameters[KeyThreshold] = threshold;
            parameters[KeyStarLevels] = starLevels;
            parameters[KeyOverLevels] = overLevels;

            JObject modeCoord = parameters[KeyModeCoord] as JObject;
            modeCoord = modeCoord != null ? (JObject)modeCoord.DeepClone() : new JObject();
            modeCoord["X"] = referenceX;
            modeCoord["Y"] = referenceY;
            modeCoord["Phi"] = referencePhiRad;
            modeCoord["Status"] = referenceStatus;
            parameters[KeyModeCoord] = modeCoord;
            parameters[KeyModeCoordLocked] = referenceLocked;

            ApplyRoiEntry(parameters, templateRoiKey, row1, col1, row2, col2);

            if (!string.IsNullOrWhiteSpace(modelPathToApply))
            {
                draft.ModelPath = modelPathToApply;
            }
        }
    }

    /// <summary>
    /// 模板匹配二级参数编辑器视图模型（B-2a 03-matching，落地 TBD-06 / TBD-07）：
    /// 1. 三个页签：basic（输入图像、模板类型、搜索 ROI、打开三级模板窗口、分栏 A 模板配置参考中心只读摘要 + 锁定状态）、
    ///    run（运行参数 + 分栏 B 试算实时只读输出，严格与分栏 A 隔离绝不互填）、display（图层显隐与样式覆写，仅触发重绘回调）；
    /// 2. 读写规范 JSON 主键，原位保留未展示的历史键；
    /// 3. 三级模板草稿窗「确定」仅写二级草稿并登记暂存映射与待失效路径，绝不直接写主文档或覆盖现网 `.shm`；
    /// 4. 所有范围校验结果携带字段定位键供宿主聚焦首个出错字段。
    /// 线程规则：仅在 UI/STA 线程操作；页签视图在首次访问 <see cref="Tabs"/> 时惰性创建。
    /// </summary>
    public sealed class MatchingOperatorEditorViewModel : IStudioOperatorEditor, INotifyPropertyChanged
    {
        private static readonly ReadOnlyCollection<string> SupportedModelTypes =
            new ReadOnlyCollection<string>(new List<string> { MatchingParameterKeys.ModelTypeShape, MatchingParameterKeys.ModelTypeGray });

        private readonly OperatorEditorContext _context;
        private readonly IMatchingService _matchingService;
        private readonly Func<VisionFrameSnapshot> _previewFrameProvider;
        private readonly Action<Action<ProjectNode>, string> _subDraftApplier;
        private readonly Action<string, string> _registerStagedModel;
        private readonly Action<JObject> _onDisplayConfigChanged;
        private readonly Func<MatchingTemplateDraftTrainingRequest, string> _stagedModelTrainerOverride;
        private readonly MatchingTemplateStagingSession _stagingSession;
        private readonly List<string> _localPendingInvalidationPaths = new List<string>();
        private readonly RelayCommand _openTemplateDraftCommand;

        private List<MatchingOperatorEditorView> _views;
        private IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private MatchingTemplateDraftViewModel _activeTemplateDraft;

        private bool _isLoading;

        // ---- basic 页签 UI 状态 ----
        private string _imageLink;
        private string _modelType;
        private double _searchRoiRow1;
        private double _searchRoiCol1;
        private double _searchRoiRow2;
        private double _searchRoiCol2;
        private string _searchRoiName;

        // ---- run 页签 UI 状态 ----
        private double _minScore;
        private int _matchCount;
        private double _maxOverl;
        private double _greedDeg;
        private double _startPhiDeg;
        private double _endPhiDeg;
        private double _minScale;
        private double _maxScale;
        private int _startLevels;
        private int _endLevels;
        private double _minLength;
        private string _subPixel;

        // ---- display 页签 UI 状态 ----
        private bool _showSearchRoi;
        private bool _showFeaturePoint;
        private bool _showResultContour;
        private bool _showAnnotation;
        private string _okColorHex;
        private string _ngColorHex;
        private double _lineWidthPx;
        private double _fontSizePt;
        private bool _displayConfigDirty;

        // ---- 加载基线（用于“未改动且原键不存在时不污染草稿”） ----
        private string _loadedImageLink;
        private string _loadedModelType;
        private double _loadedSearchRoiRow1;
        private double _loadedSearchRoiCol1;
        private double _loadedSearchRoiRow2;
        private double _loadedSearchRoiCol2;
        private bool _loadedSearchRoiExisted;
        private double _loadedMinScore;
        private int _loadedMatchCount;
        private double _loadedMaxOverl;
        private double _loadedGreedDeg;
        private double _loadedStartPhiDeg;
        private double _loadedEndPhiDeg;
        private double _loadedMinScale;
        private double _loadedMaxScale;
        private int _loadedStartLevels;
        private int _loadedEndLevels;
        private double _loadedMinLength;
        private string _loadedSubPixel;
        private bool _loadedShowSearchRoi;
        private bool _loadedShowFeaturePoint;
        private bool _loadedShowResultContour;
        private bool _loadedShowAnnotation;
        private string _loadedOkColorHex;
        private string _loadedNgColorHex;
        private double _loadedLineWidthPx;
        private double _loadedFontSizePt;

        // ---- 分栏 A：模板配置参考中心（只读摘要，只来源于草稿 mModeCoord / mModeCoordLocked） ----
        private double _referenceCenterX;
        private double _referenceCenterY;
        private double _referenceCenterPhiRad;
        private bool _referenceCenterStatus;
        private bool _isReferenceCenterLocked;
        private string _templateConfigSummary;

        // ---- 分栏 B：运行匹配输出（试算实时只读，只来源于 OnTrialResultApplied） ----
        private string _trialOutputX;
        private string _trialOutputY;
        private string _trialOutputPhi;
        private string _trialOutputScore;
        private string _trialOutputScale;
        private string _trialOutputStateText;
        private long _lastTrialGenerationId;

        private int _disposed;

        /// <summary>
        /// 初始化模板匹配二级编辑器视图模型，并从隔离草稿节点读取初始参数视图。
        /// </summary>
        public MatchingOperatorEditorViewModel(
            OperatorEditorContext context,
            IMatchingService matchingService = null,
            Func<VisionFrameSnapshot> previewFrameProvider = null,
            MatchingTemplateStagingStore stagingStore = null,
            Action<Action<ProjectNode>, string> subDraftApplier = null,
            Action<string, string> registerStagedModel = null,
            Action<JObject> onDisplayConfigChanged = null,
            Func<MatchingTemplateDraftTrainingRequest, string> stagedModelTrainer = null)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _matchingService = matchingService;
            _previewFrameProvider = previewFrameProvider;
            _stagingSession = stagingStore != null ? stagingStore.CreateSession() : null;
            _subDraftApplier = subDraftApplier;
            _registerStagedModel = registerStagedModel;
            _onDisplayConfigChanged = onDisplayConfigChanged;
            _stagedModelTrainerOverride = stagedModelTrainer;
            _openTemplateDraftCommand = new RelayCommand(ExecuteOpenTemplateDraft, () => CanEdit);

            _trialOutputX = "—";
            _trialOutputY = "—";
            _trialOutputPhi = "—";
            _trialOutputScore = "—";
            _trialOutputScale = "—";
            _trialOutputStateText = "尚未试算";

            _isLoading = true;
            try
            {
                LoadFromDraft(context.DraftNode);
            }
            finally
            {
                _isLoading = false;
            }
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <inheritdoc />
        public string ToolTypeId
        {
            get
            {
                return string.IsNullOrWhiteSpace(_context.ToolTypeId) ? Veyora.Flow.ToolTypeIds.Matching : _context.ToolTypeId;
            }
        }

        /// <inheritdoc />
        public bool IsReadOnlyFallback
        {
            get { return false; }
        }

        /// <summary>当前编辑器初始化上下文（只读能力视图）。</summary>
        public OperatorEditorContext Context
        {
            get { return _context; }
        }

        /// <summary>是否处于只读保护状态。</summary>
        public bool IsReadOnly
        {
            get { return _context.IsReadOnly; }
        }

        /// <summary>是否允许编辑（非只读且未释放）。</summary>
        public bool CanEdit
        {
            get { return !_context.IsReadOnly && Volatile.Read(ref _disposed) == 0; }
        }

        /// <summary>可选的模板类型集合（形状模板 / 灰度模板）。</summary>
        public IReadOnlyList<string> ModelTypes
        {
            get { return SupportedModelTypes; }
        }

        /// <summary>本编辑器实例所属的模板暂存会话（未注入暂存根时为 null）。</summary>
        public MatchingTemplateStagingSession StagingSession
        {
            get { return _stagingSession; }
        }

        /// <summary>打开三级模板草稿窗口命令。</summary>
        public ICommand OpenTemplateDraftCommand
        {
            get { return _openTemplateDraftCommand; }
        }

        /// <summary>最近一次打开的三级模板草稿视图模型；尚未打开或已释放时为 null。</summary>
        public MatchingTemplateDraftViewModel ActiveTemplateDraft
        {
            get { return _activeTemplateDraft; }
        }

        /// <summary>在无宿主回调回退模式下本地登记的待失效模型相对路径。</summary>
        public IReadOnlyList<string> LocalPendingInvalidationPaths
        {
            get { return new ReadOnlyCollection<string>(new List<string>(_localPendingInvalidationPaths)); }
        }

        /// <summary>最近一次 TryFocusField 成功聚焦的字段定位键。</summary>
        public string LastFocusedFieldKey { get; private set; }

        // ==================== basic 页签属性 ====================

        /// <summary>输入图像链接（对应 mImages，ComputeInput 链接）。</summary>
        public string ImageLink
        {
            get { return _imageLink; }
            set { if (SetEditableField(ref _imageLink, value ?? string.Empty, nameof(ImageLink))) { SyncScalarsToDraft(); } }
        }

        /// <summary>模板类型（对应 mModelType："形状模板" 或 "灰度模板"）。</summary>
        public string ModelType
        {
            get { return _modelType; }
            set { if (SetEditableField(ref _modelType, value ?? string.Empty, nameof(ModelType))) { SyncScalarsToDraft(); } }
        }

        /// <summary>搜索 ROI 键名（优先 `{NodeName}Search`，无 ROI 时回退默认键名）。</summary>
        public string SearchRoiName
        {
            get { return _searchRoiName; }
        }

        /// <summary>搜索 ROI 上边界（px，对应 mRoiList 搜索区 row1）。</summary>
        public double SearchRoiRow1
        {
            get { return _searchRoiRow1; }
            set { if (SetEditableField(ref _searchRoiRow1, value, nameof(SearchRoiRow1))) { SyncSearchRoiToDraft(); } }
        }

        /// <summary>搜索 ROI 左边界（px，对应 mRoiList 搜索区 col1）。</summary>
        public double SearchRoiCol1
        {
            get { return _searchRoiCol1; }
            set { if (SetEditableField(ref _searchRoiCol1, value, nameof(SearchRoiCol1))) { SyncSearchRoiToDraft(); } }
        }

        /// <summary>搜索 ROI 下边界（px，对应 mRoiList 搜索区 row2）。</summary>
        public double SearchRoiRow2
        {
            get { return _searchRoiRow2; }
            set { if (SetEditableField(ref _searchRoiRow2, value, nameof(SearchRoiRow2))) { SyncSearchRoiToDraft(); } }
        }

        /// <summary>搜索 ROI 右边界（px，对应 mRoiList 搜索区 col2）。</summary>
        public double SearchRoiCol2
        {
            get { return _searchRoiCol2; }
            set { if (SetEditableField(ref _searchRoiCol2, value, nameof(SearchRoiCol2))) { SyncSearchRoiToDraft(); } }
        }

        /// <summary>模板配置摘要（模板文件、训练区域、对比度阈值）。</summary>
        public string TemplateConfigSummary
        {
            get { return _templateConfigSummary; }
        }

        // ==================== run 页签属性 ====================

        /// <summary>最小匹配分数（对应 mMinScore，[0,1]）。</summary>
        public double MinScore
        {
            get { return _minScore; }
            set { if (SetEditableField(ref _minScore, value, nameof(MinScore))) { SyncScalarsToDraft(); } }
        }

        /// <summary>最大匹配个数（对应 mMathNumb，>= 1）。</summary>
        public int MatchCount
        {
            get { return _matchCount; }
            set { if (SetEditableField(ref _matchCount, value, nameof(MatchCount))) { SyncScalarsToDraft(); } }
        }

        /// <summary>最大重叠度（对应历史键名 mMaxOverl，[0,1]）。</summary>
        public double MaxOverl
        {
            get { return _maxOverl; }
            set { if (SetEditableField(ref _maxOverl, value, nameof(MaxOverl))) { SyncScalarsToDraft(); } }
        }

        /// <summary>贪婪度（对应 mGreedDeg，[0,1]）。</summary>
        public double GreedDeg
        {
            get { return _greedDeg; }
            set { if (SetEditableField(ref _greedDeg, value, nameof(GreedDeg))) { SyncScalarsToDraft(); } }
        }

        /// <summary>角度范围起始（deg，对应 mStarPhi）。</summary>
        public double StartPhiDeg
        {
            get { return _startPhiDeg; }
            set { if (SetEditableField(ref _startPhiDeg, value, nameof(StartPhiDeg))) { SyncScalarsToDraft(); } }
        }

        /// <summary>角度范围结束（deg，对应 mOverPhi，>= mStarPhi）。</summary>
        public double EndPhiDeg
        {
            get { return _endPhiDeg; }
            set { if (SetEditableField(ref _endPhiDeg, value, nameof(EndPhiDeg))) { SyncScalarsToDraft(); } }
        }

        /// <summary>最小缩放（对应 mMinScale，> 0）。</summary>
        public double MinScale
        {
            get { return _minScale; }
            set { if (SetEditableField(ref _minScale, value, nameof(MinScale))) { SyncScalarsToDraft(); } }
        }

        /// <summary>最大缩放（对应 mMaxScale，>= mMinScale）。</summary>
        public double MaxScale
        {
            get { return _maxScale; }
            set { if (SetEditableField(ref _maxScale, value, nameof(MaxScale))) { SyncScalarsToDraft(); } }
        }

        /// <summary>金字塔起始层级（对应 mStarLevels，>= 0）。</summary>
        public int StartLevels
        {
            get { return _startLevels; }
            set { if (SetEditableField(ref _startLevels, value, nameof(StartLevels))) { SyncScalarsToDraft(); } }
        }

        /// <summary>金字塔结束层级（对应 mOverLevels，>= 0）。</summary>
        public int EndLevels
        {
            get { return _endLevels; }
            set { if (SetEditableField(ref _endLevels, value, nameof(EndLevels))) { SyncScalarsToDraft(); } }
        }

        /// <summary>最小轮廓长度（px，对应历史拼写 mMinLenght，>= 0）。</summary>
        public double MinLength
        {
            get { return _minLength; }
            set { if (SetEditableField(ref _minLength, value, nameof(MinLength))) { SyncScalarsToDraft(); } }
        }

        /// <summary>亚像素模式（对应 mSubPixel）。</summary>
        public string SubPixel
        {
            get { return _subPixel; }
            set { if (SetEditableField(ref _subPixel, value ?? string.Empty, nameof(SubPixel))) { SyncScalarsToDraft(); } }
        }

        // ==================== display 页签属性 ====================

        /// <summary>是否显示搜索区图层（mDisplayOverlay.Layers.SearchRoi）。</summary>
        public bool ShowSearchRoi
        {
            get { return _showSearchRoi; }
            set { if (SetDisplayField(ref _showSearchRoi, value, nameof(ShowSearchRoi))) { CommitDisplayConfig(); } }
        }

        /// <summary>是否显示特征点图层（mDisplayOverlay.Layers.FeaturePoint）。</summary>
        public bool ShowFeaturePoint
        {
            get { return _showFeaturePoint; }
            set { if (SetDisplayField(ref _showFeaturePoint, value, nameof(ShowFeaturePoint))) { CommitDisplayConfig(); } }
        }

        /// <summary>是否显示结果轮廓图层（mDisplayOverlay.Layers.ResultContour）。</summary>
        public bool ShowResultContour
        {
            get { return _showResultContour; }
            set { if (SetDisplayField(ref _showResultContour, value, nameof(ShowResultContour))) { CommitDisplayConfig(); } }
        }

        /// <summary>是否显示文本标注图层（mDisplayOverlay.Layers.Annotation）。</summary>
        public bool ShowAnnotation
        {
            get { return _showAnnotation; }
            set { if (SetDisplayField(ref _showAnnotation, value, nameof(ShowAnnotation))) { CommitDisplayConfig(); } }
        }

        /// <summary>OK 语义色覆写（mDisplayOverlay.Style.OkColorHex）。</summary>
        public string OkColorHex
        {
            get { return _okColorHex; }
            set { if (SetDisplayField(ref _okColorHex, value ?? string.Empty, nameof(OkColorHex))) { CommitDisplayConfig(); } }
        }

        /// <summary>NG 语义色覆写（mDisplayOverlay.Style.NgColorHex）。</summary>
        public string NgColorHex
        {
            get { return _ngColorHex; }
            set { if (SetDisplayField(ref _ngColorHex, value ?? string.Empty, nameof(NgColorHex))) { CommitDisplayConfig(); } }
        }

        /// <summary>叠加线宽覆写（px，mDisplayOverlay.Style.LineWidthPx）。</summary>
        public double LineWidthPx
        {
            get { return _lineWidthPx; }
            set { if (SetDisplayField(ref _lineWidthPx, value, nameof(LineWidthPx))) { CommitDisplayConfig(); } }
        }

        /// <summary>叠加字号覆写（pt，mDisplayOverlay.Style.FontSizePt）。</summary>
        public double FontSizePt
        {
            get { return _fontSizePt; }
            set { if (SetDisplayField(ref _fontSizePt, value, nameof(FontSizePt))) { CommitDisplayConfig(); } }
        }

        // ==================== 分栏 A：模板配置参考中心（只读摘要 + 锁定状态） ====================

        /// <summary>模板参考中心 X（列坐标 px，只读摘要，来源 mModeCoord.X）。</summary>
        public double ReferenceCenterX
        {
            get { return _referenceCenterX; }
        }

        /// <summary>模板参考中心 Y（行坐标 px，只读摘要，来源 mModeCoord.Y）。</summary>
        public double ReferenceCenterY
        {
            get { return _referenceCenterY; }
        }

        /// <summary>模板参考中心角度 Phi（rad，只读摘要，来源 mModeCoord.Phi）。</summary>
        public double ReferenceCenterPhiRad
        {
            get { return _referenceCenterPhiRad; }
        }

        /// <summary>模板参考中心格式化的 X 摘要文本。</summary>
        public string ReferenceCenterXText
        {
            get { return FormatDisplayNumber(_referenceCenterX); }
        }

        /// <summary>模板参考中心格式化的 Y 摘要文本。</summary>
        public string ReferenceCenterYText
        {
            get { return FormatDisplayNumber(_referenceCenterY); }
        }

        /// <summary>模板参考中心格式化的 Phi（rad）摘要文本。</summary>
        public string ReferenceCenterPhiText
        {
            get { return FormatDisplayNumber(_referenceCenterPhiRad) + " rad"; }
        }

        /// <summary>模板参考中心是否已设置的只读摘要文本。</summary>
        public string ReferenceCenterStatusText
        {
            get { return _referenceCenterStatus ? "已设置" : "未设置"; }
        }

        /// <summary>模板参考中心锁定状态文本（仅锁定参考中心坐标，不影响运行期匹配）。</summary>
        public string ReferenceCenterLockText
        {
            get
            {
                return _isReferenceCenterLocked
                    ? "已锁定（仅锁定模板参考中心坐标，不影响运行期匹配）"
                    : "未锁定";
            }
        }

        /// <summary>草稿中的参考中心锁定标记（只读）。</summary>
        public bool IsReferenceCenterLockedInDraft
        {
            get { return _isReferenceCenterLocked; }
        }

        // ==================== 分栏 B：运行匹配输出（试算实时只读） ====================

        /// <summary>试算输出的匹配 X（列坐标 px，只读；与分栏 A 严格隔离）。</summary>
        public string TrialOutputX
        {
            get { return _trialOutputX; }
        }

        /// <summary>试算输出的匹配 Y（行坐标 px，只读；与分栏 A 严格隔离）。</summary>
        public string TrialOutputY
        {
            get { return _trialOutputY; }
        }

        /// <summary>试算输出的匹配 Phi（rad，只读；与分栏 A 严格隔离）。</summary>
        public string TrialOutputPhi
        {
            get { return _trialOutputPhi; }
        }

        /// <summary>试算输出的匹配分数 Score（只读）。</summary>
        public string TrialOutputScore
        {
            get { return _trialOutputScore; }
        }

        /// <summary>试算输出的匹配缩放 Scale（只读）。</summary>
        public string TrialOutputScale
        {
            get { return _trialOutputScale; }
        }

        /// <summary>试算输出状态文本。</summary>
        public string TrialOutputStateText
        {
            get { return _trialOutputStateText; }
        }

        /// <summary>最近一次应用到本编辑器的试算代际号（未收到试算时为 0）。</summary>
        public long LastTrialGenerationId
        {
            get { return _lastTrialGenerationId; }
        }

        // ==================== IStudioOperatorEditor ====================

        /// <inheritdoc />
        public IReadOnlyList<OperatorEditorTabDescriptor> Tabs
        {
            get
            {
                ThrowIfDisposed();
                if (_tabs == null)
                {
                    _views = new List<MatchingOperatorEditorView>();
                    var basicView = new MatchingOperatorEditorView { EditorTabKey = MatchingParameterKeys.TabBasic, DataContext = this };
                    var runView = new MatchingOperatorEditorView { EditorTabKey = MatchingParameterKeys.TabRun, DataContext = this };
                    var displayView = new MatchingOperatorEditorView { EditorTabKey = MatchingParameterKeys.TabDisplay, DataContext = this };
                    _views.Add(basicView);
                    _views.Add(runView);
                    _views.Add(displayView);

                    _tabs = new ReadOnlyCollection<OperatorEditorTabDescriptor>(new List<OperatorEditorTabDescriptor>
                    {
                        new OperatorEditorTabDescriptor(MatchingParameterKeys.TabBasic, "基本参数", basicView),
                        new OperatorEditorTabDescriptor(MatchingParameterKeys.TabRun, "运行参数", runView),
                        new OperatorEditorTabDescriptor(MatchingParameterKeys.TabDisplay, "结果显示", displayView)
                    });
                }

                return _tabs;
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

            WriteUiToDraft(draftNode);
            var issues = new List<OperatorEditorValidationIssue>();
            JObject parameters = draftNode.Parameters ?? new JObject();

            // ---- basic 页签校验 ----
            if (MatchingParameterKeys.IsUnconfiguredLink(_imageLink))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyImages,
                    MatchingParameterKeys.TabBasic,
                    "MATCHING_IMAGE_REQUIRED",
                    "输入图像链接不能为空（例如 @图像采集0:Image）。"));
            }

            if (!MatchingParameterKeys.IsSupportedModelType(_modelType))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyModelType,
                    MatchingParameterKeys.TabBasic,
                    "MATCHING_MODEL_TYPE_INVALID",
                    "模板类型只能为“形状模板”或“灰度模板”。"));
            }

            if (!IsRoiRectangleValid(_searchRoiRow1, _searchRoiCol1, _searchRoiRow2, _searchRoiCol2))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyRoiList,
                    MatchingParameterKeys.TabBasic,
                    "MATCHING_SEARCH_ROI_INVALID",
                    "搜索区域需满足右下坐标大于左上坐标（row2 > row1 且 col2 > col1）。"));
            }

            JObject roiList = parameters[MatchingParameterKeys.KeyRoiList] as JObject;
            JProperty templateRoiProperty = MatchingParameterKeys.FindTemplateRoiProperty(roiList, _context.NodeName);
            if (templateRoiProperty != null && templateRoiProperty.Value is JObject)
            {
                var templateRoi = (JObject)templateRoiProperty.Value;
                double row1 = MatchingParameterKeys.ReadDouble(templateRoi, "row1", 0.0);
                double col1 = MatchingParameterKeys.ReadDouble(templateRoi, "col1", 0.0);
                double row2 = MatchingParameterKeys.ReadDouble(templateRoi, "row2", 0.0);
                double col2 = MatchingParameterKeys.ReadDouble(templateRoi, "col2", 0.0);
                if (!IsRoiRectangleValid(row1, col1, row2, col2))
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        MatchingParameterKeys.KeyRoiList,
                        MatchingParameterKeys.TabBasic,
                        "MATCHING_TEMPLATE_ROI_INVALID",
                        "模板训练区域需满足右下坐标大于左上坐标（row2 > row1 且 col2 > col1）。"));
                }
            }

            int threshold = MatchingParameterKeys.ReadInt(parameters, MatchingParameterKeys.KeyThreshold, 30);
            if (threshold < 20)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyThreshold,
                    MatchingParameterKeys.TabBasic,
                    "MATCHING_THRESHOLD_TOO_LOW",
                    "模板对比度阈值必须不小于 20，请在“打开模板配置…”中调整。"));
            }

            JObject modeCoord = parameters[MatchingParameterKeys.KeyModeCoord] as JObject;
            if (modeCoord != null)
            {
                double coordX = MatchingParameterKeys.ReadDouble(modeCoord, "X", 0.0);
                double coordY = MatchingParameterKeys.ReadDouble(modeCoord, "Y", 0.0);
                double coordPhi = MatchingParameterKeys.ReadDouble(modeCoord, "Phi", 0.0);
                if (!MatchingParameterKeys.IsFinite(coordX)
                    || !MatchingParameterKeys.IsFinite(coordY)
                    || !MatchingParameterKeys.IsFinite(coordPhi))
                {
                    issues.Add(OperatorEditorValidationIssue.Error(
                        MatchingParameterKeys.KeyModeCoord,
                        MatchingParameterKeys.TabBasic,
                        "MATCHING_REFERENCE_CENTER_INVALID",
                        "模板参考中心坐标必须为有限数值。"));
                }
            }

            // ---- run 页签校验 ----
            if (!MatchingParameterKeys.IsFinite(_minScore) || _minScore < 0.0 || _minScore > 1.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyMinScore,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_MIN_SCORE_OUT_OF_RANGE",
                    "最小匹配分数必须在 0～1 之间。"));
            }

            if (_matchCount < 1)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyMathNumb,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_MATCH_COUNT_INVALID",
                    "最大匹配个数必须为不小于 1 的整数。"));
            }

            if (!MatchingParameterKeys.IsFinite(_maxOverl) || _maxOverl < 0.0 || _maxOverl > 1.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyMaxOverl,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_MAX_OVERLAP_OUT_OF_RANGE",
                    "最大重叠度必须在 0～1 之间。"));
            }

            if (!MatchingParameterKeys.IsFinite(_greedDeg) || _greedDeg < 0.0 || _greedDeg > 1.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyGreedDeg,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_GREEDINESS_OUT_OF_RANGE",
                    "贪婪度必须在 0～1 之间。"));
            }

            if (!MatchingParameterKeys.IsFinite(_startPhiDeg))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyStarPhi,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_START_PHI_INVALID",
                    "角度范围起始值必须为有限数值。"));
            }

            if (!MatchingParameterKeys.IsFinite(_endPhiDeg) || !MatchingParameterKeys.IsFinite(_startPhiDeg) || _endPhiDeg < _startPhiDeg)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyOverPhi,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_PHI_RANGE_INVALID",
                    "角度范围必须满足结束角不小于起始角（mOverPhi >= mStarPhi）。"));
            }

            if (!MatchingParameterKeys.IsFinite(_minScale) || _minScale <= 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyMinScale,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_MIN_SCALE_INVALID",
                    "最小缩放必须为大于 0 的有限数值。"));
            }

            if (!MatchingParameterKeys.IsFinite(_maxScale) || !MatchingParameterKeys.IsFinite(_minScale) || _maxScale < _minScale)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyMaxScale,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_MAX_SCALE_INVALID",
                    "最大缩放必须为有限数值且不小于最小缩放。"));
            }

            if (_startLevels < 0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyStarLevels,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_STAR_LEVELS_INVALID",
                    "金字塔起始层级必须为不小于 0 的整数。"));
            }

            if (_endLevels < 0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyOverLevels,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_OVER_LEVELS_INVALID",
                    "金字塔结束层级必须为不小于 0 的整数。"));
            }

            if (!MatchingParameterKeys.IsFinite(_minLength) || _minLength < 0.0)
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyMinLenght,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_MIN_LENGTH_INVALID",
                    "最小轮廓长度必须为不小于 0 的有限数值。"));
            }

            if (string.IsNullOrWhiteSpace(_subPixel))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeySubPixel,
                    MatchingParameterKeys.TabRun,
                    "MATCHING_SUBPIXEL_REQUIRED",
                    "亚像素模式不能为空。"));
            }

            // ---- display 页签校验 ----
            string displayError;
            if (!ValidateDisplayConfig(out displayError))
            {
                issues.Add(OperatorEditorValidationIssue.Error(
                    MatchingParameterKeys.KeyDisplayOverlay,
                    MatchingParameterKeys.TabDisplay,
                    "MATCHING_DISPLAY_CONFIG_INVALID",
                    displayError));
            }

            return new OperatorEditorValidationSummary(issues);
        }

        /// <inheritdoc />
        public void ReloadFromDraft(ProjectNode draftNode)
        {
            ThrowIfDisposed();
            if (draftNode == null)
            {
                throw new ArgumentNullException(nameof(draftNode));
            }

            _isLoading = true;
            try
            {
                LoadFromDraft(draftNode);
            }
            finally
            {
                _isLoading = false;
            }

            ResetTrialOutputs();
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

            // 试算输出只写入分栏 B，绝不改写分栏 A 的模板参考中心或草稿中的 mModeCoord。
            _lastTrialGenerationId = trialSnapshot.GenerationId;
            IReadOnlyDictionary<string, object> ports = trialSnapshot.NodePortValues;
            _trialOutputX = FormatPortValue(ports, PlatformFlowPorts.X);
            _trialOutputY = FormatPortValue(ports, PlatformFlowPorts.Y);
            _trialOutputPhi = FormatPortValue(ports, PlatformFlowPorts.Phi);
            _trialOutputScore = FormatPortValue(ports, PlatformFlowPorts.Score);
            _trialOutputScale = FormatPortValue(ports, PlatformFlowPorts.Scale);
            _trialOutputStateText = DescribeTrialState(trialSnapshot);

            OnPropertyChanged(nameof(TrialOutputX));
            OnPropertyChanged(nameof(TrialOutputY));
            OnPropertyChanged(nameof(TrialOutputPhi));
            OnPropertyChanged(nameof(TrialOutputScore));
            OnPropertyChanged(nameof(TrialOutputScale));
            OnPropertyChanged(nameof(TrialOutputStateText));
            OnPropertyChanged(nameof(LastTrialGenerationId));
        }

        /// <inheritdoc />
        public bool TryFocusField(string tabKey, string fieldKey)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(fieldKey) || _views == null)
            {
                return false;
            }

            string normalizedField = fieldKey.Trim();
            string normalizedTab = tabKey == null ? string.Empty : tabKey.Trim();
            for (int i = 0; i < _views.Count; i++)
            {
                MatchingOperatorEditorView view = _views[i];
                if (view == null)
                {
                    continue;
                }

                if (normalizedTab.Length > 0
                    && !string.Equals(view.EditorTabKey, normalizedTab, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (view.FocusField(normalizedField))
                {
                    LastFocusedFieldKey = normalizedField;
                    OnPropertyChanged(nameof(LastFocusedFieldKey));
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 创建三级模板草稿视图模型：读取当前二级草稿的快照作为初始值；
        /// 在注入暂存根时于 `.staging-models/` 新建本次窗口专属暂存训练文件。
        /// 只读模式返回 null。
        /// </summary>
        public MatchingTemplateDraftViewModel CreateTemplateDraft()
        {
            ThrowIfDisposed();
            if (!CanEdit)
            {
                return null;
            }

            if (_activeTemplateDraft != null && !_activeTemplateDraft.IsClosed)
            {
                return _activeTemplateDraft;
            }

            Action<Action<ProjectNode>, string> effectiveApplier = (applyAction, pendingRelativePath) =>
            {
                // 优先使用显式注入回调；总装走会话上下文时将自动绑定到 OperatorEditorSession.ApplySubDraft，
                // 使三级确认登记的待失效模型路径进入会话队列；独立单测两者皆缺时回退本地草稿。
                Action<Action<ProjectNode>, string> applier = _subDraftApplier ?? _context.ApplySubDraft;
                if (applier != null)
                {
                    applier(applyAction, pendingRelativePath);
                }
                else
                {
                    applyAction(_context.DraftNode);
                    _context.NotifyDraftMutated();
                    if (!string.IsNullOrWhiteSpace(pendingRelativePath))
                    {
                        TrackLocalPendingPath(pendingRelativePath);
                    }
                }

                // 无论外部回调是否主动刷新，三级确认后都同步二级编辑器面板（分栏 A 等）。
                ReloadFromDraft(_context.DraftNode);
            };

            var draftViewModel = new MatchingTemplateDraftViewModel(
                _context.NodeName,
                _context.NodeId,
                _context.DraftNode,
                _stagingSession,
                BuildDefaultTrainer(),
                effectiveApplier,
                _registerStagedModel,
                _context.IsReadOnly);
            _activeTemplateDraft = draftViewModel;
            return draftViewModel;
        }

        /// <summary>释放编辑器：取消未确认的三级草稿、清理未交接暂存文件，并幂等释放视图引用。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            MatchingTemplateDraftViewModel activeDraft = _activeTemplateDraft;
            _activeTemplateDraft = null;
            if (activeDraft != null)
            {
                activeDraft.Dispose();
            }

            if (_stagingSession != null)
            {
                _stagingSession.Dispose();
            }

            _views = null;
            _tabs = null;
        }

        private void ExecuteOpenTemplateDraft()
        {
            MatchingTemplateDraftViewModel draft = CreateTemplateDraft();
            if (draft == null)
            {
                return;
            }

            // 无界面呈现器时仅记录 ActiveTemplateDraft，由视图代码后置负责弹出真实三级窗口。
            OnPropertyChanged(nameof(ActiveTemplateDraft));
        }

        private void LoadFromDraft(ProjectNode draftNode)
        {
            JObject parameters = draftNode.Parameters ?? new JObject();

            _imageLink = MatchingParameterKeys.ReadStringAny(
                parameters,
                new[] { MatchingParameterKeys.KeyImages, "image", "source", "imageLink" },
                string.Empty);
            _modelType = MatchingParameterKeys.NormalizeModelType(MatchingParameterKeys.ReadStringAny(
                parameters,
                new[] { MatchingParameterKeys.KeyModelType, "modelType" },
                MatchingParameterKeys.ModelTypeShape));

            _minScore = MatchingParameterKeys.ReadDoubleAny(parameters, new[] { MatchingParameterKeys.KeyMinScore, "minScore" }, 0.6);
            _matchCount = MatchingParameterKeys.ReadIntAny(parameters, new[] { MatchingParameterKeys.KeyMathNumb, "matchCount", "mathNumb" }, 1);
            _maxOverl = MatchingParameterKeys.ReadDoubleAny(parameters, new[] { MatchingParameterKeys.KeyMaxOverl, "maxOverlap", "maxOverlaps" }, 0.5);
            _greedDeg = MatchingParameterKeys.ReadDoubleAny(parameters, new[] { MatchingParameterKeys.KeyGreedDeg, "greedDeg", "greedinessDeg" }, 0.7);
            _startPhiDeg = MatchingParameterKeys.ReadDoubleAny(parameters, new[] { MatchingParameterKeys.KeyStarPhi, "startPhiDeg", "starPhi" }, -180.0);
            _endPhiDeg = MatchingParameterKeys.ReadDoubleAny(parameters, new[] { MatchingParameterKeys.KeyOverPhi, "endPhiDeg", "overPhi" }, 180.0);
            _minScale = MatchingParameterKeys.ReadDoubleAny(parameters, new[] { MatchingParameterKeys.KeyMinScale, "minScale" }, 1.0);
            _maxScale = MatchingParameterKeys.ReadDoubleAny(parameters, new[] { MatchingParameterKeys.KeyMaxScale, "maxScale" }, 1.0);
            _startLevels = MatchingParameterKeys.ReadIntAny(parameters, new[] { MatchingParameterKeys.KeyStarLevels, "startLevels", "starLevels" }, 0);
            _endLevels = MatchingParameterKeys.ReadIntAny(parameters, new[] { MatchingParameterKeys.KeyOverLevels, "endLevels", "overLevels" }, 0);
            _minLength = MatchingParameterKeys.ReadDoubleAny(parameters, new[] { MatchingParameterKeys.KeyMinLenght, "minLength" }, 0.0);
            _subPixel = MatchingParameterKeys.ReadStringAny(parameters, new[] { MatchingParameterKeys.KeySubPixel, "subPixel" }, MatchingParameterKeys.DefaultSubPixel);

            JObject roiList = parameters[MatchingParameterKeys.KeyRoiList] as JObject;
            JProperty searchRoiProperty = MatchingParameterKeys.FindSearchRoiProperty(roiList, _context.NodeName);
            if (searchRoiProperty != null && searchRoiProperty.Value is JObject)
            {
                var searchRoi = (JObject)searchRoiProperty.Value;
                _searchRoiName = searchRoiProperty.Name;
                _searchRoiRow1 = MatchingParameterKeys.ReadDouble(searchRoi, "row1", 0.0);
                _searchRoiCol1 = MatchingParameterKeys.ReadDouble(searchRoi, "col1", 0.0);
                _searchRoiRow2 = MatchingParameterKeys.ReadDouble(searchRoi, "row2", 0.0);
                _searchRoiCol2 = MatchingParameterKeys.ReadDouble(searchRoi, "col2", 0.0);
                _loadedSearchRoiExisted = true;
            }
            else
            {
                _searchRoiName = MatchingParameterKeys.BuildSearchRoiKey(_context.NodeName);
                _searchRoiRow1 = 0.0;
                _searchRoiCol1 = 0.0;
                _searchRoiRow2 = 0.0;
                _searchRoiCol2 = 0.0;
                _loadedSearchRoiExisted = false;
            }

            _loadedImageLink = _imageLink;
            _loadedModelType = _modelType;
            _loadedSearchRoiRow1 = _searchRoiRow1;
            _loadedSearchRoiCol1 = _searchRoiCol1;
            _loadedSearchRoiRow2 = _searchRoiRow2;
            _loadedSearchRoiCol2 = _searchRoiCol2;
            _loadedMinScore = _minScore;
            _loadedMatchCount = _matchCount;
            _loadedMaxOverl = _maxOverl;
            _loadedGreedDeg = _greedDeg;
            _loadedStartPhiDeg = _startPhiDeg;
            _loadedEndPhiDeg = _endPhiDeg;
            _loadedMinScale = _minScale;
            _loadedMaxScale = _maxScale;
            _loadedStartLevels = _startLevels;
            _loadedEndLevels = _endLevels;
            _loadedMinLength = _minLength;
            _loadedSubPixel = _subPixel;

            LoadReferenceCenter(parameters);
            LoadDisplayConfig(parameters);
            RefreshTemplateConfigSummary(draftNode, parameters);
        }

        private void LoadReferenceCenter(JObject parameters)
        {
            JObject modeCoord = parameters[MatchingParameterKeys.KeyModeCoord] as JObject
                ?? parameters["originCoord"] as JObject
                ?? parameters["modeCoord"] as JObject;
            _referenceCenterX = MatchingParameterKeys.ReadDouble(modeCoord, "X", 0.0);
            _referenceCenterY = MatchingParameterKeys.ReadDouble(modeCoord, "Y", 0.0);
            _referenceCenterPhiRad = MatchingParameterKeys.ReadDouble(modeCoord, "Phi", 0.0);
            _referenceCenterStatus = MatchingParameterKeys.ReadBool(modeCoord, "Status", false);
            _isReferenceCenterLocked = MatchingParameterKeys.ReadBool(parameters, MatchingParameterKeys.KeyModeCoordLocked, false);
        }

        private void RefreshTemplateConfigSummary(ProjectNode draftNode, JObject parameters)
        {
            string modelPath = string.IsNullOrWhiteSpace(draftNode.ModelPath) ? "尚未配置" : draftNode.ModelPath.Trim();
            JObject roiList = parameters[MatchingParameterKeys.KeyRoiList] as JObject;
            JProperty templateRoi = MatchingParameterKeys.FindTemplateRoiProperty(roiList, _context.NodeName);
            string templateRoiText = templateRoi != null ? templateRoi.Name : "未配置";
            int threshold = MatchingParameterKeys.ReadInt(parameters, MatchingParameterKeys.KeyThreshold, 30);
            _templateConfigSummary = "模板文件：" + modelPath + " ｜ 训练区域：" + templateRoiText + " ｜ 对比度阈值：" + threshold.ToString(CultureInfo.InvariantCulture);
        }

        private void LoadDisplayConfig(JObject parameters)
        {
            JObject overlay = parameters[MatchingParameterKeys.KeyDisplayOverlay] as JObject;
            JObject layers = overlay != null ? overlay["Layers"] as JObject : null;
            JObject style = overlay != null ? overlay["Style"] as JObject : null;

            _showSearchRoi = MatchingParameterKeys.ReadBool(layers, "SearchRoi", true);
            _showFeaturePoint = MatchingParameterKeys.ReadBool(layers, "FeaturePoint", true);
            _showResultContour = MatchingParameterKeys.ReadBool(layers, "ResultContour", true);
            _showAnnotation = MatchingParameterKeys.ReadBool(layers, "Annotation", true);
            _okColorHex = MatchingParameterKeys.ReadString(style, "OkColorHex", MatchingParameterKeys.DefaultOkColorHex);
            _ngColorHex = MatchingParameterKeys.ReadString(style, "NgColorHex", MatchingParameterKeys.DefaultNgColorHex);
            _lineWidthPx = MatchingParameterKeys.ReadDouble(style, "LineWidthPx", MatchingParameterKeys.DefaultLineWidthPx);
            _fontSizePt = MatchingParameterKeys.ReadDouble(style, "FontSizePt", MatchingParameterKeys.DefaultFontSizePt);
            _displayConfigDirty = false;

            _loadedShowSearchRoi = _showSearchRoi;
            _loadedShowFeaturePoint = _showFeaturePoint;
            _loadedShowResultContour = _showResultContour;
            _loadedShowAnnotation = _showAnnotation;
            _loadedOkColorHex = _okColorHex;
            _loadedNgColorHex = _ngColorHex;
            _loadedLineWidthPx = _lineWidthPx;
            _loadedFontSizePt = _fontSizePt;
        }

        private void SyncScalarsToDraft()
        {
            if (_isLoading || !CanEdit)
            {
                return;
            }

            WriteUiToDraft(_context.DraftNode);
            _context.NotifyDraftMutated();
        }

        private void SyncSearchRoiToDraft()
        {
            if (_isLoading || !CanEdit)
            {
                return;
            }

            WriteUiToDraft(_context.DraftNode);
            _context.NotifyDraftMutated();
        }

        private void CommitDisplayConfig()
        {
            if (_isLoading)
            {
                return;
            }

            if (!CanEdit)
            {
                return;
            }

            _displayConfigDirty = true;
            string error;
            if (!ValidateDisplayConfig(out error))
            {
                return;
            }

            JObject parameters = MatchingParameterKeys.EnsureParameters(_context.DraftNode);
            WriteDisplayOverlayToDraft(parameters);
            _context.NotifyDraftMutated();
            if (_onDisplayConfigChanged != null)
            {
                JObject snapshot = CloneDisplayOverlay(parameters);
                try
                {
                    _onDisplayConfigChanged(snapshot);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    Trace.TraceWarning("显示配置重绘回调执行失败：{0}", ex.Message);
                }
            }
        }

        private void WriteUiToDraft(ProjectNode draftNode)
        {
            JObject parameters = MatchingParameterKeys.EnsureParameters(draftNode);

            WriteStringIfChanged(parameters, MatchingParameterKeys.KeyImages, _imageLink, _loadedImageLink);
            WriteStringIfChanged(parameters, MatchingParameterKeys.KeyModelType, _modelType, _loadedModelType);

            WriteDoubleIfChanged(parameters, MatchingParameterKeys.KeyMinScore, _minScore, _loadedMinScore);
            WriteIntIfChanged(parameters, MatchingParameterKeys.KeyMathNumb, _matchCount, _loadedMatchCount);
            WriteDoubleIfChanged(parameters, MatchingParameterKeys.KeyMaxOverl, _maxOverl, _loadedMaxOverl);
            WriteDoubleIfChanged(parameters, MatchingParameterKeys.KeyGreedDeg, _greedDeg, _loadedGreedDeg);
            WriteDoubleIfChanged(parameters, MatchingParameterKeys.KeyStarPhi, _startPhiDeg, _loadedStartPhiDeg);
            WriteDoubleIfChanged(parameters, MatchingParameterKeys.KeyOverPhi, _endPhiDeg, _loadedEndPhiDeg);
            WriteDoubleIfChanged(parameters, MatchingParameterKeys.KeyMinScale, _minScale, _loadedMinScale);
            WriteDoubleIfChanged(parameters, MatchingParameterKeys.KeyMaxScale, _maxScale, _loadedMaxScale);
            WriteIntIfChanged(parameters, MatchingParameterKeys.KeyStarLevels, _startLevels, _loadedStartLevels);
            WriteIntIfChanged(parameters, MatchingParameterKeys.KeyOverLevels, _endLevels, _loadedEndLevels);
            WriteDoubleIfChanged(parameters, MatchingParameterKeys.KeyMinLenght, _minLength, _loadedMinLength);
            WriteStringIfChanged(parameters, MatchingParameterKeys.KeySubPixel, _subPixel, _loadedSubPixel);

            bool searchRoiChanged = _searchRoiRow1 != _loadedSearchRoiRow1
                || _searchRoiCol1 != _loadedSearchRoiCol1
                || _searchRoiRow2 != _loadedSearchRoiRow2
                || _searchRoiCol2 != _loadedSearchRoiCol2;
            bool searchRoiExists = parameters[MatchingParameterKeys.KeyRoiList] is JObject
                && ((JObject)parameters[MatchingParameterKeys.KeyRoiList]).Property(_searchRoiName) != null;
            if ((_loadedSearchRoiExisted || searchRoiExists || searchRoiChanged)
                && MatchingParameterKeys.IsFinite(_searchRoiRow1)
                && MatchingParameterKeys.IsFinite(_searchRoiCol1)
                && MatchingParameterKeys.IsFinite(_searchRoiRow2)
                && MatchingParameterKeys.IsFinite(_searchRoiCol2))
            {
                MatchingParameterKeys.ApplyRoiEntry(parameters, _searchRoiName, _searchRoiRow1, _searchRoiCol1, _searchRoiRow2, _searchRoiCol2);
            }

            bool displayChanged = _displayConfigDirty || DisplayValuesDifferFromLoaded();
            string displayError;
            if ((parameters.Property(MatchingParameterKeys.KeyDisplayOverlay) != null || displayChanged)
                && ValidateDisplayConfig(out displayError))
            {
                WriteDisplayOverlayToDraft(parameters);
            }
        }

        private void WriteDisplayOverlayToDraft(JObject parameters)
        {
            JObject overlay = parameters[MatchingParameterKeys.KeyDisplayOverlay] as JObject;
            if (overlay == null)
            {
                overlay = new JObject();
                parameters[MatchingParameterKeys.KeyDisplayOverlay] = overlay;
            }

            JObject layers = overlay["Layers"] as JObject;
            if (layers == null)
            {
                layers = new JObject();
                overlay["Layers"] = layers;
            }

            layers["SearchRoi"] = _showSearchRoi;
            layers["FeaturePoint"] = _showFeaturePoint;
            layers["ResultContour"] = _showResultContour;
            layers["Annotation"] = _showAnnotation;

            JObject style = overlay["Style"] as JObject;
            if (style == null)
            {
                style = new JObject();
                overlay["Style"] = style;
            }

            style["OkColorHex"] = _okColorHex;
            style["NgColorHex"] = _ngColorHex;
            style["LineWidthPx"] = _lineWidthPx;
            style["FontSizePt"] = _fontSizePt;
        }

        private static JObject CloneDisplayOverlay(JObject parameters)
        {
            JObject overlay = parameters[MatchingParameterKeys.KeyDisplayOverlay] as JObject;
            return overlay != null ? (JObject)overlay.DeepClone() : new JObject();
        }

        private bool DisplayValuesDifferFromLoaded()
        {
            return _showSearchRoi != _loadedShowSearchRoi
                || _showFeaturePoint != _loadedShowFeaturePoint
                || _showResultContour != _loadedShowResultContour
                || _showAnnotation != _loadedShowAnnotation
                || !string.Equals(_okColorHex, _loadedOkColorHex, StringComparison.Ordinal)
                || !string.Equals(_ngColorHex, _loadedNgColorHex, StringComparison.Ordinal)
                || _lineWidthPx != _loadedLineWidthPx
                || _fontSizePt != _loadedFontSizePt;
        }

        private bool ValidateDisplayConfig(out string firstError)
        {
            if (!MatchingParameterKeys.IsValidColorHex(_okColorHex))
            {
                firstError = "OK 颜色必须为 #RRGGBB 或 #AARRGGBB 格式。";
                return false;
            }

            if (!MatchingParameterKeys.IsValidColorHex(_ngColorHex))
            {
                firstError = "NG 颜色必须为 #RRGGBB 或 #AARRGGBB 格式。";
                return false;
            }

            if (!MatchingParameterKeys.IsFinite(_lineWidthPx) || _lineWidthPx <= 0.0)
            {
                firstError = "叠加线宽必须为大于 0 的有限数值。";
                return false;
            }

            if (!MatchingParameterKeys.IsFinite(_fontSizePt) || _fontSizePt <= 0.0)
            {
                firstError = "叠加字号必须为大于 0 的有限数值。";
                return false;
            }

            firstError = string.Empty;
            return true;
        }

        private void WriteStringIfChanged(JObject parameters, string key, string value, string loadedValue)
        {
            string normalized = value ?? string.Empty;
            if (parameters.Property(key) != null || !string.Equals(normalized, loadedValue ?? string.Empty, StringComparison.Ordinal))
            {
                parameters[key] = normalized;
            }
        }

        private void WriteDoubleIfChanged(JObject parameters, string key, double value, double loadedValue)
        {
            if (!MatchingParameterKeys.IsFinite(value))
            {
                return;
            }

            if (parameters.Property(key) != null || value != loadedValue)
            {
                parameters[key] = value;
            }
        }

        private void WriteIntIfChanged(JObject parameters, string key, int value, int loadedValue)
        {
            if (parameters.Property(key) != null || value != loadedValue)
            {
                parameters[key] = value;
            }
        }

        private Func<MatchingTemplateDraftTrainingRequest, string> BuildDefaultTrainer()
        {
            if (_stagedModelTrainerOverride != null)
            {
                return _stagedModelTrainerOverride;
            }

            if (_matchingService == null || _previewFrameProvider == null)
            {
                return null;
            }

            return TrainTemplateToStagedFile;
        }

        private string TrainTemplateToStagedFile(MatchingTemplateDraftTrainingRequest request)
        {
            // Studio.Wpf 不直接引用 HALCON 程序集：通过反射调用 IMatchingService 的 HImage/HHandle 签名方法，
            // 避免在 WPF 工程引入 HALCON 编译依赖（与既有 StudioAppComposition 仅使用托管包装层保持一致）。
            VisionFrameSnapshot frame = null;
            IDisposable guard = null;
            try
            {
                frame = _previewFrameProvider();
                if (frame == null)
                {
                    return "缺少预览图像，无法训练模板。";
                }

                PropertyInfo imageProperty = typeof(VisionFrameSnapshot).GetProperty("Image", BindingFlags.Public | BindingFlags.Instance);
                object image = imageProperty != null ? imageProperty.GetValue(frame, null) : null;
                if (image == null)
                {
                    return "预览帧未包含有效图像。";
                }

                MatchingModelKind kind = MatchingParameterKeys.ResolveModelKind(request.ModelType);
                var templateShape = new Rectangle1RoiShape(
                    request.TemplateRoiName,
                    request.Row1,
                    request.Col1,
                    request.Row2,
                    request.Col2);
                var matchingRequest = new MatchingTrainRequest(
                    templateShape,
                    kind,
                    request.StartPhiDeg,
                    request.EndPhiDeg,
                    request.MinScale,
                    request.MaxScale,
                    request.Threshold,
                    "use_polarity");

                MethodInfo trainMethod = typeof(IMatchingService).GetMethod("TrainModel", BindingFlags.Public | BindingFlags.Instance);
                if (trainMethod == null)
                {
                    return "训练模板失败：模板服务缺少 TrainModel 契约。";
                }

                object trained = trainMethod.Invoke(_matchingService, new object[] { image, matchingRequest });
                if (trained == null || !ReadBooleanProperty(trained, "IsSuccess"))
                {
                    string trainMessage = trained != null ? ReadStringProperty(trained, "Message") : string.Empty;
                    return "训练模板失败：" + (string.IsNullOrWhiteSpace(trainMessage) ? "未返回有效训练结果。" : trainMessage);
                }

                object guardObject = ReadObjectProperty(trained, "Value");
                guard = guardObject as IDisposable;
                if (guard == null)
                {
                    return "训练模板失败：未获得模板句柄。";
                }

                object handle = ReadObjectProperty(guardObject, "Value");
                if (handle == null)
                {
                    return "训练模板失败：模板句柄为空。";
                }

                MethodInfo saveMethod = typeof(IMatchingService).GetMethod("SaveModel", BindingFlags.Public | BindingFlags.Instance);
                if (saveMethod == null)
                {
                    return "保存暂存模板失败：模板服务缺少 SaveModel 契约。";
                }

                object saved = saveMethod.Invoke(_matchingService, new object[] { handle, request.StagedFilePath });
                if (saved == null || !ReadBooleanProperty(saved, "IsSuccess"))
                {
                    string saveMessage = saved != null ? ReadStringProperty(saved, "Message") : string.Empty;
                    return "保存暂存模板失败：" + (string.IsNullOrWhiteSpace(saveMessage) ? "未返回保存结果。" : saveMessage);
                }

                return null;
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Exception root = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                Trace.TraceWarning("训练模板到暂存文件失败：{0}", root.Message);
                return "训练模板失败：" + root.Message;
            }
            finally
            {
                if (guard != null)
                {
                    guard.Dispose();
                }

                if (frame != null)
                {
                    frame.Dispose();
                }
            }
        }

        private static object ReadObjectProperty(object instance, string propertyName)
        {
            if (instance == null || string.IsNullOrEmpty(propertyName))
            {
                return null;
            }

            PropertyInfo property = instance.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            return property != null ? property.GetValue(instance, null) : null;
        }

        private static bool ReadBooleanProperty(object instance, string propertyName)
        {
            object value = ReadObjectProperty(instance, propertyName);
            return value is bool && (bool)value;
        }

        private static string ReadStringProperty(object instance, string propertyName)
        {
            object value = ReadObjectProperty(instance, propertyName);
            return value as string ?? string.Empty;
        }

        private void TrackLocalPendingPath(string relativePath)
        {
            string normalized = relativePath.Trim();
            for (int i = 0; i < _localPendingInvalidationPaths.Count; i++)
            {
                if (string.Equals(_localPendingInvalidationPaths[i], normalized, StringComparison.Ordinal))
                {
                    return;
                }
            }

            _localPendingInvalidationPaths.Add(normalized);
        }

        private void ResetTrialOutputs()
        {
            _lastTrialGenerationId = 0;
            _trialOutputX = "—";
            _trialOutputY = "—";
            _trialOutputPhi = "—";
            _trialOutputScore = "—";
            _trialOutputScale = "—";
            _trialOutputStateText = "尚未试算";
        }

        private bool SetEditableField<T>(ref T field, T value, string propertyName)
        {
            if (_isLoading)
            {
                field = value;
                return false;
            }

            if (!CanEdit)
            {
                return false;
            }

            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private bool SetDisplayField<T>(ref T field, T value, string propertyName)
        {
            if (_isLoading)
            {
                field = value;
                return false;
            }

            if (!CanEdit)
            {
                return false;
            }

            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private static bool IsRoiRectangleValid(double row1, double col1, double row2, double col2)
        {
            return MatchingParameterKeys.IsFinite(row1)
                && MatchingParameterKeys.IsFinite(col1)
                && MatchingParameterKeys.IsFinite(row2)
                && MatchingParameterKeys.IsFinite(col2)
                && row2 > row1
                && col2 > col1;
        }

        private static string FormatDisplayNumber(double value)
        {
            if (!MatchingParameterKeys.IsFinite(value))
            {
                return "—";
            }

            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static string FormatPortValue(IReadOnlyDictionary<string, object> ports, string portKey)
        {
            if (ports == null || string.IsNullOrEmpty(portKey))
            {
                return "—";
            }

            object value;
            if (!ports.TryGetValue(portKey, out value) || value == null)
            {
                return "—";
            }

            if (value is double)
            {
                return FormatDisplayNumber((double)value);
            }

            if (value is float)
            {
                return FormatDisplayNumber((float)value);
            }

            if (value is decimal)
            {
                return FormatDisplayNumber((double)(decimal)value);
            }

            if (value is int || value is long || value is short || value is byte)
            {
                return Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            }

            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            return string.IsNullOrEmpty(text) ? "—" : text;
        }

        private static string DescribeTrialState(OperatorEditorTrialSnapshot snapshot)
        {
            if (!string.IsNullOrWhiteSpace(snapshot.Message))
            {
                return snapshot.Message;
            }

            switch (snapshot.NodeState)
            {
                case StudioNodeRunState.Ok:
                    return "试算完成";
                case StudioNodeRunState.BusinessNg:
                    return "试算完成（业务 NG）";
                case StudioNodeRunState.AlgorithmFailed:
                    return "试算失败";
                case StudioNodeRunState.Canceled:
                    return "试算已取消";
                case StudioNodeRunState.Skipped:
                    return "试算跳过";
                case StudioNodeRunState.Disabled:
                    return "节点已禁用";
                default:
                    return "尚未试算";
            }
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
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
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(MatchingOperatorEditorViewModel));
            }
        }

        /// <summary>轻量中继命令：CanExecute 实时由编辑状态决定。</summary>
        private sealed class RelayCommand : ICommand
        {
            private readonly Action _execute;
            private readonly Func<bool> _canExecute;

            public RelayCommand(Action execute, Func<bool> canExecute)
            {
                _execute = execute ?? throw new ArgumentNullException(nameof(execute));
                _canExecute = canExecute;
            }

            public event EventHandler CanExecuteChanged
            {
                add { }
                remove { }
            }

            public bool CanExecute(object parameter)
            {
                return _canExecute == null || _canExecute();
            }

            public void Execute(object parameter)
            {
                if (CanExecute(parameter))
                {
                    _execute();
                }
            }
        }
    }
}
