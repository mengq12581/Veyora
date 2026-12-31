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
    public abstract class StationFixture : IStationDialogService, Veyora.Station6418.Wpf.ViewModels.Statistics.IStatisticsExportDialogAdapter
    {
        protected const string Work = @"E:\jst\6418-bot-work\";
        protected const string Evidence = Work + @"phase3-evidence\";
        protected const string Projects = Work + @"golden-baseline\migrated-rvproj\";
        protected const string Samples = @"E:\jst\6418\artifacts\screw-samples\";
        protected const string Pair = @"E:\jst\6418\artifacts\本地验收\模拟图片\";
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
            SubPagesPaths.DeleteDirectoryRobustly(Root);
            Assert.IsFalse(Directory.Exists(Root));
        }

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
            Model = new MainWindowViewModel(new StationSessionController(new OfflineManifestSource(), Root, this), Root, Theme, this);
            _dialogs = new StationDialogs(() => Host);
            Host = new MainWindow(Model)
            {
                Resources = resources, Left = -4000, Top = -3000, ShowInTaskbar = false, ShowActivated = false
            };
            Host.Show();
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await check();
            }
            finally
            {
                if (Host.IsVisible)
                    Host.Close();
                await UntilAsync(() => !Host.IsVisible);
            }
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
