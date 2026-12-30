using System.Diagnostics;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Wpf.Services;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Core;
using Veyora.Station6418.Wpf.Runtime;

namespace Veyora.Tests.Station6418.Runtime
{
    [TestClass, DoNotParallelize]
    public sealed class RuntimeTests
    {
        private const string Golden = @"E:\jst\6418-bot-work\golden-baseline\";
        private const string Projects = Golden + @"migrated-rvproj\";
        private readonly string _root = Path.Combine(@"E:\jst\6418-bot-work\tmp\slice3a-tests", Guid.NewGuid().ToString("N"));

        [TestCleanup]
        public void Cleanup()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        [TestMethod]
        public async Task UnconfirmedHardwareRejectsBothOperations()
        {
            var source = new LiveHardwareSource();
            Assert.AreEqual("LIVE_HARDWARE_NOT_CONFIRMED", (await source.LoadCatalogAsync("", default)).ErrorCode);
            Assert.AreEqual("LIVE_HARDWARE_NOT_CONFIRMED", (await source.RunCycleAsync(null, null, default)).ErrorCode);
        }

        [TestMethod]
        public async Task WorkerValidatesCatalogAndRejectsChangedProject()
        {
            var source = new OfflineManifestSource();
            Assert.AreEqual("PROJECT_LEGACY_FORMAT_UNSUPPORTED", (await source.LoadCatalogAsync("old.RV", default)).ErrorCode);
            Assert.AreEqual("PROJECT_NO_ENABLED_RECIPES", (await source.LoadCatalogAsync(Projects + "6418-demo.rvproj.json", default)).ErrorCode);
            foreach (var name in new[] { "6418-products", "6418-multi", "carrier-54" })
            {
                var loaded = await source.LoadCatalogAsync(Projects + name + ".rvproj.json", default);
                Assert.IsTrue(loaded.IsSuccess, loaded.Message);
                var c = loaded.Value;
                var request = new StationCycleRequest(c.ProjectPath, c.ProjectStampTicks - 1,
                    c.Recipes[0].ProductLabel, null, _root, "", null);
                Assert.AreEqual("PROJECT_FILE_MODIFIED", (await source.RunCycleAsync(request, null, default)).ErrorCode);
                Assert.IsFalse(Directory.Exists(_root));
            }
        }

        private sealed class Sink : IProgress<StationCycleProgressEvent>
        {
            public Action<StationCycleProgressEvent> OnReport { get; set; }
            public void Report(StationCycleProgressEvent value) => OnReport(value);
        }

        [DataTestMethod]
        [DataRow("6418-products", "shift", 2)]
        [DataRow("6418-multi", "good", 6)]
        public async Task InspectionStreamsOnlyArchivedImages(string name, string manifest, int expected)
        {
            var source = new OfflineManifestSource();
            var c = (await source.LoadCatalogAsync(Projects + name + ".rvproj.json", default)).Value;
            var request = new StationCycleRequest(c.ProjectPath, c.ProjectStampTicks, c.Recipes[0].ProductLabel,
                Golden + @"sandbox\" + manifest + ".tsv", _root, "", "explicit");
            int events = 0;
            var sink = new Sink
            {
                OnReport = p =>
                {
                    Assert.AreEqual("explicit", p.RunId);
                    Assert.AreEqual(events++ % 2 == 1, p.IsCompleted);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(p.HoleKey));
                    if (p.IsCompleted)
                    {
                        Assert.IsNotNull(p.AppliedLimits);
                        Assert.IsTrue(File.Exists(Path.Combine(_root, p.RunFolder, p.PreAnnotatedFile)));
                        Assert.IsTrue(File.Exists(Path.Combine(_root, p.RunFolder, p.PreRawFile)));
                    }
                }
            };
            var run = await source.RunCycleAsync(request, sink, default);
            Assert.IsTrue(run.IsSuccess, run.ErrorCode + run.Message);
            Assert.AreEqual(expected * 2, events);
            Assert.AreEqual(expected, run.Value.CompletedHoleCount);
            Assert.IsTrue(File.Exists(Path.Combine(_root, run.Value.RunFolder, "result.json")));
        }

