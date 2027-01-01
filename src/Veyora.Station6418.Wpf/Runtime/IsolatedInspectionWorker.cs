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
using Veyora.Platform.Projects;
using Veyora.Station6418.Domain.FlowAdapters;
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
            bool package = ProjectPackageFormat.IsPackageExtension(path);
            bool legacyJson = ProjectPackageFormat.IsLegacyJsonExtension(path);
            if (!package && !legacyJson)
                return Invalid("PROJECT_LEGACY_FORMAT_UNSUPPORTED", "仅接受 .VY 工程包或 .rvproj.json 工程");

            LoadedVyPackage loadedPackage = null;
            try
            {
                long stamp;
                string projectBaseDirectory;
                ProjectDocument<StationData> document;
                if (package)
                {
                    // 工程包只在子进程私有资源根解压；模型与标定一律相对该资源根解析，绝不回退包外原工程目录。
                    if (!File.Exists(path))
                        return Invalid(ProjectPackageErrorCodes.NotFound, "工程包不存在：" + path);
                    stamp = File.GetLastWriteTimeUtc(path).Ticks;
                    if (!catalog && request.ProjectStampTicks != stamp)
                        return Invalid("PROJECT_FILE_MODIFIED", "工程文件已变更，请重新加载");
                    try
                    {
                        loadedPackage = VyPackageReader.Open(path);
                        document = ProjectJson.Read<StationData>(loadedPackage.ProjectJson);
                    }
                    catch (ProjectPackageException ex)
                    {
                        return Invalid(ex.ErrorCode, ex.DetailMessage);
                    }
                    catch (InvalidDataException ex)
                    {
                        return Invalid(ProjectPackageErrorCodes.Corrupt, "工程包内工程正文无效：" + ex.Message);
                    }
                    catch (IOException ex)
                    {
                        return Invalid(ProjectPackageFileErrors.IsLocked(ex) ? "PROJECT_FILE_LOCKED" : "PROJECT_OPEN_FAILED", "打开工程包失败：" + ex.Message);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        return Invalid("PROJECT_OPEN_FAILED", "打开工程包失败：" + ex.Message);
                    }
                    projectBaseDirectory = loadedPackage.ResourceRoot;
                }
                else
                {
                    using (var reader = new StreamReader(path, Encoding.UTF8))
                    {
                        stamp = File.GetLastWriteTimeUtc(path).Ticks;
                        if (!catalog && request.ProjectStampTicks != stamp)
                            return Invalid("PROJECT_FILE_MODIFIED", "工程文件已变更，请重新加载");
                        document = ProjectJson.Read<StationData>(reader.ReadToEnd());
                    }
                    projectBaseDirectory = Path.GetDirectoryName(path);
                }

                // 工站运行前始终装配 6418 扩展校验：工站节点引用始终核验；配方清单严格相对路径仅适用于 .VY 包，
                // 旧 .rvproj.json 保留既有绝对/相对路径兼容。
                try
                {
                    new Station6418ProjectPackageExtension().ValidateDocument(document,
                        package ? ProjectPackageDocumentSource.Package : ProjectPackageDocumentSource.LegacyJson);
                }
                catch (ProjectPackageException ex)
                {
                    return Invalid(ex.ErrorCode, ex.DetailMessage);
                }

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
                return await InspectAsync(flow, recipes[index], request, projectBaseDirectory, ct).ConfigureAwait(false);
            }
            finally
            {
                loadedPackage?.Dispose();
            }
        }

        private static async Task<int> InspectAsync(ProjectFlow<StationData> flow, PartRecipe recipe,
            StationCycleRequest request, string projectBaseDirectory, CancellationToken ct)
        {
            string directory = projectBaseDirectory ?? Path.GetDirectoryName(Path.GetFullPath(request.ProjectPath));
            bool packageMode = ProjectPackageFormat.IsPackageExtension(request.ProjectPath);
            bool hasOverride = !string.IsNullOrWhiteSpace(request.ManifestOverridePath);
            string raw = hasOverride ? request.ManifestOverridePath : recipe.Manifest;
            if (string.IsNullOrWhiteSpace(raw))
                return Invalid("MANIFEST_REQUIRED", packageMode
                    ? "当前工程包没有指定检测清单；请在产线界面点击“选择清单”指定本轮的 .tsv 清单文件。"
                    : "请指定整件清单");
            string path = Path.GetFullPath(Path.Combine(directory, raw));
            if (packageMode && !hasOverride && !File.Exists(path))
            {
                // 工程包只携带工程与模板/标定资源；清单与生产图片属于外部输入，提示用户从界面选择，不暴露解包目录。
                return Invalid("MANIFEST_NOT_FOUND",
                    "工程包未随附默认检测清单（清单与生产图片属于外部输入）；请在产线界面点击“选择清单”，指定本轮检测使用的 .tsv 清单文件。");
            }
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
