using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Station6418.Domain.Archive;

namespace Veyora.Station6418.Domain.Statistics
{
    /// <summary>
    /// 生产统计与可取消流式 9 文件 ZIP 导出服务。
    /// 口径与旧版完全一致：Welford 仅纳入 OK/OFFSET/WRONG 且有限非负偏移；
    /// 锁前锁后双 SKIP 记锁前缺陷“缺项”；99.7% 良率参考用整数精确比较；
    /// Cpk 参考 1.33，窗口不足报“样本不足”，标准差为零报“零方差”。
    /// </summary>
    public sealed class ProductionStatisticsService : IProductionStatisticsService
    {
        private static readonly string[] ZipEntryOrder =
        {
            "统计口径.txt",
            "产品良率.csv",
            "缺陷分类.csv",
            "孔位分布.csv",
            "分批统计.csv",
            "偏移 Cpk.csv",
            "分批 Cpk.csv",
            "整件明细.csv",
            "逐孔明细.csv"
        };

        private readonly string _traceRoot;

        /// <summary>
        /// 初始化生产统计服务。
        /// </summary>
        /// <param name="traceRoot">归档根目录（history.db 与各轮次目录所在目录）。</param>
        public ProductionStatisticsService(string traceRoot)
        {
            if (string.IsNullOrWhiteSpace(traceRoot))
            {
                throw new ArgumentException("归档根目录不能为空。", nameof(traceRoot));
            }

            _traceRoot = Path.GetFullPath(traceRoot);
        }

        /// <summary>归档根目录完整路径。</summary>
        public string TraceRoot => _traceRoot;

        /// <summary>固定导出的 9 个 ZIP 条目名称（按写入顺序）。</summary>
        public static IReadOnlyList<string> ZipEntryNames => ZipEntryOrder;

        /// <summary>
        /// 按良率 99.7% 参考与 Cpk 1.33 参考计算比率文本（保留 3 位小数；无样本时为 "—"）。
        /// </summary>
        internal static string Rate(int good, int total)
        {
            return total == 0
                ? "—"
                : (100.0 * good / total).ToString("F3", CultureInfo.InvariantCulture) + "%";
        }

        /// <summary>
        /// 99.7% 良率参考判定：样本数不足窗口返回“样本不足”，否则用整数精确比较
        /// <c>1000L * good &gt;= 997L * sampleCount</c> 返回“达到”或“低于”。
        /// </summary>
        public static string CompareYieldToReference(int good, int sampleCount, int window)
        {
            if (sampleCount < window)
            {
                return "样本不足";
            }

            return 1000L * good >= 997L * sampleCount ? "达到" : "低于";
        }

        /// <inheritdoc />
        public async Task<OperationResult<ProductionStatisticsReport>> ComputeAsync(
            StatisticsQueryRequest request,
            CancellationToken ct)
        {
            try
            {
                ProductionStatisticsReport report = await Task.Run(() => Compute(request, ct), ct).ConfigureAwait(false);
                return OperationResult<ProductionStatisticsReport>.Ok(report);
            }
            catch (Exception ex)
            {
                return MapFailure<ProductionStatisticsReport>(ex, "计算生产统计");
            }
        }

        /// <inheritdoc />
        public async Task<OperationResult> ExportZipAsync(
            ProductionStatisticsReport report,
            string destinationZipPath,
            CancellationToken ct)
        {
            try
            {
                await Task.Run(() => ExportZip(report, destinationZipPath, ct), ct).ConfigureAwait(false);
                return OperationResult.Ok();
            }
            catch (Exception ex)
            {
                return MapFailure(ex, "导出统计报表");
            }
        }

