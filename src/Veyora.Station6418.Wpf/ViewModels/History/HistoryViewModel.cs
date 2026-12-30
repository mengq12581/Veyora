using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.Input;

using Veyora.Core;
using Veyora.Halcon;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;
using Veyora.Wpf.Common.ViewModels;

namespace Veyora.Station6418.Wpf.ViewModels.History
{
    /// <summary>历史追溯页整件归档列表行视图模型：包装 <see cref="TraceRunSummary"/> 并投影判定语义。</summary>
    public sealed class HistoryRunRowViewModel
    {
        /// <summary>由归档摘要创建行视图模型。</summary>
        public HistoryRunRowViewModel(TraceRunSummary summary)
        {
            Summary = summary ?? new TraceRunSummary();
        }

        /// <summary>原始归档摘要。</summary>
        public TraceRunSummary Summary { get; }

        /// <summary>轮次唯一标识。</summary>
        public string Id
        {
            get { return Summary.Id ?? string.Empty; }
        }

        /// <summary>检测开始本地时间文本。</summary>
        public string Started
        {
            get { return Summary.Started ?? string.Empty; }
        }

        /// <summary>产品版本标签。</summary>
        public string Product
        {
            get { return Summary.Product ?? string.Empty; }
        }

        /// <summary>产品序列号。</summary>
        public string Serial
        {
            get { return Summary.Serial ?? string.Empty; }
        }

        /// <summary>载具标识。</summary>
        public string Carrier
        {
            get { return Summary.Carrier ?? string.Empty; }
        }

        /// <summary>判定结果（OK / NG）。</summary>
        public string Verdict
        {
            get { return Summary.Verdict ?? string.Empty; }
        }

        /// <summary>异常孔位摘要。</summary>
        public string Failed
        {
            get { return Summary.Failed ?? string.Empty; }
        }

