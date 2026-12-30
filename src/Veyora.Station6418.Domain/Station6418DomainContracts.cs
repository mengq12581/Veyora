using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Station6418.Domain
{
    /// <summary>
    /// 6418 工站产品检测结论。
    /// </summary>
    public enum InspectionVerdict
    {
        Unknown = 0,
        Ok = 1,
        Ng = 2
    }

    /// <summary>
    /// 6418 单次检测判定结果，严格区分流程总耗时与产品 OK/NG 结论。
    /// </summary>
    public sealed class InspectionDecision
    {
        /// <summary>
        /// 初始化检测判定结果。
        /// </summary>
        public InspectionDecision(
            string recipeId,
            InspectionVerdict verdict,
            double totalElapsedMs,
            string summary)
        {
            RecipeId = recipeId ?? string.Empty;
            Verdict = verdict;
            TotalElapsedMs = totalElapsedMs;
            Summary = summary ?? string.Empty;
            DecidedAtUtc = DateTimeOffset.UtcNow;
        }

        /// <summary>
        /// 关联的配方标识。
        /// </summary>
        public string RecipeId { get; }

        /// <summary>
        /// 产品判定结论（OK / NG）。
        /// </summary>
        public InspectionVerdict Verdict { get; }

        /// <summary>
        /// 本次流程总耗时（单位：ms）。
        /// </summary>
        public double TotalElapsedMs { get; }

        /// <summary>
        /// 判定摘要说明。
        /// </summary>
        public string Summary { get; }

        /// <summary>
        /// 判定完成时间（UTC）。
        /// </summary>
        public DateTimeOffset DecidedAtUtc { get; }
    }

    /// <summary>
    /// 6418 检测归档记录骨架。
    /// </summary>
    public sealed class InspectionArchiveRecord
    {
        /// <summary>
        /// 初始化归档记录。
        /// </summary>
        public InspectionArchiveRecord(string recordId, InspectionDecision decision, string imageRelativePath)
        {
            RecordId = string.IsNullOrWhiteSpace(recordId) ? Guid.NewGuid().ToString("N") : recordId;
            Decision = decision ?? throw new ArgumentNullException(nameof(decision));
            ImageRelativePath = imageRelativePath ?? string.Empty;
        }

        /// <summary>
        /// 归档记录唯一标识。
        /// </summary>
        public string RecordId { get; }

        /// <summary>
        /// 关联的检测判定结果。
        /// </summary>
        public InspectionDecision Decision { get; }

        /// <summary>
        /// 关联图像文件的相对路径（无图像时为空字符串）。
        /// </summary>
        public string ImageRelativePath { get; }
    }

    /// <summary>
    /// 6418 配方仓储契约。
    /// </summary>
    public interface IRecipeRepository
    {
        /// <summary>
        /// 列出当前可用配方列表。
        /// </summary>
        Task<OperationResult<IReadOnlyList<PartRecipe>>> ListAsync(CancellationToken ct);

        /// <summary>
        /// 按标识加载单个配方。
        /// </summary>
        Task<OperationResult<PartRecipe>> LoadAsync(string recipeId, CancellationToken ct);
    }

    /// <summary>
    /// 6418 判定规则引擎契约。
    /// </summary>
    public interface IInspectionJudge
    {
        /// <summary>
        /// 根据配方与实测指标输出 OK/NG 判定结果。
        /// </summary>
        OperationResult<InspectionDecision> Evaluate(
            PartRecipe recipe,
            IReadOnlyDictionary<string, double> metrics,
            double totalElapsedMs);
    }

    /// <summary>
    /// 6418 检测结果归档存储契约。
    /// </summary>
    public interface IInspectionArchiveStore
    {
        /// <summary>
        /// 异步持久化一条检测归档记录。
        /// </summary>
        Task<OperationResult> AppendAsync(InspectionArchiveRecord record, CancellationToken ct);
    }
}