        private ProductionStatisticsReport Compute(StatisticsQueryRequest request, CancellationToken ct)
        {
            if (request == null)
            {
                throw new ArgumentException("统计查询条件为空", nameof(request));
            }

            if (request.UntilLocalExclusive <= request.FromLocal
                || request.Window < 2
                || request.Window > 100000
                || !IsFinite(request.LowerSpecLimitPx)
                || !IsFinite(request.UpperSpecLimitPx)
                || request.LowerSpecLimitPx < 0.0
                || request.UpperSpecLimitPx <= request.LowerSpecLimitPx)
            {
                throw new ArgumentException("请检查起止日期、窗口大小(2..100000)和偏移规格上下限");
            }

            DateTime start = request.FromLocal;
            DateTime end = request.UntilLocalExclusive;
            int window = request.Window;
            double lower = request.LowerSpecLimitPx;
            double upper = request.UpperSpecLimitPx;
            string keyword = request.Keyword ?? string.Empty;
            string scope = string.Format(
                CultureInfo.InvariantCulture,
                "{0:yyyy-MM-dd} 至 {1:yyyy-MM-dd}  关键词 {2}  N={3}  临时规格 [{4}, {5}] px",
                start,
                end.AddDays(-1),
                keyword,
                window,
                lower,
                upper);

            List<TraceRunSummary> rows = TraceSqliteIndex.Query(_traceRoot, start, end, keyword, string.Empty, 0, -1, ct);

            var products = new StatisticsSheet("产品良率", "产品版本|轮次|序列号数|OK|NG|良率|最近窗口数|窗口良率|99.7% 参考");
            var defects = new StatisticsSheet("缺陷分类", "产品版本|孔位|阶段|分类|代码|次数");
            var holes = new StatisticsSheet("孔位分布", "产品版本|孔位|应检|通过|未通过|孔位通过率");
            var batches = new StatisticsSheet("分批统计", "产品版本|批次|首轮时间|末轮时间|轮次|OK|NG|良率|99.7% 参考");
            var capability = new StatisticsSheet("偏移 Cpk", "产品版本|孔位|阶段|窗口轮次|有效数|均值 px|样本偏差 px|Cpk|1.33 参考");
            var batchCapability = new StatisticsSheet("分批 Cpk", "产品版本|批次|孔位|阶段|轮次|有效数|均值 px|样本偏差 px|Cpk|1.33 参考");

            int totalPassed = 0;
            int totalPoints = 0;
            int failedPoints = 0;

            foreach (IGrouping<string, TraceRunSummary> group in rows.GroupBy(row => row.Product))
            {
                string product = group.Key;
                List<TraceRunSummary> productRows = group.ToList();
                int count = productRows.Count;
                int passed = 0;
                int latest = 0;
                int n = Math.Min(count, window);
                var byHole = new Dictionary<string, HoleAccumulator>(StringComparer.Ordinal);
                var defectCounts = new Dictionary<DefectKey, int>();
                var batch = new Dictionary<string, HoleAccumulator>(StringComparer.Ordinal);

                void Stage(string holeKey, string stage, string code, double? value, WelfordAccumulator moments, WelfordAccumulator current, bool recent)
                {
                    if (!string.Equals(code, "OK", StringComparison.Ordinal)
                        && !string.Equals(code, "SKIP", StringComparison.Ordinal))
                    {
                        var defectKey = new DefectKey(holeKey, stage, code ?? "未知");
                        int amount;
                        defectCounts.TryGetValue(defectKey, out amount);
                        defectCounts[defectKey] = amount + 1;
                    }

                    if ((string.Equals(code, "OK", StringComparison.Ordinal)
                            || string.Equals(code, "OFFSET", StringComparison.Ordinal)
                            || string.Equals(code, "WRONG", StringComparison.Ordinal))
                        && value.HasValue
                        && value.Value >= 0.0
                        && !double.IsInfinity(value.Value))
                    {
                        current.Add(value.Value);
                        if (recent)
                        {
                            moments.Add(value.Value);
                        }
                    }
                }

                void ShowCapability(string holeKey, string stage, WelfordAccumulator moments, int length, int number)
                {
                    double? cpk = moments.ComputeCpk(lower, upper);
                    var fields = new List<object> { product };
                    if (number > 0)
                    {
                        fields.Add(number);
                    }

                    fields.AddRange(new object[]
                    {
                        holeKey,
                        stage,
                        length,
                        moments.Count,
                        moments.Count > 0 ? Num(moments.Mean) : "—",
                        moments.Count > 1 ? Num(moments.SampleStandardDeviation) : "—",
                        cpk.HasValue ? Num(cpk.Value) : "—",
                        moments.Count < window ? "样本不足" : !cpk.HasValue ? "零方差" : cpk.Value >= 1.33 ? "达到" : "低于"
                    });
                    (number > 0 ? batchCapability : capability).Add(fields.ToArray());
                }

                productRows.Reverse();
                int batchOk = 0;
                for (int i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    TraceRunSummary summary = productRows[i];
                    TraceRunRecord record = TraceRecordStore.ReadValidated(_traceRoot, summary);
                    summary.Finished = record.Finished;
                    bool recent = i >= count - n;
                    if (string.Equals(record.Verdict, "OK", StringComparison.Ordinal))
                    {
                        passed++;
                        batchOk++;
                        if (recent)
                        {
                            latest++;
                        }
                    }

                    foreach (TraceHoleRecord point in record.Rows)
                    {
                        HoleAccumulator hole;
                        if (!byHole.TryGetValue(point.Key, out hole))
                        {
                            hole = new HoleAccumulator();
                            byHole[point.Key] = hole;
                        }

                        hole.Total++;
                        totalPoints++;
                        if (point.Pass)
                        {
                            hole.OK++;
                        }
                        else
                        {
                            failedPoints++;
                        }

                        HoleAccumulator batchHole;
                        if (!batch.TryGetValue(point.Key, out batchHole))
                        {
                            batchHole = new HoleAccumulator();
                            batch[point.Key] = batchHole;
                        }

                        string beforeCode = string.Equals(point.Before, "SKIP", StringComparison.Ordinal)
                            && string.Equals(point.After, "SKIP", StringComparison.Ordinal)
                            ? "缺项"
                            : point.Before;
                        Stage(point.Key, "锁前", beforeCode, point.Pre, hole.Pre, batchHole.Pre, recent);
                        Stage(point.Key, "锁后", point.After, point.Post, hole.Post, batchHole.Post, recent);
                    }

                    if ((i + 1) % window == 0 || i + 1 == count)
                    {
                        int length = i % window + 1;
                        int number = i / window + 1;
                        batches.Add(
                            product,
                            number,
                            productRows[i - length + 1].Started,
                            productRows[i].Started,
                            length,
                            batchOk,
                            length - batchOk,
                            Rate(batchOk, length),
                            CompareYieldToReference(batchOk, length, window));
                        foreach (KeyValuePair<string, HoleAccumulator> entry in batch)
                        {
                            ShowCapability(entry.Key, "锁前", entry.Value.Pre, length, number);
                            ShowCapability(entry.Key, "锁后", entry.Value.Post, length, number);
                        }

                        batch.Clear();
                        batchOk = 0;
                    }
                }

                totalPassed += passed;
                int distinctSerials = productRows.Select(row => row.Serial).Distinct().Count();
                products.Add(product, count, distinctSerials, passed, count - passed, Rate(passed, count), n, Rate(latest, n), CompareYieldToReference(latest, n, window));
                foreach (KeyValuePair<DefectKey, int> defect in defectCounts)
                {
                    defects.Add(product, defect.Key.HoleKey, defect.Key.Stage, DefectLabel(defect.Key.Code), defect.Key.Code, defect.Value);
                }

                foreach (KeyValuePair<string, HoleAccumulator> item in byHole)
                {
                    HoleAccumulator hole = item.Value;
                    holes.Add(product, item.Key, hole.Total, hole.OK, hole.Total - hole.OK, Rate(hole.OK, hole.Total));
                    ShowCapability(item.Key, "锁前", hole.Pre, n, 0);
                    ShowCapability(item.Key, "锁后", hole.Post, n, 0);
                }
            }

            defects.SortByCountColumnDescending(5);
            var sheets = new List<StatisticsSheet>
            {
                products,
                defects,
                holes,
                batches,
                capability,
                batchCapability
            };
            return new ProductionStatisticsReport(_traceRoot, scope, window, lower, upper, rows, sheets, totalPassed, totalPoints, failedPoints);
        }

