using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;
using Veyora.Core.Contracts;

namespace Veyora.Station6418.Domain.Archive
{
    /// <summary>
    /// 追溯归档服务：只增不覆落盘（PNG/JPG 与含阈值快照的 result.json 先写完，最后才插入 SQLite 索引），
    /// 目录分段统一加下划线前缀并严格防路径穿越。
    /// </summary>
    public sealed class TraceArchiveService : ITraceArchiveService
    {
        private readonly string _traceRoot;
        private readonly IClock _clock;
        private readonly Func<string, DiskCapacityInfo> _capacityProbe;

        /// <summary>
        /// 初始化追溯归档服务。
        /// </summary>
        /// <param name="traceRoot">归档根目录（所有轮次与 history.db 均位于其下）。</param>
        /// <param name="clock">可注入时钟；为空时使用系统时钟。</param>
        /// <param name="capacityProbe">可注入容量探针（测试磁盘告警 / 满拒止）；为空时读取真实磁盘。</param>
        public TraceArchiveService(
            string traceRoot,
            IClock clock = null,
            Func<string, DiskCapacityInfo> capacityProbe = null)
        {
            if (string.IsNullOrWhiteSpace(traceRoot))
            {
                throw new ArgumentException("归档根目录不能为空。", nameof(traceRoot));
            }

            _traceRoot = Path.GetFullPath(traceRoot);
            _clock = clock ?? SystemClock.Instance;
            _capacityProbe = capacityProbe ?? ReadDriveCapacity;
        }

        /// <summary>归档根目录的完整路径。</summary>
        public string TraceRoot => _traceRoot;

        /// <inheritdoc />
        public OperationResult<DiskCapacityInfo> CheckDiskCapacity()
        {
            try
            {
                return OperationResult<DiskCapacityInfo>.Ok(_capacityProbe(_traceRoot));
            }
            catch (Exception ex)
            {
                return OperationResult<DiskCapacityInfo>.FromException(ex, "检查归档磁盘容量", OperationFailureKind.DeviceFault);
            }
        }

        /// <inheritdoc />
        public Task<OperationResult<ITraceRunWriter>> BeginRunAsync(TraceRunHeader header, CancellationToken ct)
        {
            return Task.Run(() => BeginRun(header, ct));
        }

        /// <inheritdoc />
        public Task<OperationResult<IReadOnlyList<TraceRunSummary>>> QueryRunsAsync(TraceQueryFilter filter, CancellationToken ct)
        {
            return Task.Run(() => QueryRuns(filter, ct));
        }

        /// <inheritdoc />
        public Task<OperationResult<TraceRunRecord>> LoadRunDetailAsync(TraceRunSummary summary, CancellationToken ct)
        {
            return Task.Run(() => LoadRunDetail(summary, ct));
        }

        private OperationResult<ITraceRunWriter> BeginRun(TraceRunHeader header, CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return OperationResult<ITraceRunWriter>.Canceled();
            }

            if (header == null)
            {
                return OperationResult<ITraceRunWriter>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_INVALID_HEADER", "归档头部为空");
            }

            if (string.IsNullOrWhiteSpace(header.Serial))
            {
                return OperationResult<ITraceRunWriter>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_SERIAL_REQUIRED", "缺少产品序列号，无法归档");
            }

            DiskCapacityInfo capacity;
            try
            {
                capacity = _capacityProbe(_traceRoot);
            }
            catch (Exception ex)
            {
                return OperationResult<ITraceRunWriter>.FromException(ex, "检查归档磁盘容量", OperationFailureKind.DeviceFault);
            }

            if (capacity.IsFull)
            {
                return OperationResult<ITraceRunWriter>.Fail(
                    OperationFailureKind.DeviceFault, "ARCHIVE_DISK_FULL", "归档盘已满，已停止归档");
            }

            string runId = string.IsNullOrWhiteSpace(header.RunId)
                ? Guid.NewGuid().ToString("N")
                : header.RunId.Trim();
            if (!TraceArchivePaths.IsSafeRunId(runId))
            {
                return OperationResult<ITraceRunWriter>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_INVALID_RUN_ID", "轮次标识包含非法字符");
            }

            DateTime startedLocal = header.StartedLocal ?? _clock.LocalNow;
            string product = header.Product ?? string.Empty;
            string serial = header.Serial;
            string carrier = header.Carrier ?? string.Empty;
            string project = header.Project ?? string.Empty;
            string manifest = header.Manifest ?? string.Empty;
            string relativeFolder = TraceArchivePaths.BuildRunFolder(startedLocal, product, serial, runId);
            string runFolderPath;
            try
            {
                runFolderPath = TraceArchivePaths.ResolveUnderRoot(_traceRoot, relativeFolder);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                InvalidDataException pathError = ex as InvalidDataException ?? new InvalidDataException("归档路径异常", ex);
                return OperationResult<ITraceRunWriter>.Fail(OperationFailureKind.ValidationError, "ARCHIVE_PATH_UNSAFE", pathError.Message);
            }

