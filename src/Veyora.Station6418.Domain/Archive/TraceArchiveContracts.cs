using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Station6418.Domain.Archive
{
    /// <summary>
    /// 归档盘容量快照；85% 起告警，可用空间归零时判定为满并拒绝新归档。
    /// </summary>
    public sealed class DiskCapacityInfo
    {
        /// <summary>
        /// 初始化磁盘容量快照。
        /// </summary>
        public DiskCapacityInfo(string driveRoot, double usedPercent, long freeBytes)
        {
            DriveRoot = driveRoot ?? string.Empty;
            UsedPercent = usedPercent;
            FreeBytes = freeBytes;
        }

        /// <summary>
        /// 归档根目录所在盘符根路径（如 <c>E:\</c>）。
        /// </summary>
        public string DriveRoot { get; }

        /// <summary>
        /// 已用百分比（0~100）。
        /// </summary>
        public double UsedPercent { get; }

        /// <summary>
        /// 可用字节数。
        /// </summary>
        public long FreeBytes { get; }

        /// <summary>
        /// 是否达到 85% 告警阈值（含边界）。
        /// </summary>
        public bool IsWarning => UsedPercent >= 85.0;

        /// <summary>
        /// 是否已满（可用空间小于等于 0 时拒绝新归档）。
        /// </summary>
        public bool IsFull => FreeBytes <= 0;
    }

    /// <summary>
    /// 追溯归档查询条件。关键字匹配序列号 / 产品 / 载具（大小写不敏感）；分页按时间倒序。
    /// </summary>
    public sealed class TraceQueryFilter
    {
        /// <summary>
        /// 初始化查询条件。
        /// </summary>
        /// <param name="fromLocal">起始本地时间（含）。</param>
        /// <param name="untilLocalExclusive">结束本地时间（不含）。</param>
        /// <param name="keyword">关键字（序列号 / 产品 / 载具，大小写不敏感）。</param>
        /// <param name="verdictFilter">判定筛选：空串 / OK / NG。</param>
        /// <param name="pageIndex">页码，从 0 开始。</param>
        /// <param name="pageSize">每页条数，默认 50；-1 表示统计快照模式（返回全部匹配行）。</param>
        public TraceQueryFilter(
            DateTime fromLocal,
            DateTime untilLocalExclusive,
            string keyword = "",
            string verdictFilter = "",
            int pageIndex = 0,
            int pageSize = 50)
        {
            FromLocal = fromLocal;
            UntilLocalExclusive = untilLocalExclusive;
            Keyword = keyword ?? string.Empty;
            VerdictFilter = verdictFilter ?? string.Empty;
            PageIndex = pageIndex;
            PageSize = pageSize;
        }

        /// <summary>
        /// 起始本地时间（含）。
        /// </summary>
        public DateTime FromLocal { get; }

        /// <summary>
        /// 结束本地时间（不含）。
        /// </summary>
        public DateTime UntilLocalExclusive { get; }

        /// <summary>
        /// 关键字：匹配序列号 / 产品 / 载具（大小写不敏感）。
        /// </summary>
        public string Keyword { get; }

        /// <summary>
        /// 判定筛选：空串 / OK / NG。
        /// </summary>
        public string VerdictFilter { get; }

        /// <summary>
        /// 页码（从 0 开始）。
        /// </summary>
        public int PageIndex { get; }

        /// <summary>
        /// 每页条数；默认 50，统计快照模式为 -1。
        /// </summary>
        public int PageSize { get; }
    }

    /// <summary>
    /// 一轮检测归档的不可变头部信息；由调用方在开始一轮检测前提供。
    /// </summary>
    public sealed class TraceRunHeader
    {
        /// <summary>
        /// 初始化归档头部。
        /// </summary>
        public TraceRunHeader(
            string serial,
            string product = null,
            string carrier = null,
            string project = null,
            string manifest = null,
            string runId = null,
            DateTime? startedLocal = null)
        {
            Serial = serial;
            Product = product;
            Carrier = carrier;
            Project = project;
            Manifest = manifest;
            RunId = runId;
            StartedLocal = startedLocal;
        }

        /// <summary>产品序列号（必填，用于目录分段并截断/替换非法字符）。</summary>
        public string Serial { get; set; }

        /// <summary>产品版本标签（如 <c>SIM-A · V1</c>）。</summary>
        public string Product { get; set; }

        /// <summary>载具标识。</summary>
        public string Carrier { get; set; }

        /// <summary>来源工程名。</summary>
        public string Project { get; set; }

        /// <summary>清单文件名。</summary>
        public string Manifest { get; set; }

        /// <summary>可选轮次标识；为空时自动生成 32 位十六进制 GUID。</summary>
        public string RunId { get; set; }

        /// <summary>可选开始本地时间；为空时使用注入时钟的当前时间。</summary>
        public DateTime? StartedLocal { get; set; }
    }

    /// <summary>
    /// 单孔生效阈值快照；随每孔明细写入 result.json 以便追溯判定依据。
    /// </summary>
    public sealed class TraceAppliedLimits
    {
        /// <summary>锁前孔偏移上限（px，&lt;= 通过）。</summary>
        public double PreOffsetLimitPx { get; set; }

        /// <summary>锁后钉偏移上限（px，&lt;= 通过）。</summary>
        public double PostOffsetLimitPx { get; set; }

        /// <summary>黑色亮度上限（px 灰度，严格小于通过）。</summary>
        public double BlackMeanUpperLimit { get; set; }

        /// <summary>银色亮度下限（px 灰度，严格大于通过）。</summary>
        public double SilverMeanLowerLimit { get; set; }

        /// <summary>过曝判定下限（&gt;= 即过曝）。</summary>
        public double GlareMaxLowerLimit { get; set; }

        /// <summary>空孔半径容差（px，严格小于判定漏锁）。</summary>
        public double EmptyHoleRadiusTolerancePx { get; set; }

        /// <summary>目标钉色。</summary>
        public ScrewColor TargetColor { get; set; }
    }

    /// <summary>
    /// 单孔归档明细；JSON 属性名与旧版 result.json 保持兼容，并增量携带 AppliedLimits 阈值快照。
    /// </summary>
    public sealed class TraceHoleRecord
    {
        /// <summary>请求标识。</summary>
        public string Request { get; set; }

        /// <summary>测量时间（本地时间，yyyy-MM-dd HH:mm:ss.fff）。</summary>
        public string Inspected { get; set; }

        /// <summary>孔位联合键（如 <c>A/01</c>，保留前导零）。</summary>
        public string Key { get; set; }

        /// <summary>目标钉色文本（如 银色 / 黑色）。</summary>
        public string Target { get; set; }

        /// <summary>序列号（由写入器按轮次填充）。</summary>
        public string Serial { get; set; }

        /// <summary>载具（由写入器按轮次填充）。</summary>
        public string Carrier { get; set; }

        /// <summary>锁前状态码（OK/OFFSET/.../SKIP）。</summary>
        public string Before { get; set; }

        /// <summary>锁后状态码（OK/OFFSET/.../SKIP）。</summary>
        public string After { get; set; }

        /// <summary>判定说明。</summary>
        public string Detail { get; set; }

        /// <summary>锁前原图文件名主干（不含扩展名）；跳过采集时为 null。</summary>
        public string Left { get; set; }

        /// <summary>锁后原图文件名主干（不含扩展名）；跳过采集时为 null。</summary>
        public string Right { get; set; }

        /// <summary>本孔是否通过（必须与 Before=="OK" &amp;&amp; After=="OK" 一致）。</summary>
        public bool Pass { get; set; }

        /// <summary>锁前孔偏移（px）。</summary>
        public double? Pre { get; set; }

        /// <summary>锁后钉偏移（px）。</summary>
        public double? Post { get; set; }

        /// <summary>亮度均值。</summary>
        public double? Mean { get; set; }

        /// <summary>亮度峰值。</summary>
        public double? Max { get; set; }

        /// <summary>锁前孔偏移 X 分量（px）。</summary>
        public double? HoleDeltaXPx { get; set; }

        /// <summary>锁前孔偏移 Y 分量（px）。</summary>
        public double? HoleDeltaYPx { get; set; }

        /// <summary>锁后钉偏移 X 分量（px）。</summary>
        public double? HeadDeltaXPx { get; set; }

        /// <summary>锁后钉偏移 Y 分量（px）。</summary>
        public double? HeadDeltaYPx { get; set; }

        /// <summary>亮度有效面积（px²）。</summary>
        public double? LumaValidAreaPx { get; set; }

        /// <summary>本孔生效阈值快照。</summary>
        public TraceAppliedLimits AppliedLimits { get; set; }
    }

    /// <summary>
    /// 一轮检测归档索引摘要（对应 SQLite runs 表一行）。
    /// </summary>
    public class TraceRunSummary
    {
        /// <summary>轮次唯一标识。</summary>
        public string Id { get; set; }

        /// <summary>开始本地时间（yyyy-MM-dd HH:mm:ss.fff）。</summary>
        public string Started { get; set; }

        /// <summary>结束本地时间；列表查询时为空，读取 result.json 后填充。</summary>
        public string Finished { get; set; }

        /// <summary>产品版本标签。</summary>
        public string Product { get; set; }

        /// <summary>产品序列号。</summary>
        public string Serial { get; set; }

        /// <summary>载具标识。</summary>
        public string Carrier { get; set; }

        /// <summary>判定结果（OK / NG）。</summary>
        public string Verdict { get; set; }

        /// <summary>异常孔位摘要。</summary>
        public string Failed { get; set; }

        /// <summary>相对归档根目录的轮次目录路径。</summary>
        public string Folder { get; set; }
    }

    /// <summary>
    /// 一轮检测归档明细（读取 result.json 得到）。
    /// </summary>
    public sealed class TraceRunRecord : TraceRunSummary
    {
        /// <summary>来源工程名。</summary>
        public string Project { get; set; }

        /// <summary>清单文件名。</summary>
        public string Manifest { get; set; }

        /// <summary>逐孔明细。</summary>
        public List<TraceHoleRecord> Rows { get; set; } = new List<TraceHoleRecord>();
    }

    /// <summary>
    /// 单孔写入请求：元数据与原始 PNG / 标注 JPG 字节成对提供。
    /// </summary>
    public sealed class TraceHoleWriteRequest
    {
        /// <summary>可选期望轮次标识；提供时必须与写入器 RunId 一致，防止跨件错绑。</summary>
        public string ExpectedRunId { get; set; }

        /// <summary>孔位明细元数据。</summary>
        public TraceHoleRecord Hole { get; set; }

        /// <summary>锁前无损原图 PNG 字节；与 BeforeAnnotatedJpg 必须同时提供或同时为空。</summary>
        public byte[] BeforeRawPng { get; set; }

        /// <summary>锁前标注预览 JPG 字节。</summary>
        public byte[] BeforeAnnotatedJpg { get; set; }

        /// <summary>锁后无损原图 PNG 字节；与 AfterAnnotatedJpg 必须同时提供或同时为空。</summary>
        public byte[] AfterRawPng { get; set; }

        /// <summary>锁后标注预览 JPG 字节。</summary>
        public byte[] AfterAnnotatedJpg { get; set; }
    }

    /// <summary>
    /// 整件完成提交参数。
    /// </summary>
    public sealed class TraceRunCommit
    {
        /// <summary>整件是否通过；必须与所有孔 Pass 的合取一致。</summary>
        public bool IsPass { get; set; }

        /// <summary>异常孔位摘要（写入 result.json 与索引表 Failed 列）。</summary>
        public string FailedHoleKeys { get; set; }
    }

    /// <summary>
    /// 单轮追溯归档写入器；写入列出的每孔图像，提交时才写 result.json 并最后插入 SQLite 索引。
    /// </summary>
    public interface ITraceRunWriter : IDisposable
    {
        /// <summary>本轮唯一标识。</summary>
        string RunId { get; }

        /// <summary>本轮绑定的载具标识。</summary>
        string CarrierId { get; }

        /// <summary>本轮绑定的工件序列号。</summary>
        string PartSerial { get; }

        /// <summary>相对归档根目录的轮次目录。</summary>
        string Folder { get; }

        /// <summary>已写入的孔数。</summary>
        int HoleCount { get; }

        /// <summary>
        /// 写入一孔：先以 FileMode.CreateNew 落盘 PNG/JPG，成功后才记入待提交明细。
        /// </summary>
        Task<OperationResult> AppendHoleAsync(TraceHoleWriteRequest request, CancellationToken ct);

        /// <summary>
        /// 提交整轮：写 result.json（UTF-8 无 BOM，含每孔阈值快照），最后插入 history.db 索引。
        /// </summary>
        Task<OperationResult<TraceRunSummary>> CommitAsync(TraceRunCommit commit, CancellationToken ct);
    }

    /// <summary>
    /// 追溯归档服务契约：磁盘检查、开始一轮、分页查询与读取明细。
    /// </summary>
    public interface ITraceArchiveService
    {
        /// <summary>检查归档盘容量。</summary>
        OperationResult<DiskCapacityInfo> CheckDiskCapacity();

        /// <summary>开始一轮检测归档；磁盘已满或头部非法时拒绝。</summary>
        Task<OperationResult<ITraceRunWriter>> BeginRunAsync(TraceRunHeader header, CancellationToken ct);

        /// <summary>按时间 / 关键字 / 判定分页查询归档摘要（时间倒序）。</summary>
        Task<OperationResult<IReadOnlyList<TraceRunSummary>>> QueryRunsAsync(TraceQueryFilter filter, CancellationToken ct);

        /// <summary>按索引摘要读取并校验轮次明细 result.json。</summary>
        Task<OperationResult<TraceRunRecord>> LoadRunDetailAsync(TraceRunSummary summary, CancellationToken ct);
    }
}
