using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Veyora.Station6418.Domain.Archive
{
    /// <summary>
    /// SQLite 追溯索引存取：每次操作独立短连接，表结构与查询口径与旧版 history.db 完全兼容。
    /// 多实例并发写同一归档根时对 SQLITE_BUSY/SQLITE_LOCKED 执行有界退避重试，失败时给出明确可恢复错误。
    /// </summary>
    internal static class TraceSqliteIndex
    {
        private const string DatabaseFileName = "history.db";
        private const int InsertAttempts = 3;
        private const int QueryAttempts = 2;
        private const int BaseBackoffMs = 120;
        private const int MaxBackoffMs = 500;
        private const int MaxJitterMs = 60;

        private const string CreateRunsSql =
            "CREATE TABLE IF NOT EXISTS runs(id TEXT PRIMARY KEY,stamp TEXT,product TEXT,serial TEXT,carrier TEXT,verdict TEXT,failed TEXT,folder TEXT)";

        private const string CreateIndexSql =
            "CREATE INDEX IF NOT EXISTS bytime ON runs(stamp DESC,id DESC)";

        private const string InsertSql =
            "INSERT INTO runs(id,stamp,product,serial,carrier,verdict,failed,folder) VALUES(?1,?2,?3,?4,?5,?6,?7,?8)";

        private const string QuerySql =
            @"SELECT id,stamp,product,serial,carrier,verdict,failed,folder FROM runs WHERE stamp>=?1 AND stamp<?2
              AND (instr(lower(serial),lower(?3)) OR instr(lower(product),lower(?3)) OR instr(lower(carrier),lower(?3)))
              AND (?4='' OR verdict=?4) ORDER BY stamp DESC,id DESC LIMIT ?6 OFFSET ?5";

        /// <summary>返回 history.db 的完整路径。</summary>
        internal static string DatabasePath(string traceRoot)
        {
            return Path.Combine(Path.GetFullPath(traceRoot), DatabaseFileName);
        }

        /// <summary>插入一轮索引（调用方须保证 result.json 已先成功落盘）。</summary>
        internal static void Insert(string traceRoot, TraceRunSummary summary, CancellationToken ct)
        {
            ExecuteWithBusyRetry(
                "写入归档索引",
                InsertAttempts,
                summary != null ? summary.Id : null,
                ct,
                () => InsertOnce(traceRoot, summary, ct));
        }

        private static void InsertOnce(string traceRoot, TraceRunSummary summary, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(traceRoot);
            using (SafeSqliteHandle db = SafeSqliteHandle.Open(DatabasePath(traceRoot)))
            using (db.RegisterInterrupt(ct))
            {
                db.ExecuteNonQuery(CreateRunsSql, ct);
                db.ExecuteNonQuery(CreateIndexSql, ct);
                db.ExecuteNonQuery(
                    InsertSql,
                    ct,
                    summary.Id ?? string.Empty,
                    summary.Started ?? string.Empty,
                    summary.Product ?? string.Empty,
                    summary.Serial ?? string.Empty,
                    summary.Carrier ?? string.Empty,
                    summary.Verdict ?? string.Empty,
                    summary.Failed ?? string.Empty,
                    summary.Folder ?? string.Empty);
            }
        }

        /// <summary>
        /// 查询归档摘要（时间倒序）。<paramref name="limit"/> 为 -1 时返回全部匹配行；
        /// 数据库文件尚未创建时返回空列表。
        /// </summary>
        internal static List<TraceRunSummary> Query(
            string traceRoot,
            DateTime fromLocal,
            DateTime untilLocalExclusive,
            string keyword,
            string verdictFilter,
            int offset,
            int limit,
            CancellationToken ct)
        {
            string dbPath = DatabasePath(traceRoot);
            if (!File.Exists(dbPath))
            {
                return new List<TraceRunSummary>();
            }

            return ExecuteWithBusyRetry(
                "查询归档索引",
                QueryAttempts,
                keyword,
                ct,
                () => QueryOnce(
                    traceRoot,
                    fromLocal,
                    untilLocalExclusive,
                    keyword,
                    verdictFilter,
                    offset,
                    limit,
                    ct));
        }

        private static List<TraceRunSummary> QueryOnce(
            string traceRoot,
            DateTime fromLocal,
            DateTime untilLocalExclusive,
            string keyword,
            string verdictFilter,
            int offset,
            int limit,
            CancellationToken ct)
        {
            var rows = new List<TraceRunSummary>();
            string dbPath = DatabasePath(traceRoot);
            ct.ThrowIfCancellationRequested();
            using (SafeSqliteHandle db = SafeSqliteHandle.Open(dbPath))
            using (db.RegisterInterrupt(ct))
            {
                // 首个写连接打开文件后、建表提交前，其他进程也能看到该文件。
                // 只接受 SQLite 读到的零页初态，已有页的库缺表或损坏仍须报错。
                bool isNewDatabase = false;
                db.ExecuteQuery("PRAGMA page_count", ct, row => isNewDatabase = row.GetText(0) == "0");
                if (isNewDatabase)
                {
                    ct.ThrowIfCancellationRequested();
                    return rows;
                }

                db.ExecuteQuery(
                    QuerySql,
                    ct,
                    statement =>
                    {
                        rows.Add(new TraceRunSummary
                        {
                            Id = statement.GetText(0),
                            Started = statement.GetText(1),
                            Product = statement.GetText(2),
                            Serial = statement.GetText(3),
                            Carrier = statement.GetText(4),
                            Verdict = statement.GetText(5),
                            Failed = statement.GetText(6),
                            Folder = statement.GetText(7),
                            Finished = string.Empty
                        });
                    },
                    TraceArchivePaths.FormatTime(fromLocal),
                    TraceArchivePaths.FormatTime(untilLocalExclusive),
                    (keyword ?? string.Empty).Trim(),
                    verdictFilter ?? string.Empty,
                    offset,
                    limit);
            }

            return rows;
        }

        private static void ExecuteWithBusyRetry(string context, int maxAttempts, string key, CancellationToken ct, Action action)
        {
            ExecuteWithBusyRetry<object>(
                context,
                maxAttempts,
                key,
                ct,
                () =>
                {
                    action();
                    return null;
                });
        }

        private static T ExecuteWithBusyRetry<T>(string context, int maxAttempts, string key, CancellationToken ct, Func<T> action)
        {
            for (int attempt = 1; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return action();
                }
                catch (SqliteBusyException ex)
                {
                    if (ct.IsCancellationRequested)
                    {
                        throw new OperationCanceledException("SQLite 操作已取消。", ct);
                    }

                    if (attempt >= maxAttempts)
                    {
                        // 重试预算耗尽后按既有契约抛出 IOException，保持 "写入归档索引: IOException: 历史索引忙等待超时 …" 口径。
                        throw new IOException(ex.Message);
                    }

                    int delayMs = ComputeBackoffMs(attempt, key);
                    Trace.TraceWarning(context + " 遇到 SQLite 忙锁，第 " + attempt + " 次重试前退避 " + delayMs + " ms：" + ex.Message);
                    if (ct.WaitHandle.WaitOne(delayMs))
                    {
                        throw new OperationCanceledException("SQLite 操作已取消。", ct);
                    }
                }
            }
        }

        private static int ComputeBackoffMs(int attempt, string key)
        {
            int baseDelay = Math.Min(MaxBackoffMs, BaseBackoffMs << Math.Min(attempt - 1, 4));
            int jitter = ((key ?? string.Empty).GetHashCode() & 0x7fffffff) % (MaxJitterMs + 1);
            return baseDelay + jitter;
        }
    }
}