            if (Directory.Exists(runFolderPath))
            {
                return OperationResult<ITraceRunWriter>.Fail(
                    OperationFailureKind.DeviceFault, "ARCHIVE_RUN_EXISTS", "归档轮次目录已存在：" + relativeFolder);
            }

            if (ct.IsCancellationRequested)
            {
                return OperationResult<ITraceRunWriter>.Canceled();
            }

            try
            {
                Directory.CreateDirectory(runFolderPath);
            }
            catch (Exception ex)
            {
                return OperationResult<ITraceRunWriter>.FromException(ex, "创建归档轮次目录", OperationFailureKind.DeviceFault);
            }

            // 快照头部字段，避免调用方在写入期间修改 TraceRunHeader 导致归档元数据漂移。
            TraceRunHeader headerSnapshot = new TraceRunHeader(serial, product, carrier, project, manifest, runId, startedLocal);
            var writer = new TraceRunWriter(_traceRoot, _clock, headerSnapshot, runId, relativeFolder, runFolderPath, startedLocal);
            return OperationResult<ITraceRunWriter>.Ok(writer);
        }

        private OperationResult<IReadOnlyList<TraceRunSummary>> QueryRuns(TraceQueryFilter filter, CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return OperationResult<IReadOnlyList<TraceRunSummary>>.Canceled();
            }

            if (filter == null)
            {
                return OperationResult<IReadOnlyList<TraceRunSummary>>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_INVALID_FILTER", "查询条件为空");
            }

            if (filter.UntilLocalExclusive <= filter.FromLocal)
            {
                return OperationResult<IReadOnlyList<TraceRunSummary>>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_INVALID_FILTER", "结束时间必须晚于开始时间");
            }

            if (filter.PageIndex < 0)
            {
                return OperationResult<IReadOnlyList<TraceRunSummary>>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_INVALID_FILTER", "页码不能为负数");
            }

            int pageSize = filter.PageSize;
            if (pageSize == 0)
            {
                pageSize = 50;
            }

            if (pageSize < -1)
            {
                return OperationResult<IReadOnlyList<TraceRunSummary>>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_INVALID_FILTER", "每页条数仅支持正整数或 -1（统计快照模式）");
            }

            string verdict = (filter.VerdictFilter ?? string.Empty).Trim().ToUpperInvariant();
            if (verdict.Length > 0 && verdict != "OK" && verdict != "NG")
            {
                return OperationResult<IReadOnlyList<TraceRunSummary>>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_INVALID_VERDICT", "判定筛选仅支持空值、OK 或 NG");
            }

            long offsetValue = pageSize == -1 ? 0L : (long)filter.PageIndex * pageSize;
            if (offsetValue > int.MaxValue)
            {
                return OperationResult<IReadOnlyList<TraceRunSummary>>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_INVALID_FILTER", "分页偏移超出范围");
            }