        /// <summary>是否通过。</summary>
        public bool IsPass
        {
            get { return string.Equals(Summary.Verdict, "OK", StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>判定语义等级。</summary>
        public StatusSeverity VerdictSeverity
        {
            get { return IsPass ? StatusSeverity.Ok : StatusSeverity.Ng; }
        }
    }

    /// <summary>
    /// 历史追溯页视图模型：快捷日期 / 关键字 / 判定筛选、SQLite 阻塞可取消分页倒序查询、
    /// 80 ms 防抖明细加载（代次防陈旧）、同款孔位图投影、锁前/锁后双图原图/标注切换与四项实测-限值映射。
    /// 严格不持有任何 Window / 控件引用；所有外部异步结果回写前均核对代次，过期快照立即释放。
    /// </summary>
    public sealed class HistoryViewModel : ViewModelBase, IDisposable
    {
        private const string EmptyStagePlaceholder = "本阶段未采集/跳过";

        private readonly ITraceArchiveService _archiveService;
        private readonly IHistoryShellAdapter _shellAdapter;
        private readonly IHistoryImageLoader _imageLoader;
        private readonly string _archiveRoot;
        private readonly Func<DateTime> _nowProvider;
        private readonly int _detailDebounceMs;

        private CancellationTokenSource _queryCts;
        private CancellationTokenSource _detailCts;
        private CancellationTokenSource _imageCts;
        private int _queryGeneration;
        private int _detailGeneration;
        private int _imageGeneration;
        private bool _disposed;
        private bool _suppressDatePresetSync;
        private HistoryDatePreset _selectedPreset;
        private DateTime? _fromDate;
        private DateTime? _untilDate;
        private string _keyword = string.Empty;
        private string _selectedVerdict = "全部";
        private bool _showOriginalImage;
        private int _pageIndex;
        private bool _hasNextPage;
        private HistoryRunRowViewModel _selectedRun;
        private HistoryHoleRowViewModel _selectedHoleRow;
        private string _selectedHoleKey;
        private VisionFrameSnapshot _preSnapshot;
        private VisionFrameSnapshot _postSnapshot;
        private string _prePlaceholderText = string.Empty;
        private string _postPlaceholderText = string.Empty;
        private bool _isDualPart;
        private Task _detailLoadTask = Task.CompletedTask;
        private Task _imageLoadTask = Task.CompletedTask;

        /// <summary>初始化历史追溯页视图模型。</summary>
        /// <param name="archiveService">追溯归档服务（真实 SQLite 索引与 result.json 读取）。</param>
        /// <param name="shellAdapter">打开归档目录的 Shell 适配器；为空时仅提示不打开。</param>
        /// <param name="imageLoader">归档图像加载器；为空时使用 HALCON 默认实现。</param>
        /// <param name="archiveRoot">归档根目录（用于拼装图像完整路径与打开目录）。</param>
        /// <param name="localNowProvider">可注入本地时钟（测试固定“今日”）。</param>
        /// <param name="pageSize">每页条数，默认 50。</param>
        /// <param name="detailDebounceMs">明细加载防抖毫秒数，默认 80。</param>
        public HistoryViewModel(
            ITraceArchiveService archiveService,
            IHistoryShellAdapter shellAdapter = null,
            IHistoryImageLoader imageLoader = null,
            string archiveRoot = "",
            Func<DateTime> localNowProvider = null,
            int pageSize = 50,
            int detailDebounceMs = 80)
        {
            if (archiveService == null)
            {
                throw new ArgumentNullException(nameof(archiveService));
            }

            _archiveService = archiveService;
            _shellAdapter = shellAdapter;
            _imageLoader = imageLoader ?? new HalconHistoryImageLoader();
            _archiveRoot = archiveRoot ?? string.Empty;
            _nowProvider = localNowProvider ?? (() => DateTime.Now);
            PageSize = pageSize > 0 ? pageSize : 50;
            _detailDebounceMs = detailDebounceMs < 0 ? 0 : detailDebounceMs;

            Runs = new ObservableCollection<HistoryRunRowViewModel>();
            HoleRows = new ObservableCollection<HistoryHoleRowViewModel>();
            HoleMapItems = new ObservableCollection<HoleMapItem>();
            VerdictOptions = new[] { "全部", "OK", "NG" };

            _selectedPreset = HistoryDatePreset.Last7Days;
            DateTime today = _nowProvider().Date;
            _fromDate = today.AddDays(-6);
            _untilDate = today;

            SearchCommand = new AsyncRelayCommand(SearchAsync, () => !IsBusy && !_disposed);
            CancelCommand = new RelayCommand(CancelActiveQuery, () => CanCancel);
            PreviousPageCommand = new AsyncRelayCommand(PreviousPageAsync, () => CanGoPrevious && !IsBusy);
            NextPageCommand = new AsyncRelayCommand(NextPageAsync, () => CanGoNext && !IsBusy);
            OpenArchiveDirectoryCommand = new RelayCommand(OpenArchiveDirectory, () => !_disposed);
            SelectPresetCommand = new RelayCommand<string>(SelectPresetText);
            SelectMapHoleCommand = new RelayCommand<HoleMapItem>(SelectMapHole);
        }

        /// <summary>当前快捷日期选项；赋值即应用对应预设范围（Custom 仅切换状态不改日期）。</summary>
        public HistoryDatePreset SelectedPreset
        {
            get { return _selectedPreset; }
            set { ApplyPreset(value); }
        }

        /// <summary>是否选中今日。</summary>
        public bool IsPresetToday
        {
            get { return _selectedPreset == HistoryDatePreset.Today; }
        }

        /// <summary>是否选中近 7 天。</summary>
        public bool IsPresetLast7Days
        {
            get { return _selectedPreset == HistoryDatePreset.Last7Days; }
        }

        /// <summary>是否选中近 30 天。</summary>
        public bool IsPresetLast30Days
        {
            get { return _selectedPreset == HistoryDatePreset.Last30Days; }
        }

        /// <summary>是否选中自定义日期。</summary>
        public bool IsPresetCustom
        {
            get { return _selectedPreset == HistoryDatePreset.Custom; }
        }

        /// <summary>起始日期（本地，含当日）；手动改动自动切换为自定义。</summary>
        public DateTime? FromDate
        {
            get { return _fromDate; }
            set
            {
                DateTime? normalized = value.HasValue ? value.Value.Date : (DateTime?)null;
                if (_fromDate == normalized)
                {
                    return;
                }

                _fromDate = normalized;
                OnPropertyChanged(nameof(FromDate));
                if (!_suppressDatePresetSync)
                {
                    SwitchToCustomPreset();
                }
            }
        }

        /// <summary>结束日期（本地，含当日）；手动改动自动切换为自定义。</summary>
        public DateTime? UntilDate
        {
            get { return _untilDate; }
            set
            {
                DateTime? normalized = value.HasValue ? value.Value.Date : (DateTime?)null;
                if (_untilDate == normalized)
                {
                    return;
                }

                _untilDate = normalized;
                OnPropertyChanged(nameof(UntilDate));
                if (!_suppressDatePresetSync)
                {
                    SwitchToCustomPreset();
                }
            }
        }

        /// <summary>关键字（匹配序列号 / 产品 / 载具，大小写不敏感，参数化查询免疫注入）。</summary>
        public string Keyword
        {
            get { return _keyword; }
            set
            {
                string next = value ?? string.Empty;
                if (string.Equals(_keyword, next, StringComparison.Ordinal))
                {
                    return;
                }

                _keyword = next;
                OnPropertyChanged(nameof(Keyword));
                if (!_disposed)
                {
                    ResetPageToFirst();
                }
            }
        }

        /// <summary>判定筛选：全部 / OK / NG。</summary>
        public string SelectedVerdict
        {
            get { return _selectedVerdict; }
            set
            {
                string next = NormalizeVerdictSelection(value);
                if (string.Equals(_selectedVerdict, next, StringComparison.Ordinal))
                {
                    return;
                }

                _selectedVerdict = next;
                OnPropertyChanged(nameof(SelectedVerdict));
                if (!_disposed)
                {
                    ResetPageToFirst();
                }
            }
        }

        /// <summary>判定筛选可选项。</summary>
        public IReadOnlyList<string> VerdictOptions { get; }

        /// <summary>是否显示原图 PNG（false 为标注 JPG）；切换后按当前选中孔重新加载。</summary>
        public bool ShowOriginalImage
        {
            get { return _showOriginalImage; }
            set
            {
                if (!SetProperty(ref _showOriginalImage, value))
                {
                    return;
                }

                if (!_disposed && _selectedHoleRow != null)
                {
                    StartImageLoad(_selectedHoleRow);
                }
            }
        }

        /// <summary>每页条数。</summary>
        public int PageSize { get; }

        /// <summary>当前页码（从 0 开始）。</summary>
        public int PageIndex
        {
            get { return _pageIndex; }
        }

        /// <summary>页码展示文本。</summary>
        public string PageText
        {
            get { return "第 " + (_pageIndex + 1).ToString() + " 页"; }
        }

        /// <summary>是否可上一页。</summary>
        public bool CanGoPrevious
        {
            get { return _pageIndex > 0 && !IsBusy; }
        }

        /// <summary>是否可下一页。</summary>
        public bool CanGoNext
        {
            get { return _hasNextPage && !IsBusy; }
        }

        /// <summary>当前页归档摘要行（按检测时间倒序）。</summary>
        public ObservableCollection<HistoryRunRowViewModel> Runs { get; }

        /// <summary>选中整件归档行；赋值触发 80 ms 防抖明细加载。</summary>
        public HistoryRunRowViewModel SelectedRun
        {
            get { return _selectedRun; }
            set
            {
                if (_disposed || ReferenceEquals(_selectedRun, value))
                {
                    return;
                }

                _selectedRun = value;
                OnPropertyChanged(nameof(SelectedRun));
                OnPropertyChanged(nameof(HasSelectedRun));
                StartDetailLoad(value);
            }
        }

        /// <summary>是否已选中整件。</summary>
        public bool HasSelectedRun
        {
            get { return _selectedRun != null; }
        }

        /// <summary>选中整件的逐孔明细行。</summary>
        public ObservableCollection<HistoryHoleRowViewModel> HoleRows { get; }

        /// <summary>孔位图节点集合（与 <see cref="HoleRows"/> 一一对应）。</summary>
        public ObservableCollection<HoleMapItem> HoleMapItems { get; }

        /// <summary>是否双件 54 孔模式。</summary>
        public bool IsDualPart
        {
            get { return _isDualPart; }
        }

        /// <summary>选中孔位行；赋值触发双图与四项实测-限值刷新。</summary>
        public HistoryHoleRowViewModel SelectedHoleRow
        {
            get { return _selectedHoleRow; }
            set
            {
                if (_disposed || ReferenceEquals(_selectedHoleRow, value))
                {
                    return;
                }

                ApplySelectedHole(value, true);
            }
        }

        /// <summary>选中孔位联合键（与孔位图双向绑定）。</summary>
        public string SelectedHoleKey
        {
            get { return _selectedHoleKey; }
            set
            {
                if (_disposed || string.Equals(_selectedHoleKey, value, StringComparison.Ordinal))
                {
                    return;
                }

                if (string.IsNullOrEmpty(value))
                {
                    ApplySelectedHole(null, true);
                    return;
                }

                HistoryHoleRowViewModel match = FindHoleRow(value);
                if (match != null)
                {
                    ApplySelectedHole(match, true);
                }
                else
                {
                    _selectedHoleKey = value;
                    OnPropertyChanged(nameof(SelectedHoleKey));
                }
            }
        }

        /// <summary>是否已选中孔位。</summary>
        public bool HasSelectedHole
        {
            get { return _selectedHoleRow != null; }
        }

        /// <summary>锁前帧快照（ViewModel 持有所有权，替换/清空/销毁时释放）。</summary>
        public VisionFrameSnapshot PreSnapshot
        {
            get { return _preSnapshot; }
        }

        /// <summary>锁后帧快照（ViewModel 持有所有权，替换/清空/销毁时释放）。</summary>
        public VisionFrameSnapshot PostSnapshot
        {
            get { return _postSnapshot; }
        }

        /// <summary>锁前阶段标题（含状态码）。</summary>
        public string PreStageText
        {
            get
            {
                if (_selectedHoleRow == null)
                {
                    return "锁前";
                }

                string code = string.IsNullOrEmpty(_selectedHoleRow.Before) ? "—" : _selectedHoleRow.Before;
                return "锁前 " + code;
            }
        }

        /// <summary>锁后阶段标题（含状态码）。</summary>
        public string PostStageText
        {
            get
            {
                if (_selectedHoleRow == null)
                {
                    return "锁后";
                }

                string code = string.IsNullOrEmpty(_selectedHoleRow.After) ? "—" : _selectedHoleRow.After;
                return "锁后 " + code;
            }
        }

        /// <summary>锁前画布空态提示。</summary>
        public string PrePlaceholderText
        {
            get { return _prePlaceholderText; }
            private set
            {
                if (!string.Equals(_prePlaceholderText, value, StringComparison.Ordinal))
                {
                    _prePlaceholderText = value ?? string.Empty;
                    OnPropertyChanged(nameof(PrePlaceholderText));
                }
            }
        }

        /// <summary>锁后画布空态提示。</summary>
        public string PostPlaceholderText
        {
            get { return _postPlaceholderText; }
            private set
            {
                if (!string.Equals(_postPlaceholderText, value, StringComparison.Ordinal))
                {
                    _postPlaceholderText = value ?? string.Empty;
                    OnPropertyChanged(nameof(PostPlaceholderText));
                }
            }
        }

        /// <summary>锁前偏移实测值（px）。</summary>
        public double? MetricPreActual
        {
            get { return _selectedHoleRow != null ? _selectedHoleRow.Hole.Pre : null; }
        }

        /// <summary>锁前偏移限值（px）；旧数据缺失时为 null（界面显示 "—"）。</summary>
        public double? MetricPreLimit
        {
            get { return SelectedLimits != null ? (double?)SelectedLimits.PreOffsetLimitPx : null; }
        }

        /// <summary>锁后偏移实测值（px）。</summary>
        public double? MetricPostActual
        {
            get { return _selectedHoleRow != null ? _selectedHoleRow.Hole.Post : null; }
        }

        /// <summary>锁后偏移限值（px）；旧数据缺失时为 null。</summary>
        public double? MetricPostLimit
        {
            get { return SelectedLimits != null ? (double?)SelectedLimits.PostOffsetLimitPx : null; }
        }

        /// <summary>亮度均值实测值。</summary>
        public double? MetricMeanActual
        {
            get { return _selectedHoleRow != null ? _selectedHoleRow.Hole.Mean : null; }
        }

        /// <summary>亮度均值限值（按目标钉色取黑色上限或银色下限）；缺失时为 null。</summary>
        public double? MetricMeanLimit
        {
            get
            {
                TraceAppliedLimits limits = SelectedLimits;
                if (limits == null)
                {
                    return null;
                }

                return IsSilverTarget ? (double?)limits.SilverMeanLowerLimit : (double?)limits.BlackMeanUpperLimit;
            }
        }

        /// <summary>亮度均值指标标签（随目标钉色切换）。</summary>
        public string MetricMeanLabel
        {
            get { return IsSilverTarget ? "亮度均值 vs 银色下限" : "亮度均值 vs 黑色上限"; }
        }

        /// <summary>亮度均值是否下限约束（银色为下限，黑色为上限）。</summary>
        public bool MetricMeanIsInverted
        {
            get { return IsSilverTarget; }
        }

        /// <summary>亮度峰值实测值。</summary>
        public double? MetricMaxActual
        {
            get { return _selectedHoleRow != null ? _selectedHoleRow.Hole.Max : null; }
        }

        /// <summary>亮度峰值过曝限值；缺失时为 null。</summary>
        public double? MetricMaxLimit
        {
            get { return SelectedLimits != null ? (double?)SelectedLimits.GlareMaxLowerLimit : null; }
        }

        /// <summary>查询命令。</summary>
        public IAsyncRelayCommand SearchCommand { get; }

        /// <summary>取消查询命令。</summary>
        public IRelayCommand CancelCommand { get; }

        /// <summary>上一页命令。</summary>
        public IAsyncRelayCommand PreviousPageCommand { get; }

        /// <summary>下一页命令。</summary>
        public IAsyncRelayCommand NextPageCommand { get; }

        /// <summary>打开归档目录命令。</summary>
        public IRelayCommand OpenArchiveDirectoryCommand { get; }

        /// <summary>快捷日期命令（参数为预设名称字符串）。</summary>
        public IRelayCommand<string> SelectPresetCommand { get; }

        /// <summary>孔位图点击命令（参数为被点击的 <see cref="HoleMapItem"/>），驱动明细区反向联动。</summary>
        public IRelayCommand<HoleMapItem> SelectMapHoleCommand { get; }

        /// <summary>是否能取消当前查询。</summary>
        public bool CanCancel
        {
            get { return IsBusy && _queryCts != null; }
        }

        /// <summary>最近一次整件明细加载任务（含 80 ms 防抖，供测试与宿主观察）。</summary>
        public Task DetailLoadTask
        {
            get { return _detailLoadTask; }
        }

        /// <summary>最近一次单孔图像加载任务（供测试与宿主观察）。</summary>
        public Task ImageLoadTask
        {
            get { return _imageLoadTask; }
        }

        private TraceAppliedLimits SelectedLimits
        {
            get { return _selectedHoleRow != null ? _selectedHoleRow.Hole.AppliedLimits : null; }
        }

        private bool IsSilverTarget
        {
            get
            {
                if (_selectedHoleRow == null)
                {
                    return false;
                }

                TraceAppliedLimits limits = _selectedHoleRow.Hole.AppliedLimits;
                if (limits != null)
                {
                    return limits.TargetColor == ScrewColor.Silver;
                }

                string target = _selectedHoleRow.Target ?? string.Empty;
                return target.IndexOf("银", StringComparison.Ordinal) >= 0
                    || target.IndexOf("Silver", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        /// <summary>应用快捷日期预设（Custom 仅切换状态，不改动日期）。</summary>
        public void ApplyPreset(HistoryDatePreset preset)
        {
            if (_disposed)
            {
                return;
            }

            if (!Enum.IsDefined(typeof(HistoryDatePreset), preset))
            {
                preset = HistoryDatePreset.Last7Days;
            }

            _selectedPreset = preset;
            if (preset != HistoryDatePreset.Custom)
            {
                DateTime today = _nowProvider().Date;
                DateTime from;
                DateTime until;
                switch (preset)
                {
                    case HistoryDatePreset.Today:
                        from = today;
                        until = today;
                        break;
                    case HistoryDatePreset.Last30Days:
                        from = today.AddDays(-29);
                        until = today;
                        break;
                    default:
                        from = today.AddDays(-6);
                        until = today;
                        break;
                }

                _suppressDatePresetSync = true;
                try
                {
                    SetDateRangeInternal(from, until);
                }
                finally
                {
                    _suppressDatePresetSync = false;
                }
            }

            OnPropertyChanged(nameof(SelectedPreset));
            RaisePresetFlags();
            ResetPageToFirst();
        }

        /// <summary>选中指定孔位行并刷新双图与四项限值。</summary>
        public void SelectHole(HistoryHoleRowViewModel row)
        {
            if (_disposed)
            {
                return;
            }

            ApplySelectedHole(row, true);
        }

        /// <summary>按当前筛选条件从第 1 页查询归档（SQLite 阻塞期间可经 <see cref="CancelActiveQuery"/> 取消）。</summary>
        public async Task SearchAsync()
        {
            if (_disposed || IsBusy)
            {
                return;
            }

            DateTime from;
            DateTime untilExclusive;
            string validationError;
            if (!TryBuildQueryRange(out from, out untilExclusive, out validationError))
            {
                StatusMessage = validationError;
                return;
            }

            await QueryCoreAsync(0, from, untilExclusive);
        }

        /// <summary>取消当前进行中的归档查询；取消后恢复可操作态并给出明确状态提示。</summary>
        public void CancelActiveQuery()
        {
            CancellationTokenSource cts = _queryCts;
            if (cts == null || cts.IsCancellationRequested)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                Trace.TraceWarning("取消查询时取消令牌已释放：" + ex.Message);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _queryGeneration++;
            _detailGeneration++;
            _imageGeneration++;
            CancelCts(ref _queryCts);
            CancelCts(ref _detailCts);
            CancelCts(ref _imageCts);
            ClearSnapshots();
            StatusMessage = string.Empty;
            IsBusy = false;
            RaiseCommandStates();
        }

        private async Task QueryCoreAsync(int pageIndex, DateTime from, DateTime untilExclusive)
        {
            CancelCts(ref _queryCts);
            var cts = new CancellationTokenSource();
            _queryCts = cts;
            int generation = ++_queryGeneration;
            if (_pageIndex != pageIndex)
            {
                _pageIndex = pageIndex;
                OnPropertyChanged(nameof(PageIndex));
            }

            OnPropertyChanged(nameof(PageText));
            IsBusy = true;
            StatusMessage = "正在查询归档…";
            RaiseCommandStates();
            ResetSelectionAndDetail();

            try
            {
                var filter = new TraceQueryFilter(
                    from,
                    untilExclusive,
                    _keyword ?? string.Empty,
                    NormalizeVerdictFilter(_selectedVerdict),
                    _pageIndex,
                    PageSize);
                OperationResult<IReadOnlyList<TraceRunSummary>> result = await _archiveService.QueryRunsAsync(filter, cts.Token);
                if (_disposed || generation != _queryGeneration)
                {
                    return;
                }

                if (!result.IsSuccess)
                {
                    Runs.Clear();
                    _hasNextPage = false;
                    StatusMessage = result.FailureKind == OperationFailureKind.UserCanceled || cts.IsCancellationRequested
                        ? "已取消查询"
                        : "查询失败：" + result.Message;
                    NotifyPagingChanged();
                    return;
                }

                Runs.Clear();
                IReadOnlyList<TraceRunSummary> rows = result.Value;
                if (rows != null)
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        Runs.Add(new HistoryRunRowViewModel(rows[i]));
                    }
                }

                _hasNextPage = rows != null && rows.Count >= PageSize;
                NotifyPagingChanged();
                StatusMessage = Runs.Count == 0
                    ? "未找到匹配的归档记录"
                    : "已加载第 " + (_pageIndex + 1).ToString() + " 页，共 " + Runs.Count + " 条";
            }
            catch (OperationCanceledException ex)
            {
                if (!_disposed && generation == _queryGeneration)
                {
                    StatusMessage = "已取消查询";
                }

                Trace.TraceInformation("归档查询已取消：" + ex.Message);
            }
            catch (Exception ex)
            {
                if (!_disposed && generation == _queryGeneration)
                {
                    Runs.Clear();
                    _hasNextPage = false;
                    NotifyPagingChanged();
                    StatusMessage = "查询失败：" + ex.Message;
                }
            }
            finally
            {
                if (generation == _queryGeneration)
                {
                    IsBusy = false;
                    if (ReferenceEquals(_queryCts, cts))
                    {
                        _queryCts = null;
                    }

                    RaiseCommandStates();
                }

                // 无论代次是否已推进（例如销毁/重入），本地 CTS 都必须无条件释放，避免等待句柄泄漏。
                cts.Dispose();
            }
        }

        private async Task PreviousPageAsync()
        {
            if (_disposed || IsBusy || _pageIndex <= 0)
            {
                return;
            }

            DateTime from;
            DateTime untilExclusive;
            string validationError;
            if (!TryBuildQueryRange(out from, out untilExclusive, out validationError))
            {
                StatusMessage = validationError;
                return;
            }

            await QueryCoreAsync(_pageIndex - 1, from, untilExclusive);
        }

        private async Task NextPageAsync()
        {
            if (_disposed || IsBusy || !_hasNextPage)
            {
                return;
            }

            DateTime from;
            DateTime untilExclusive;
            string validationError;
            if (!TryBuildQueryRange(out from, out untilExclusive, out validationError))
            {
                StatusMessage = validationError;
                return;
            }

            await QueryCoreAsync(_pageIndex + 1, from, untilExclusive);
        }

        private void SelectMapHole(HoleMapItem item)
        {
            if (_disposed || item == null)
            {
                return;
            }

            HistoryHoleRowViewModel row = FindHoleRow(item.HoleKey);
            if (row != null && !ReferenceEquals(_selectedHoleRow, row))
            {
                ApplySelectedHole(row, true);
            }
        }

        private void SelectPresetText(string presetText)
        {
            if (string.IsNullOrWhiteSpace(presetText))
            {
                return;
            }

            HistoryDatePreset preset;
            if (Enum.TryParse(presetText.Trim(), true, out preset))
            {
                ApplyPreset(preset);
            }
        }

        private void OpenArchiveDirectory()
        {
            if (_disposed)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(_archiveRoot) || !Directory.Exists(_archiveRoot))
            {
                StatusMessage = string.IsNullOrWhiteSpace(_archiveRoot)
                    ? "归档根目录未配置，无法打开归档目录"
                    : "归档目录不存在：" + _archiveRoot;
                return;
            }

            if (_shellAdapter == null)
            {
                StatusMessage = "未配置归档目录打开适配器";
                return;
            }

            OperationResult result = _shellAdapter.OpenArchiveDirectory(_archiveRoot);
            if (result != null && result.IsSuccess)
            {
                StatusMessage = "已打开归档目录：" + _archiveRoot;
            }
            else
            {
                StatusMessage = "打开归档目录失败：" + (result != null ? result.Message : "未知错误");
            }
        }

        private void StartDetailLoad(HistoryRunRowViewModel run)
        {
            CancelCts(ref _detailCts);
            CancelCts(ref _imageCts);
            int generation = ++_detailGeneration;
            _imageGeneration++;
            ApplySelectedHole(null, false);
            HoleRows.Clear();
            HoleMapItems.Clear();
            if (_isDualPart)
            {
                _isDualPart = false;
                OnPropertyChanged(nameof(IsDualPart));
            }

            ClearSnapshots();
            PrePlaceholderText = string.Empty;
            PostPlaceholderText = string.Empty;
            if (run == null)
            {
                _detailLoadTask = Task.CompletedTask;
                return;
            }

            var cts = new CancellationTokenSource();
            _detailCts = cts;
            _detailLoadTask = LoadDetailCoreAsync(run.Summary, generation, cts);
        }

        private async Task LoadDetailCoreAsync(TraceRunSummary summary, int generation, CancellationTokenSource cts)
        {
            CancellationToken ct = cts.Token;
            try
            {
                if (_detailDebounceMs > 0)
                {
                    await Task.Delay(_detailDebounceMs, ct);
                }

                if (_disposed || ct.IsCancellationRequested || generation != _detailGeneration)
                {
                    return;
                }

                OperationResult<TraceRunRecord> result = await _archiveService.LoadRunDetailAsync(summary, ct);
                if (_disposed || ct.IsCancellationRequested || generation != _detailGeneration)
                {
                    return;
                }

                if (!result.IsSuccess)
                {
                    if (result.FailureKind != OperationFailureKind.UserCanceled)
                    {
                        StatusMessage = "加载明细失败：" + result.Message;
                    }

                    return;
                }

                TraceRunRecord record = result.Value;
                List<TraceHoleRecord> rows = record != null && record.Rows != null
                    ? record.Rows
                    : new List<TraceHoleRecord>();
                HoleRows.Clear();
                HoleMapItems.Clear();
                bool dual = false;
                for (int i = 0; i < rows.Count; i++)
                {
                    var rowVm = new HistoryHoleRowViewModel(rows[i]);
                    HoleRows.Add(rowVm);
                    HoleMapItem mapItem = CreateMapItem(rowVm);
                    if (!string.IsNullOrEmpty(mapItem.PartSlot))
                    {
                        dual = true;
                    }

                    HoleMapItems.Add(mapItem);
                }

                if (_isDualPart != dual)
                {
                    _isDualPart = dual;
                    OnPropertyChanged(nameof(IsDualPart));
                }

                StatusMessage = "已加载 " + rows.Count.ToString() + " 孔明细";
                if (HoleRows.Count > 0)
                {
                    ApplySelectedHole(HoleRows[0], true);
                }
                else
                {
                    ApplySelectedHole(null, false);
                }
            }
            catch (OperationCanceledException ex)
            {
                Trace.TraceInformation("归档明细加载已取消：" + ex.Message);
            }
            catch (Exception ex)
            {
                if (!_disposed && generation == _detailGeneration)
                {
                    StatusMessage = "加载明细失败：" + ex.Message;
                }
            }
            finally
            {
                if (ReferenceEquals(_detailCts, cts))
                {
                    _detailCts = null;
                }

                cts.Dispose();
            }
        }

        private void ApplySelectedHole(HistoryHoleRowViewModel row, bool startImageLoad)
        {
            HistoryHoleRowViewModel previous = _selectedHoleRow;
            if (previous != null && !ReferenceEquals(previous, row))
            {
                previous.IsSelected = false;
            }

            _selectedHoleRow = row;
            if (row != null)
            {
                row.IsSelected = true;
            }

            string key = row != null ? row.HoleKey : null;
            for (int i = 0; i < HoleMapItems.Count; i++)
            {
                HoleMapItem mapItem = HoleMapItems[i];
                bool isSelected = row != null && string.Equals(mapItem.HoleKey, key, StringComparison.Ordinal);
                if (mapItem.IsSelected != isSelected)
                {
                    mapItem.IsSelected = isSelected;
                }
            }

            if (!string.Equals(_selectedHoleKey, key, StringComparison.Ordinal))
            {
                _selectedHoleKey = key;
                OnPropertyChanged(nameof(SelectedHoleKey));
            }

            OnPropertyChanged(nameof(SelectedHoleRow));
            OnPropertyChanged(nameof(HasSelectedHole));
            OnPropertyChanged(nameof(PreStageText));
            OnPropertyChanged(nameof(PostStageText));
            RaiseMetricProperties();
            if (startImageLoad)
            {
                StartImageLoad(row);
            }
        }

        private void StartImageLoad(HistoryHoleRowViewModel row)
        {
            CancelCts(ref _imageCts);
            int generation = ++_imageGeneration;
            ClearSnapshots();
            OnPropertyChanged(nameof(PreStageText));
            OnPropertyChanged(nameof(PostStageText));
            if (row == null)
            {
                PrePlaceholderText = string.Empty;
                PostPlaceholderText = string.Empty;
                _imageLoadTask = Task.CompletedTask;
                return;
            }

            string folder = _selectedRun != null ? _selectedRun.Summary.Folder : string.Empty;
            // 阶段状态码为 SKIP 时显式短路，不拼装任何图像路径，防止残留上一孔图像。
            bool preSkipped = string.Equals(row.Before, "SKIP", StringComparison.Ordinal);
            bool postSkipped = string.Equals(row.After, "SKIP", StringComparison.Ordinal);
            string prePath = preSkipped ? null : BuildImagePath(folder, row.Hole.Left, _showOriginalImage);
            string postPath = postSkipped ? null : BuildImagePath(folder, row.Hole.Right, _showOriginalImage);
            PrePlaceholderText = prePath == null ? EmptyStagePlaceholder : "正在加载锁前图像…";
            PostPlaceholderText = postPath == null ? EmptyStagePlaceholder : "正在加载锁后图像…";
            if (prePath == null && postPath == null)
            {
                _imageLoadTask = Task.CompletedTask;
                return;
            }

            var cts = new CancellationTokenSource();
            _imageCts = cts;
            _imageLoadTask = LoadImagesCoreAsync(prePath, postPath, generation, cts);
        }

        private async Task LoadImagesCoreAsync(string prePath, string postPath, int generation, CancellationTokenSource cts)
        {
            CancellationToken ct = cts.Token;
            try
            {
                if (prePath != null)
                {
                    OperationResult<VisionFrameSnapshot> preResult;
                    try
                    {
                        preResult = await _imageLoader.LoadAsync(prePath, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        preResult = OperationResult<VisionFrameSnapshot>.FromException(ex, "加载锁前归档图像", OperationFailureKind.DeviceFault);
                    }

                    ApplyLoadedImage(preResult, generation, true);
                }

                if (postPath != null && !ct.IsCancellationRequested && !_disposed && generation == _imageGeneration)
                {
                    OperationResult<VisionFrameSnapshot> postResult;
                    try
                    {
                        postResult = await _imageLoader.LoadAsync(postPath, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        postResult = OperationResult<VisionFrameSnapshot>.FromException(ex, "加载锁后归档图像", OperationFailureKind.DeviceFault);
                    }

                    ApplyLoadedImage(postResult, generation, false);
                }
            }
            catch (OperationCanceledException ex)
            {
                Trace.TraceInformation("归档图像加载已取消：" + ex.Message);
            }
            finally
            {
                if (ReferenceEquals(_imageCts, cts))
                {
                    _imageCts = null;
                }

                cts.Dispose();
            }
        }

        private void ApplyLoadedImage(OperationResult<VisionFrameSnapshot> result, int generation, bool isPre)
        {
            if (result != null && result.IsSuccess && result.Value != null)
            {
                if (_disposed || generation != _imageGeneration)
                {
                    // 代次已过期（切换孔位 / 切换原图 / 选中新整件）：立刻释放刚加载的快照，绝不让旧图覆盖新图。
                    DisposeSnapshotSafely(result.Value);
                    return;
                }

                if (isPre)
                {
                    ReplacePreSnapshot(result.Value);
                    PrePlaceholderText = string.Empty;
                }
                else
                {
                    ReplacePostSnapshot(result.Value);
                    PostPlaceholderText = string.Empty;
                }

                return;
            }

            if (_disposed || generation != _imageGeneration)
            {
                return;
            }

            string message;
            if (result != null && result.FailureKind == OperationFailureKind.UserCanceled)
            {
                message = "已取消加载";
            }
            else
            {
                message = "图像加载失败" + (result != null && !string.IsNullOrEmpty(result.Message) ? "：" + result.Message : string.Empty);
            }

            if (isPre)
            {
                PrePlaceholderText = message;
            }
            else
            {
                PostPlaceholderText = message;
            }
        }

        private void ReplacePreSnapshot(VisionFrameSnapshot next)
        {
            VisionFrameSnapshot old = _preSnapshot;
            _preSnapshot = next;
            if (old != null && !ReferenceEquals(old, next))
            {
                DisposeSnapshotSafely(old);
            }

            OnPropertyChanged(nameof(PreSnapshot));
        }

        private void ReplacePostSnapshot(VisionFrameSnapshot next)
        {
            VisionFrameSnapshot old = _postSnapshot;
            _postSnapshot = next;
            if (old != null && !ReferenceEquals(old, next))
            {
                DisposeSnapshotSafely(old);
            }

            OnPropertyChanged(nameof(PostSnapshot));
        }

        private void ClearSnapshots()
        {
            VisionFrameSnapshot pre = _preSnapshot;
            _preSnapshot = null;
            VisionFrameSnapshot post = _postSnapshot;
            _postSnapshot = null;
            if (pre != null)
            {
                DisposeSnapshotSafely(pre);
                OnPropertyChanged(nameof(PreSnapshot));
            }

            if (post != null)
            {
                DisposeSnapshotSafely(post);
                OnPropertyChanged(nameof(PostSnapshot));
            }
        }

        private void ResetSelectionAndDetail()
        {
            CancelCts(ref _detailCts);
            CancelCts(ref _imageCts);
            _detailGeneration++;
            _imageGeneration++;
            if (_selectedRun != null)
            {
                _selectedRun = null;
                OnPropertyChanged(nameof(SelectedRun));
                OnPropertyChanged(nameof(HasSelectedRun));
            }

            ApplySelectedHole(null, false);
            HoleRows.Clear();
            HoleMapItems.Clear();
            if (_isDualPart)
            {
                _isDualPart = false;
                OnPropertyChanged(nameof(IsDualPart));
            }

            ClearSnapshots();
            PrePlaceholderText = string.Empty;
            PostPlaceholderText = string.Empty;
            _detailLoadTask = Task.CompletedTask;
            _imageLoadTask = Task.CompletedTask;
        }

        private bool TryBuildQueryRange(out DateTime from, out DateTime untilExclusive, out string error)
        {
            from = default(DateTime);
            untilExclusive = default(DateTime);
            error = string.Empty;
            if (!_fromDate.HasValue || !_untilDate.HasValue)
            {
                error = "请选择起始日期与结束日期";
                return false;
            }

            DateTime fromDate = _fromDate.Value.Date;
            DateTime untilDate = _untilDate.Value.Date;
            if (fromDate > untilDate)
            {
                error = "起始日期不能晚于结束日期";
                return false;
            }

            from = fromDate;
            untilExclusive = untilDate.AddDays(1);
            return true;
        }

        private void SetDateRangeInternal(DateTime from, DateTime until)
        {
            if (_fromDate != from)
            {
                _fromDate = from;
                OnPropertyChanged(nameof(FromDate));
            }

            if (_untilDate != until)
            {
                _untilDate = until;
                OnPropertyChanged(nameof(UntilDate));
            }
        }

        private void SwitchToCustomPreset()
        {
            if (_selectedPreset != HistoryDatePreset.Custom)
            {
                _selectedPreset = HistoryDatePreset.Custom;
                OnPropertyChanged(nameof(SelectedPreset));
                RaisePresetFlags();
            }

            ResetPageToFirst();
        }

        private void ResetPageToFirst()
        {
            _hasNextPage = false;
            if (_pageIndex != 0)
            {
                _pageIndex = 0;
                OnPropertyChanged(nameof(PageIndex));
            }

            OnPropertyChanged(nameof(PageText));
            NotifyPagingCommands();
        }

        private void NotifyPagingChanged()
        {
            OnPropertyChanged(nameof(PageIndex));
            OnPropertyChanged(nameof(PageText));
            NotifyPagingCommands();
        }

        private void NotifyPagingCommands()
        {
            OnPropertyChanged(nameof(CanGoPrevious));
            OnPropertyChanged(nameof(CanGoNext));
            NotifyCommand(PreviousPageCommand);
            NotifyCommand(NextPageCommand);
        }

        private void RaiseMetricProperties()
        {
            OnPropertyChanged(nameof(MetricPreActual));
            OnPropertyChanged(nameof(MetricPreLimit));
            OnPropertyChanged(nameof(MetricPostActual));
            OnPropertyChanged(nameof(MetricPostLimit));
            OnPropertyChanged(nameof(MetricMeanActual));
            OnPropertyChanged(nameof(MetricMeanLimit));
            OnPropertyChanged(nameof(MetricMeanLabel));
            OnPropertyChanged(nameof(MetricMeanIsInverted));
            OnPropertyChanged(nameof(MetricMaxActual));
            OnPropertyChanged(nameof(MetricMaxLimit));
        }

        private void RaisePresetFlags()
        {
            OnPropertyChanged(nameof(IsPresetToday));
            OnPropertyChanged(nameof(IsPresetLast7Days));
            OnPropertyChanged(nameof(IsPresetLast30Days));
            OnPropertyChanged(nameof(IsPresetCustom));
        }

        private void RaiseCommandStates()
        {
            OnPropertyChanged(nameof(CanCancel));
            OnPropertyChanged(nameof(CanGoPrevious));
            OnPropertyChanged(nameof(CanGoNext));
            NotifyCommand(SearchCommand);
            NotifyCommand(CancelCommand);
            NotifyCommand(PreviousPageCommand);
            NotifyCommand(NextPageCommand);
        }

        private HistoryHoleRowViewModel FindHoleRow(string key)
        {
            for (int i = 0; i < HoleRows.Count; i++)
            {
                if (string.Equals(HoleRows[i].HoleKey, key, StringComparison.Ordinal))
                {
                    return HoleRows[i];
                }
            }

            return null;
        }

        private string BuildImagePath(string folder, string stem, bool original)
        {
            if (string.IsNullOrWhiteSpace(stem))
            {
                return null;
            }

            string trimmed = stem.Trim();
            // 文件名主干只允许纯文件名：拒绝路径分隔符、上跳片段与绝对路径，杜绝拼接越出归档轮次目录。
            if (trimmed.IndexOf('/') >= 0
                || trimmed.IndexOf('\\') >= 0
                || trimmed.IndexOf("..", StringComparison.Ordinal) >= 0
                || Path.IsPathRooted(trimmed)
                || trimmed.IndexOf(':') >= 0)
            {
                return null;
            }

            string fileName = trimmed + (original ? ".png" : ".jpg");
            if (string.IsNullOrWhiteSpace(folder))
            {
                return fileName;
            }

            if (string.IsNullOrWhiteSpace(_archiveRoot))
            {
                return Path.Combine(folder, fileName);
            }

            return Path.Combine(_archiveRoot, folder, fileName);
        }

        private static HoleMapItem CreateMapItem(HistoryHoleRowViewModel row)
        {
            var item = new HoleMapItem(row.HoleKey, row.Face, row.HoleLabel, row.PartSlot);
            if (row.IsSkipped)
            {
                item.Status = HoleMapStatus.Skip;
                item.StatusCode = "SKIP";
            }
            else if (row.IsPass)
            {
                item.Status = HoleMapStatus.Ok;
                item.StatusCode = "OK";
            }
            else
            {
                item.Status = HoleMapStatus.Ng;
                string code = !string.IsNullOrEmpty(row.Before) && !string.Equals(row.Before, "OK", StringComparison.Ordinal)
                    ? row.Before
                    : row.After;
                item.StatusCode = string.IsNullOrEmpty(code) ? "NG" : code;
            }

            item.TooltipSummary = row.HoleKey + " · " + item.StatusCode
                + (string.IsNullOrEmpty(row.Detail) ? string.Empty : " · " + row.Detail);
            return item;
        }

        private static string NormalizeVerdictSelection(string value)
        {
            string trimmed = (value ?? string.Empty).Trim();
            if (string.Equals(trimmed, "OK", StringComparison.OrdinalIgnoreCase))
            {
                return "OK";
            }

            if (string.Equals(trimmed, "NG", StringComparison.OrdinalIgnoreCase))
            {
                return "NG";
            }

            return "全部";
        }

        private static string NormalizeVerdictFilter(string selection)
        {
            if (string.Equals(selection, "OK", StringComparison.OrdinalIgnoreCase))
            {
                return "OK";
            }

            if (string.Equals(selection, "NG", StringComparison.OrdinalIgnoreCase))
            {
                return "NG";
            }

            return string.Empty;
        }

        private static void CancelCts(ref CancellationTokenSource cts)
        {
            CancellationTokenSource current = cts;
            cts = null;
            if (current == null)
            {
                return;
            }

            try
            {
                current.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                Trace.TraceWarning("取消归档异步任务时令牌已释放：" + ex.Message);
            }
        }

        private static void NotifyCommand(IRelayCommand command)
        {
            if (command != null)
            {
                command.NotifyCanExecuteChanged();
            }
        }

        private static void DisposeSnapshotSafely(VisionFrameSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            try
            {
                snapshot.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("释放历史追溯帧快照失败：" + ex.Message);
            }
        }
    }
}