        private const string Pwsh = @"C:\Program Files\PowerShell\7\pwsh.exe";
        private const string Options = "-NoLogo -NoProfile -NonInteractive -Command ";

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task UnresponsiveChildIsReapedBeforeReturn(bool cancel)
        {
            Directory.CreateDirectory(_root);
            string pid = Path.Combine(_root, "worker.pid");
            var client = new IsolatedWorkerClient(Pwsh,
                Options + "\"[IO.File]::WriteAllText('" + pid + "', [string]$PID); Start-Sleep 30\"",
                cancel ? 30000 : 1100, 350);
            using (var stop = new CancellationTokenSource())
            {
                var clock = Stopwatch.StartNew();
                var pending = client.LoadCatalogAsync("ignored", stop.Token);
                if (cancel)
                {
                    while (!File.Exists(pid) && clock.ElapsedMilliseconds < 2000)
                        await Task.Delay(20);
                    stop.Cancel();
                }
                var result = await pending;
                Assert.IsTrue(clock.ElapsedMilliseconds < 4000);
                if (cancel)
                    Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
                else
                    Assert.AreEqual("WORKER_TIMEOUT", result.ErrorCode);
                int id = int.Parse(File.ReadAllText(pid));
                Assert.ThrowsException<ArgumentException>(() => Process.GetProcessById(id));
            }
        }

        [TestMethod]
        public async Task NonzeroExitIsIsolated()
        {
            var crash = new IsolatedWorkerClient(Pwsh, Options + "\"[Console]::Error.WriteLine('broken'); exit 17\"");
            var result = await crash.LoadCatalogAsync("ignored", default);
            Assert.AreEqual("WORKER_CRASHED", result.ErrorCode);
            StringAssert.Contains(result.Message, "17");
            Assert.IsTrue((await new OfflineManifestSource().LoadCatalogAsync(Projects + "6418-multi.rvproj.json", default)).IsSuccess);
        }

        [DataTestMethod]
        [DataRow(84.99, 1, false, false)]
        [DataRow(85.0, 1, true, false)]
        [DataRow(100.0, 0, true, true)]
        [DataRow(-1.0, 0, false, true)]
        public void DiskBoundaries(double used, int free, bool warning, bool full)
        {
            using (var disk = new DiskMonitorService(() => used < 0 ? throw new IOException() :
                OperationResult<DiskCapacityInfo>.Ok(new DiskCapacityInfo("E", used, free))))
            {
                Assert.AreEqual(warning, disk.IsDiskWarning);
                Assert.AreEqual(full, disk.IsDiskFull);
            }
        }

        [TestMethod]
        public async Task ImageLoaderRejectsStaleSelectionsAndDisposal()
        {
            string path = Golden + @"sandbox\pair\good-00-before.png";
            using (var loader = new ArchiveImageLoader())
            {
                long old = loader.BeginSelection();
                long current = loader.BeginSelection();
                Assert.AreEqual(OperationFailureKind.UserCanceled, (await loader.LoadAsync(path, old)).FailureKind);
                var image = await loader.LoadAsync(path, current);
                Assert.IsTrue(image.IsSuccess, image.Message);
                using (image.Value)
                    Assert.IsTrue(image.Value.WidthPx > 0);
                loader.Dispose();
                Assert.AreEqual(OperationFailureKind.UserCanceled, (await loader.LoadAsync(path, current)).FailureKind);
            }
        }

        private sealed class Dialog : IStationDialogService
        {
            public bool Accept { get; set; }
            public Task<bool> ConfirmRecipeSwitchAsync(StationRecipeCatalogItem currentRecipe, StationRecipeCatalogItem targetRecipe)
                => Task.FromResult(Accept);
        }

        [TestMethod]
        public async Task SwitchIsTransactionalAndClearsPriorResults()
        {
            var dialog = new Dialog();
            using (var session = new StationSessionController(new OfflineManifestSource(), _root, dialog))
            {
                Assert.IsTrue((await session.LoadProjectAsync(Projects + "6418-products.rvproj.json")).IsSuccess);
                session.ManifestOverridePath = Golden + @"sandbox\shift.tsv";
                Assert.IsTrue((await session.StartAsync()).IsSuccess);
                var previous = session.Left;
                var target = session.Catalog.Recipes[1];
                Assert.AreEqual(OperationFailureKind.UserCanceled, (await session.SwitchRecipeAsync(target)).FailureKind);
                Assert.AreSame(previous, session.Left);
                Assert.AreSame(session.Catalog.Recipes[0], session.CurrentRecipe);
                Assert.IsNotNull(session.ManifestOverridePath);
                dialog.Accept = true;
                Assert.IsTrue((await session.SwitchRecipeAsync(target)).IsSuccess);
                Assert.AreSame(target, session.CurrentRecipe);
                Assert.IsNull(session.ManifestOverridePath);
                Assert.IsNull(session.Left);
                Assert.IsNull(session.IsPass);
            }
        }

