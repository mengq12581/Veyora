using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Veyora.Core;
using Veyora.Halcon;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.Services;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;

namespace Veyora.Station6418.Wpf.ViewModels.LiveRun
{
    /// <summary>会话回调按到达顺序投递到 UI，只有当前选孔代次可接管快照。</summary>
    public sealed class LiveRunViewModel : ObservableObject, IDisposable
    {
        private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        private readonly string _root;
        private readonly List<Task> _reads = new List<Task>();
        // 快速连点孔位时只让最后一次手动选择解码；该值经实测覆盖本地 PNG 解码延迟。
        private const int SelectionDebounceMs = 35;
        // 诊断日志固定落 E 盘，与归档目录分离，预检拒绝时不污染归档根。
        private const string DiagnosticLogDirectory = @"E:\jst\6418-bot-work\logs";
        // 停止/关窗排空上限：任何状态下都必须有界完成，绝不无限等待子进程或图像解码。
        private const int ActiveDrainTimeoutMs = 4000;
        private const int ImageDrainTimeoutMs = 2000;
        private static readonly string[] Faces = { null, "A", "B" };
        private string _defaultLeft;
        private string _defaultRight;
        private bool _disposed;
        private bool _closed;
        public bool IsLoaded => _loaded;
        private bool _loaded;
        private bool _raw;
        private bool _onlyNg;
        private int _mode;
        private int _face;
        private LiveHoleItemViewModel _selected;
        private Task _active = Task.CompletedTask;
        private CancellationTokenSource _imageCts;

        public LiveRunViewModel(StationSessionController session, string root)
        {
            Session = session;
            _root = root;
            session.Reset += Reset;
            session.Progress += Report;
            session.Disk.Changed += DiskChanged;
            StartCommand = new AsyncRelayCommand(StartAsync);
            StopCommand = new RelayCommand(Stop);
            LocateCommand = new RelayCommand<LiveHoleItemViewModel>(Locate);
            MapCommand = new RelayCommand<HoleMapItem>(item => Locate(Holes.FirstOrDefault(h => h.Map == item)));
        }

        public StationSessionController Session { get; }
        public IAsyncRelayCommand StartCommand { get; }
        public IRelayCommand StopCommand { get; }
        public IRelayCommand<LiveHoleItemViewModel> LocateCommand { get; }
        public IRelayCommand<HoleMapItem> MapCommand { get; }
        public bool IsBusy { get; private set; }
        public bool CanEdit => !IsBusy && !_closed;
        public bool CanStart => CanEdit && _loaded && Session.CanStart;
        public bool CanStop => IsBusy && Session.State == StationSessionState.Running;
        public bool Follow { get; set; } = true;
        public string Message { get; private set; } = "请打开离线工程";
        public string Meta { get; private set; }
        public VerdictBannerState Verdict { get; private set; }
        public string Primary => new[] { "待机", "检测中", "OK", "NG", "异常" }[(int)Verdict];
        public string DiskText => Session.Disk.IsDiskFull ? "归档盘不可用" : $"归档盘 {Session.Disk.Current?.UsedPercent:F1}%";
        public StatusSeverity DiskLevel => Session.Disk.IsDiskFull ? StatusSeverity.Ng :
            Session.Disk.IsDiskWarning ? StatusSeverity.Warning : StatusSeverity.Ok;
        public IReadOnlyList<StationRecipeCatalogItem> Recipes => Session.Catalog?.Recipes;
        public StationRecipeCatalogItem PendingSelectedRecipe => Session.CurrentRecipe;
        public LiveHoleItemViewModel[] Holes { get; private set; } = Array.Empty<LiveHoleItemViewModel>();
        public HoleMapItem[] MapItems { get; private set; }
        public IEnumerable<LiveHoleItemViewModel> Rows => OnlyNg ? Holes.Where(h => h.IsFailed).ToArray() : Holes;
        public IEnumerable<LiveHoleItemViewModel> FailedHoleChips => Holes.Where(h => h.IsFailed).Take(6);
        public int Failed => Holes.Count(h => h.IsFailed);
        public string Overflow => Failed > 6 ? "+" + (Failed - 6) : "";
        public string Counts => $"进度  {Holes.Count(h => h.Point != null)} / {Holes.Length}     OK  {Holes.Count(h => h.Point?.IsPass == true)}     NG  {Failed}";
        public string Identity { get; private set; }
        public bool IsDual => Mode == (int)StationExecutionMode.DualCarrier;
        public int Mode
        {
            get => _mode;
            set
            {
                if (CanEdit && _loaded && Enum.IsDefined(typeof(StationExecutionMode), value) && SetProperty(ref _mode, value))
                    Rebuild();
            }
        }

