using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Veyora.Station6418.Domain.Archive
{
    /// <summary>
    /// SQLite 追溯索引存取：每次操作独立短连接，表结构与查询口径与旧版 history.db 完全兼容。
    /// </summary>
    internal static class TraceSqliteIndex
    {
        private const string DatabaseFileName = "history.db";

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
            var rows = new List<TraceRunSummary>();
            string dbPath = DatabasePath(traceRoot);
            if (!File.Exists(dbPath))
            {
                return rows;
            }

            ct.ThrowIfCancellationRequested();
            using (SafeSqliteHandle db = SafeSqliteHandle.Open(dbPath))
            using (db.RegisterInterrupt(ct))
            {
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
    }
}
