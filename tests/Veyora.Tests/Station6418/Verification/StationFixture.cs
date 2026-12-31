using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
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
using Veyora.Halcon;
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
using Veyora.Tests.Wpf.Canvas;
using Veyora.Tests.Wpf.CommonUi;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Station6418.Verification
{
    public abstract class StationFixture : IStationDialogService, Veyora.Station6418.Wpf.ViewModels.Statistics.IStatisticsExportDialogAdapter
    {
        protected const string Work = @"E:\jst\6418-bot-work\";
        protected const string Evidence = Work + @"phase3-evidence\";
        protected const string Projects = Work + @"golden-baseline\migrated-rvproj\";
        protected const string Samples = @"E:\jst\6418\artifacts\screw-samples\";
        protected const string Pair = @"E:\jst\6418\artifacts\本地验收\模拟图片\";
        private const int CloseWaitTimeoutMs = 10000;
        // 每个测试夹具独占 E:\jst\6418-bot-work\tmp 下独立临时归档根，结束时清理，杜绝与其他测试或人工实例共享 history.db。
        protected string Root { get; } = Work + @"tmp\station-" + Guid.NewGuid().ToString("N");
        protected MainWindow Host { get; private set; }
        protected MainWindowViewModel Model { get; private set; }
        protected LiveRunViewModel Live => Model.Live;
        protected ThemeManager Theme { get; private set; }
        protected string ExportPath { get; set; }
        public string PickExportPath(string suggestedFileName) => ExportPath;
        protected bool RealDialogs { get; set; }
        protected bool Confirm { get; set; }

        public Task<bool> ConfirmRecipeSwitchAsync(StationRecipeCatalogItem current, StationRecipeCatalogItem target)
            => RealDialogs ? _dialogs.ConfirmRecipeSwitchAsync(current, target) : Task.FromResult(Confirm);
        private StationDialogs _dialogs;

        [TestCleanup]
        public void Cleanup()
        {
            try
            {
                IsolatedWorkerClient.TerminateActiveWorkers();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("清理残留检测子进程失败：{0}", ex);
            }

            SubPagesPaths.DeleteDirectoryRobustly(Root);
            Assert.IsFalse(Directory.Exists(Root));
        }

        /// <summary>可注入运行源；默认使用真实隔离检测子进程的离线清单源。</summary>
        protected virtual IInspectionSource CreateSource() => new OfflineManifestSource();

        /// <summary>可注入 HALCON 图像读取服务；返回 null 时使用真实实现。</summary>
        protected virtual IHalconImageService CreateImages() => null;

        protected void Run(Func<Task> check)
        {
            Directory.CreateDirectory(Evidence);
            Directory.CreateDirectory(Root);
            StaSubPageRunner.Run(() =>
            {
                var frame = new DispatcherFrame();
                Task task = ExerciseAsync(check);
                task.GetAwaiter().OnCompleted(() => frame.Continue = false);
                Dispatcher.PushFrame(frame);
                task.GetAwaiter().GetResult();
            }, 240000);
        }

        private async Task ExerciseAsync(Func<Task> check)
        {
            var resources = new ResourceDictionary();
            resources.MergedDictionaries.Add(ThemeTestHelper.Load(ThemeTestHelper.ThemeUri));
            Theme = new ThemeManager(resources);
            Model = new MainWindowViewModel(new StationSessionController(CreateSource(), Root, this, null, CreateImages()), Root, Theme, this);
            _dialogs = new StationDialogs(() => Host);
            Host = new MainWindow(Model)
            {
                Resources = resources, Left = -4000, Top = -3000, ShowInTaskbar = false, ShowActivated = false
            };
            Host.Show();
            RegisterTimeoutCleanup();
            Exception failure = null;
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await check();
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            bool closed = false;
            try
            {
                if (Host.IsVisible)
                    Host.Close();
                closed = await WaitReadyAsync(() => !Host.IsVisible, CloseWaitTimeoutMs);
                if (!closed)
                {
                    // 关窗未在限时内完成时必须把窗口从桌面移除，避免残留可见窗口；同时保留原始失败不掩盖。
                    try
                    {
                        Host.Hide();
                    }
                    catch (Exception hideError)
                    {
                        Trace.TraceWarning("隐藏超时未关闭窗口失败：{0}", hideError);
                    }
                }
            }
            catch (Exception closeError)
            {
                if (failure == null)
                    failure = closeError;
                else
                    Trace.TraceWarning("关窗收尾异常（保留原始失败）：{0}", closeError);
            }

            if (!closed && failure == null)
                Assert.IsTrue(closed, "等待状态超时 关窗未在限定时间内完成 " + Live.Message + Live.Session.State);
            if (failure != null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }

        private void RegisterTimeoutCleanup()
        {
            WpfStaTestHelper.RegisterCleanup(() =>
            {
                try
                {
                    foreach (Window child in Host.OwnedWindows.Cast<Window>().ToArray())
                    {
                        try
                        {
                            child.Hide();
                        }
                        catch (Exception ex)
                        {
                            Trace.TraceWarning("超时清理隐藏子窗口失败：{0}", ex);
                        }
                    }

                    if (Host.IsVisible)
                        Host.Hide();
                }
                finally
                {
                    try
                    {
                        Model.Live.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("超时清理释放会话失败：{0}", ex);
                    }
                }
            });
            WpfStaTestHelper.RegisterCleanup(IsolatedWorkerClient.TerminateActiveWorkers);
        }

        protected async Task<bool> WaitReadyAsync(Func<bool> ready, int timeoutMs)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                if (timer.ElapsedMilliseconds >= timeoutMs)
                    return ready();
                await Task.Delay(20);
            }
            return true;
        }

        protected async Task UntilAsync(Func<bool> ready)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                Assert.IsTrue(timer.ElapsedMilliseconds < 10000, "等待状态超时 " + Live.Message + Live.Session.State + Live.IsBusy + Host.IsEnabled);
                await Task.Delay(20);
            }
        }

        protected async Task PrepareAsync(string project = "6418-multi", string manifest = "good")
        {
            await Live.LoadAsync(Projects + project + ".rvproj.json");
            Assert.IsTrue(Live.CanStart, Live.Message);
            Live.Mode = project == "carrier-54" ? 2 : 0;
            if (Live.IsDual)
                Live.SetDefaultManifests(Pair + "good.tsv", Pair + "mixed.tsv");
            else
                Live.SetManifest(Samples + manifest + ".tsv");
        }

        protected async Task InspectAsync(bool pass)
        {
            await Live.StartAsync();
            Assert.AreEqual(pass ? VerdictBannerState.Pass : VerdictBannerState.Fail, Live.Verdict, Live.Message);
            await Live.ImagesReady;
            Assert.IsTrue(Live.Holes.All(h => h.Point != null));
        }

        protected PartHoleMapControl Map => (PartHoleMapControl)((FrameworkElement)Host.FindName("LiveView")).FindName("Map");
    }
}
