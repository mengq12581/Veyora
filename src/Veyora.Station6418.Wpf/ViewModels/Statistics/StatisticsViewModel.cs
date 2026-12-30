using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.Input;

using Veyora.Core;
using Veyora.Station6418.Domain.Statistics;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.ViewModels;

namespace Veyora.Station6418.Wpf.ViewModels.Statistics
{
    /// <summary>
    /// 生产统计页视图模型：日期 / 关键字 / 窗口 N(2..100000) / LSL-USL 校验与脏标记、
    /// 后台可取消统计、4 张 KPI 大卡聚合（99.7% 达标徽标与 Cpk 1.33 达标态）、6 张固定表投影，
    /// 以及后台低优先级可取消 9 文件流式 ZIP 导出（拒覆既有文件、取消由领域服务清理 .tmp）。
    /// </summary>
    public sealed class StatisticsViewModel : ViewModelBase, IDisposable
    {
        private readonly IProductionStatisticsService _statisticsService;
        private readonly IStatisticsExportDialogAdapter _exportDialogAdapter;
        private readonly Func<DateTime> _nowProvider;

        private CancellationTokenSource _activeCts;
        private int _operationGeneration;
        private int _filterVersion;
        private bool _disposed;
        private bool _suppressFilterSideEffects;
        private StatisticsDatePreset _selectedPreset;
        private DateTime? _fromDate;
        private DateTime? _untilDate;
        private string _keyword = string.Empty;
        private string _windowText = "500";
        private string _lowerSpecLimitText = "0.00";
        private string _upperSpecLimitText = "3.00";
        private bool _isFilterDirty;
        private bool _isExporting;
        private int _selectedTabIndex;
        private ProductionStatisticsReport _lastReport;
        private string _lastExportPath;
        private StatisticsKpiCard _totalRunsCard;
        private StatisticsKpiCard _yieldCard;
        private StatisticsKpiCard _ngMainCauseCard;
        private StatisticsKpiCard _cpkCard;

        /// <summary>初始化生产统计页视图模型。</summary>
        /// <param name="statisticsService">生产统计与导出服务（Domain）。</param>
        /// <param name="exportDialogAdapter">保存文件对话框适配器；为空时导出命令给出明确提示。</param>
        /// <param name="localNowProvider">可注入本地时钟（测试固定“今日”）。</param>
        public StatisticsViewModel(
            IProductionStatisticsService statisticsService,
            IStatisticsExportDialogAdapter exportDialogAdapter = null,
            Func<DateTime> localNowProvider = null)
        {
            if (statisticsService == null)
            {
                throw new ArgumentNullException(nameof(statisticsService));
            }

            _statisticsService = statisticsService;
            _exportDialogAdapter = exportDialogAdapter;
            _nowProvider = localNowProvider ?? (() => DateTime.Now);

            ProductRows = new ObservableCollection<StatisticsRowViewModel>();
            DefectRows = new ObservableCollection<StatisticsRowViewModel>();
            HoleRows = new ObservableCollection<StatisticsRowViewModel>();
            BatchRows = new ObservableCollection<StatisticsRowViewModel>();
            CapabilityRows = new ObservableCollection<StatisticsRowViewModel>();
            BatchCapabilityRows = new ObservableCollection<StatisticsRowViewModel>();

            _totalRunsCard = new StatisticsKpiCard("总检轮次", "—", string.Empty);
            _yieldCard = new StatisticsKpiCard("整件良率", "—", "参考 良率 ≥ 99.7%");
            _ngMainCauseCard = new StatisticsKpiCard("NG 主因", "—", string.Empty);
            _cpkCard = new StatisticsKpiCard("Cpk 达标态", "—", "参考 Cpk ≥ 1.33 · 偏移 Cpk 表");

            _selectedPreset = StatisticsDatePreset.Last7Days;
            DateTime today = _nowProvider().Date;
            _fromDate = today.AddDays(-6);
            _untilDate = today;

            ComputeCommand = new AsyncRelayCommand(ComputeAsync, () => !IsBusy && !_disposed);
            ExportZipCommand = new AsyncRelayCommand(ExportZipAsync, () => CanExportZip);
            CancelCommand = new RelayCommand(CancelActiveOperation, () => CanCancel);
            SelectPresetCommand = new RelayCommand<string>(SelectPresetText);
        }

