using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using Newtonsoft.Json;

namespace Veyora.Station6418.Domain.Archive
{
    /// <summary>
    /// result.json 的读写与一致性校验；归档服务与统计服务共用同一口径，
    /// 保证索引摘要与磁盘明细不一致时显式失败而不是静默误统计。
    /// </summary>
    internal static class TraceRecordStore
    {
        private const string ResultFileName = "result.json";

        /// <summary>读取并序列化一轮明细（仅校验 Id 与 Folder 一致）。</summary>
        internal static TraceRunRecord Load(string traceRoot, TraceRunSummary summary)
        {
            if (summary == null)
            {
                throw new InvalidDataException("归档索引摘要为空");
            }

            string folder = TraceArchivePaths.ResolveUnderRoot(traceRoot, summary.Folder);
            string path = Path.Combine(folder, ResultFileName);
            string json;
            try
            {
                json = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (FileNotFoundException ex)
            {
                throw new InvalidDataException("归档明细缺失 " + summary.Id, ex);
            }
            catch (DirectoryNotFoundException ex)
            {
                throw new InvalidDataException("归档明细缺失 " + summary.Id, ex);
            }

            TraceRunRecord record = Deserialize(json);
            if (record == null
                || !string.Equals(record.Id, summary.Id, StringComparison.Ordinal)
                || !string.Equals(record.Folder, summary.Folder, StringComparison.Ordinal))
            {
                throw new InvalidDataException("索引与明细不符");
            }

            return record;
        }

        /// <summary>
        /// 读取并执行统计前的一致性校验：摘要字段一致、判定仅 OK/NG、孔明细非空且键唯一、
        /// 每孔 Pass 与锁前/锁后状态一致、整件判定与全部孔通过性一致。
        /// </summary>
        internal static TraceRunRecord ReadValidated(string traceRoot, TraceRunSummary summary)
        {
            TraceRunRecord record = Load(traceRoot, summary);
            bool verdictValid = string.Equals(record.Verdict, "OK", StringComparison.Ordinal)
                || string.Equals(record.Verdict, "NG", StringComparison.Ordinal);
            bool consistent = string.Equals(record.Product, summary.Product, StringComparison.Ordinal)
                && string.Equals(record.Serial, summary.Serial, StringComparison.Ordinal)
                && string.Equals(record.Started, summary.Started, StringComparison.Ordinal)
                && string.Equals(record.Verdict, summary.Verdict, StringComparison.Ordinal)
                && verdictValid
                && record.Rows != null
                && record.Rows.Count > 0
                && record.Rows.All(RowIsValid)
                && record.Rows.Select(row => row.Key).Distinct().Count() == record.Rows.Count
                && record.Rows.All(row => row.Pass) == string.Equals(record.Verdict, "OK", StringComparison.Ordinal);
            if (!consistent)
            {
                throw new InvalidDataException("归档不一致 " + summary.Id);
            }

            return record;
        }

        /// <summary>序列化为紧凑 JSON 并以 UTF-8 无 BOM、CreateNew 写入 result.json。</summary>
        internal static void WriteResultJson(string runFolderPath, TraceRunRecord record)
        {
            string path = Path.Combine(runFolderPath, ResultFileName);
            string json = JsonConvert.SerializeObject(record);
            using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(json);
            }
        }

        private static TraceRunRecord Deserialize(string json)
        {
            return JsonConvert.DeserializeObject<TraceRunRecord>(json);
        }

        private static bool RowIsValid(TraceHoleRecord row)
        {
            if (row == null || string.IsNullOrWhiteSpace(row.Key))
            {
                return false;
            }

            bool expectedPass = string.Equals(row.Before, "OK", StringComparison.Ordinal)
                && string.Equals(row.After, "OK", StringComparison.Ordinal);
            return row.Pass == expectedPass;
        }
    }
}
