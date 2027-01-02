using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.Matching
{
    /// <summary>
    /// 三级模板草稿的训练请求：由三级窗口确认时组装并交给注入的训练委托
    /// （生产环境委托内部调用 <see cref="Veyora.Halcon.IMatchingService.TrainModel"/> / SaveModel，
    /// 测试环境可注入受控写入委托，无需 HALCON 句柄）。
    /// </summary>
    public sealed class MatchingTemplateDraftTrainingRequest
    {
        /// <summary>初始化训练请求。</summary>
        public MatchingTemplateDraftTrainingRequest(
            string modelType,
            int threshold,
            int starLevels,
            int overLevels,
            string templateRoiName,
            double row1,
            double col1,
            double row2,
            double col2,
            double startPhiDeg,
            double endPhiDeg,
            double minScale,
            double maxScale,
            string stagedFilePath)
        {
            ModelType = modelType ?? string.Empty;
            Threshold = threshold;
            StarLevels = starLevels;
            OverLevels = overLevels;
            TemplateRoiName = templateRoiName ?? string.Empty;
            Row1 = row1;
            Col1 = col1;
            Row2 = row2;
            Col2 = col2;
            StartPhiDeg = startPhiDeg;
            EndPhiDeg = endPhiDeg;
            MinScale = minScale;
            MaxScale = maxScale;
            StagedFilePath = stagedFilePath ?? string.Empty;
        }

        /// <summary>模板类型（"形状模板" 或 "灰度模板"）。</summary>
        public string ModelType { get; }

        /// <summary>模板训练对比度阈值（>= 20）。</summary>
        public int Threshold { get; }

        /// <summary>金字塔起始层级（>= 0）。</summary>
        public int StarLevels { get; }

        /// <summary>金字塔结束层级（>= 0）。</summary>
        public int OverLevels { get; }

        /// <summary>训练 ROI 键名（优先沿用已有 `{NodeName}Templet` / `{NodeName}Template`）。</summary>
        public string TemplateRoiName { get; }

        /// <summary>训练 ROI 上边界（px）。</summary>
        public double Row1 { get; }

        /// <summary>训练 ROI 左边界（px）。</summary>
        public double Col1 { get; }

        /// <summary>训练 ROI 下边界（px）。</summary>
        public double Row2 { get; }

        /// <summary>训练 ROI 右边界（px）。</summary>
        public double Col2 { get; }

        /// <summary>训练角度范围起始（deg，继承二级草稿 mStarPhi）。</summary>
        public double StartPhiDeg { get; }

        /// <summary>训练角度范围结束（deg，继承二级草稿 mOverPhi）。</summary>
        public double EndPhiDeg { get; }

        /// <summary>训练最小缩放（继承二级草稿 mMinScale）。</summary>
        public double MinScale { get; }

        /// <summary>训练最大缩放（继承二级草稿 mMaxScale）。</summary>
        public double MaxScale { get; }

        /// <summary>隔离暂存目录中的目标 `.shm` / `.ncm` 绝对路径。</summary>
        public string StagedFilePath { get; }
    }

    /// <summary>
    /// 独立三级模板草稿窗视图模型（TBD-07）：
    /// 编辑二级草稿的独立子草稿（模板类型、对比度阈值、金字塔层级、训练 ROI、模板参考中心与锁定）；
    /// 1. 打开时在隔离暂存目录 `.staging-models/` 新建本次窗口专属的暂存训练文件；
    /// 2. 「取消 / X」立即删除本次新建的暂存文件，二级草稿与现网 `.shm` 零改动；
    /// 3. 「确定」仅调用注入的 ApplySubDraft 回调写入二级草稿并登记暂存映射与待失效相对路径，绝不直接写主文档或覆盖现网 `.shm`；
    /// 4. 「锁定」只保护模板参考中心坐标不被拖动或重算改写，不影响运行期匹配。
    /// 线程规则：仅在 UI/STA 线程操作。
    /// </summary>
    public sealed class MatchingTemplateDraftViewModel : INotifyPropertyChanged, IDisposable
    {
        private static readonly IReadOnlyList<string> SupportedModelTypes =
            new ReadOnlyCollection<string>(new List<string> { MatchingParameterKeys.ModelTypeShape, MatchingParameterKeys.ModelTypeGray });

        private readonly string _nodeName;
        private readonly string _nodeId;
        private readonly ProjectNode _secondaryDraft;
        private readonly MatchingTemplateStagingSession _stagingSession;
        private readonly Func<MatchingTemplateDraftTrainingRequest, string> _stagedModelTrainer;
        private readonly Action<Action<ProjectNode>, string> _applySubDraft;
        private readonly Action<string, string> _registerStagedModel;
        private readonly bool _isReadOnly;

        private readonly double _trainingStartPhiDeg;
        private readonly double _trainingEndPhiDeg;
        private readonly double _trainingMinScale;
        private readonly double _trainingMaxScale;
        private readonly string _existingModelPath;
        private readonly string _templateRoiKey;

        private string _modelType;
        private int _threshold;
        private int _starLevels;
        private int _overLevels;
        private double _templateRoiRow1;
        private double _templateRoiCol1;
        private double _templateRoiRow2;
        private double _templateRoiCol2;
        private double _referenceCenterX;
        private double _referenceCenterY;
        private double _referenceCenterPhiRad;
        private bool _referenceCenterStatus;
        private bool _isReferenceCenterLocked;

        private string _stagedFilePath;
        private bool _stagedFileReady;
        private string _validationMessage;
        private bool _confirmed;
        private bool _cancelled;
        private bool _closed;
        private bool _disposed;

        /// <summary>
        /// 初始化三级模板草稿视图模型并从二级草稿读取初始子草稿状态。
        /// </summary>
        public MatchingTemplateDraftViewModel(
            string nodeName,
            string nodeId,
            ProjectNode secondaryDraft,
            MatchingTemplateStagingSession stagingSession,
            Func<MatchingTemplateDraftTrainingRequest, string> stagedModelTrainer,
            Action<Action<ProjectNode>, string> applySubDraft,
            Action<string, string> registerStagedModel,
            bool isReadOnly = false)
        {
            if (secondaryDraft == null)
            {
                throw new ArgumentNullException(nameof(secondaryDraft));
            }

            if (applySubDraft == null)
            {
                throw new ArgumentNullException(nameof(applySubDraft));
            }

            _nodeName = nodeName ?? string.Empty;
            _nodeId = nodeId ?? string.Empty;
            _secondaryDraft = secondaryDraft;
            _stagingSession = stagingSession;
            _stagedModelTrainer = stagedModelTrainer;
            _applySubDraft = applySubDraft;
            _registerStagedModel = registerStagedModel;
            _isReadOnly = isReadOnly;
            _validationMessage = string.Empty;

            JObject parameters = secondaryDraft.Parameters ?? new JObject();
            _modelType = MatchingParameterKeys.NormalizeModelType(MatchingParameterKeys.ReadString(parameters, "mModelType", MatchingParameterKeys.ModelTypeShape));
            _threshold = MatchingParameterKeys.ReadInt(parameters, "mThreshold", 30);
            _starLevels = MatchingParameterKeys.ReadInt(parameters, "mStarLevels", 0);
            _overLevels = MatchingParameterKeys.ReadInt(parameters, "mOverLevels", 0);

            _trainingStartPhiDeg = MatchingParameterKeys.ReadDouble(parameters, "mStarPhi", -180.0);
            _trainingEndPhiDeg = MatchingParameterKeys.ReadDouble(parameters, "mOverPhi", 180.0);
            _trainingMinScale = MatchingParameterKeys.ReadDouble(parameters, "mMinScale", 1.0);
            _trainingMaxScale = MatchingParameterKeys.ReadDouble(parameters, "mMaxScale", 1.0);

            _existingModelPath = secondaryDraft.ModelPath ?? string.Empty;

            JObject roiList = parameters["mRoiList"] as JObject;
            JProperty templateRoiProperty = MatchingParameterKeys.FindTemplateRoiProperty(roiList, _nodeName);
            if (templateRoiProperty != null && templateRoiProperty.Value is JObject)
            {
                _templateRoiKey = templateRoiProperty.Name;
                JObject templateRoi = (JObject)templateRoiProperty.Value;
                _templateRoiRow1 = MatchingParameterKeys.ReadDouble(templateRoi, "row1", 0.0);
                _templateRoiCol1 = MatchingParameterKeys.ReadDouble(templateRoi, "col1", 0.0);
                _templateRoiRow2 = MatchingParameterKeys.ReadDouble(templateRoi, "row2", 0.0);
                _templateRoiCol2 = MatchingParameterKeys.ReadDouble(templateRoi, "col2", 0.0);
            }
            else
            {
                _templateRoiKey = MatchingParameterKeys.BuildTemplateRoiKey(_nodeName);
                _templateRoiRow1 = 0.0;
                _templateRoiCol1 = 0.0;
                _templateRoiRow2 = 0.0;
                _templateRoiCol2 = 0.0;
            }

            JObject modeCoord = parameters["mModeCoord"] as JObject;
            _referenceCenterX = MatchingParameterKeys.ReadDouble(modeCoord, "X", 0.0);
            _referenceCenterY = MatchingParameterKeys.ReadDouble(modeCoord, "Y", 0.0);
            _referenceCenterPhiRad = MatchingParameterKeys.ReadDouble(modeCoord, "Phi", 0.0);
            _referenceCenterStatus = MatchingParameterKeys.ReadBool(modeCoord, "Status", false);
            _isReferenceCenterLocked = MatchingParameterKeys.ReadBool(parameters, "mModeCoordLocked", false);

            InitializeStagedModelFile();
        }

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>是否为只读草稿（只读会话禁止确认与改写）。</summary>
        public bool IsReadOnly
        {
            get { return _isReadOnly; }
        }

        /// <summary>是否允许编辑（非只读且未关闭）。</summary>
        public bool CanEdit
        {
            get { return !_isReadOnly && !_closed; }
        }

        /// <summary>可选的模板类型集合（形状模板 / 灰度模板）。</summary>
        public IReadOnlyList<string> ModelTypes
        {
            get { return SupportedModelTypes; }
        }

        /// <summary>模板类型（"形状模板" 或 "灰度模板"）。</summary>
        public string ModelType
        {
            get { return _modelType; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                string normalized = value ?? string.Empty;
                if (SetEditableField(ref _modelType, normalized, nameof(ModelType)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>模板训练对比度阈值（必填 >= 20，对应 mThreshold）。</summary>
        public int Threshold
        {
            get { return _threshold; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                if (SetEditableField(ref _threshold, value, nameof(Threshold)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>金字塔起始层级（>= 0，对应 mStarLevels）。</summary>
        public int StarLevels
        {
            get { return _starLevels; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                if (SetEditableField(ref _starLevels, value, nameof(StarLevels)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>金字塔结束层级（>= 0，对应 mOverLevels）。</summary>
        public int OverLevels
        {
            get { return _overLevels; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                if (SetEditableField(ref _overLevels, value, nameof(OverLevels)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>训练 ROI 键名（已有历史键原样沿用，缺失时使用 `{NodeName}Templet`）。</summary>
        public string TemplateRoiName
        {
            get { return _templateRoiKey; }
        }

        /// <summary>训练 ROI 上边界（px）。</summary>
        public double TemplateRoiRow1
        {
            get { return _templateRoiRow1; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                if (SetEditableField(ref _templateRoiRow1, value, nameof(TemplateRoiRow1)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>训练 ROI 左边界（px）。</summary>
        public double TemplateRoiCol1
        {
            get { return _templateRoiCol1; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                if (SetEditableField(ref _templateRoiCol1, value, nameof(TemplateRoiCol1)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>训练 ROI 下边界（px）。</summary>
        public double TemplateRoiRow2
        {
            get { return _templateRoiRow2; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                if (SetEditableField(ref _templateRoiRow2, value, nameof(TemplateRoiRow2)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>训练 ROI 右边界（px）。</summary>
        public double TemplateRoiCol2
        {
            get { return _templateRoiCol2; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                if (SetEditableField(ref _templateRoiCol2, value, nameof(TemplateRoiCol2)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>模板参考中心 X（列坐标，px，对应 mModeCoord.X）；锁定或只读时禁止改写。</summary>
        public double ReferenceCenterX
        {
            get { return _referenceCenterX; }
            set
            {
                if (!CanEditReferenceCenterCoordinate)
                {
                    return;
                }

                if (SetEditableField(ref _referenceCenterX, value, nameof(ReferenceCenterX)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>模板参考中心 Y（行坐标，px，对应 mModeCoord.Y）；锁定或只读时禁止改写。</summary>
        public double ReferenceCenterY
        {
            get { return _referenceCenterY; }
            set
            {
                if (!CanEditReferenceCenterCoordinate)
                {
                    return;
                }

                if (SetEditableField(ref _referenceCenterY, value, nameof(ReferenceCenterY)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>模板参考中心角度 Phi（rad，对应 mModeCoord.Phi）；锁定或只读时禁止改写。</summary>
        public double ReferenceCenterPhiRad
        {
            get { return _referenceCenterPhiRad; }
            set
            {
                if (!CanEditReferenceCenterCoordinate)
                {
                    return;
                }

                if (SetEditableField(ref _referenceCenterPhiRad, value, nameof(ReferenceCenterPhiRad)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>模板参考中心是否已设置（对应 mModeCoord.Status）。</summary>
        public bool ReferenceCenterStatus
        {
            get { return _referenceCenterStatus; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                if (SetEditableField(ref _referenceCenterStatus, value, nameof(ReferenceCenterStatus)))
                {
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>
        /// 锁定模板参考中心坐标（对应 mModeCoordLocked）：仅阻止画布拖动或自动重算改写参考中心，不影响运行期匹配。
        /// </summary>
        public bool IsReferenceCenterLocked
        {
            get { return _isReferenceCenterLocked; }
            set
            {
                if (!CanEdit)
                {
                    return;
                }

                if (SetEditableField(ref _isReferenceCenterLocked, value, nameof(IsReferenceCenterLocked)))
                {
                    OnPropertyChanged(nameof(IsReferenceCenterCoordinateEditable));
                    ClearValidationMessage();
                }
            }
        }

        /// <summary>参考中心坐标输入框是否可用（未锁定且非只读）。</summary>
        public bool IsReferenceCenterCoordinateEditable
        {
            get { return CanEditReferenceCenterCoordinate; }
        }

        /// <summary>本次三级窗口专属的隔离暂存 `.shm` / `.ncm` 绝对路径；未注入暂存会话时为空串。</summary>
        public string StagedFilePath
        {
            get { return _stagedFilePath ?? string.Empty; }
        }

        /// <summary>本次三级窗口是否成功创建了暂存文件。</summary>
        public bool HasStagedFile
        {
            get { return _stagedFileReady && !string.IsNullOrWhiteSpace(_stagedFilePath); }
        }

        /// <summary>校验或训练失败提示（成功或初始为空串）。</summary>
        public string ValidationMessage
        {
            get { return _validationMessage ?? string.Empty; }
        }

        /// <summary>是否存在校验/训练错误提示。</summary>
        public bool HasValidationError
        {
            get { return !string.IsNullOrWhiteSpace(_validationMessage); }
        }

        /// <summary>是否已点击「确定」并成功写入二级草稿。</summary>
        public bool IsConfirmed
        {
            get { return _confirmed; }
        }

        /// <summary>是否已取消（含 X 关闭）。</summary>
        public bool IsCancelled
        {
            get { return _cancelled; }
        }

        /// <summary>当前窗口是否已结束（确认或取消后为 true）。</summary>
        public bool IsClosed
        {
            get { return _closed; }
        }

        private bool CanEditReferenceCenterCoordinate
        {
            get { return !_isReadOnly && !_isReferenceCenterLocked && !_closed; }
        }

        /// <summary>
        /// 尝试由画布拖动或自动重算写入模板参考中心坐标：
        /// 处于锁定状态或只读时拒绝改写并返回 false；解锁后写入并返回 true。
        /// </summary>
        public bool TryApplyReferenceCenter(double x, double y, double phiRad, bool status)
        {
            ThrowIfDisposed();
            if (!CanEditReferenceCenterCoordinate)
            {
                return false;
            }

            bool changed = false;
            changed |= SetEditableField(ref _referenceCenterX, x, nameof(ReferenceCenterX));
            changed |= SetEditableField(ref _referenceCenterY, y, nameof(ReferenceCenterY));
            changed |= SetEditableField(ref _referenceCenterPhiRad, phiRad, nameof(ReferenceCenterPhiRad));
            changed |= SetEditableField(ref _referenceCenterStatus, status, nameof(ReferenceCenterStatus));
            if (changed)
            {
                ClearValidationMessage();
            }

            return true;
        }

        /// <summary>
        /// 「确定」：校验子草稿、按需训练到隔离暂存文件、仅调用注入的 ApplySubDraft 回调写入二级草稿，
        /// 并登记暂存映射与待失效相对路径；绝不直接写主文档或覆盖现网 `.shm`。
        /// </summary>
        public bool TryConfirm()
        {
            ThrowIfDisposed();
            if (_closed)
            {
                return false;
            }

            if (_isReadOnly)
            {
                SetValidationMessage("当前编辑器处于只读模式，禁止提交模板配置。");
                return false;
            }

            string error;
            if (!ValidateFields(out error))
            {
                SetValidationMessage(error);
                return false;
            }

            bool hasStagedModel = _stagingSession != null && HasStagedFile;
            string targetRelativeModelPath = null;
            if (hasStagedModel)
            {
                try
                {
                    targetRelativeModelPath = ResolveTargetRelativeModelPath();
                }
                catch (ArgumentException ex)
                {
                    SetValidationMessage("模板输出路径非法：" + ex.Message);
                    return false;
                }

                if (_stagedModelTrainer != null)
                {
                    var trainingRequest = new MatchingTemplateDraftTrainingRequest(
                        _modelType,
                        _threshold,
                        _starLevels,
                        _overLevels,
                        _templateRoiKey,
                        _templateRoiRow1,
                        _templateRoiCol1,
                        _templateRoiRow2,
                        _templateRoiCol2,
                        _trainingStartPhiDeg,
                        _trainingEndPhiDeg,
                        _trainingMinScale,
                        _trainingMaxScale,
                        _stagedFilePath);
                    string trainingError = null;
                    try
                    {
                        trainingError = _stagedModelTrainer(trainingRequest);
                    }
                    catch (Exception ex) when (IsRecoverable(ex))
                    {
                        Trace.TraceWarning("三级模板草稿训练暂存模型异常：{0}", ex.Message);
                        trainingError = "训练模板失败：" + ex.Message;
                    }

                    if (!string.IsNullOrWhiteSpace(trainingError))
                    {
                        SetValidationMessage(trainingError.Trim());
                        return false;
                    }
                }

                if (!File.Exists(_stagedFilePath))
                {
                    SetValidationMessage("暂存模板文件不存在，无法提交模板配置：" + _stagedFilePath);
                    return false;
                }
            }

            string modelType = _modelType;
            int threshold = _threshold;
            int starLevels = _starLevels;
            int overLevels = _overLevels;
            string templateRoiKey = _templateRoiKey;
            double row1 = _templateRoiRow1;
            double col1 = _templateRoiCol1;
            double row2 = _templateRoiRow2;
            double col2 = _templateRoiCol2;
            double referenceX = _referenceCenterX;
            double referenceY = _referenceCenterY;
            double referencePhiRad = _referenceCenterPhiRad;
            bool referenceStatus = _referenceCenterStatus;
            bool referenceLocked = _isReferenceCenterLocked;
            string modelPathToApply = hasStagedModel ? targetRelativeModelPath : null;

            Action<ProjectNode> applyAction = draft =>
            {
                MatchingParameterKeys.ApplyTemplateDraft(
                    draft,
                    modelType,
                    threshold,
                    starLevels,
                    overLevels,
                    templateRoiKey,
                    row1,
                    col1,
                    row2,
                    col2,
                    referenceX,
                    referenceY,
                    referencePhiRad,
                    referenceStatus,
                    referenceLocked,
                    modelPathToApply);
            };

            try
            {
                _applySubDraft(applyAction, modelPathToApply);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("三级模板草稿写入二级草稿失败：{0}", ex.Message);
                SetValidationMessage("写入模板草稿失败：" + ex.Message);
                return false;
            }

            if (hasStagedModel)
            {
                try
                {
                    _stagingSession.RegisterMapping(_stagedFilePath, targetRelativeModelPath);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    Trace.TraceWarning("登记模板暂存映射失败：{0}", ex.Message);
                    SetValidationMessage("登记暂存模板失败：" + ex.Message);
                    return false;
                }

                if (_registerStagedModel != null)
                {
                    _registerStagedModel(_stagedFilePath, targetRelativeModelPath);
                }
            }

            _confirmed = true;
            _closed = true;
            _cancelled = false;
            SetValidationMessage(string.Empty);
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(IsReferenceCenterCoordinateEditable));
            OnPropertyChanged(nameof(IsConfirmed));
            OnPropertyChanged(nameof(IsClosed));
            return true;
        }

        /// <summary>
        /// 「取消 / X」：立即删除本次三级窗口新建的隔离暂存文件，二级草稿与现网 `.shm` 零改动；重复调用幂等安全。
        /// </summary>
        public void Cancel()
        {
            if (_disposed || _confirmed || _cancelled)
            {
                if (!_disposed && _cancelled)
                {
                    _closed = true;
                }

                return;
            }

            _cancelled = true;
            _closed = true;
            DeleteOwnStagedFile();
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(IsReferenceCenterCoordinateEditable));
            OnPropertyChanged(nameof(IsCancelled));
            OnPropertyChanged(nameof(IsClosed));
        }

        /// <summary>释放子草稿：未确认时等价于取消（清理本次暂存文件）；重复调用幂等安全。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (!_confirmed && !_cancelled)
            {
                Cancel();
            }

            _disposed = true;
        }

        private void InitializeStagedModelFile()
        {
            if (_stagingSession == null || _isReadOnly)
            {
                _stagedFilePath = null;
                _stagedFileReady = false;
                return;
            }

            string extension = MatchingParameterKeys.ResolveModelExtension(_modelType);
            try
            {
                _stagedFilePath = _stagingSession.AllocateStagedFilePath(
                    string.IsNullOrWhiteSpace(_nodeId) ? _nodeName : _nodeId,
                    extension);

                // 若现网已有同目标模型，先复制一份作为暂存工作副本，确保无真实训练器时提交也不会损坏既有模型。
                string existingFullPath = null;
                if (!string.IsNullOrWhiteSpace(_existingModelPath))
                {
                    try
                    {
                        existingFullPath = _stagingSession.Store.ResolveTargetFullPath(_existingModelPath);
                    }
                    catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
                    {
                        Trace.TraceWarning("现有模板路径不是合法相对路径，将使用新目标路径：{0}", ex.Message);
                    }
                }

                if (!string.IsNullOrEmpty(existingFullPath) && File.Exists(existingFullPath))
                {
                    File.Copy(existingFullPath, _stagedFilePath, true);
                }
                else
                {
                    File.WriteAllBytes(_stagedFilePath, new byte[0]);
                }

                _stagedFileReady = true;
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("创建隔离暂存模型文件失败：{0}", ex.Message);
                _stagedFileReady = false;
            }
        }

        private string ResolveTargetRelativeModelPath()
        {
            string extension = MatchingParameterKeys.ResolveModelExtension(_modelType);
            string normalizedExisting = null;
            if (!string.IsNullOrWhiteSpace(_existingModelPath))
            {
                try
                {
                    normalizedExisting = MatchingTemplateStagingStore.NormalizeTargetRelativePath(_existingModelPath);
                }
                catch (ArgumentException ex)
                {
                    Trace.TraceWarning("现有模板路径非法，回退到按节点生成的目标路径：{0}", ex.Message);
                }
            }

            if (string.IsNullOrWhiteSpace(normalizedExisting))
            {
                string seed = string.IsNullOrWhiteSpace(_nodeId) ? _nodeName : _nodeId;
                string safeName = MatchingTemplateStagingStore.SanitizeFileNameSegment(seed, "matching");
                return "models/" + safeName + extension;
            }

            string currentExtension = Path.GetExtension(normalizedExisting);
            if (string.Equals(currentExtension, extension, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedExisting;
            }

            string withoutExtension = string.IsNullOrEmpty(currentExtension)
                ? normalizedExisting
                : normalizedExisting.Substring(0, normalizedExisting.Length - currentExtension.Length);
            return withoutExtension + extension;
        }

        private bool ValidateFields(out string firstError)
        {
            if (!MatchingParameterKeys.IsSupportedModelType(_modelType))
            {
                firstError = "模板类型只能为“形状模板”或“灰度模板”。";
                return false;
            }

            if (_threshold < 20)
            {
                firstError = "对比度阈值必须不小于 20。";
                return false;
            }

            if (_starLevels < 0 || _overLevels < 0)
            {
                firstError = "金字塔层级必须为不小于 0 的整数。";
                return false;
            }

            if (!MatchingParameterKeys.IsFinite(_templateRoiRow1)
                || !MatchingParameterKeys.IsFinite(_templateRoiCol1)
                || !MatchingParameterKeys.IsFinite(_templateRoiRow2)
                || !MatchingParameterKeys.IsFinite(_templateRoiCol2))
            {
                firstError = "训练区域坐标必须为有限数值。";
                return false;
            }

            if (_templateRoiRow2 <= _templateRoiRow1 || _templateRoiCol2 <= _templateRoiCol1)
            {
                firstError = "训练区域需满足右下坐标大于左上坐标（row2 > row1 且 col2 > col1）。";
                return false;
            }

            if (!MatchingParameterKeys.IsFinite(_referenceCenterX)
                || !MatchingParameterKeys.IsFinite(_referenceCenterY)
                || !MatchingParameterKeys.IsFinite(_referenceCenterPhiRad))
            {
                firstError = "模板参考中心坐标必须为有限数值。";
                return false;
            }

            if (_stagedModelTrainer != null)
            {
                if (!MatchingParameterKeys.IsFinite(_trainingStartPhiDeg)
                    || !MatchingParameterKeys.IsFinite(_trainingEndPhiDeg)
                    || _trainingEndPhiDeg < _trainingStartPhiDeg)
                {
                    firstError = "训练角度范围无效：需满足结束角不小于起始角。";
                    return false;
                }

                if (!MatchingParameterKeys.IsFinite(_trainingMinScale) || _trainingMinScale <= 0.0
                    || !MatchingParameterKeys.IsFinite(_trainingMaxScale) || _trainingMaxScale < _trainingMinScale)
                {
                    firstError = "训练缩放范围无效：需满足最小缩放大于 0 且最大缩放不小于最小缩放。";
                    return false;
                }
            }

            firstError = string.Empty;
            return true;
        }

        private void DeleteOwnStagedFile()
        {
            if (_stagingSession == null || string.IsNullOrWhiteSpace(_stagedFilePath))
            {
                return;
            }

            try
            {
                _stagingSession.DeleteUncommittedStagedFile(_stagedFilePath);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("清理三级模板暂存文件失败：{0}", ex.Message);
            }
            finally
            {
                _stagedFileReady = false;
            }
        }

        private void SetValidationMessage(string message)
        {
            string normalized = message ?? string.Empty;
            if (string.Equals(_validationMessage, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _validationMessage = normalized;
            OnPropertyChanged(nameof(ValidationMessage));
            OnPropertyChanged(nameof(HasValidationError));
        }

        private void ClearValidationMessage()
        {
            if (!string.IsNullOrEmpty(_validationMessage))
            {
                SetValidationMessage(string.Empty);
            }
        }

        private bool SetEditableField<T>(ref T field, T value, string propertyName)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(MatchingTemplateDraftViewModel));
            }
        }
    }
}