        private void ExportZip(ProductionStatisticsReport report, string destinationZipPath, CancellationToken ct)
        {
            if (report == null)
            {
                throw new ArgumentException("统计结果为空", nameof(report));
            }

            if (string.IsNullOrWhiteSpace(destinationZipPath))
            {
                throw new ArgumentException("导出路径不能为空", nameof(destinationZipPath));
            }

            ct.ThrowIfCancellationRequested();
            string fullPath = Path.GetFullPath(destinationZipPath);
            if (File.Exists(fullPath))
            {
                throw new IOException("目标 ZIP 文件已存在，请指定新文件名（不覆盖已有报表）: " + fullPath);
            }

            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    using (StreamWriter note = OpenEntry(zip, "统计口径.txt"))
                    {
                        ct.ThrowIfCancellationRequested();
                        note.WriteLine("离线模拟，非现场验收。" + report.Scope);
                        note.WriteLine(
                            "归档轮次 " + report.Records.Count
                            + "，OK " + report.Passed
                            + "，NG " + (report.Records.Count - report.Passed)
                            + "，良率 " + Rate(report.Passed, report.Records.Count));
                        note.WriteLine("复测分别计次。按产品版本独立分批，筛选起点为批次起点。窗口取最近 N 轮。参考值为良率 99.7%、Cpk 1.33。");
                        note.WriteLine("缺陷按孔和阶段计次，跳过不重复计。Cpk 采用临时双侧规格及样本标准差，仅含有效偏移，非现场能力结论。");
                    }

                    foreach (StatisticsSheet sheet in report.Sheets)
                    {
                        using (StreamWriter output = OpenEntry(zip, sheet.Name + ".csv"))
                        {
                            WriteHeader(output, ct, sheet.Header);
                            for (int r = 0; r < sheet.Rows.Count; r++)
                            {
                                WriteCsvRow(output, ct, sheet.Rows[r]);
                            }
                        }
                    }

                    using (StreamWriter parts = OpenEntry(zip, "整件明细.csv"))
                    {
                        WriteCsvRow(parts, ct, new object[] { "轮次ID", "开始时间", "结束时间", "产品版本", "序列号", "载具", "判定", "异常孔位" });
                        for (int i = 0; i < report.Records.Count; i++)
                        {
                            TraceRunSummary row = report.Records[i];
                            WriteCsvRow(
                                parts,
                                ct,
                                new object[] { row.Id, row.Started, row.Finished, row.Product, row.Serial, row.Carrier, row.Verdict, row.Failed });
                        }
                    }

                    using (StreamWriter points = OpenEntry(zip, "逐孔明细.csv"))
                    {
                        WriteCsvRow(points, ct, new object[]
                        {
                            "轮次ID", "序列号", "产品版本", "测量时间", "孔位", "目标", "锁前", "锁后", "孔偏移px", "钉偏移px", "均值", "峰值", "判定", "说明"
                        });
                        for (int i = 0; i < report.Records.Count; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            TraceRunRecord record = TraceRecordStore.ReadValidated(report.TraceRoot, report.Records[i]);
                            foreach (TraceHoleRecord point in record.Rows)
                            {
                                WriteCsvRow(
                                    points,
                                    ct,
                                    new object[]
                                    {
                                        record.Id,
                                        record.Serial,
                                        record.Product,
                                        point.Inspected,
                                        point.Key,
                                        point.Target,
                                        point.Before,
                                        point.After,
                                        point.Pre,
                                        point.Post,
                                        point.Mean,
                                        point.Max,
                                        point.Pass ? "OK" : "NG",
                                        point.Detail
                                    });
                            }
                        }
                    }
                }

