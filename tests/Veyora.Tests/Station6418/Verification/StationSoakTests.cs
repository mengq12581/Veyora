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
    public sealed class StationSoakTests : StationFixture
    {
        [DllImport("user32.dll")]
        private static extern int GetGuiResources(IntPtr process, int flag);

        [TestMethod]
        public void ReplayWithQueriesExportAndStop() => Run(async () =>
        {
            await PrepareAsync();
            await InspectAsync(true);
            var stats = new ProductionStatisticsService(Root);
            await Task.Run(async () =>
            {
                var clock = new FixedClock { LocalNow = DateTime.Now, UtcNow = DateTimeOffset.UtcNow };
                var rows = Enumerable.Range(1, 3000).Select(i => new TraceHoleRecord
                {
                    Key = "A/" + i.ToString("D4"), Before = "OK", After = "OK", Pass = true, Pre = 1, Post = 1
                }).ToArray();
                await ArchiveFixture.SeedRunAsync(ArchiveFixture.NewService(Root, clock), clock, "ZIP", "BULK", "C", clock.LocalNow, rows);
            });
            var bulk = await stats.ComputeAsync(new StatisticsQueryRequest(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(2)), default);
            Assert.IsTrue(bulk.IsSuccess, bulk.Message);
            Model.History.Keyword = Model.Statistics.Keyword = "SIM";
            await Task.WhenAll(Model.History.SearchAsync(), Model.Statistics.ComputeAsync());
            var ui = Dispatcher.CurrentDispatcher;
            var watch = Stopwatch.StartNew();
            var trace = new List<string> { "ms,timerGapMs,dispatchDelayMs,privateBytes,handles,gdi,user" };
            long last = 0, maxGap = 0, maxDelay = 0, delay = 0;
            int posts = 0;
            using (var process = Process.GetCurrentProcess())
            using (var stop = new CancellationTokenSource())
            {
                var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(50) };
                timer.Tick += (s, e) =>
                {
                    long now = watch.ElapsedMilliseconds;
                    long gap = now - last;
                    last = now;
                    maxGap = Math.Max(maxGap, gap);
                    process.Refresh();
                    trace.Add($"{now},{gap},{delay},{process.PrivateMemorySize64},{process.HandleCount},{GetGuiResources(process.Handle, 0)},{GetGuiResources(process.Handle, 1)}");
                };
                timer.Start();
                var probe = Task.Run(async () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        await Task.Delay(50);
                        long sent = watch.ElapsedMilliseconds;
                        await ui.InvokeAsync(() =>
                        {
                            posts++;
                            delay = watch.ElapsedMilliseconds - sent;
                            maxDelay = Math.Max(maxDelay, delay);
                        });
                    }
                });
                try
                {
                    Live.Mode = 1;
                    int cycles = 0;
                    Live.Session.CycleCompleted += (left, right) => Interlocked.Increment(ref cycles);
                    for (int round = 0; round < 3; round++)
                    {
                        int initial = Volatile.Read(ref cycles);
                        Task running = Live.StartAsync();
                        try
                        {
                            var segment = Stopwatch.StartNew();
                            for (int i = 0; i < 6 || segment.Elapsed < TimeSpan.FromSeconds(15); i++)
                            {
                                Model.Page = 1;
                                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                                Assert.IsTrue(((FrameworkElement)Host.FindName("HistoryView")).IsVisible);
                                await Task.WhenAll(Model.History.SearchAsync(), Model.Statistics.ComputeAsync());
                                Model.Page = 2;
                                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                                Assert.IsTrue(((FrameworkElement)Host.FindName("StatisticsView")).IsVisible);
                                Assert.IsTrue(Model.History.Runs.Count > 0);
                                Assert.IsTrue(Model.Statistics.HasResult, Model.Statistics.StatusMessage);
                                string zip = Path.Combine(Root, $"{round}-{i}.zip");
                                ExportPath = zip;
                                await Model.Statistics.ExportZipCommand.ExecuteAsync(null);
                                Assert.AreEqual(zip, Model.Statistics.LastExportPath, Model.Statistics.StatusMessage);
                                Model.Page = 0;
                                using (var archive = new ZipInspector(zip))
                                    Assert.AreEqual(9, archive.EntryNames().Count);
                                await Task.Delay(450);
                            }
                            Model.Page = 2;
                            Model.Statistics.Keyword = "ZIP";
                            await Model.Statistics.ComputeAsync();
                            Assert.IsTrue(Model.Statistics.HasResult, Model.Statistics.StatusMessage);
                            ExportPath = Path.Combine(Root, "cancel.zip");
                            var monitor = Task.Run(async () =>
                            {
                                bool started = SpinWait.SpinUntil(() => Directory.GetFiles(Root, "*.tmp").Length > 0, 5000);
                                await ui.InvokeAsync(() => Model.Statistics.CancelCommand.Execute(null));
                                return started;
                            });
                            await Model.Statistics.ExportZipCommand.ExecuteAsync(null);
                            Assert.IsTrue(await monitor);
                            StringAssert.Contains(Model.Statistics.StatusMessage, "已取消导出");
                            Assert.IsFalse(File.Exists(ExportPath));
                            Assert.AreEqual(0, Directory.GetFiles(Root, "*.tmp").Length);
                            Model.Statistics.Keyword = "SIM";
                            Model.Page = 0;
                            await UntilAsync(() => Volatile.Read(ref cycles) >= initial + 4);
                        }
                        finally
                        {
                            Live.Stop();
                            await running;
                        }
                        Assert.IsTrue(Live.CanStart);
                    }
                    await Model.History.SearchAsync();
                    Assert.IsTrue(Model.History.Runs.Count >= 13);
                }
                finally
                {
                    stop.Cancel();
                    await probe;
                    timer.Stop();
                    File.WriteAllLines(Evidence + "heartbeat.csv", trace);
                    File.WriteAllText(Evidence + "heartbeat.txt", $"elapsedMs={watch.ElapsedMilliseconds} ticks={trace.Count - 1} posts={posts} maxGapMs={maxGap} maxDispatchMs={maxDelay}");
                }
                Assert.IsTrue(watch.Elapsed.TotalSeconds >= 45 && trace.Count > 500 && posts > 500);
                Assert.IsTrue(maxGap < 300 && maxDelay < 300, $"timer={maxGap} dispatcher={maxDelay}");
            }
        });
    }
}
