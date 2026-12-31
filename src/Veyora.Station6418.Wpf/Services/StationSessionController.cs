using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Veyora.Core;
using Veyora.Halcon;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;
using System.Linq;
using Veyora.Station6418.Domain.Inspection;
using Veyora.Station6418.Wpf.Runtime;

namespace Veyora.Station6418.Wpf.Services
{
    /// <summary>独占会话门闸覆盖整个异步作业，含进程退出与回收。</summary>
    public sealed class StationSessionController : IDisposable
    {
        private readonly IInspectionSource _source;
        private readonly string _traceRoot;
        private readonly IStationDialogService _dialogs;

        public StationSessionController(IInspectionSource source, string traceRoot,
            IStationDialogService dialogs = null, DiskMonitorService disk = null, IHalconImageService images = null)
        {
            _source = source;
            _traceRoot = traceRoot;
            _dialogs = dialogs;
            Disk = disk ?? new DiskMonitorService(new TraceArchiveService(traceRoot).CheckDiskCapacity);
            Images = new ArchiveImageLoader(images);
        }

        public DiskMonitorService Disk { get; }
        public StationCatalogSnapshot Catalog { get; private set; }
        public StationRecipeCatalogItem CurrentRecipe { get; private set; }
        public StationSessionState State { get; private set; }
        public string ManifestOverridePath { get; set; }
        public string LeftManifestPath { get; set; }
        public string RightManifestPath { get; set; }
        public StationCycleSummary Left { get; private set; }
        public StationCycleSummary Right { get; private set; }
        public bool? IsPass { get; private set; }

        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly object _sync = new object();
        private CancellationTokenSource _active;
        private long _generation;
        private volatile bool _disposed;

        public ArchiveImageLoader Images { get; }
        public long Generation => Interlocked.Read(ref _generation);
        public bool CanStart => !_disposed && _gate.CurrentCount == 1 && CurrentRecipe != null && !Disk.IsDiskFull;
        public event Action StateChanged;
        public event Action Reset;
        public event Action<StationCycleProgressEvent> Progress;

        public Task<OperationResult> LoadProjectAsync(string path, CancellationToken ct = default)
        {
            return ExclusiveAsync(StationSessionState.LoadingProject, async token =>
            {
                var result = await _source.LoadCatalogAsync(path, token).ConfigureAwait(false);
                if (!result.IsSuccess)
                    return result;
                token.ThrowIfCancellationRequested();
                Catalog = result.Value;
                SelectRecipe(Catalog.Recipes[0]);
                return OperationResult.Ok();
            }, ct);
        }

        public Task<OperationResult> SwitchRecipeAsync(StationRecipeCatalogItem target, CancellationToken ct = default)
        {
            return ExclusiveAsync(null, async token =>
            {
                if (target == null || Catalog == null || !Catalog.Recipes.Contains(target))
                    return Invalid("RECIPE_UNKNOWN", "配方不属于当前工程");
                if (target == CurrentRecipe)
                    return OperationResult.Ok();
                if (_dialogs == null || !await _dialogs.ConfirmRecipeSwitchAsync(CurrentRecipe, target).ConfigureAwait(false))
                    return OperationResult.Canceled();
                token.ThrowIfCancellationRequested();
                SelectRecipe(target);
                return OperationResult.Ok();
            }, ct);
        }

        private void SelectRecipe(StationRecipeCatalogItem recipe)
        {
            // 持有门闸即保证前序任务已经回收。先使所有旧回调失效，再通知视图释放持有的快照。
            ManifestOverridePath = LeftManifestPath = RightManifestPath = null;
            CurrentRecipe = recipe;
            ClearCycle();
        }

        private void ClearCycle()
        {
            Interlocked.Increment(ref _generation);
            Images.BeginSelection();
            Left = Right = null;
            IsPass = null;
            Reset?.Invoke();
        }

        public Task<OperationResult> StartAsync(StationExecutionMode mode = StationExecutionMode.SinglePart,
            CancellationToken ct = default)
        {
            return ExclusiveAsync(StationSessionState.Running, async token =>
            {
                if (CurrentRecipe == null)
                    return Invalid("NO_PROJECT", "请先加载工程");
                if (!Enum.IsDefined(typeof(StationExecutionMode), mode))
                    return Invalid("MODE_INVALID", "不支持此运行模式");
                bool dual = mode == StationExecutionMode.DualCarrier;
                string left = dual ? LeftManifestPath : ManifestOverridePath;
                string right = RightManifestPath;
                await Task.Run(Disk.Refresh, token).ConfigureAwait(false);
                if (Disk.IsDiskFull)
                    return Full();
                if (dual)
                {
                    var valid = await Task.Run(() => ValidatePair(left, right, token), token).ConfigureAwait(false);
                    if (!valid.IsSuccess)
                        return valid;
                }
                do
                {
                    token.ThrowIfCancellationRequested();
                    if (Disk.IsDiskFull)
                        return Full();
                    ClearCycle();
                    var first = await RunAsync(left, dual ? "L" : "", token).ConfigureAwait(false);
                    if (!first.IsSuccess)
                        return first;
                    Left = first.Value;
                    if (dual)
                    {
                        if (Disk.IsDiskFull)
                            return Full();
                        var second = await RunAsync(right, "R", token).ConfigureAwait(false);
                        if (!second.IsSuccess)
                            return second;
                        Right = second.Value;
                        if (Left.CompletedHoleCount != 27 || Right.CompletedHoleCount != 27 ||
                            Left.RunId == Right.RunId || Left.PartSerial == Right.PartSerial)
                            return Invalid("PAIR_INCONSISTENT", "双件结果的身份或孔数异常");
                    }
                    IsPass = Left.IsPass && (!dual || Right.IsPass);
                    CycleCompleted?.Invoke(Left, Right);
                }
                while (mode == StationExecutionMode.Continuous);
                return OperationResult.Ok();
            }, ct);
        }