                ct.ThrowIfCancellationRequested();
                if (File.Exists(fullPath))
                {
                    throw new IOException("目标 ZIP 文件已存在，请指定新文件名（不覆盖已有报表）: " + fullPath);
                }

                File.Move(temp, fullPath);
            }
            catch (Exception ex)
            {
                string cleanupError = TryDeleteTempFile(temp);
                if (cleanupError != null)
                {
                    throw new IOException(ex.Message + "；临时文件清理失败: " + cleanupError, ex);
                }

                throw;
            }

            string leftover = TryDeleteTempFile(temp);
            if (leftover != null)
            {
                throw new IOException("临时文件清理失败: " + leftover);
            }
        }

        private static StreamWriter OpenEntry(ZipArchive zip, string entryName)
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
            return new StreamWriter(entry.Open(), new UTF8Encoding(true), 65536);
        }

        private static void WriteHeader(TextWriter output, CancellationToken ct, IReadOnlyList<string> header)
        {
            var cells = new string[header.Count];
            for (int i = 0; i < cells.Length; i++)
            {
                cells[i] = header[i];
            }

            WriteCsvRow(output, ct, cells);
        }

        private static void WriteCsvRow(TextWriter output, CancellationToken ct, object[] values)
        {
            ct.ThrowIfCancellationRequested();
            output.WriteLine(FormatCsvRow(values));
        }

        private static string FormatCsvRow(object[] row)
        {
            var builder = new StringBuilder(128);
            for (int i = 0; i < row.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append(QuoteCsv(row[i]));
            }

            return builder.ToString();
        }

        /// <summary>
        /// CSV 单元格：统一双引号包裹并转义内部引号；字符串首非空字符为 = + - @ 时前插单引号防公式注入。
        /// </summary>
        private static string QuoteCsv(object value)
        {
            string text = value == null ? string.Empty : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            if (value is string)
            {
                string trimmed = text.TrimStart();
                if (trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0)
                {
                    text = "'" + text;
                }
            }

            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static string Num(double value)
        {
            return value.ToString("F4", CultureInfo.InvariantCulture);
        }

        private static string DefectLabel(string code)
        {
            switch (code)
            {
                case "OFFSET":
                    return "偏心";
                case "MISSING":
                    return "漏锁";
                case "WRONG":
                    return "异色";
                case "INVALID":
                    return "不可判";
                case "NO_HOLE":
                    return "无孔";
                case "NO_DATUM":
                    return "无基准";
                case "SKIP":
                    return "跳过";
                case "缺项":
                    return "缺项";
                default:
                    return code ?? "未知";
            }
        }

        private static string TryDeleteTempFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return null;
            }
            catch (IOException ex)
            {
                return ex.Message;
            }
            catch (UnauthorizedAccessException ex)
            {
                return ex.Message;
            }
        }

        private static OperationResult MapFailure(Exception ex, string context)
        {
            if (ex is ArgumentException || ex is InvalidDataException)
            {
                return OperationResult.FromException(ex, context, OperationFailureKind.ValidationError);
            }

            return OperationResult.FromException(ex, context, OperationFailureKind.DeviceFault);
        }

        private static OperationResult<T> MapFailure<T>(Exception ex, string context)
        {
            if (ex is ArgumentException || ex is InvalidDataException)
            {
                return OperationResult<T>.FromException(ex, context, OperationFailureKind.ValidationError);
            }

            return OperationResult<T>.FromException(ex, context, OperationFailureKind.DeviceFault);
        }

        private sealed class HoleAccumulator
        {
            internal int Total;
            internal int OK;
            internal readonly WelfordAccumulator Pre = new WelfordAccumulator();
            internal readonly WelfordAccumulator Post = new WelfordAccumulator();
        }

        private struct DefectKey : IEquatable<DefectKey>
        {
            internal DefectKey(string holeKey, string stage, string code)
            {
                HoleKey = holeKey ?? string.Empty;
                Stage = stage ?? string.Empty;
                Code = code ?? string.Empty;
            }

            internal string HoleKey { get; }

            internal string Stage { get; }

            internal string Code { get; }

            public bool Equals(DefectKey other)
            {
                return string.Equals(HoleKey, other.HoleKey, StringComparison.Ordinal)
                    && string.Equals(Stage, other.Stage, StringComparison.Ordinal)
                    && string.Equals(Code, other.Code, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is DefectKey && Equals((DefectKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = HoleKey.GetHashCode();
                    hash = (hash * 397) ^ Stage.GetHashCode();
                    hash = (hash * 397) ^ Code.GetHashCode();
                    return hash;
                }
            }
        }
    }
}
