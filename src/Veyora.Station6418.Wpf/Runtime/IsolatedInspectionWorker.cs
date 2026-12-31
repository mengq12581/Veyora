using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Veyora.Core;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;
using System.IO;
using System.Linq;
using System.Text;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Station6418.Wpf.Runtime
{
    /// <summary>单次请求的隔离执行入口。进程退出时后台管道监听线程随之结束。</summary>
    internal static class IsolatedInspectionWorker
    {
        public static int Run(string[] args)
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
            try
            {
                HalconRuntime.EnsureInitialized();
                var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
                var command = WorkerCommandEnvelope.Decode(input.ReadLine());
                var stop = new CancellationTokenSource();
                new Thread(() =>
                {
                    try
                    {
                        while (input.ReadLine() != null)
                            stop.Token.ThrowIfCancellationRequested();
                    }
                    catch (IOException)
                    {
                        // 父进程异常退出也按取消处理。
                        stop.Cancel();
                    }
                    finally
                    {
                        stop.Cancel();
                    }
                }) { IsBackground = true }.Start();
                return ExecuteAsync(command, stop.Token).GetAwaiter().GetResult();
            }
            catch (ArchiveException ex)
            {
                return Error(OperationResult.Fail(ex.Kind, "ARCHIVE_HOLE_FAILED", ex.Message));
            }
            catch (OperationCanceledException)
            {
                return Error(OperationResult.Canceled());
            }
            catch (Exception ex)
            {
                return Error(OperationResult.FromException(ex, "读取检测请求或工程", OperationFailureKind.ValidationError));
            }
        }

        private sealed class ArchiveException : IOException
        {
            public ArchiveException(OperationResult failure) : base(failure.Message)
            {
                Kind = failure.FailureKind;
            }

            public OperationFailureKind Kind { get; }
        }

        private static int Error(OperationResult result)
        {
            WorkerMessageEnvelope.Send("error", new
            {
                FailureKind = result.FailureKind.ToString(), result.ErrorCode, result.Message
            });
            return 1;
        }

        private static int Invalid(string code, string message)
            => Error(OperationResult.Fail(OperationFailureKind.ValidationError, code, message));

        private static async Task<int> ExecuteAsync(WorkerCommandEnvelope command, CancellationToken ct)
        {
            var request = command.Request;
            bool catalog = command.Kind == "catalog";
            if (!catalog && (command.Kind != "run" || request == null))
                return Invalid("INVALID_COMMAND", "无效检测请求");
            string path = Path.GetFullPath(catalog ? command.ProjectPath : request.ProjectPath);
            if (!path.EndsWith(".rvproj.json", StringComparison.OrdinalIgnoreCase))
                return Invalid("PROJECT_LEGACY_FORMAT_UNSUPPORTED", "仅接受 .rvproj.json 工程");

            using (var reader = new StreamReader(path, Encoding.UTF8))
            {
                long stamp = File.GetLastWriteTimeUtc(path).Ticks;
                if (!catalog && request.ProjectStampTicks != stamp)
                    return Invalid("PROJECT_FILE_MODIFIED", "工程文件已变更，请重新加载");

                var document = ProjectJson.Read<StationData>(reader.ReadToEnd());
                if (document.Flows?.Count != 1 || document.Flows[0]?.Station == null)
                    return Invalid("PROJECT_FLOW_INVALID", "工程必须包含一个工站流程");
                var flow = document.Flows[0];
                var recipes = new[] { flow.Station.Recipe }
                    .Concat(flow.Station.OtherRecipes ?? new List<PartRecipe>())
                    .Where(r => r?.IsEnabled == true && r.Points?.Count > 0).ToList();
                if (recipes.Count == 0)
                    return Invalid("PROJECT_NO_ENABLED_RECIPES", "工程没有启用的整件配方");
                var names = PartManifestLoader.ValidateRecipeNames(recipes);
                if (!names.IsSuccess)
                    return Error(names);
                var items = new List<StationRecipeCatalogItem>();
                foreach (var recipe in recipes)
                {
                    var valid = PartManifestLoader.ValidatePoints(recipe);
                    if (!valid.IsSuccess)
                        return Error(valid);
                    var holes = recipe.Points.Select(p => new StationHoleSpec(
                        PartManifestLoader.BuildHoleKey(p.Face, p.Hole).Value, p.Face, p.Hole,
                        p.Color, p.PreLimit, p.PostLimit)).ToList();
                    items.Add(new StationRecipeCatalogItem(recipe.ProductName + " · " + recipe.Version,
                        recipe.ProductName, recipe.Version, recipe.Manifest, holes));
                }
                if (catalog)
                {
                    WorkerMessageEnvelope.Send("catalog", new StationCatalogSnapshot(path, stamp, items));
                    return 0;
                }
                int index = items.FindIndex(i => i.ProductLabel == request.ProductLabel);
                if (index < 0)
                    return Invalid("RECIPE_UNKNOWN", "未找到指定配方");
                return await InspectAsync(flow, recipes[index], request, ct).ConfigureAwait(false);
            }
        }

        private static async Task<int> InspectAsync(ProjectFlow<StationData> flow, PartRecipe recipe,
            StationCycleRequest request, CancellationToken ct)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(request.ProjectPath));
            string raw = string.IsNullOrWhiteSpace(request.ManifestOverridePath) ? recipe.Manifest : request.ManifestOverridePath;
            if (string.IsNullOrWhiteSpace(raw))
                return Invalid("MANIFEST_REQUIRED", "请指定整件清单");
            string path = Path.GetFullPath(Path.Combine(directory, raw));
            var loaded = PartManifestLoader.Load(recipe, path, ct);
            if (!loaded.IsSuccess)
                return Error(loaded);
            var manifest = loaded.Value;
            if (!string.Equals(Path.GetPathRoot(Path.GetFullPath(request.TraceRoot)), @"E:\", StringComparison.OrdinalIgnoreCase))
                return Invalid("TRACE_ROOT_INVALID", "归档目录必须位于 E 盘");

            var archive = new TraceArchiveService(request.TraceRoot);
            var header = new TraceRunHeader(manifest.PartSerial, request.ProductLabel, manifest.CarrierId,
                request.ProjectPath, path, runId: request.RunId);
            var opened = await archive.BeginRunAsync(header, ct).ConfigureAwait(false);
            if (!opened.IsSuccess)
                return Error(opened);

            using (var writer = opened.Value)
            {
                var inspection = new PartInspectionRequest(flow, directory, recipe, path,
                    generatePreviewSnapshots: true, runId: writer.RunId);
                var renderer = new HeadlessOverlayRenderer();
                int passed = 0;
                var run = await new PartInspectionOrchestrator().InspectPartAsync(inspection, async (ev, token) =>
                {
                    if (ev.IsCompleted)
                    {
                        var append = await PartArchiveBridge.AppendCompletedHoleAsync(writer, ev, renderer, token)
                            .ConfigureAwait(false);
                        if (!append.IsSuccess)
                        {
                            token.ThrowIfCancellationRequested();
                            throw new ArchiveException(append);
                        }
                        if (ev.Result.IsPass)
                            passed++;
                    }
                    var point = Project(ev, writer, manifest.Entries[ev.HoleIndex], request.PartSlot);
                    WorkerMessageEnvelope.Send(ev.IsCompleted ? "point" : "begin", point);
                }, ct).ConfigureAwait(false);

                if (ct.IsCancellationRequested)
                    return Error(OperationResult.Canceled());
                if (!run.IsSuccess)
                    return Error(run);
                var part = run.Value;
                if (writer.HoleCount != recipe.Points.Count || part.Holes.Count != writer.HoleCount ||
                    part.IsPass != (passed == writer.HoleCount))
                    return Invalid("RUN_INCONSISTENT", "整件孔数或判定不一致");
                var commit = await writer.CommitAsync(new TraceRunCommit
                {
                    IsPass = part.IsPass, FailedHoleKeys = part.FailedHoleKeys
                }, ct).ConfigureAwait(false);
                if (!commit.IsSuccess)
                    return Error(OperationResult.Fail(commit.FailureKind, "ARCHIVE_COMMIT_FAILED", commit.Message));
                WorkerMessageEnvelope.Send("result", new StationCycleSummary
                {
                    RunId = writer.RunId, RunFolder = writer.Folder, PartSlot = request.PartSlot,
                    ProductLabel = part.ProductLabel, CarrierId = part.CarrierId, PartSerial = part.PartSerial,
                    IsPass = part.IsPass, FailedHoleKeys = part.FailedHoleKeys, CompletedHoleCount = writer.HoleCount,
                    PassedHoleCount = passed, TotalElapsedMs = part.TotalElapsedMs
                });
                return 0;
            }
        }

        private static StationCycleProgressEvent Project(HoleProgressEvent ev, ITraceRunWriter writer,
            PartManifestEntry entry, string slot)
        {
            var point = new StationCycleProgressEvent
            {
                IsCompleted = ev.IsCompleted, HoleIndex = ev.HoleIndex, TotalHoles = ev.TotalHoles,
                PartSlot = slot, RunId = ev.RunId, RunFolder = writer.Folder,
                CarrierId = ev.CarrierId, PartSerial = ev.PartSerial, HoleKey = entry.HoleKey,
                RequestId = entry.RequestId, TargetColor = entry.Point.Color
            };
            if (!ev.IsCompleted)
                return point;

            var hole = ev.Result;
            point.BeforeStatus = hole.BeforeStatus;
            point.AfterStatus = hole.AfterStatus;
            point.IsPass = hole.IsPass;
            point.Detail = hole.Detail;
            point.HoleDistancePx = hole.HoleDistancePx;
            point.HoleDeltaXPx = hole.HoleDeltaXPx;
            point.HoleDeltaYPx = hole.HoleDeltaYPx;
            point.HeadDistancePx = hole.HeadDistancePx;
            point.HeadDeltaXPx = hole.HeadDeltaXPx;
            point.HeadDeltaYPx = hole.HeadDeltaYPx;
            point.LumaMean = hole.LumaMean;
            point.LumaMax = hole.LumaMax;
            point.LumaValidAreaPx = hole.LumaValidAreaPx;
            point.AppliedLimits = hole.AppliedLimits?.ToTraceAppliedLimits();
            point.InspectedLocalText = hole.InspectedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff",
                System.Globalization.CultureInfo.InvariantCulture);
            // 与 TraceRunWriter 已写入的顺序及命名一致，跳过未采集阶段。
            string stem = writer.HoleCount.ToString("D4", System.Globalization.CultureInfo.InvariantCulture)
                + (hole.IsPass ? "_OK" : "_NG");
            if (ev.PreRawSnapshot != null)
            {
                point.PreAnnotatedFile = stem + "_before.jpg";
                point.PreRawFile = stem + "_before.png";
            }
            if (ev.PostRawSnapshot != null)
            {
                point.PostAnnotatedFile = stem + "_after.jpg";
                point.PostRawFile = stem + "_after.png";
            }
            return point;
        }
    }
}