        public event Action<StationCycleSummary, StationCycleSummary> CycleCompleted;

        private OperationResult ValidatePair(string left, string right, CancellationToken ct)
        {
            if (CurrentRecipe.Holes.Count != 27 || string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
                return Invalid("PAIR_REQUIRED", "双件模式需要 27 孔配方及左右两份清单");
            // 预检只需目录点表。完整工程及算法始终留在子进程中。
            var recipe = new PartRecipe
            {
                Points = CurrentRecipe.Holes.Select(h => new HolePoint
                {
                    Face = h.Face, Hole = h.HoleLabel, Color = h.TargetColor
                }).ToList()
            };
            string directory = System.IO.Path.GetDirectoryName(Catalog.ProjectPath);
            var first = PartManifestLoader.Load(recipe, System.IO.Path.Combine(directory, left), ct);
            if (!first.IsSuccess)
                return first;
            var second = PartManifestLoader.Load(recipe, System.IO.Path.Combine(directory, right), ct);
            if (!second.IsSuccess)
                return second;
            if (string.Equals(first.Value.PartSerial, second.Value.PartSerial, StringComparison.OrdinalIgnoreCase))
                return Invalid("DUPLICATE_PART_SERIAL", "左右件序列号不能相同");
            return OperationResult.Ok();
        }

        private async Task<OperationResult<StationCycleSummary>> RunAsync(string path, string slot, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var request = new StationCycleRequest(Catalog.ProjectPath, Catalog.ProjectStampTicks,
                CurrentRecipe.ProductLabel, path, _traceRoot, slot, null);
            long generation = Generation;
            var sink = new ProgressSink(point =>
            {
                if (!_disposed && generation == Generation && !ct.IsCancellationRequested)
                    Progress?.Invoke(point);
            });
            var result = await _source.RunCycleAsync(request, sink, ct).ConfigureAwait(false);
            await Task.Run(Disk.Refresh).ConfigureAwait(false);
            return result;
        }

        private sealed class ProgressSink : IProgress<StationCycleProgressEvent>
        {
            private readonly Action<StationCycleProgressEvent> _report;
            public ProgressSink(Action<StationCycleProgressEvent> report) => _report = report;
            public void Report(StationCycleProgressEvent value) => _report(value);
        }

        private static OperationResult Full()
            => OperationResult.Fail(OperationFailureKind.DeviceFault, "ARCHIVE_DISK_FULL", "归档盘已满或不可用");

        private static OperationResult Invalid(string code, string message)
            => OperationResult.Fail(OperationFailureKind.ValidationError, code, message);

        private async Task<OperationResult> ExclusiveAsync(StationSessionState? entering,
            Func<CancellationToken, Task<OperationResult>> operation, CancellationToken ct)
        {
            if (!await _gate.WaitAsync(0).ConfigureAwait(false))
                return Invalid("SESSION_BUSY", "已有任务在运行，请先停止");
            bool fault = false;
            try
            {
                lock (_sync)
                {
                    if (_disposed)
                        return Invalid("SESSION_CLOSED", "会话已关闭");
                    _active = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    if (entering.HasValue)
                        State = entering.Value;
                }
                StateChanged?.Invoke();
                _active.Token.ThrowIfCancellationRequested();
                var result = await operation(_active.Token).ConfigureAwait(false);
                fault = result.FailureKind == OperationFailureKind.DeviceFault ||
                    result.FailureKind == OperationFailureKind.AlgorithmFailed;
                return result;
            }
            catch (OperationCanceledException)
            {
                return OperationResult.Canceled();
            }
            catch (Exception ex)
            {
                fault = true;
                return OperationResult.FromException(ex, "产线作业", OperationFailureKind.DeviceFault);
            }
            finally
            {
                lock (_sync)
                {
                    _active?.Dispose();
                    _active = null;
                    Interlocked.Increment(ref _generation);
                    State = fault ? StationSessionState.Fault :
                        CurrentRecipe == null ? StationSessionState.NoProject : StationSessionState.Ready;
                    _gate.Release();
                }
                StateChanged?.Invoke();
            }
        }

        public void RequestStop()
        {
            bool changed = false;
            lock (_sync)
            {
                if (_active == null)
                    return;
                if (State != StationSessionState.Stopping)
                {
                    State = StationSessionState.Stopping;
                    changed = true;
                }

                // 重复停止也再次触发取消，避免门闸切换窗口内漏掉停止信号。
                _active.Cancel();
            }

            if (changed)
                StateChanged?.Invoke();
        }

        public void Dispose()
        {
            _disposed = true;
            RequestStop();
            Images.Dispose();
            Disk.Dispose();
        }
    }
}