            try
            {
                List<TraceRunSummary> rows = TraceSqliteIndex.Query(
                    _traceRoot,
                    filter.FromLocal,
                    filter.UntilLocalExclusive,
                    filter.Keyword ?? string.Empty,
                    verdict,
                    (int)offsetValue,
                    pageSize,
                    ct);
                return OperationResult<IReadOnlyList<TraceRunSummary>>.Ok(rows);
            }
            catch (Exception ex)
            {
                return MapFailure<IReadOnlyList<TraceRunSummary>>(ex, "查询归档索引");
            }
        }

        private OperationResult<TraceRunRecord> LoadRunDetail(TraceRunSummary summary, CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return OperationResult<TraceRunRecord>.Canceled();
            }

            if (summary == null)
            {
                return OperationResult<TraceRunRecord>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_INVALID_SUMMARY", "归档摘要为空");
            }

            try
            {
                TraceArchivePaths.ResolveUnderRoot(_traceRoot, summary.Folder);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return OperationResult<TraceRunRecord>.Fail(
                    OperationFailureKind.ValidationError, "ARCHIVE_PATH_UNSAFE", "归档路径异常");
            }

            try
            {
                TraceRunRecord record = TraceRecordStore.Load(_traceRoot, summary);
                return OperationResult<TraceRunRecord>.Ok(record);
            }
            catch (Exception ex)
            {
                return MapFailure<TraceRunRecord>(ex, "读取归档明细");
            }
        }

        private static DiskCapacityInfo ReadDriveCapacity(string traceRoot)
        {
            string driveRoot = Path.GetPathRoot(traceRoot);
            var drive = new DriveInfo(driveRoot);
            long free = drive.AvailableFreeSpace;
            long total = drive.TotalSize;
            double usedPercent = total > 0 ? 100.0 * (total - free) / total : 0.0;
            return new DiskCapacityInfo(driveRoot, usedPercent, free);
        }

        internal static OperationResult MapFailure(Exception ex, string context)
        {
            if (ex is ArgumentException || ex is InvalidDataException)
            {
                return OperationResult.FromException(ex, context, OperationFailureKind.ValidationError);
            }

            return OperationResult.FromException(ex, context, OperationFailureKind.DeviceFault);
        }

        internal static OperationResult<T> MapFailure<T>(Exception ex, string context)
        {
            if (ex is ArgumentException || ex is InvalidDataException)
            {
                return OperationResult<T>.FromException(ex, context, OperationFailureKind.ValidationError);
            }

            return OperationResult<T>.FromException(ex, context, OperationFailureKind.DeviceFault);
        }

        /// <summary>
        /// 单轮写入器：所有文件 CreateNew；图像先于 result.json，result.json 先于 SQLite 索引。
        /// </summary>
        private sealed class TraceRunWriter : ITraceRunWriter
        {
            private readonly string _traceRoot;
            private readonly IClock _clock;
            private readonly TraceRunHeader _header;
            private readonly string _runId;
            private readonly string _relativeFolder;
            private readonly string _runFolderPath;
            private readonly DateTime _startedLocal;
            private readonly object _sync = new object();
            private readonly List<TraceHoleRecord> _rows = new List<TraceHoleRecord>();
            private readonly HashSet<string> _holeKeys = new HashSet<string>(StringComparer.Ordinal);
            private bool _disposed;
            private bool _committed;

            internal TraceRunWriter(
                string traceRoot,
                IClock clock,
                TraceRunHeader header,
                string runId,
                string relativeFolder,
                string runFolderPath,
                DateTime startedLocal)
            {
                _traceRoot = traceRoot;
                _clock = clock;
                _header = header;
                _runId = runId;
                _relativeFolder = relativeFolder;
                _runFolderPath = runFolderPath;
                _startedLocal = startedLocal;
            }

            public string RunId => _runId;

            public string CarrierId => _header.Carrier ?? string.Empty;

            public string PartSerial => _header.Serial;

            public string Folder => _relativeFolder;

            public int HoleCount
            {
                get
                {
                    lock (_sync)
                    {
                        return _rows.Count;
                    }
                }
            }

            public Task<OperationResult> AppendHoleAsync(TraceHoleWriteRequest request, CancellationToken ct)
            {
                return Task.Run(() => AppendHole(request, ct));
            }

            public Task<OperationResult<TraceRunSummary>> CommitAsync(TraceRunCommit commit, CancellationToken ct)
            {
                return Task.Run(() => Commit(commit, ct));
            }

            public void Dispose()
            {
                lock (_sync)
                {
                    _disposed = true;
                }
            }

            private OperationResult AppendHole(TraceHoleWriteRequest request, CancellationToken ct)
            {
                lock (_sync)
                {
                    return AppendHoleCore(request, ct);
                }
            }

            private OperationResult<TraceRunSummary> Commit(TraceRunCommit commit, CancellationToken ct)
            {
                lock (_sync)
                {
                    return CommitCore(commit, ct);
                }
            }

            private OperationResult AppendHoleCore(TraceHoleWriteRequest request, CancellationToken ct)
            {
                if (_disposed)
                {
                    return OperationResult.Fail(OperationFailureKind.DeviceFault, "ARCHIVE_WRITER_DISPOSED", "归档写入器已释放");
                }

                if (_committed)
                {
                    return OperationResult.Fail(OperationFailureKind.ValidationError, "ARCHIVE_ALREADY_COMMITTED", "归档轮次已提交，不能再追加孔位");
                }

                if (ct.IsCancellationRequested)
                {
                    return OperationResult.Canceled();
                }

                if (request == null || request.Hole == null)
                {
                    return OperationResult.Fail(OperationFailureKind.ValidationError, "ARCHIVE_INVALID_HOLE", "缺少孔位归档数据");
                }

                TraceHoleRecord hole = request.Hole;
                if (!string.IsNullOrWhiteSpace(request.ExpectedRunId)
                    && !string.Equals(request.ExpectedRunId.Trim(), _runId, StringComparison.Ordinal))
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError,
                        "ARCHIVE_IDENTITY_MISMATCH",
                        "归档轮次标识不匹配：期望 " + _runId + "，实际 " + request.ExpectedRunId);
                }

                if (!string.IsNullOrEmpty(hole.Serial)
                    && !string.Equals(hole.Serial, _header.Serial, StringComparison.Ordinal))
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError,
                        "ARCHIVE_IDENTITY_MISMATCH",
                        "归档序列号不匹配：期望 " + _header.Serial + "，实际 " + hole.Serial);
                }

                string expectedCarrier = _header.Carrier ?? string.Empty;
                if (hole.Carrier != null
                    && !string.Equals(hole.Carrier, expectedCarrier, StringComparison.Ordinal))
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError,
                        "ARCHIVE_IDENTITY_MISMATCH",
                        "归档载具标识不匹配：期望 " + expectedCarrier + "，实际 " + hole.Carrier);
                }

                if (string.IsNullOrWhiteSpace(hole.Key))
                {
                    return OperationResult.Fail(OperationFailureKind.ValidationError, "ARCHIVE_INVALID_HOLE", "缺少孔位标识，无法归档");
                }

                if (_holeKeys.Contains(hole.Key))
                {
                    return OperationResult.Fail(OperationFailureKind.ValidationError, "ARCHIVE_DUPLICATE_HOLE", "孔位重复：" + hole.Key);
                }

                bool expectedPass = string.Equals(hole.Before, "OK", StringComparison.Ordinal)
                    && string.Equals(hole.After, "OK", StringComparison.Ordinal);
                if (hole.Pass != expectedPass)
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError,
                        "ARCHIVE_INVALID_HOLE",
                        "孔位 " + hole.Key + " 判定与锁前/锁后状态不一致");
                }

                bool hasBeforeRaw = HasBytes(request.BeforeRawPng);
                bool hasBeforeJpg = HasBytes(request.BeforeAnnotatedJpg);
                bool hasAfterRaw = HasBytes(request.AfterRawPng);
                bool hasAfterJpg = HasBytes(request.AfterAnnotatedJpg);
                if (hasBeforeRaw != hasBeforeJpg)
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError, "ARCHIVE_INVALID_HOLE", "锁前图像不完整：PNG 与 JPG 必须成对提供");
                }

                if (hasAfterRaw != hasAfterJpg)
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError, "ARCHIVE_INVALID_HOLE", "锁后图像不完整：PNG 与 JPG 必须成对提供");
                }

                string stem = (_rows.Count + 1).ToString("D4", CultureInfo.InvariantCulture) + "_" + (hole.Pass ? "OK" : "NG");
                string left = null;
                string right = null;
                try
                {
                    if (hasBeforeRaw)
                    {
                        WriteCreateNew(stem + "_before.png", request.BeforeRawPng);
                        WriteCreateNew(stem + "_before.jpg", request.BeforeAnnotatedJpg);
                        left = stem + "_before";
                    }

                    if (hasAfterRaw)
                    {
                        WriteCreateNew(stem + "_after.png", request.AfterRawPng);
                        WriteCreateNew(stem + "_after.jpg", request.AfterAnnotatedJpg);
                        right = stem + "_after";
                    }

                    TraceHoleRecord persisted = CopyHole(hole);
                    persisted.Serial = _header.Serial;
                    persisted.Carrier = _header.Carrier ?? string.Empty;
                    persisted.Inspected = string.IsNullOrWhiteSpace(hole.Inspected)
                        ? TraceArchivePaths.FormatTime(_clock.LocalNow)
                        : hole.Inspected;
                    persisted.Left = left;
                    persisted.Right = right;
                    _rows.Add(persisted);
                    _holeKeys.Add(persisted.Key);
                    return OperationResult.Ok();
                }
                catch (Exception ex)
                {
                    return MapFailure(ex, "写入归档孔位");
                }
            }

            private OperationResult<TraceRunSummary> CommitCore(TraceRunCommit commit, CancellationToken ct)
            {
                if (_disposed)
                {
                    return OperationResult<TraceRunSummary>.Fail(
                        OperationFailureKind.DeviceFault, "ARCHIVE_WRITER_DISPOSED", "归档写入器已释放");
                }

                if (_committed)
                {
                    return OperationResult<TraceRunSummary>.Fail(
                        OperationFailureKind.ValidationError, "ARCHIVE_ALREADY_COMMITTED", "归档轮次已提交");
                }

                if (ct.IsCancellationRequested)
                {
                    return OperationResult<TraceRunSummary>.Canceled();
                }

                if (commit == null)
                {
                    return OperationResult<TraceRunSummary>.Fail(
                        OperationFailureKind.ValidationError, "ARCHIVE_INVALID_COMMIT", "缺少提交参数");
                }

                if (_rows.Count == 0)
                {
                    return OperationResult<TraceRunSummary>.Fail(
                        OperationFailureKind.ValidationError, "ARCHIVE_INCOMPLETE", "归档记录不完整");
                }

                bool allPass = _rows.All(row => row.Pass);
                if (commit.IsPass != allPass)
                {
                    return OperationResult<TraceRunSummary>.Fail(
                        OperationFailureKind.ValidationError, "ARCHIVE_INCOMPLETE", "整件判定与孔位明细不一致");
                }

                string started = TraceArchivePaths.FormatTime(_startedLocal);
                string finished = TraceArchivePaths.FormatTime(_clock.LocalNow);
                string verdict = commit.IsPass ? "OK" : "NG";
                var record = new TraceRunRecord
                {
                    Id = _runId,
                    Started = started,
                    Finished = finished,
                    Product = _header.Product ?? string.Empty,
                    Serial = _header.Serial,
                    Carrier = _header.Carrier ?? string.Empty,
                    Verdict = verdict,
                    Failed = commit.FailedHoleKeys ?? string.Empty,
                    Folder = _relativeFolder,
                    Project = _header.Project ?? string.Empty,
                    Manifest = _header.Manifest ?? string.Empty,
                    Rows = new List<TraceHoleRecord>(_rows)
                };

                try
                {
                    TraceRecordStore.WriteResultJson(_runFolderPath, record);
                }
                catch (Exception ex)
                {
                    return MapFailure<TraceRunSummary>(ex, "写入归档明细");
                }

                var summary = new TraceRunSummary
                {
                    Id = record.Id,
                    Started = record.Started,
                    Finished = record.Finished,
                    Product = record.Product,
                    Serial = record.Serial,
                    Carrier = record.Carrier,
                    Verdict = record.Verdict,
                    Failed = record.Failed,
                    Folder = record.Folder
                };

                try
                {
                    TraceSqliteIndex.Insert(_traceRoot, summary, ct);
                }
                catch (Exception ex)
                {
                    return MapFailure<TraceRunSummary>(ex, "写入归档索引");
                }

                _committed = true;
                return OperationResult<TraceRunSummary>.Ok(summary);
            }

            private void WriteCreateNew(string fileName, byte[] content)
            {
                string path = Path.Combine(_runFolderPath, fileName);
                using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(content, 0, content.Length);
                }
            }

            private static bool HasBytes(byte[] data)
            {
                return data != null && data.Length > 0;
            }

            private static TraceHoleRecord CopyHole(TraceHoleRecord source)
            {
                return new TraceHoleRecord
                {
                    Request = source.Request,
                    Inspected = source.Inspected,
                    Key = source.Key,
                    Target = source.Target,
                    Serial = source.Serial,
                    Carrier = source.Carrier,
                    Before = source.Before,
                    After = source.After,
                    Detail = source.Detail,
                    Left = source.Left,
                    Right = source.Right,
                    Pass = source.Pass,
                    Pre = source.Pre,
                    Post = source.Post,
                    Mean = source.Mean,
                    Max = source.Max,
                    HoleDeltaXPx = source.HoleDeltaXPx,
                    HoleDeltaYPx = source.HoleDeltaYPx,
                    HeadDeltaXPx = source.HeadDeltaXPx,
                    HeadDeltaYPx = source.HeadDeltaYPx,
                    LumaValidAreaPx = source.LumaValidAreaPx,
                    AppliedLimits = source.AppliedLimits == null
                        ? null
                        : new TraceAppliedLimits
                        {
                            PreOffsetLimitPx = source.AppliedLimits.PreOffsetLimitPx,
                            PostOffsetLimitPx = source.AppliedLimits.PostOffsetLimitPx,
                            BlackMeanUpperLimit = source.AppliedLimits.BlackMeanUpperLimit,
                            SilverMeanLowerLimit = source.AppliedLimits.SilverMeanLowerLimit,
                            GlareMaxLowerLimit = source.AppliedLimits.GlareMaxLowerLimit,
                            EmptyHoleRadiusTolerancePx = source.AppliedLimits.EmptyHoleRadiusTolerancePx,
                            TargetColor = source.AppliedLimits.TargetColor
                        }
                };
            }
        }
    }
}