        public int Face
        {
            get => _face;
            set
            {
                if (SetProperty(ref _face, value))
                    OnPropertyChanged(nameof(FaceFilter));
            }
        }

        public string FaceFilter => Face >= 0 && Face < Faces.Length ? Faces[Face] : null;
        public bool OnlyNg
        {
            get => _onlyNg;
            set
            {
                if (SetProperty(ref _onlyNg, value))
                    OnPropertyChanged(nameof(Rows));
            }
        }

        public bool Raw
        {
            get => _raw;
            set
            {
                if (SetProperty(ref _raw, value))
                    RefreshImages();
            }
        }

        public LiveHoleItemViewModel Selected
        {
            get => _selected;
            set
            {
                if (value != null && value != _selected)
                    Locate(value);
            }
        }

        public VisionFrameSnapshot Pre { get; private set; }
        public VisionFrameSnapshot Post { get; private set; }
        public string PreHint { get; private set; }
        public string PostHint { get; private set; }
        public Task ImagesReady { get; private set; } = Task.CompletedTask;

        public void Locate(LiveHoleItemViewModel row)
        {
            if (_closed || row == null || !Holes.Contains(row))
                return;
            Follow = false;
            OnPropertyChanged(nameof(Follow));
            Face = 0;
            if (!row.IsFailed)
                OnlyNg = false;
            Select(row);
        }

        private void Select(LiveHoleItemViewModel row)
        {
            _selected = row;
            OnPropertyChanged(nameof(Selected));
            RefreshImages();
        }

        private void RefreshImages()
        {
            if (_closed)
                return;
            long version = Session.Images.BeginSelection();
            CancelPendingImages();
            var pre = Pre;
            var post = Post;
            Pre = Post = null;
            OnPropertyChanged(nameof(Pre));
            OnPropertyChanged(nameof(Post));
            pre?.Dispose();
            post?.Dispose();
            var point = Selected?.Point;
            _reads.RemoveAll(t => t.IsCompleted);
            // 一次选点只保留一个可取消的读图任务：锁前、锁后共用同一次 35 ms 防抖等待，
            // 新选区立即取消旧令牌，突发连点不再为过期选区堆积延时任务与线程池回调。
            var cts = new CancellationTokenSource();
            _imageCts = cts;
            ImagesReady = LoadPairAsync(point, version, !Follow, cts);
            _reads.Add(ImagesReady);
        }

        private void CancelPendingImages()
        {
            CancellationTokenSource current = _imageCts;
            _imageCts = null;
            if (current == null)
                return;
            try
            {
                current.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                System.Diagnostics.Trace.TraceWarning("取消读图等待时令牌已释放：" + ex.Message);
            }
        }

