using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Station6418.Domain.Archive;

namespace Veyora.Station6418.Domain.Statistics
{
    /// <summary>
    /// 生产统计查询条件；窗口 N 同时决定滚动良率与分批大小，偏移规格为临时双侧规格。
    /// </summary>
    public sealed class StatisticsQueryRequest
    {
        /// <summary>初始化默认查询条件（窗口 500、规格 [0, 3] px）。</summary>
        public StatisticsQueryRequest()
        {
            Keyword = string.Empty;
            Window = 500;
            LowerSpecLimitPx = 0.0;
            UpperSpecLimitPx = 3.0;
        }

        /// <summary>初始化查询条件。</summary>
        public StatisticsQueryRequest(
            DateTime fromLocal,
            DateTime untilLocalExclusive,
            string keyword = "",
            int window = 500,
            double lowerSpecLimitPx = 0.0,
            double upperSpecLimitPx = 3.0)
        {
            FromLocal = fromLocal;
            UntilLocalExclusive = untilLocalExclusive;
            Keyword = keyword ?? string.Empty;
            Window = window;
            LowerSpecLimitPx = lowerSpecLimitPx;
            UpperSpecLimitPx = upperSpecLimitPx;
        }

        /// <summary>起始本地时间（含）。</summary>
        public DateTime FromLocal { get; set; }

        /// <summary>结束本地时间（不含）。</summary>
        public DateTime UntilLocalExclusive { get; set; }

        /// <summary>关键字（匹配序列号 / 产品 / 载具，大小写不敏感）。</summary>
        public string Keyword { get; set; }

        /// <summary>统计窗口 N（2..100000）：最近 N 轮计算窗口良率与偏移 Cpk，同时作为分批大小。</summary>
        public int Window { get; set; }

        /// <summary>临时双侧规格下限（px，&gt;= 0）。</summary>
        public double LowerSpecLimitPx { get; set; }

        /// <summary>临时双侧规格上限（px，必须大于下限）。</summary>
        public double UpperSpecLimitPx { get; set; }
    }

    /// <summary>
    /// 单张统计表（对应 ZIP 内一个同名 CSV 文件）。
    /// </summary>
    public sealed class StatisticsSheet
    {
        private readonly List<string[]> _rows = new List<string[]>();

        internal StatisticsSheet(string name, string pipeSeparatedHeader)
        {
            Name = name ?? string.Empty;
            Header = (pipeSeparatedHeader ?? string.Empty).Split('|');
        }

        /// <summary>表名兼 ZIP 条目文件名（不含扩展名）。</summary>
        public string Name { get; }

        /// <summary>列标题。</summary>
        public IReadOnlyList<string> Header { get; }

        /// <summary>行数据（全部为不变文化字符串，便于直接导出 CSV）。</summary>
        public IReadOnlyList<string[]> Rows => _rows;

        internal void Add(params object[] values)
        {
            var row = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                row[i] = values[i] == null ? string.Empty : Convert.ToString(values[i], CultureInfo.InvariantCulture);
            }

            _rows.Add(row);
        }

        internal void SortByCountColumnDescending(int columnIndex)
        {
            _rows.Sort((left, right) =>
            {
                int leftCount = int.Parse(left[columnIndex], CultureInfo.InvariantCulture);
                int rightCount = int.Parse(right[columnIndex], CultureInfo.InvariantCulture);
                return rightCount.CompareTo(leftCount);
            });
        }
    }

    /// <summary>
    /// 生产统计结果快照：六张统计表、整件明细摘要与总体计数；导出 ZIP 时据此重新校验读取逐孔明细。
    /// </summary>
    public sealed class ProductionStatisticsReport
    {
        internal ProductionStatisticsReport(
            string traceRoot,
            string scope,
            int window,
            double lowerSpecLimitPx,
            double upperSpecLimitPx,
            IReadOnlyList<TraceRunSummary> records,
            IReadOnlyList<StatisticsSheet> sheets,
            int passed,
            int totalPoints,
            int failedPoints)
        {
            TraceRoot = traceRoot ?? string.Empty;
            Scope = scope ?? string.Empty;
            Window = window;
            LowerSpecLimitPx = lowerSpecLimitPx;
            UpperSpecLimitPx = upperSpecLimitPx;
            Records = records ?? new List<TraceRunSummary>();
            Sheets = sheets ?? new List<StatisticsSheet>();
            Passed = passed;
            Points = totalPoints;
            FailedPoints = failedPoints;
        }

        /// <summary>统计来源归档根目录。</summary>
        public string TraceRoot { get; }

        /// <summary>统计口径说明（写入 ZIP 的 统计口径.txt）。</summary>
        public string Scope { get; }

        /// <summary>窗口 N。</summary>
        public int Window { get; }

        /// <summary>临时规格下限（px）。</summary>
        public double LowerSpecLimitPx { get; }

        /// <summary>临时规格上限（px）。</summary>
        public double UpperSpecLimitPx { get; }

        /// <summary>纳入统计的归档轮次摘要（索引时间倒序，Finished 已从 result.json 填充）。</summary>
        public IReadOnlyList<TraceRunSummary> Records { get; }

        /// <summary>六张统计表，顺序固定：产品良率、缺陷分类、孔位分布、分批统计、偏移 Cpk、分批 Cpk。</summary>
        public IReadOnlyList<StatisticsSheet> Sheets { get; }

        /// <summary>通过的整件轮次数。</summary>
        public int Passed { get; }

        /// <summary>未通过的整件轮次数。</summary>
        public int Failed => Records.Count - Passed;

        /// <summary>累计检查孔数。</summary>
        public int Points { get; }

        /// <summary>累计未通过孔数。</summary>
        public int FailedPoints { get; }

        /// <summary>整件良率文本（保留 3 位小数；无轮次时为 "—"）。</summary>
        public string OverallYield => ProductionStatisticsService.Rate(Passed, Records.Count);

        /// <summary>产品良率表。</summary>
        public StatisticsSheet Products => Sheets[0];

        /// <summary>缺陷分类表。</summary>
        public StatisticsSheet Defects => Sheets[1];

        /// <summary>孔位分布表。</summary>
        public StatisticsSheet Holes => Sheets[2];

        /// <summary>分批统计表。</summary>
        public StatisticsSheet Batches => Sheets[3];

        /// <summary>偏移 Cpk 表。</summary>
        public StatisticsSheet Capability => Sheets[4];

        /// <summary>分批 Cpk 表。</summary>
        public StatisticsSheet BatchCapability => Sheets[5];
    }

    /// <summary>
    /// 生产统计与 9 文件可取消流式 ZIP 导出服务契约。
    /// </summary>
    public interface IProductionStatisticsService
    {
        /// <summary>读取归档索引快照与 result.json 并计算全部统计口径。</summary>
        Task<OperationResult<ProductionStatisticsReport>> ComputeAsync(
            StatisticsQueryRequest request,
            CancellationToken ct);

        /// <summary>将统计快照导出为固定 9 文件的 ZIP（UTF-8 带 BOM、CSV 公式注入防护、.tmp 原子落盘）。</summary>
        Task<OperationResult> ExportZipAsync(
            ProductionStatisticsReport report,
            string destinationZipPath,
            CancellationToken ct);
    }
}
