using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Domain.Statistics;
using Veyora.Station6418.Wpf;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.Services;
using Veyora.Station6418.Wpf.ViewModels;
using Veyora.Station6418.Wpf.ViewModels.LiveRun;
using Veyora.Station6418.Wpf.ViewModels.Dialogs;
using Veyora.Station6418.Wpf.Views.Dialogs;
using Veyora.Tests.Station6418.SubPages;
using Veyora.Tests.Wpf.CommonUi;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Station6418.Verification
{
    [TestClass, DoNotParallelize]
    public sealed class StationEndToEndTests : StationFixture
    {
        [TestMethod]
        public void OperateSwitchInspectAndClose() => Run(async () =>
        {
            await Live.LoadAsync(Projects + "6418-demo.rvproj.json");
            Assert.IsFalse(Live.CanStart);
            string fault = Live.Message;
            Live.SetDefaultManifests(Pair + "good.tsv", Pair + "mixed.tsv");
            Live.Mode = (int)StationExecutionMode.DualCarrier;
            Assert.AreEqual(fault, Live.Message);
            Assert.AreEqual(VerdictBannerState.Fault, Live.Verdict);
            await PrepareAsync("6418-products", "shift");
            Assert.AreEqual(2, Live.Recipes.Count);
            StringAssert.Contains(Live.Selected.Offset, "— / —");
            await InspectAsync(true);
            Assert.AreEqual(2, Live.Holes.Length);
            var previous = Live.Pre;
            Assert.IsNotNull(previous, "PreHint=" + Live.PreHint + " PostHint=" + Live.PostHint + " Message=" + Live.Message + " Follow=" + Live.Follow + " Busy=" + Live.IsBusy);
            await Live.SwitchAsync(Live.Recipes[1]);
            Assert.AreSame(previous, Live.Pre);
            Assert.AreSame(Live.Recipes[0], Live.PendingSelectedRecipe);
            Assert.AreEqual(Samples + "shift.tsv", Live.Session.ManifestOverridePath);
            Confirm = true;
            await Live.SwitchAsync(Live.Recipes[1]);
            Assert.IsNull(Live.Session.ManifestOverridePath);
            Assert.IsNull(Live.Pre);
            Assert.IsNull(Live.Post);
            Live.SetManifest(Samples + "good.tsv");
            await InspectAsync(true);
            Assert.AreEqual(6, Live.Holes.Length);
            string first = Live.Session.Left.RunId;
            await InspectAsync(true);
            Assert.AreNotEqual(first, Live.Session.Left.RunId);
            await Model.History.SearchAsync();
            Assert.AreEqual(3, Model.History.Runs.Count);
            await PrepareAsync("6418-multi", "mixed");
            await InspectAsync(false);
            Assert.AreEqual(5, Live.Failed);
            foreach (var chip in Live.FailedHoleChips)
            {
                Live.LocateCommand.Execute(chip);
                await Live.ImagesReady;
                Assert.IsFalse(Live.Follow);
                Assert.AreEqual(chip.Key, Map.SelectedHoleKey);
                Assert.IsNotNull(chip.Point.AppliedLimits);
                Assert.IsTrue(Live.Pre.SourceNodeName.EndsWith(chip.Point.PreAnnotatedFile));
                if (chip.Point.AfterStatus == "SKIP")
                    Assert.IsNull(Live.Post);
                else
                    Assert.IsTrue(Live.Post.SourceNodeName.EndsWith(chip.Point.PostAnnotatedFile));
            }
            Live.Mode = 1;
            var running = Live.StartAsync();
            await UntilAsync(() => Live.Holes.Any(h => h.Point != null));
            var timer = Stopwatch.StartNew();
            Live.Stop();
            await running;
            Assert.IsTrue(timer.ElapsedMilliseconds < 3500);
            Assert.IsTrue(Live.CanStart);
            var stoppedRows = Live.Holes;
            running = Live.StartAsync();
            await UntilAsync(() => Live.Holes != stoppedRows && Live.Holes.Any(h => h.Point != null));
            Host.Close();
            Assert.IsTrue(Host.IsVisible);
            await running;
            await UntilAsync(() => !Host.IsVisible);
            Assert.IsFalse(Live.CanStart);
            Assert.IsTrue(((Veyora.Station6418.Wpf.Views.History.HistoryView)Host.FindName("HistoryView")).IsDisposed && Model.Statistics.IsDisposed);
        });

        [TestMethod]
        public void LockedIndexAndInvalidArchiveFailClosed() => Run(async () =>
        {
            await PrepareAsync();
            await InspectAsync(true);
            var db = NativeSqliteLock.OpenExclusive(Path.Combine(Root, "history.db"));
            try
            {
                await Live.StartAsync();
                Assert.AreEqual(VerdictBannerState.Fault, Live.Verdict, Live.Message);
                Assert.IsFalse(Live.IsBusy, "归档提交失败后不得停留在检测中状态");
                Assert.IsTrue(Live.CanStart, Live.Message);
            }
            finally
            {
                NativeSqliteLock.CloseLock(db);
            }
            // 索引锁释放后必须可恢复并再次成功检测归档，而不是永久卡死在异常态。
            Live.SetManifest(Samples + "good.tsv");
            await InspectAsync(true);
            string file = Path.Combine(Root, "blocked");
            File.WriteAllText(file, "occupied");
            using (var session = new StationSessionController(new OfflineManifestSource(), file))
            {
                Assert.IsTrue((await session.LoadProjectAsync(Projects + "6418-multi.rvproj.json")).IsSuccess);
                session.ManifestOverridePath = Samples + "good.tsv";
                Assert.IsFalse((await session.StartAsync()).IsSuccess);
            }
        });
    }

    [TestClass, DoNotParallelize]
    public sealed class StationBurstTests : StationFixture
    {
        [DllImport("user32.dll")]
        private static extern int GetGuiResources(IntPtr process, int flag);

        [TestMethod]
        public void RapidSelectionsAndConcurrentQueries() => Run(async () =>
        {
            await PrepareAsync();
            await InspectAsync(true);
            using (var process = Process.GetCurrentProcess())
            {
                // 每轮使用独立证据目录保留首轮及后续各轮 CSV/TXT，避免复跑覆盖失败现场。
                string burstRunId = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                string burstEvidenceDir = Path.Combine(Evidence, "burst", burstRunId);
                Directory.CreateDirectory(burstEvidenceDir);
                // 第一次完整回放初始化原图解码、WPF 模板、线程池与统计线程。
                // 同样记录冷启动消耗，随后在相同工作负载下连续测量四轮。
                var samples = new List<int> { process.HandleCount };
                var metrics = new List<string> { "pass,handles,gdi,user,releasedNativeFrames" };
                int handles = 0;
                int gdi = 0;
                int user = 0;
                for (int pass = -1; pass < 4; pass++)
                {
                    var oldPre = Live.Pre;
                    var oldPost = Live.Post;
                    var nativePre = oldPre.Image;
                    var nativePost = oldPost.Image;
                    var queries = new List<Task>();
                    for (int i = 0; i < 60; i++)
                    {
                        Live.Locate(Live.Holes[i % 6]);
                        Live.Raw = i % 2 == 1;
                        queries.Add(Model.History.SearchAsync());
                        queries.Add(Model.Statistics.ComputeAsync());
                        if (i % 10 == 0)
                            await Task.Delay(5);
                    }
                    await Task.WhenAll(queries);
                    await Live.ImagesReady;
                    Assert.ThrowsException<ObjectDisposedException>(() => { var image = oldPre.Image; });
                    Assert.ThrowsException<ObjectDisposedException>(() => { var image = oldPost.Image; });
                    Assert.IsFalse(nativePre.IsInitialized() || nativePost.IsInitialized());
                    StringAssert.EndsWith(Live.Pre.SourceNodeName, Live.Selected.Point.PreRawFile);
                    StringAssert.EndsWith(Live.Post.SourceNodeName, Live.Selected.Point.PostRawFile);
                    // 每轮在相同的静置点读进程级计数。原生快照已在 GC 前断言释放。
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    await Task.Run(() =>
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                    });
                    await Task.Delay(150);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    process.Refresh();
                    metrics.Add($"{pass},{process.HandleCount},{GetGuiResources(process.Handle, 0)},{GetGuiResources(process.Handle, 1)},2");
                    samples.Add(process.HandleCount);
                    if (pass == -1)
                    {
                        handles = process.HandleCount;
                        gdi = GetGuiResources(process.Handle, 0);
                        user = GetGuiResources(process.Handle, 1);
                    }
                }
                process.Refresh();
                File.WriteAllLines(Path.Combine(burstEvidenceDir, "burst-resources.csv"), metrics);
                File.WriteAllText(Path.Combine(burstEvidenceDir, "burst-handles.txt"), string.Join(",", samples));
                Assert.IsTrue(process.HandleCount - handles < 100, string.Join(",", samples));
                Assert.IsTrue(GetGuiResources(process.Handle, 0) - gdi < 10, "GDI 句柄持续增长");
                Assert.IsTrue(GetGuiResources(process.Handle, 1) - user < 10, "USER 句柄持续增长");
            }
        });
    }

    [TestClass, DoNotParallelize]
    public sealed class StationCarrier54Tests : StationFixture
    {
        private readonly Dictionary<string, Newtonsoft.Json.Linq.JObject> _golden =
            new Dictionary<string, Newtonsoft.Json.Linq.JObject>();

        private void Compare(string serial, string key, string request, string before, string after, bool pass,
            params double?[] values)
        {
            var row = _golden[serial + ":" + key];
            Assert.AreEqual((string)row["Request"], request, key);
            Assert.AreEqual((string)row["Before"], before, key);
            Assert.AreEqual((string)row["After"], after, key);
            Assert.AreEqual((bool)row["Pass"], pass, key);
            var fields = new[] { "pre.Distance", "pre.DeltaX", "pre.DeltaY", "post.Distance", "post.DeltaX",
                "post.DeltaY", "Mean", "Max", "Area" };
            Assert.AreEqual(fields.Length, values.Length);
            for (int i = 0; i < fields.Length; i++)
            {
                var expected = (double?)row.SelectToken(fields[i]);
                string context = serial + " " + key + " " + fields[i];
                Assert.AreEqual(expected.HasValue, values[i].HasValue, context);
                if (expected.HasValue)
                    Assert.AreEqual(expected.Value, values[i].Value, 0.000001, context);
            }
        }

        [TestMethod]
        public void DualCarrierIsolationAndAudit() => Run(async () =>
        {
            await PrepareAsync("carrier-54");
            foreach (string name in new[] { "good", "mixed" })
            {
                var baseline = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(
                    Work + @"golden-baseline\golden-results\carrier-" + name + ".json"));
                foreach (Newtonsoft.Json.Linq.JObject row in baseline["rows"])
                    _golden.Add((string)baseline["serial"] + ":" + (string)row["Key"], row);
            }
            Assert.AreEqual(54, _golden.Count);
            Live.SetManifest(Pair + "mixed.tsv", Pair + "good.tsv");
            Live.SetManifest(null);
            Assert.AreEqual(Pair + "good.tsv", Live.Session.LeftManifestPath);
            Assert.AreEqual(Pair + "mixed.tsv", Live.Session.RightManifestPath);
            var archive = new TraceArchiveService(Root);
            for (int round = 1; round <= 3; round++)
            {
                await InspectAsync(false);
                Assert.AreEqual(27, Live.Session.Left.PassedHoleCount);
                Assert.AreEqual(4, Live.Session.Right.PassedHoleCount);
                Assert.AreEqual(54, Map.LastLayout.Nodes.Count);
                Assert.AreEqual(54, Map.LastLayout.Nodes.Select(x => x.Item.HoleKey).Distinct().Count());
                Assert.AreEqual(6, Live.FailedHoleChips.Count());
                Assert.AreEqual("+17", Live.Overflow);
                foreach (var row in Live.Holes)
                {
                    Map.SelectHole(row.Map, true);
                    Assert.AreSame(row, Live.Selected);
                    Assert.AreEqual(row.Key, Map.SelectedHoleKey);
                    var point = row.Point;
                    Assert.AreEqual(row.Map.PartSlot == "L" ? "SIM-001" : "SIM-002", point.PartSerial);
                    Compare(point.PartSerial, point.HoleKey, point.RequestId, point.BeforeStatus, point.AfterStatus,
                        point.IsPass, point.HoleDistancePx, point.HoleDeltaXPx, point.HoleDeltaYPx, point.HeadDistancePx,
                        point.HeadDeltaXPx, point.HeadDeltaYPx, point.LumaMean, point.LumaMax, point.LumaValidAreaPx);
                    Assert.IsNotNull(point.PreRawFile);
                    if (point.AfterStatus != "SKIP")
                        Assert.IsNotNull(point.PostRawFile);
                    foreach (string file in new[] { point.PreRawFile, point.PostRawFile, point.PreAnnotatedFile, point.PostAnnotatedFile })
                        if (file != null)
                            Assert.IsTrue(new FileInfo(Path.Combine(Root, point.RunFolder, file)).Length > 100);
                }
                var list = await archive.QueryRunsAsync(new TraceQueryFilter(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(2)), default);
                Assert.AreEqual(round * 2, list.Value.Count);
                foreach (var summary in list.Value)
                {
                    var detail = await archive.LoadRunDetailAsync(summary, default);
                    Assert.IsTrue(detail.IsSuccess, detail.Message);
                    Assert.AreEqual(27, detail.Value.Rows.Count);
                    Assert.IsTrue(detail.Value.Rows.All(h => h.Serial == summary.Serial && h.Carrier == summary.Carrier && h.AppliedLimits != null));
                    foreach (var hole in detail.Value.Rows)
                        Compare(hole.Serial, hole.Key, hole.Request, hole.Before, hole.After, hole.Pass, hole.Pre,
                            hole.HoleDeltaXPx, hole.HoleDeltaYPx, hole.Post, hole.HeadDeltaXPx, hole.HeadDeltaYPx,
                            hole.Mean, hole.Max, hole.LumaValidAreaPx);
                    Assert.AreEqual(summary.Id, detail.Value.Id);
                    Assert.IsTrue(File.Exists(Path.Combine(Root, summary.Folder, "result.json")));
                }
            }
        });
    }
}
