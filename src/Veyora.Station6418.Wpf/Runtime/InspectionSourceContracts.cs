using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Veyora.Core;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;

namespace Veyora.Station6418.Wpf.Runtime
{
    /// <summary>运行源类型。</summary>
    public enum StationRunSourceKind
    {
        OfflineManifest = 0,
        LiveHardware = 1
    }

    /// <summary>配方目录中单个孔位的不可变元信息。</summary>
    public sealed class StationHoleSpec
    {
        public string HoleKey { get; }          // 如 "A/01"（保留前导零）
        public string Face { get; }             // 如 "A" / "B"
        public string HoleLabel { get; }        // 如 "01"
        public ScrewColor TargetColor { get; }
        public double? PreLimitOverridePx { get; }
        public double? PostLimitOverridePx { get; }

        public StationHoleSpec(
            string holeKey,
            string face,
            string holeLabel,
            ScrewColor targetColor,
            double? preLimitOverridePx,
            double? postLimitOverridePx)
        {
            HoleKey = holeKey;
            Face = face;
            HoleLabel = holeLabel;
            TargetColor = targetColor;
            PreLimitOverridePx = preLimitOverridePx;
            PostLimitOverridePx = postLimitOverridePx;
        }
    }

    /// <summary>配方目录中单个启用产品的不可变元信息。</summary>
    public sealed class StationRecipeCatalogItem
    {
        public string ProductLabel { get; }     // "{ProductName} · {Version}"
        public string ProductName { get; }
        public string Version { get; }
        public string DefaultManifestPath { get; }
        public IReadOnlyList<StationHoleSpec> Holes { get; }

        public StationRecipeCatalogItem(
            string productLabel,
            string productName,
            string version,
            string defaultManifestPath,
            IReadOnlyList<StationHoleSpec> holes)
        {
            ProductLabel = productLabel;
            ProductName = productName;
            Version = version;
            DefaultManifestPath = defaultManifestPath;
            Holes = new List<StationHoleSpec>(holes).AsReadOnly();
        }
    }

    /// <summary>工程目录加载结果快照。</summary>
    public sealed class StationCatalogSnapshot
    {
        public string ProjectPath { get; }
        public long ProjectStampTicks { get; }  // File.GetLastWriteTimeUtc(projectPath).Ticks
        public IReadOnlyList<StationRecipeCatalogItem> Recipes { get; }

        public StationCatalogSnapshot(
            string projectPath,
            long projectStampTicks,
            IReadOnlyList<StationRecipeCatalogItem> recipes)
        {
            ProjectPath = projectPath;
            ProjectStampTicks = projectStampTicks;
            Recipes = new List<StationRecipeCatalogItem>(recipes).AsReadOnly();
        }
    }

    /// <summary>单件（或双件载具的左/右单侧）检测请求。</summary>
    public sealed class StationCycleRequest
    {
        public string ProjectPath { get; }
        public long ProjectStampTicks { get; }
        public string ProductLabel { get; }
        public string ManifestOverridePath { get; } // 为空时使用配方默认清单
        public string TraceRoot { get; }            // 归档根目录（必须落 E 盘）
        public string PartSlot { get; }             // 单件为空；双件载具为 "L" 或 "R"
        public string RunId { get; }                // 可选预分配 RunId，空时由归档服务生成

        public StationCycleRequest(
            string projectPath,
            long projectStampTicks,
            string productLabel,
            string manifestOverridePath,
            string traceRoot,
            string partSlot,
            string runId)
        {
            ProjectPath = projectPath;
            ProjectStampTicks = projectStampTicks;
            ProductLabel = productLabel;
            ManifestOverridePath = manifestOverridePath;
            TraceRoot = traceRoot;
            PartSlot = partSlot;
            RunId = runId;
        }
    }

    /// <summary>流式进度回调载荷（对应 begin / point 事件）。</summary>
    public sealed class StationCycleProgressEvent
    {
        public bool IsCompleted { get; set; }            // false=begin, true=point
        public int HoleIndex { get; set; }
        public int TotalHoles { get; set; }
        public string PartSlot { get; set; }
        public string RunId { get; set; }
        public string RunFolder { get; set; }            // 相对 TraceRoot 的轮次目录
        public string CarrierId { get; set; }
        public string PartSerial { get; set; }
        public string HoleKey { get; set; }
        public string RequestId { get; set; }
        public ScrewColor TargetColor { get; set; }
        public string BeforeStatus { get; set; }
        public string AfterStatus { get; set; }
        public bool IsPass { get; set; }
        public string Detail { get; set; }
        public double? HoleDistancePx { get; set; }
        public double? HoleDeltaXPx { get; set; }
        public double? HoleDeltaYPx { get; set; }
        public double? HeadDistancePx { get; set; }
        public double? HeadDeltaXPx { get; set; }
        public double? HeadDeltaYPx { get; set; }
        public double? LumaMean { get; set; }
        public double? LumaMax { get; set; }
        public double? LumaValidAreaPx { get; set; }
        public TraceAppliedLimits AppliedLimits { get; set; }
        public string PreAnnotatedFile { get; set; }     // 如 "0001_OK_before.jpg"（可空）
        public string PostAnnotatedFile { get; set; }    // 如 "0001_OK_after.jpg"（可空）
        public string PreRawFile { get; set; }           // 如 "0001_OK_before.png"（可空）
        public string PostRawFile { get; set; }          // 如 "0001_OK_after.png"（可空）
        public string InspectedLocalText { get; set; }
    }

    /// <summary>单件整轮完成终态回执。</summary>
    public sealed class StationCycleSummary
    {
        public string RunId { get; set; }
        public string RunFolder { get; set; }
        public string PartSlot { get; set; }
        public string ProductLabel { get; set; }
        public string CarrierId { get; set; }
        public string PartSerial { get; set; }
        public bool IsPass { get; set; }
        public string FailedHoleKeys { get; set; }
        public int CompletedHoleCount { get; set; }
        public int PassedHoleCount { get; set; }
        public double TotalElapsedMs { get; set; }
    }

    /// <summary>产线操作端统一运行源契约。</summary>
    public interface IInspectionSource
    {
        StationRunSourceKind SourceKind { get; }
        string DisplayName { get; }
        bool SupportsManifestOverride { get; }

        Task<OperationResult<StationCatalogSnapshot>> LoadCatalogAsync(
            string projectPath,
            CancellationToken ct);

        Task<OperationResult<StationCycleSummary>> RunCycleAsync(
            StationCycleRequest request,
            IProgress<StationCycleProgressEvent> progress,
            CancellationToken ct);
    }

    /// <summary>预留实机硬件触发适配器契约（未完成现场确认前不得启用真实设备）。</summary>
    public interface ILiveHardwareAdapter
    {
        bool IsFieldConfirmed { get; }
        Task<OperationResult<StationCatalogSnapshot>> LoadCatalogAsync(string projectPath, CancellationToken ct);
        Task<OperationResult<StationCycleSummary>> RunTriggeredCycleAsync(
            StationCycleRequest request,
            IProgress<StationCycleProgressEvent> progress,
            CancellationToken ct);
    }
}