        private async Task LoadPairAsync(StationCycleProgressEvent point, long version, bool debounce,
            CancellationTokenSource cts)
        {
            CancellationToken ct = cts.Token;
            try
            {
                string beforeFile = point == null ? null : Raw ? point.PreRawFile : point.PreAnnotatedFile;
                string afterFile = point == null ? null : Raw ? point.PostRawFile : point.PostAnnotatedFile;
                bool skipBefore = IsSkip(point, beforeFile, true);
                bool skipAfter = IsSkip(point, afterFile, false);
                Hint(true, point == null ? "等待检测" : skipBefore ? "本阶段未采集 / 跳过" : "正在读取…");
                Hint(false, point == null ? "等待检测" : skipAfter ? "本阶段未采集 / 跳过" : "正在读取…");
                if (skipBefore && skipAfter)
                    return;
                try
                {
                    // 先清屏，快速切孔只为最后一次手动选择解码；锁前、锁后合并等待同一次防抖。
                    if (debounce)
                        await Task.Delay(SelectionDebounceMs, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (_closed || ct.IsCancellationRequested || !Session.Images.IsCurrent(version))
                    return;
                var loads = new List<Task>(2);
                if (!skipBefore)
                    loads.Add(ReadImageAsync(point, true, beforeFile, version, ct));
                if (!skipAfter)
                    loads.Add(ReadImageAsync(point, false, afterFile, version, ct));
                await Task.WhenAll(loads);
            }
            finally
            {
                if (ReferenceEquals(_imageCts, cts))
                    _imageCts = null;
                cts.Dispose();
            }
        }

        private static bool IsSkip(StationCycleProgressEvent point, string file, bool before)
        {
            return string.IsNullOrEmpty(file) ||
                (before ? point.BeforeStatus : point.AfterStatus) == LiveHoleItemViewModel.SkipStatus;
        }

        private async Task ReadImageAsync(StationCycleProgressEvent point, bool before, string file, long version,
            CancellationToken ct)
        {
            try
            {
                var read = await Session.Images.LoadAsync(Path.Combine(_root, point.RunFolder, file), version, ct);
                if (_closed || _disposed || ct.IsCancellationRequested || !Session.Images.IsCurrent(version))
                {
                    read.Value?.Dispose();
                    return;
                }
                Hint(before, read.IsSuccess ? "" : read.Message);
                if (before)
                    Pre = read.Value;
                else
                    Post = read.Value;
                OnPropertyChanged(before ? nameof(Pre) : nameof(Post));
            }
            catch (Exception ex)
            {
                if (!_closed && !ct.IsCancellationRequested && Session.Images.IsCurrent(version))
                {
                    Record("读图 " + file + " " + ex);
                    Hint(before, "读图失败 " + ex.Message);
                }
            }
        }

        private void Hint(bool before, string value)
        {
            if (before)
                PreHint = value;
            else
                PostHint = value;
            OnPropertyChanged(before ? nameof(PreHint) : nameof(PostHint));
        }

        private void DiskChanged() => _ui.InvokeAsync(() =>
        {
            OnPropertyChanged(nameof(DiskText));
            OnPropertyChanged(nameof(DiskLevel));
            OnPropertyChanged(nameof(CanStart));
        });

        private void Reset() => _ui.InvokeAsync(Rebuild);

        private void Rebuild()
        {
            if (_closed)
                return;
            var rows = new List<LiveHoleItemViewModel>();
            if (Session.CurrentRecipe != null)
                foreach (var slot in IsDual ? new[] { "L", "R" } : new[] { "" })
                    foreach (var spec in Session.CurrentRecipe.Holes)
                        rows.Add(new LiveHoleItemViewModel(spec, slot));
            Holes = rows.ToArray();
            MapItems = Holes.Select(h => h.Map).ToArray();
            Identity = Meta = "";
            Follow = true;
            OnlyNg = false;
            Face = 0;
            Verdict = CanStop ? VerdictBannerState.Running : VerdictBannerState.Idle;
            Message = CanStop ? "正在检测" : Session.CurrentRecipe == null ? "请打开离线工程" : "已就绪";
            Select(Holes.FirstOrDefault());
            OnPropertyChanged(string.Empty);
        }

        private void Report(StationCycleProgressEvent point) => _ui.InvokeAsync(() =>
        {
            if (_closed)
                return;
            string key = string.IsNullOrEmpty(point.PartSlot) ? point.HoleKey : point.PartSlot + ":" + point.HoleKey;
            var row = Holes.FirstOrDefault(h => h.Key == key);
            if (row == null)
                return;
            row.Apply(point);
            Identity = $"载具  {point.CarrierId}     {point.PartSlot}  {point.PartSerial}";
            if (Follow || Selected == row)
                Select(row);
            OnPropertyChanged(nameof(Identity));
            OnPropertyChanged(nameof(Counts));
            OnPropertyChanged(nameof(FailedHoleChips));
            OnPropertyChanged(nameof(Overflow));
            if (OnlyNg)
                OnPropertyChanged(nameof(Rows));
        });

        public OfflineEventReplay OpenReplay(string manifest) =>
            new OfflineEventReplay(_root, Session.CurrentRecipe, manifest);

        public async Task<bool> RunReplayAsync(OfflineEventReplay replay)
        {
            if (!CanStart || Mode != (int)StationExecutionMode.SinglePart)
                return false;
            string path = replay.Seal(Session.CurrentRecipe);
            if (path == null)
                return false;
            SetManifest(path);
            await StartAsync();
            return Verdict == VerdictBannerState.Pass || Verdict == VerdictBannerState.Fail;
        }

        public string SampleRoot { get; set; }

        private void ResolveSample()
        {
            string name = Session.CurrentRecipe?.DefaultManifestPath;
            if (!string.IsNullOrEmpty(SampleRoot) && !string.IsNullOrEmpty(name))
            {
                string path = Path.Combine(SampleRoot, Path.GetFileName(name));
                if (File.Exists(path))
                    Session.ManifestOverridePath = path;
            }
        }

        // 重置返回本次工程与配方的初始样图对，不沿用上次手选的右件。
        public void SetDefaultManifests(string left, string right)
        {
            if (!CanEdit || !_loaded)
                return;
            _defaultLeft = left;
            _defaultRight = right;
            SetManifest(left, right);
        }

        public void SetManifest(string path, string right = null)
        {
            if (!CanEdit)
                return;
            if (path == null)
            {
                path = _defaultLeft;
                right = _defaultRight;
            }
            Session.ManifestOverridePath = Session.LeftManifestPath = path;
            Session.RightManifestPath = right;
            if (path == null)
                ResolveSample();
            OnPropertyChanged(nameof(Session));
        }

        public Task LoadAsync(string project) => ExecuteAsync(async () =>
        {
            _operation = "打开工程 " + project;
            _loaded = false;
            var result = await Session.LoadProjectAsync(project);
            _loaded = result.IsSuccess;
            return result;
        }, false);
        private string _operation;

        public Task SwitchAsync(StationRecipeCatalogItem recipe) => ExecuteAsync(() =>
        {
            _operation = "换型至 " + recipe?.ProductLabel;
            return Session.SwitchRecipeAsync(recipe);
        }, false);
        public Task StartAsync() => !CanStart ? Task.CompletedTask : ExecuteAsync(() => Session.StartAsync((StationExecutionMode)Mode), true);

        private Task ExecuteAsync(Func<Task<OperationResult>> action, bool run)
        {
            if (!CanEdit)
                return Task.CompletedTask;
            IsBusy = true;
            return _active = RunAsync(action, run);
        }

        private async Task RunAsync(Func<Task<OperationResult>> action, bool run)
        {
            try
            {
                if (run)
                    _operation = "检测 " + Session.ManifestOverridePath;
                var task = action();
                if (run)
                {
                    Verdict = VerdictBannerState.Running;
                    Message = "正在检测";
                }
                OnPropertyChanged(string.Empty);
                var result = await task;
                // 排空同优先级中早于终态到达的逐孔通知。
                await _ui.InvokeAsync(() => { }, DispatcherPriority.DataBind);
                if (!result.IsSuccess)
                {
                    Record(result.FailureKind + " " + result.ErrorCode + " " + result.Message);
                    if (result.FailureKind != OperationFailureKind.UserCanceled || run)
                    {
                        Verdict = result.FailureKind == OperationFailureKind.UserCanceled ? VerdictBannerState.Idle : VerdictBannerState.Fault;
                        if (run && Verdict == VerdictBannerState.Idle)
                            Select(null);
                        Message = Verdict == VerdictBannerState.Idle ? "已停止" : result.ErrorCode + "  " + result.Message;
                    }
                }
                else if (!run)
                {
                    _defaultLeft = _defaultRight = null;
                    ResolveSample();
                }
                else if (run)
                {
                    Verdict = Session.IsPass == true ? VerdictBannerState.Pass : VerdictBannerState.Fail;
                    Message = Failed == 0 ? "全部通过" : $"未通过 {Failed} 孔";
                    Meta = $"{Session.CurrentRecipe.ProductLabel}   {Session.Left.CarrierId}   {Session.Left.TotalElapsedMs + (Session.Right?.TotalElapsedMs ?? 0):F1} ms";
                }
            }
            catch (OperationCanceledException ex)
            {
                Record("操作已取消 " + ex);
                if (run)
                {
                    Verdict = VerdictBannerState.Idle;
                    Message = "已停止";
                    Select(null);
                }
            }
            catch (Exception ex)
            {
                RecordFailure(run ? "检测" : "加载或换型", ex);
            }
            finally
            {
                IsBusy = false;
                OnPropertyChanged(string.Empty);
            }
        }

        public void ShowError(string text)
        {
            Message = text;
            OnPropertyChanged(nameof(Message));
        }

        public void Stop()
        {
            Session.RequestStop();
            Message = "正在停止检测子进程…";
            OnPropertyChanged(string.Empty);
        }

        public void RecordFailure(string operation, Exception error)
        {
            Record(operation + " " + error);
            Verdict = VerdictBannerState.Fault;
            ShowError(operation + "失败 " + error.Message);
            OnPropertyChanged(nameof(Verdict));
            OnPropertyChanged(nameof(Primary));
        }

        private void Record(string detail)
        {
            string entry = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} 工程={Session.Catalog?.ProjectPath} 配方={Session.CurrentRecipe?.ProductLabel} 模式={(StationExecutionMode)Mode} 状态={Session.State} 操作={_operation} {detail}";
            try
            {
                // 预检拒绝时归档目录必须保持原样，诊断文件独立存放在 E 盘。
                Directory.CreateDirectory(DiagnosticLogDirectory);
                File.AppendAllText(Path.Combine(DiagnosticLogDirectory, $"station-{DateTime.Today:yyyyMMdd}.log"), entry + Environment.NewLine);
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceError(entry + " 日志写入失败 " + error);
            }
        }

        public async Task StopAndDrainAsync()
        {
            _closed = true;
            CancelPendingImages();
            Session.Images.BeginSelection();
            Session.RequestStop();
            Task active = _active;
            if (active != null && await Task.WhenAny(active, Task.Delay(ActiveDrainTimeoutMs)) != active)
            {
                Record("等待检测任务退出超时 " + ActiveDrainTimeoutMs + " ms，继续释放资源");
                TerminateActiveWorkersQuietly("检测任务排空超时");
            }
            if (!_disposed)
                ShowError("正在释放图像…");
            Task[] reads = _reads.ToArray();
            if (reads.Length > 0)
            {
                Task allReads = Task.WhenAll(reads);
                if (await Task.WhenAny(allReads, Task.Delay(ImageDrainTimeoutMs)) != allReads)
                {
                    Record("等待图像解码退出超时 " + ImageDrainTimeoutMs + " ms，继续释放资源");
                    TerminateActiveWorkersQuietly("图像排空超时");
                }
            }
        }

        private void TerminateActiveWorkersQuietly(string reason)
        {
            try
            {
                IsolatedWorkerClient.TerminateActiveWorkers();
            }
            catch (Exception ex)
            {
                Record(reason + " 回收检测子进程失败 " + ex.Message);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = _closed = true;
            CancelPendingImages();
            Session.Reset -= Reset;
            Session.Progress -= Report;
            Session.Disk.Changed -= DiskChanged;
            try { Pre?.Dispose(); }
            finally
            {
                try { Post?.Dispose(); }
                finally { Session.Dispose(); }
            }
        }
    }
}