        private sealed class DelayedSource : IInspectionSource
        {
            public int Calls { get; private set; }
            public TaskCompletionSource<bool> Entered { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> Exited { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public StationRunSourceKind SourceKind => StationRunSourceKind.OfflineManifest;
            public string DisplayName => "回放";
            public bool SupportsManifestOverride => true;

            public Task<OperationResult<StationCatalogSnapshot>> LoadCatalogAsync(string projectPath, CancellationToken ct)
                => new OfflineManifestSource().LoadCatalogAsync(projectPath, ct);

            public async Task<OperationResult<StationCycleSummary>> RunCycleAsync(StationCycleRequest request,
                IProgress<StationCycleProgressEvent> progress, CancellationToken ct)
            {
                if (++Calls == 2)
                {
                    Entered.SetResult(true);
                    await Exited.Task;
                    ct.ThrowIfCancellationRequested();
                }
                return OperationResult<StationCycleSummary>.Ok(new StationCycleSummary { IsPass = true });
            }
        }

        [TestMethod]
        public async Task ContinuousStopKeepsGateUntilExitAndAllowsRestart()
        {
            var source = new DelayedSource();
            using (var session = new StationSessionController(source, _root))
            {
                await session.LoadProjectAsync(Projects + "6418-products.rvproj.json");
                var running = session.StartAsync(StationExecutionMode.Continuous);
                Assert.AreSame(source.Entered.Task, await Task.WhenAny(source.Entered.Task, running, Task.Delay(3000)));
                Assert.AreEqual("SESSION_BUSY", (await session.StartAsync()).ErrorCode);
                session.RequestStop();
                Assert.AreEqual(StationSessionState.Stopping, session.State);
                Assert.IsFalse(session.CanStart);
                Assert.AreEqual("SESSION_BUSY", (await session.SwitchRecipeAsync(session.Catalog.Recipes[1])).ErrorCode);
                Assert.AreEqual("SESSION_BUSY", (await session.LoadProjectAsync("ignored")).ErrorCode);
                source.Exited.SetResult(true);
                Assert.AreEqual(OperationFailureKind.UserCanceled, (await running).FailureKind);
                Assert.AreEqual(StationSessionState.Ready, session.State);
                Assert.IsTrue((await session.StartAsync()).IsSuccess);
                Assert.AreEqual(3, source.Calls);
            }
        }

        [TestMethod]
        public async Task DualCarrierRejectsDuplicatesThenArchivesTwoIndependentParts()
        {
            using (var session = new StationSessionController(new OfflineManifestSource(), _root))
            {
                await session.LoadProjectAsync(Projects + "carrier-54.rvproj.json");
                session.LeftManifestPath = session.RightManifestPath = Golden + @"sandbox\pair\good.tsv";
                Assert.AreEqual("DUPLICATE_PART_SERIAL", (await session.StartAsync(StationExecutionMode.DualCarrier)).ErrorCode);
                Assert.IsFalse(Directory.Exists(_root));
                session.RightManifestPath = Golden + @"sandbox\pair\mixed.tsv";
                var points = new System.Collections.Generic.List<StationCycleProgressEvent>();
                session.Progress += p => { if (p.IsCompleted) points.Add(p); };
                var result = await session.StartAsync(StationExecutionMode.DualCarrier);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(54, points.Count);
                Assert.AreNotEqual(session.Left.RunId, session.Right.RunId);
                Assert.AreNotEqual(session.Left.PartSerial, session.Right.PartSerial);
                Assert.IsTrue(session.Left.IsPass);
                Assert.IsFalse(session.Right.IsPass);
                Assert.AreEqual(false, session.IsPass);
                for (int i = 0; i < points.Count; i++)
                {
                    var side = i < 27 ? session.Left : session.Right;
                    Assert.AreEqual(i < 27 ? "L" : "R", points[i].PartSlot);
                    Assert.AreEqual(side.RunId, points[i].RunId);
                    Assert.AreEqual(side.PartSerial, points[i].PartSerial);
                    Assert.AreEqual(side.CarrierId, points[i].CarrierId);
                    Assert.IsTrue(File.Exists(Path.Combine(_root, side.RunFolder, "result.json")));
                }
            }
        }
    }
}