        /// <summary>当前快捷日期选项；赋值即应用对应预设范围（Custom 仅切换状态不改日期）并置脏。</summary>
        public StatisticsDatePreset SelectedPreset
        {
            get { return _selectedPreset; }
            set { ApplyPreset(value); }
        }

        /// <summary>是否选中今日。</summary>
        public bool IsPresetToday
        {
            get { return _selectedPreset == StatisticsDatePreset.Today; }
        }

        /// <summary>是否选中近 7 天。</summary>
        public bool IsPresetLast7Days
        {
            get { return _selectedPreset == StatisticsDatePreset.Last7Days; }
        }

        /// <summary>是否选中近 30 天。</summary>
        public bool IsPresetLast30Days
        {
            get { return _selectedPreset == StatisticsDatePreset.Last30Days; }
        }

        /// <summary>是否选中自定义日期。</summary>
        public bool IsPresetCustom
        {
            get { return _selectedPreset == StatisticsDatePreset.Custom; }
        }

        /// <summary>起始日期（本地，含当日）；手动改动自动切为自定义并置脏。</summary>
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
                if (!_suppressFilterSideEffects)
                {
                    SwitchToCustomPreset();
                }
            }
        }

        /// <summary>结束日期（本地，含当日）；手动改动自动切为自定义并置脏。</summary>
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
                if (!_suppressFilterSideEffects)
                {
                    SwitchToCustomPreset();
                }
            }
        }

        /// <summary>关键字（匹配序列号 / 产品 / 载具，大小写不敏感）；变化立即置脏。</summary>
        public string Keyword
        {
            get { return _keyword; }
            set
            {
                string next = value ?? string.Empty;
                if (!SetProperty(ref _keyword, next))
                {
                    return;
                }

                if (!_suppressFilterSideEffects)
                {
                    MarkFilterDirty();
                }
            }
        }

        /// <summary>窗口 N 文本（2..100000，默认 500）；变化立即置脏。</summary>
        public string WindowText
        {
            get { return _windowText; }
            set
            {
                if (!SetProperty(ref _windowText, value ?? string.Empty))
                {
                    return;
                }

                if (!_suppressFilterSideEffects)
                {
                    MarkFilterDirty();
                }
            }
        }

        /// <summary>临时规格下限 LSL 文本（px，默认 0.00）；变化立即置脏。</summary>
        public string LowerSpecLimitText
        {
            get { return _lowerSpecLimitText; }
            set
            {
                if (!SetProperty(ref _lowerSpecLimitText, value ?? string.Empty))
                {
                    return;
                }

                if (!_suppressFilterSideEffects)
                {
                    MarkFilterDirty();
                }
            }
        }

        /// <summary>临时规格上限 USL 文本（px，默认 3.00）；变化立即置脏。</summary>
        public string UpperSpecLimitText
        {
            get { return _upperSpecLimitText; }
            set
            {
                if (!SetProperty(ref _upperSpecLimitText, value ?? string.Empty))
                {
                    return;
                }

                if (!_suppressFilterSideEffects)
                {
                    MarkFilterDirty();
                }
            }
        }

        /// <summary>筛选或规格是否相对上次统计已变脏（变脏后禁用导出）。</summary>
        public bool IsFilterDirty
        {
            get { return _isFilterDirty; }
            private set { SetProperty(ref _isFilterDirty, value); }
        }

        /// <summary>是否正在导出 ZIP。</summary>
        public bool IsExporting
        {
            get { return _isExporting; }
            private set { SetProperty(ref _isExporting, value); }
        }

        /// <summary>当前选中的统计表页签索引（0..5）。</summary>
        public int SelectedTabIndex
        {
            get { return _selectedTabIndex; }
            set { SetProperty(ref _selectedTabIndex, value); }
        }

        /// <summary>产品良率表行（产品良率）。</summary>
        public ObservableCollection<StatisticsRowViewModel> ProductRows { get; }

        /// <summary>缺陷分类表行。</summary>
        public ObservableCollection<StatisticsRowViewModel> DefectRows { get; }

        /// <summary>孔位分布表行。</summary>
        public ObservableCollection<StatisticsRowViewModel> HoleRows { get; }

        /// <summary>分批统计表行。</summary>
        public ObservableCollection<StatisticsRowViewModel> BatchRows { get; }

        /// <summary>偏移 Cpk 表行。</summary>
        public ObservableCollection<StatisticsRowViewModel> CapabilityRows { get; }

        /// <summary>分批 Cpk 表行。</summary>
        public ObservableCollection<StatisticsRowViewModel> BatchCapabilityRows { get; }

        /// <summary>总检轮次 KPI 卡。</summary>
        public StatisticsKpiCard TotalRunsCard
        {
            get { return _totalRunsCard; }
            private set { SetProperty(ref _totalRunsCard, value); }
        }

        /// <summary>整件良率 KPI 卡（含 99.7% 达标徽标）。</summary>
        public StatisticsKpiCard YieldCard
        {
            get { return _yieldCard; }
            private set { SetProperty(ref _yieldCard, value); }
        }

        /// <summary>NG 主因 KPI 卡。</summary>
        public StatisticsKpiCard NgMainCauseCard
        {
            get { return _ngMainCauseCard; }
            private set { SetProperty(ref _ngMainCauseCard, value); }
        }

        /// <summary>Cpk 达标态 KPI 卡（含 1.33 参考徽标）。</summary>
        public StatisticsKpiCard CpkCard
        {
            get { return _cpkCard; }
            private set { SetProperty(ref _cpkCard, value); }
        }

        /// <summary>最近一次成功统计的报告快照（空结果时 Records.Count 为 0）。</summary>
        public ProductionStatisticsReport LastReport
        {
            get { return _lastReport; }
            private set { SetProperty(ref _lastReport, value); }
        }

        /// <summary>最近一次成功导出的目标 ZIP 路径。</summary>
        public string LastExportPath
        {
            get { return _lastExportPath; }
            private set { SetProperty(ref _lastExportPath, value); }
        }

        /// <summary>是否存在可导出的非空统计结果。</summary>
        public bool HasResult
        {
            get { return _lastReport != null && _lastReport.Records.Count > 0; }
        }

        /// <summary>当前是否允许导出 ZIP（未脏、非空结果、非忙碌）。</summary>
        public bool CanExportZip
        {
            get { return HasResult && !_isFilterDirty && !IsBusy && !_isExporting; }
        }

        /// <summary>是否能取消当前统计或导出。</summary>
        public bool CanCancel
        {
            get { return IsBusy && _activeCts != null; }
        }

        /// <summary>是否已执行终态释放。</summary>
        public bool IsDisposed
        {
            get { return _disposed; }
        }

        /// <summary>统计命令。</summary>
        public IAsyncRelayCommand ComputeCommand { get; }

        /// <summary>导出 ZIP 命令。</summary>
        public IAsyncRelayCommand ExportZipCommand { get; }

        /// <summary>取消当前统计或导出命令。</summary>
        public IRelayCommand CancelCommand { get; }

        /// <summary>快捷日期命令（参数为预设名称字符串）。</summary>
        public IRelayCommand<string> SelectPresetCommand { get; }

        /// <summary>应用快捷日期预设并置脏。</summary>
        public void ApplyPreset(StatisticsDatePreset preset)
        {
            if (_disposed)
            {
                return;
            }

            if (!Enum.IsDefined(typeof(StatisticsDatePreset), preset))
            {
                preset = StatisticsDatePreset.Last7Days;
            }

            _selectedPreset = preset;
            if (preset != StatisticsDatePreset.Custom)
            {
                DateTime today = _nowProvider().Date;
                DateTime from;
                DateTime until;
                switch (preset)
                {
                    case StatisticsDatePreset.Today:
                        from = today;
                        until = today;
                        break;
                    case StatisticsDatePreset.Last30Days:
                        from = today.AddDays(-29);
                        until = today;
                        break;
                    default:
                        from = today.AddDays(-6);
                        until = today;
                        break;
                }

                _suppressFilterSideEffects = true;
                try
                {
                    SetDateRangeInternal(from, until);
                }
                finally
                {
                    _suppressFilterSideEffects = false;
                }
            }

            OnPropertyChanged(nameof(SelectedPreset));
            RaisePresetFlags();
            MarkFilterDirty();
        }

        /// <summary>按当前筛选与规格计算生产统计（互斥防重入，可经 <see cref="CancelActiveOperation"/> 取消）。</summary>
        public async Task ComputeAsync()
        {
            if (_disposed || IsBusy)
            {
                return;
            }

            StatisticsQueryRequest request;
            string validationError;
            if (!TryBuildRequest(out request, out validationError))
            {
                StatusMessage = validationError;
                return;
            }

            var cts = new CancellationTokenSource();
            _activeCts = cts;
            int generation = ++_operationGeneration;
            int startFilterVersion = _filterVersion;
            IsBusy = true;
            StatusMessage = "正在统计…";
            RaiseCommandStates();
            try
            {
                OperationResult<ProductionStatisticsReport> result = await _statisticsService.ComputeAsync(request, cts.Token);
                if (_disposed || generation != _operationGeneration)
                {
                    return;
                }

                if (!result.IsSuccess)
                {
                    StatusMessage = result.FailureKind == OperationFailureKind.UserCanceled
                        ? "已取消统计"
                        : "统计失败：" + result.Message;
                    return;
                }

                ApplyReport(result.Value, startFilterVersion);
            }
            catch (OperationCanceledException ex)
            {
                if (!_disposed && generation == _operationGeneration)
                {
                    StatusMessage = "已取消统计";
                }

                Trace.TraceInformation("生产统计已取消：" + ex.Message);
            }
            catch (Exception ex)
            {
                if (!_disposed && generation == _operationGeneration)
                {
                    StatusMessage = "统计失败：" + ex.Message;
                }
            }
            finally
            {
                if (generation == _operationGeneration)
                {
                    IsBusy = false;
                    if (ReferenceEquals(_activeCts, cts))
                    {
                        _activeCts = null;
                    }

                    RaiseCommandStates();
                }

                cts.Dispose();
            }
        }

        /// <summary>将最近一次统计快照导出为 9 文件 ZIP（后台低优先级、可取消、拒覆既有文件）。</summary>
        public async Task ExportZipAsync()
        {
            if (_disposed || IsBusy || _isExporting)
            {
                return;
            }

            ProductionStatisticsReport report = _lastReport;
            if (report == null || report.Records.Count == 0 || _isFilterDirty)
            {
                StatusMessage = _isFilterDirty ? "筛选或规格发生变化，请重新统计" : "暂无可导出的统计结果";
                return;
            }

            if (_exportDialogAdapter == null)
            {
                StatusMessage = "未配置导出路径选择适配器，无法导出";
                return;
            }

            string suggested = "统计_" + _nowProvider().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".zip";
            string destination = _exportDialogAdapter.PickExportPath(suggested);
            if (string.IsNullOrWhiteSpace(destination))
            {
                StatusMessage = "已取消导出";
                return;
            }

            destination = destination.Trim();
            if (File.Exists(destination))
            {
                StatusMessage = "目标文件已存在，请选择新文件名（不覆盖已有报表）：" + destination;
                return;
            }

            var cts = new CancellationTokenSource();
            _activeCts = cts;
            int generation = ++_operationGeneration;
            IsExporting = true;
            IsBusy = true;
            StatusMessage = "正在导出 ZIP…";
            RaiseCommandStates();
            try
            {
                Task<OperationResult> exportTask = Task.Factory.StartNew(
                    () =>
                    {
                        // 导出为纯 I/O 长任务：独立线程降为 BelowNormal，避免与 UI 刷新争抢 CPU。
                        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                        return _statisticsService.ExportZipAsync(report, destination, cts.Token);
                    },
                    cts.Token,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default).Unwrap();
                OperationResult result = await exportTask;
                if (_disposed || generation != _operationGeneration)
                {
                    return;
                }

                if (result.IsSuccess)
                {
                    LastExportPath = destination;
                    StatusMessage = "导出完成：" + destination;
                }
                else if (result.FailureKind == OperationFailureKind.UserCanceled)
                {
                    StatusMessage = "已取消导出（未生成目标 ZIP，临时文件已清理）";
                }
                else
                {
                    StatusMessage = "导出失败：" + result.Message;
                }
            }
            catch (OperationCanceledException ex)
            {
                if (!_disposed && generation == _operationGeneration)
                {
                    StatusMessage = "已取消导出（未生成目标 ZIP，临时文件已清理）";
                }

                Trace.TraceInformation("导出统计报表已取消：" + ex.Message);
            }
            catch (Exception ex)
            {
                if (!_disposed && generation == _operationGeneration)
                {
                    StatusMessage = "导出失败：" + ex.Message;
                }
            }
            finally
            {
                if (generation == _operationGeneration)
                {
                    IsExporting = false;
                    IsBusy = false;
                    if (ReferenceEquals(_activeCts, cts))
                    {
                        _activeCts = null;
                    }

                    RaiseCommandStates();
                }

                cts.Dispose();
            }
        }

        /// <summary>取消当前进行中的统计或导出操作。</summary>
        public void CancelActiveOperation()
        {
            CancellationTokenSource cts = _activeCts;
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
                Trace.TraceWarning("取消统计/导出时取消令牌已释放：" + ex.Message);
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
            _operationGeneration++;
            CancellationTokenSource cts = _activeCts;
            _activeCts = null;
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException ex)
                {
                    Trace.TraceWarning("销毁统计页时取消令牌已释放：" + ex.Message);
                }
            }

            IsExporting = false;
            IsBusy = false;
        }

        private void SelectPresetText(string presetText)
        {
            if (string.IsNullOrWhiteSpace(presetText))
            {
                return;
            }

            StatisticsDatePreset preset;
            if (Enum.TryParse(presetText.Trim(), true, out preset))
            {
                ApplyPreset(preset);
            }
        }

        private bool TryBuildRequest(out StatisticsQueryRequest request, out string error)
        {
            request = null;
            error = string.Empty;
            if (!_fromDate.HasValue || !_untilDate.HasValue)
            {
                error = "请选择起始日期与结束日期";
                return false;
            }

            DateTime from = _fromDate.Value.Date;
            DateTime untilDate = _untilDate.Value.Date;
            if (from > untilDate)
            {
                error = "起始日期不能晚于结束日期";
                return false;
            }

            int window;
            if (!int.TryParse(
                    (_windowText ?? string.Empty).Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out window)
                || window < 2
                || window > 100000)
            {
                error = "窗口 N 必须为 2~100000 的整数";
                return false;
            }

            double lower;
            if (!double.TryParse(
                    (_lowerSpecLimitText ?? string.Empty).Trim(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out lower)
                || double.IsNaN(lower)
                || double.IsInfinity(lower))
            {
                error = "临时规格下限 LSL 必须为有效数字（px）";
                return false;
            }

            double upper;
            if (!double.TryParse(
                    (_upperSpecLimitText ?? string.Empty).Trim(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out upper)
                || double.IsNaN(upper)
                || double.IsInfinity(upper))
            {
                error = "临时规格上限 USL 必须为有效数字（px）";
                return false;
            }

            if (lower < 0.0 || upper <= lower)
            {
                error = "偏移规格必须满足 0 ≤ LSL < USL";
                return false;
            }

            request = new StatisticsQueryRequest(from, untilDate.AddDays(1), _keyword ?? string.Empty, window, lower, upper);
            return true;
        }

        private void ApplyReport(ProductionStatisticsReport report, int startFilterVersion)
        {
            LastReport = report;
            ObservableCollection<StatisticsRowViewModel>[] targets =
            {
                ProductRows,
                DefectRows,
                HoleRows,
                BatchRows,
                CapabilityRows,
                BatchCapabilityRows
            };
            for (int i = 0; i < targets.Length; i++)
            {
                targets[i].Clear();
            }

            bool empty = report == null || report.Records == null || report.Records.Count == 0;
            if (report != null && report.Sheets != null)
            {
                int sheetCount = Math.Min(report.Sheets.Count, targets.Length);
                for (int s = 0; s < sheetCount; s++)
                {
                    StatisticsSheet sheet = report.Sheets[s];
                    if (sheet == null)
                    {
                        continue;
                    }

                    for (int r = 0; r < sheet.Rows.Count; r++)
                    {
                        targets[s].Add(new StatisticsRowViewModel(sheet.Rows[r]));
                    }
                }
            }

            if (empty)
            {
                // 空结果必须回到 Tab 0，避免停留在上一轮有数据的页签造成误解。
                SelectedTabIndex = 0;
            }

            // 统计在途期间若筛选/规格被改动，报告对应旧条件：必须保持脏态并禁用导出，防止错配导出。
            bool changedWhileComputing = _filterVersion != startFilterVersion;
            IsFilterDirty = changedWhileComputing;
            UpdateCards(report, empty);
            StatusMessage = changedWhileComputing
                ? "筛选或规格发生变化，请重新统计"
                : (empty
                    ? "统计完成：所选条件无归档记录（0 轮）"
                    : "统计完成：共 " + report.Records.Count.ToString(CultureInfo.InvariantCulture) + " 轮");
            RaiseCommandStates();
        }

        private void UpdateCards(ProductionStatisticsReport report, bool empty)
        {
            int total = report != null && report.Records != null ? report.Records.Count : 0;
            int passed = report != null ? report.Passed : 0;
            int failed = report != null ? report.Failed : 0;
            int points = report != null ? report.Points : 0;
            int failedPoints = report != null ? report.FailedPoints : 0;
            TotalRunsCard = new StatisticsKpiCard(
                "总检轮次",
                total.ToString(CultureInfo.InvariantCulture),
                string.Format(
                    CultureInfo.InvariantCulture,
                    "OK {0} · NG {1} · 检孔 {2}（NG孔 {3}）",
                    passed,
                    failed,
                    points,
                    failedPoints));

            string yieldText = report != null ? report.OverallYield : "—";
            string yieldState = AggregateReference(report != null ? report.Products : null);
            string yieldBadge;
            StatusSeverity yieldSeverity;
            if (string.Equals(yieldState, StatisticsCellSemantics.Below, StringComparison.Ordinal))
            {
                yieldBadge = "99.7% 低于";
                yieldSeverity = StatusSeverity.Ng;
            }
            else if (string.Equals(yieldState, StatisticsCellSemantics.Reached, StringComparison.Ordinal))
            {
                yieldBadge = "99.7% 达到";
                yieldSeverity = StatusSeverity.Ok;
            }
            else
            {
                yieldBadge = "99.7% 样本不足";
                yieldSeverity = StatusSeverity.Warning;
            }

            YieldCard = new StatisticsKpiCard("整件良率", yieldText, "参考 良率 ≥ 99.7%", yieldBadge, yieldSeverity, true);

            string ngValue = "无缺陷";
            string ngSubtitle = "零异常";
            StatisticsSheet defects = report != null ? report.Defects : null;
            if (defects != null && defects.Rows.Count > 0)
            {
                int bestIndex = -1;
                int bestCount = 0;
                int sum = 0;
                for (int i = 0; i < defects.Rows.Count; i++)
                {
                    string[] row = defects.Rows[i];
                    int count = ParseInt(row.Length > 5 ? row[5] : null);
                    sum += count;
                    if (count > bestCount)
                    {
                        bestCount = count;
                        bestIndex = i;
                    }
                }

                if (bestIndex >= 0 && bestCount > 0)
                {
                    string[] top = defects.Rows[bestIndex];
                    string stage = top.Length > 2 ? top[2] : string.Empty;
                    string category = top.Length > 3 ? top[3] : string.Empty;
                    string code = top.Length > 4 ? top[4] : string.Empty;
                    string holeKey = top.Length > 1 ? top[1] : string.Empty;
                    ngValue = stage + " · " + category + " (" + code + ")";
                    string share = sum > 0
                        ? (100.0 * bestCount / sum).ToString("F1", CultureInfo.InvariantCulture) + "%"
                        : "—";
                    ngSubtitle = "孔位 " + holeKey + " · " + bestCount.ToString(CultureInfo.InvariantCulture) + " 次 · 占比 " + share;
                }
            }

            NgMainCauseCard = new StatisticsKpiCard("NG 主因", ngValue, ngSubtitle);

            StatisticsSheet capability = report != null ? report.Capability : null;
            int cpkOk = 0;
            int cpkBelow = 0;
            int cpkZero = 0;
            int cpkInsufficient = 0;
            if (capability != null && capability.Rows.Count > 0)
            {
                int refIndex = capability.Header.Count > 0 ? capability.Header.Count - 1 : 8;
                for (int i = 0; i < capability.Rows.Count; i++)
                {
                    string[] row = capability.Rows[i];
                    string state = row.Length > refIndex ? row[refIndex] : string.Empty;
                    switch ((state ?? string.Empty).Trim())
                    {
                        case StatisticsCellSemantics.Reached:
                            cpkOk++;
                            break;
                        case StatisticsCellSemantics.Below:
                            cpkBelow++;
                            break;
                        case StatisticsCellSemantics.ZeroVariance:
                            cpkZero++;
                            break;
                        case StatisticsCellSemantics.Insufficient:
                            cpkInsufficient++;
                            break;
                    }
                }
            }

            int cpkRows = cpkOk + cpkBelow + cpkZero + cpkInsufficient;
            string cpkValue;
            string cpkBadge;
            StatusSeverity cpkSeverity;
            if (cpkBelow > 0)
            {
                cpkValue = "低于";
                cpkBadge = "1.33 低于";
                cpkSeverity = StatusSeverity.Ng;
            }
            else if (cpkRows > 0 && cpkOk == cpkRows)
            {
                cpkValue = "达到";
                cpkBadge = "1.33 达到";
                cpkSeverity = StatusSeverity.Ok;
            }
            else if (cpkInsufficient > 0)
            {
                cpkValue = "样本不足";
                cpkBadge = "样本不足";
                cpkSeverity = StatusSeverity.Warning;
            }
            else if (cpkRows > 0)
            {
                cpkValue = "零方差";
                cpkBadge = "零方差";
                cpkSeverity = StatusSeverity.Neutral;
            }
            else
            {
                cpkValue = "—";
                cpkBadge = "样本不足";
                cpkSeverity = StatusSeverity.Warning;
            }

            string cpkSubtitle = string.Format(
                CultureInfo.InvariantCulture,
                "偏移 Cpk：达到 {0} · 低于 {1} · 零方差 {2} · 样本不足 {3}",
                cpkOk,
                cpkBelow,
                cpkZero,
                cpkInsufficient);
            CpkCard = new StatisticsKpiCard("Cpk 达标态", cpkValue, cpkSubtitle, cpkBadge, cpkSeverity, true);
        }

        private static string AggregateReference(StatisticsSheet sheet)
        {
            if (sheet == null || sheet.Rows.Count == 0)
            {
                return StatisticsCellSemantics.Insufficient;
            }

            int refIndex = sheet.Header.Count > 0 ? sheet.Header.Count - 1 : 8;
            bool anyBelow = false;
            bool allReached = true;
            for (int i = 0; i < sheet.Rows.Count; i++)
            {
                string[] row = sheet.Rows[i];
                string state = (row.Length > refIndex ? row[refIndex] : string.Empty) ?? string.Empty;
                state = state.Trim();
                if (string.Equals(state, StatisticsCellSemantics.Below, StringComparison.Ordinal))
                {
                    anyBelow = true;
                    allReached = false;
                }
                else if (!string.Equals(state, StatisticsCellSemantics.Reached, StringComparison.Ordinal))
                {
                    allReached = false;
                }
            }

            if (anyBelow)
            {
                return StatisticsCellSemantics.Below;
            }

            return allReached ? StatisticsCellSemantics.Reached : StatisticsCellSemantics.Insufficient;
        }

        private static int ParseInt(string text)
        {
            int value;
            return int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                ? value
                : 0;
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
            if (_selectedPreset != StatisticsDatePreset.Custom)
            {
                _selectedPreset = StatisticsDatePreset.Custom;
                OnPropertyChanged(nameof(SelectedPreset));
                RaisePresetFlags();
            }

            MarkFilterDirty();
        }

        private void MarkFilterDirty()
        {
            if (_disposed)
            {
                return;
            }

            _filterVersion++;
            IsFilterDirty = true;
            if (!IsBusy && _lastReport != null)
            {
                StatusMessage = "筛选或规格发生变化，请重新统计";
            }

            RaiseCommandStates();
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
            OnPropertyChanged(nameof(CanExportZip));
            OnPropertyChanged(nameof(HasResult));
            NotifyCommand(ComputeCommand);
            NotifyCommand(ExportZipCommand);
            NotifyCommand(CancelCommand);
        }

        private static void NotifyCommand(IRelayCommand command)
        {
            if (command != null)
            {
                command.NotifyCanExecuteChanged();
            }
        }
    }
}
