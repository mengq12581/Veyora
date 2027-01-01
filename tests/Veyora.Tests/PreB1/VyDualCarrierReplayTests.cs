using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Platform.Projects;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Domain.FlowAdapters;
using Veyora.Station6418.Wpf;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.Services;
using Veyora.Station6418.Wpf.ViewModels;
using Veyora.Station6418.Wpf.ViewModels.LiveRun;
using Veyora.Tests.Platform;
using Veyora.Tests.Station6418.SubPages;
using Veyora.Tests.Wpf.Canvas;
using Veyora.Tests.Wpf.CommonUi;
using Veyora.Wpf.Common.Canvas;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// B-1b 双件单文件工程包（.VY）定向回放与产线离线窗口走查：
    /// 复制单一 .VY 到独立中文目录、移除源工程资产副本后，仅凭外部左右清单与图片由真实隔离进程完成 54 孔并逐孔核对黄金结果与归档；
    /// 同时在离屏隔离窗口中加载该 .VY，检查缺清单中文提示、单件成功与双件结果截图，不触碰用户已有窗口与真实设备。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class VyDualCarrierReplayTests
    {
        private const string DualRoot = @"E:\jst\6418-bot-work\B-1b\dual";
        private const double GoldenTolerance = 1e-6;
        private const int CloseWaitTimeoutMs = 10000;

        private static string EvidenceRoot
        {
            get { return Path.Combine(DualRoot, "evidence"); }
        }

        private static string ScreenshotRoot
        {
            get { return Path.Combine(DualRoot, "screenshots"); }
        }

        private static string TempRoot
        {
            get { return Path.Combine(DualRoot, "tmp"); }
        }

        private static string GoldenRoot
        {
            get { return PlatformTestKit.ResolveBaselineRoot(); }
        }

        private static string MigratedDir
        {
            get { return Path.Combine(GoldenRoot, "migrated-rvproj"); }
        }

        private static string PairDir
        {
            get { return Path.Combine(GoldenRoot, "sandbox", "pair"); }
        }

        private static string GoldenResultsDir
        {
            get { return Path.Combine(GoldenRoot, "golden-results"); }
        }

        private string _previousTemp;
        private string _previousTmp;
        private string _previousTestTempRoot;

        [TestInitialize]
        public void PrepareEnvironment()
        {
            Directory.CreateDirectory(DualRoot);
            Directory.CreateDirectory(EvidenceRoot);
            Directory.CreateDirectory(ScreenshotRoot);
            Directory.CreateDirectory(TempRoot);
            _previousTemp = Environment.GetEnvironmentVariable("TEMP");
            _previousTmp = Environment.GetEnvironmentVariable("TMP");
            _previousTestTempRoot = Environment.GetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT");
            // 测试进程与其拉起的真实隔离检测子进程、包解压根及 WPF 临时文件统一落在本切片的 dual 目录。
            Environment.SetEnvironmentVariable("TEMP", TempRoot);
            Environment.SetEnvironmentVariable("TMP", TempRoot);
            Environment.SetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT", Path.Combine(TempRoot, "test-temp"));
        }

        [TestCleanup]
        public void RestoreEnvironment()
        {
            try
            {
                IsolatedWorkerClient.TerminateActiveWorkers();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("清理残留检测子进程失败：{0}", ex);
            }

            Environment.SetEnvironmentVariable("TEMP", _previousTemp);
            Environment.SetEnvironmentVariable("TMP", _previousTmp);
            Environment.SetEnvironmentVariable("VEYORA_TEST_TEMP_ROOT", _previousTestTempRoot);
        }

        [TestMethod, Timeout(600000)]
        public async Task SingleVy_DualCarrier54_IsolatedChineseDirectory_MatchesGoldenAndArchive()
        {
            string runDirectory = NewRunDirectory("dual-process");
            IsolatedCarrierPackage package = BuildIsolatedCarrierVy(runDirectory);
            ExternalPairFixtures external = CreateExternalPairFixtures(runDirectory);

            Assert.AreEqual(1, Directory.GetFiles(package.IsolatedDirectory).Length, "隔离目录中只能存在单一 .VY 工程包");
            Assert.AreEqual(package.IsolatedPackagePath, Directory.GetFiles(package.IsolatedDirectory).Single());
            Assert.IsFalse(Directory.Exists(package.SourceDirectory), "源工程及其模板副本必须已移除");
            Assert.IsFalse(Directory.Exists(Path.Combine(package.IsolatedDirectory, "models")), "隔离目录不得残留解包模型目录");
            Assert.IsFalse(Directory.Exists(Path.Combine(package.IsolatedDirectory, "图像")), "隔离目录不得包含外部图片目录");
            Assert.AreEqual(108, external.CopiedImageCount, "左右两份 27 孔清单共应复制 108 张外部图片");

            GoldenSide leftGolden = LoadGoldenSide("carrier-good");
            GoldenSide rightGolden = LoadGoldenSide("carrier-mixed");
            string traceRoot = Path.Combine(runDirectory, "archive");
            Directory.CreateDirectory(traceRoot);

            var allEvents = new List<StationCycleProgressEvent>();
            var completedEvents = new List<StationCycleProgressEvent>();
            StationCycleSummary leftSummary;
            StationCycleSummary rightSummary;
            bool controllerIsPass;

            using (var controller = new StationSessionController(new OfflineManifestSource(), traceRoot))
            {
                OperationResult catalogResult = await controller.LoadProjectAsync(package.IsolatedPackagePath, CancellationToken.None);
                Assert.IsTrue(catalogResult.IsSuccess, catalogResult.ErrorCode + " " + catalogResult.Message);
                Assert.IsNotNull(controller.Catalog);
                AssertPathEqual(package.IsolatedPackagePath, controller.Catalog.ProjectPath, "加载后的工程路径必须是隔离 .VY");
                Assert.AreEqual(1, controller.Catalog.Recipes.Count);
                Assert.AreEqual("SIM-54 · V1", controller.Catalog.Recipes[0].ProductLabel);
                Assert.AreEqual(27, controller.Catalog.Recipes[0].Holes.Count, "双件单侧配方应为 27 孔");

                Action<StationCycleProgressEvent> onProgress = point =>
                {
                    lock (allEvents)
                    {
                        allEvents.Add(point);
                        if (point.IsCompleted)
                        {
                            completedEvents.Add(point);
                        }
                    }
                };

                controller.LeftManifestPath = external.LeftManifestPath;
                controller.RightManifestPath = external.RightManifestPath;
                controller.Progress += onProgress;
                OperationResult run;
                try
                {
                    run = await controller.StartAsync(StationExecutionMode.DualCarrier, CancellationToken.None);
                }
                finally
                {
                    controller.Progress -= onProgress;
                }

                Assert.IsTrue(run.IsSuccess, run.ErrorCode + " " + run.Message);
                leftSummary = controller.Left;
                rightSummary = controller.Right;
                controllerIsPass = controller.IsPass == true;
                Assert.IsNotNull(leftSummary, "双件左件摘要为空");
                Assert.IsNotNull(rightSummary, "双件右件摘要为空");
            }

            Assert.AreEqual(108, allEvents.Count, "双件 54 孔应收到 54 次开始与 54 次完成事件");
            Assert.AreEqual(54, allEvents.Count(point => !point.IsCompleted), "双件开始事件数");
            Assert.AreEqual(54, completedEvents.Count, "双件完成事件数");
            Assert.AreEqual("L", leftSummary.PartSlot);
            Assert.AreEqual("R", rightSummary.PartSlot);
            Assert.AreEqual(27, leftSummary.CompletedHoleCount);
            Assert.AreEqual(27, rightSummary.CompletedHoleCount);
            Assert.AreEqual(27, leftSummary.PassedHoleCount);
            Assert.AreEqual(4, rightSummary.PassedHoleCount);
            Assert.IsTrue(leftSummary.IsPass);
            Assert.IsFalse(rightSummary.IsPass);
            Assert.IsFalse(controllerIsPass, "左右件一 OK 一 NG 时整轮不得通过");
            Assert.AreNotEqual(leftSummary.RunId, rightSummary.RunId, "左右件必须使用不同 RunId");
            Assert.AreNotEqual(leftSummary.RunFolder, rightSummary.RunFolder, "左右件必须写入不同归档目录");
            Assert.AreEqual("SIM-001", leftSummary.PartSerial);
            Assert.AreEqual("SIM-002", rightSummary.PartSerial);
            Assert.AreEqual("T01", leftSummary.CarrierId);
            Assert.AreEqual("T01", rightSummary.CarrierId);
            Assert.AreEqual("SIM-54 · V1", leftSummary.ProductLabel);
            Assert.AreEqual("SIM-54 · V1", rightSummary.ProductLabel);

            Assert.AreEqual(ExpectedFailedText(leftGolden), leftSummary.FailedHoleKeys);
            Assert.AreEqual(ExpectedFailedText(rightGolden), rightSummary.FailedHoleKeys);

            Dictionary<string, StationCycleProgressEvent> leftEvents = completedEvents
                .Where(point => string.Equals(point.PartSlot, "L", StringComparison.Ordinal))
                .ToDictionary(point => point.HoleKey, StringComparer.Ordinal);
            Dictionary<string, StationCycleProgressEvent> rightEvents = completedEvents
                .Where(point => string.Equals(point.PartSlot, "R", StringComparison.Ordinal))
                .ToDictionary(point => point.HoleKey, StringComparer.Ordinal);
            Assert.AreEqual(27, leftEvents.Count);
            Assert.AreEqual(27, rightEvents.Count);

            var archive = new TraceArchiveService(traceRoot);
            OperationResult<IReadOnlyList<TraceRunSummary>> listed = await archive.QueryRunsAsync(
                new TraceQueryFilter(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(2), pageSize: -1),
                CancellationToken.None);
            Assert.IsTrue(listed.IsSuccess, listed.ErrorCode + " " + listed.Message);
            Assert.AreEqual(2, listed.Value.Count, "一次双件运行应归档两轮（左右件各一轮）");
            var summariesBySerial = listed.Value.ToDictionary(item => item.Serial, StringComparer.Ordinal);

            JObject archiveEvidence = new JObject();
            await VerifySideAsync("L", leftGolden, external.LeftManifestPath, leftSummary, leftEvents, summariesBySerial, archive, traceRoot, package.IsolatedPackagePath, archiveEvidence);
            await VerifySideAsync("R", rightGolden, external.RightManifestPath, rightSummary, rightEvents, summariesBySerial, archive, traceRoot, package.IsolatedPackagePath, archiveEvidence);

            Assert.AreEqual(1, Directory.GetFiles(package.IsolatedDirectory).Length, "检测完成后隔离目录仍只能有单一 .VY");
            Assert.IsFalse(Directory.Exists(package.SourceDirectory), "检测完成后源资产副本仍不可用");

            var evidence = new JObject
            {
                ["test"] = "SingleVy_DualCarrier54_IsolatedChineseDirectory_MatchesGoldenAndArchive",
                ["completedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                ["isolatedPackage"] = package.IsolatedPackagePath,
                ["isolatedPackageSha256"] = package.PackageSha256,
                ["isolatedDirectory"] = package.IsolatedDirectory,
                ["isolatedDirectoryFileCount"] = Directory.GetFiles(package.IsolatedDirectory).Length,
                ["sourceDirectoryRemoved"] = !Directory.Exists(package.SourceDirectory),
                ["packageEntries"] = new JArray(package.PackageEntries),
                ["externalLeftManifest"] = external.LeftManifestPath,
                ["externalRightManifest"] = external.RightManifestPath,
                ["externalImageCount"] = external.CopiedImageCount,
                ["goldenRowsCompared"] = 54,
                ["progressBeginEvents"] = allEvents.Count(point => !point.IsCompleted),
                ["progressCompletedEvents"] = completedEvents.Count,
                ["archiveRowsCompared"] = 54,
                ["runSummaries"] = new JArray(
                    new JObject
                    {
                        ["partSlot"] = leftSummary.PartSlot,
                        ["runId"] = leftSummary.RunId,
                        ["runFolder"] = leftSummary.RunFolder,
                        ["serial"] = leftSummary.PartSerial,
                        ["passedHoles"] = leftSummary.PassedHoleCount,
                        ["completedHoles"] = leftSummary.CompletedHoleCount,
                        ["isPass"] = leftSummary.IsPass
                    },
                    new JObject
                    {
                        ["partSlot"] = rightSummary.PartSlot,
                        ["runId"] = rightSummary.RunId,
                        ["runFolder"] = rightSummary.RunFolder,
                        ["serial"] = rightSummary.PartSerial,
                        ["passedHoles"] = rightSummary.PassedHoleCount,
                        ["completedHoles"] = rightSummary.CompletedHoleCount,
                        ["isPass"] = rightSummary.IsPass
                    }),
                ["archiveRuns"] = archiveEvidence
            };
            WriteJson(Path.Combine(runDirectory, "dual-process-evidence.json"), evidence);
        }

        [TestMethod, Timeout(600000)]
        public void OfflineIsolatedWindow_LoadsVy_ShowsMissingManifestPrompt_AndCapturesResults()
        {
            string runDirectory = NewRunDirectory("window");
            IsolatedCarrierPackage package = BuildIsolatedCarrierVy(runDirectory);
            ExternalPairFixtures external = CreateExternalPairFixtures(runDirectory);
            string traceRoot = Path.Combine(runDirectory, "archive");
            Directory.CreateDirectory(traceRoot);
            string runStamp = Path.GetFileName(runDirectory);
            string missingScreenshot = Path.Combine(ScreenshotRoot, "vy-missing-manifest-" + runStamp + ".png");
            string singleScreenshot = Path.Combine(ScreenshotRoot, "vy-success-result-" + runStamp + ".png");
            string dualScreenshot = Path.Combine(ScreenshotRoot, "vy-dual-54-result-" + runStamp + ".png");
            JObject capturedEvidence = null;

            StaSubPageRunner.Run(() =>
            {
                var frame = new DispatcherFrame();
                Task task = ExerciseWindowAsync(
                    package,
                    external,
                    traceRoot,
                    missingScreenshot,
                    singleScreenshot,
                    dualScreenshot,
                    evidence => capturedEvidence = evidence);
                task.GetAwaiter().OnCompleted(() => frame.Continue = false);
                Dispatcher.PushFrame(frame);
                task.GetAwaiter().GetResult();
            }, 300000);

            Assert.IsNotNull(capturedEvidence, "离线隔离窗口未产出走查证据");
            Assert.IsTrue(File.Exists(missingScreenshot), "缺少缺清单提示截图");
            Assert.IsTrue(File.Exists(singleScreenshot), "缺少单件成功结果截图");
            Assert.IsTrue(File.Exists(dualScreenshot), "缺少双件 54 孔结果截图");
            WriteJson(Path.Combine(runDirectory, "window-evidence.json"), capturedEvidence);
        }

        private static async Task ExerciseWindowAsync(
            IsolatedCarrierPackage package,
            ExternalPairFixtures external,
            string traceRoot,
            string missingScreenshot,
            string singleScreenshot,
            string dualScreenshot,
            Action<JObject> onEvidence)
        {
            var resources = new ResourceDictionary();
            resources.MergedDictionaries.Add(ThemeTestHelper.Load(ThemeTestHelper.ThemeUri));
            var theme = new ThemeManager(resources);
            var session = new StationSessionController(new OfflineManifestSource(), traceRoot);
            var model = new MainWindowViewModel(session, traceRoot, theme);
            LiveRunViewModel live = model.Live;
            var host = new MainWindow(model)
            {
                Resources = resources,
                Left = -4000,
                Top = -3000,
                Width = 1280,
                Height = 800,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            host.Show();
            WpfStaTestHelper.RegisterCleanup(() =>
            {
                try
                {
                    foreach (Window child in host.OwnedWindows.Cast<Window>().ToArray())
                    {
                        try
                        {
                            child.Hide();
                        }
                        catch (Exception ex)
                        {
                            Trace.TraceWarning("超时清理隐藏窗口失败：{0}", ex);
                        }
                    }

                    if (host.IsVisible)
                    {
                        host.Hide();
                    }
                }
                finally
                {
                    try
                    {
                        live.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("超时清理释放会话失败：{0}", ex);
                    }
                }
            });
            WpfStaTestHelper.RegisterCleanup(IsolatedWorkerClient.TerminateActiveWorkers);

            Exception failure = null;
            JObject evidence = null;
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                evidence = await DriveWindowAsync(package, external, traceRoot, live, host, missingScreenshot, singleScreenshot, dualScreenshot);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            bool closed = false;
            try
            {
                if (host.IsVisible)
                {
                    host.Close();
                }

                closed = await WaitUntilAsync(() => !host.IsVisible, CloseWaitTimeoutMs);
                if (!closed)
                {
                    try
                    {
                        host.Hide();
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
                {
                    failure = closeError;
                }
                else
                {
                    Trace.TraceWarning("关窗收尾异常（保留原始失败）：{0}", closeError);
                }
            }

            try
            {
                IsolatedWorkerClient.TerminateActiveWorkers();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("收尾回收检测子进程失败：{0}", ex);
            }

            if (!closed && failure == null)
            {
                Assert.Fail("等待状态超时 关窗未在限定时间内完成 " + live.Message + " " + live.Session.State);
            }

            if (failure != null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }

            if (evidence != null)
            {
                onEvidence(evidence);
            }
        }

        private static async Task<JObject> DriveWindowAsync(
            IsolatedCarrierPackage package,
            ExternalPairFixtures external,
            string traceRoot,
            LiveRunViewModel live,
            MainWindow host,
            string missingScreenshot,
            string singleScreenshot,
            string dualScreenshot)
        {
            var liveView = (FrameworkElement)host.FindName("LiveView");
            Assert.IsNotNull(liveView, "未找到产线操作视图");
            var startButton = (Button)liveView.FindName("Start");
            Assert.IsNotNull(startButton, "未找到开始检测按钮");
            ComboBox recipeCombo = liveView.FindName("Recipe") as ComboBox;
            Assert.IsNotNull(recipeCombo, "未找到配方选择框");
            var preCanvas = liveView.FindName("PreCanvas") as VisionCanvasControl;
            var postCanvas = liveView.FindName("PostCanvas") as VisionCanvasControl;
            Assert.IsNotNull(preCanvas, "未找到锁前画布");
            Assert.IsNotNull(postCanvas, "未找到锁后画布");

            Button openButton = Descendants(liveView).OfType<Button>()
                .SingleOrDefault(button => string.Equals(button.Content as string, "打开工程", StringComparison.Ordinal));
            Button manifestButton = Descendants(liveView).OfType<Button>()
                .SingleOrDefault(button => string.Equals(button.Content as string, "清单", StringComparison.Ordinal));
            Assert.IsNotNull(openButton, "产线界面缺少打开工程入口");
            Assert.IsNotNull(manifestButton, "产线界面缺少清单选择入口");

            // 产线打开工程对话框返回 .VY 路径后调用同一个 Live.LoadAsync；这里直接走该入口，不弹原生文件框、不触碰用户窗口。
            await live.LoadAsync(package.IsolatedPackagePath);
            Assert.IsTrue(live.IsLoaded, "产线加载 .VY 失败：" + live.Message);
            Assert.AreEqual(VerdictBannerState.Idle, live.Verdict, live.Message);
            Assert.AreEqual("已就绪", live.Message);
            Assert.IsTrue(live.CanStart, live.Message);
            Assert.AreEqual(1, live.Recipes.Count);
            Assert.AreEqual("SIM-54 · V1", live.Recipes[0].ProductLabel);
            Assert.AreEqual(27, live.Recipes[0].Holes.Count);
            Assert.AreEqual(27, live.Holes.Length);
            AssertPathEqual(package.IsolatedPackagePath, live.Session.Catalog.ProjectPath, "产线加载后的工程路径必须是隔离 .VY");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.IsTrue(openButton.IsEnabled, "加载后打开工程入口应可用");
            Assert.IsTrue(manifestButton.IsEnabled, "加载后清单入口应可用");
            Assert.IsTrue(startButton.IsEnabled, "加载后开始检测按钮应可用");
            Assert.AreSame(live.Recipes[0], recipeCombo.SelectedItem, "产线配方下拉应选中工程包中的唯一启用配方");
            Assert.IsNull(live.Session.ManifestOverridePath, ".VY 未自动带入包外清单");
            Assert.IsNull(live.Session.LeftManifestPath);
            Assert.IsNull(live.Session.RightManifestPath);

            // 1) 缺清单提示：未选清单直接开始，隔离 worker 应返回含“选择清单”的可操作中文提示，不暴露临时解包根。
            StartByButton(live, startButton);
            await UntilAsync(
                () => !live.IsBusy && !live.StartCommand.IsRunning && live.Verdict == VerdictBannerState.Fault,
                "等待缺清单提示",
                30000);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            string missingMessage = live.Message;
            StringAssert.Contains(missingMessage, "MANIFEST_NOT_FOUND");
            StringAssert.Contains(missingMessage, "工程包未随附默认检测清单");
            StringAssert.Contains(missingMessage, "选择清单");
            Assert.AreEqual("异常", live.Primary);
            Assert.IsFalse(ContainsIgnoreCase(missingMessage, TempRoot), "提示不得暴露临时解包根：" + missingMessage);
            Assert.IsFalse(ContainsIgnoreCase(missingMessage, package.RunDirectory), "提示不得暴露隔离包目录：" + missingMessage);
            Assert.IsFalse(ContainsIgnoreCase(missingMessage, "artifacts"), "提示不得暴露包内不存在的默认清单路径：" + missingMessage);
            Assert.IsTrue(live.Holes.All(hole => hole.Point == null), "缺清单拒绝时不得残留逐孔结果");
            Assert.IsTrue(live.CanStart, "缺清单拒绝后应允许重新选择清单再启动：" + live.Message);
            CaptureWindowPng(host, missingScreenshot, "缺清单提示");
            AssertPngNonBlank(missingScreenshot, "缺清单提示截图");

            // 2) 单件成功：从界面“清单”入口确定同一外部清单后运行，全部 27 孔通过并截图。
            string singleRunId;
            live.SetManifest(external.LeftManifestPath);
            AssertPathEqual(external.LeftManifestPath, live.Session.ManifestOverridePath, "单件清单路径");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.IsTrue(startButton.IsEnabled, "选择清单后开始检测按钮应可用");
            StartByButton(live, startButton);
            await UntilAsync(
                () => !live.IsBusy && !live.StartCommand.IsRunning && live.Verdict == VerdictBannerState.Pass,
                "等待单件成功结果",
                60000);
            await live.ImagesReady;
            await UntilAsync(() => live.Pre != null && live.Post != null && preCanvas.HasFrame && postCanvas.HasFrame, "等待单件成功图像与画布刷新", 15000);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.AreEqual("OK", live.Primary);
            Assert.AreEqual("全部通过", live.Message);
            Assert.AreEqual(27, live.Holes.Length);
            Assert.IsTrue(live.Holes.All(hole => hole.Point != null && hole.Point.IsPass), "单件 good 清单应 27 孔全通过");
            Assert.IsNotNull(live.Session.Left);
            Assert.AreEqual(27, live.Session.Left.CompletedHoleCount);
            Assert.AreEqual(27, live.Session.Left.PassedHoleCount);
            Assert.IsTrue(live.Session.Left.IsPass);
            Assert.IsNull(live.Session.Right);
            Assert.IsTrue(live.Session.IsPass == true);
            singleRunId = live.Session.Left.RunId;
            Assert.IsFalse(string.IsNullOrWhiteSpace(singleRunId), "单件成功缺少归档 RunId");
            StringAssert.Contains(live.Meta, "SIM-54 · V1");
            StringAssert.Contains(live.Meta, "T01");
            CaptureWindowPng(host, singleScreenshot, "单件成功结果");
            AssertPngNonBlank(singleScreenshot, "单件成功结果截图");

            // 3) 通过界面模式下拉切换到双件，再选左右外部清单并完成 54 孔（mixed 右件按黄金结果应 NG）。
            ComboBox modeCombo = Descendants(liveView).OfType<ComboBox>()
                .SingleOrDefault(combo => combo.Items.Cast<object>()
                    .Any(item => string.Equals((item as ComboBoxItem)?.Content as string, "双件", StringComparison.Ordinal)));
            Assert.IsNotNull(modeCombo, "未找到产线模式下拉框");
            modeCombo.SelectedIndex = 2;
            await UntilAsync(() => live.IsDual && live.Holes.Length == 54, "等待切换双件模式", 10000);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.AreEqual(54, live.Holes.Length);
            live.SetManifest(external.LeftManifestPath, external.RightManifestPath);
            AssertPathEqual(external.LeftManifestPath, live.Session.LeftManifestPath, "双件左清单路径");
            AssertPathEqual(external.RightManifestPath, live.Session.RightManifestPath, "双件右清单路径");

            var completedEvents = new List<StationCycleProgressEvent>();
            Action<StationCycleProgressEvent> onProgress = point =>
            {
                if (point.IsCompleted)
                {
                    lock (completedEvents)
                    {
                        completedEvents.Add(point);
                    }
                }
            };
            live.Session.Progress += onProgress;
            try
            {
                Assert.IsTrue(startButton.IsEnabled, "双件模式选择清单后开始检测按钮应可用");
                StartByButton(live, startButton);
                await UntilAsync(
                    () => !live.IsBusy && !live.StartCommand.IsRunning
                        && (live.Verdict == VerdictBannerState.Fail || live.Verdict == VerdictBannerState.Pass),
                    "等待双件 54 孔结果",
                    90000);
            }
            finally
            {
                live.Session.Progress -= onProgress;
            }

            await live.ImagesReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.AreEqual(VerdictBannerState.Fail, live.Verdict);
            Assert.AreEqual("NG", live.Primary);
            Assert.AreEqual("未通过 23 孔", live.Message);
            Assert.AreEqual(54, live.Holes.Length);
            Assert.AreEqual(54, live.Holes.Count(hole => hole.Point != null));
            Assert.AreEqual(31, live.Holes.Count(hole => hole.Point.IsPass));
            Assert.AreEqual(23, live.Failed);
            Assert.AreEqual(54, completedEvents.Count, "双件完成事件应为 54 个");
            Assert.IsNotNull(live.Session.Left);
            Assert.IsNotNull(live.Session.Right);
            Assert.AreEqual(27, live.Session.Left.CompletedHoleCount);
            Assert.AreEqual(27, live.Session.Left.PassedHoleCount);
            Assert.IsTrue(live.Session.Left.IsPass);
            Assert.AreEqual(27, live.Session.Right.CompletedHoleCount);
            Assert.AreEqual(4, live.Session.Right.PassedHoleCount);
            Assert.IsFalse(live.Session.Right.IsPass);
            Assert.AreEqual(false, live.Session.IsPass);
            Assert.AreNotEqual(live.Session.Left.RunId, live.Session.Right.RunId);
            StringAssert.Contains(live.Meta, "SIM-54 · V1");
            StringAssert.Contains(live.Meta, "T01");

            // 定位首个 NG 孔位，使截图同时展示双件 NG 判定、孔位图与锁前/锁后图像。
            LiveHoleItemViewModel failedHole = live.FailedHoleChips.FirstOrDefault();
            Assert.IsNotNull(failedHole, "双件 mixed 结果应至少包含一个 NG 孔位");
            live.Locate(failedHole);
            await live.ImagesReady;
            await UntilAsync(() => live.Pre != null && live.Post != null && preCanvas.HasFrame && postCanvas.HasFrame, "等待双件 NG 孔位图像与画布刷新", 15000);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            CaptureWindowPng(host, dualScreenshot, "双件 54 孔结果");
            AssertPngNonBlank(dualScreenshot, "双件 54 孔结果截图");

            var archive = new TraceArchiveService(traceRoot);
            OperationResult<IReadOnlyList<TraceRunSummary>> runs = await archive.QueryRunsAsync(
                new TraceQueryFilter(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(2), pageSize: -1),
                CancellationToken.None);
            Assert.IsTrue(runs.IsSuccess, runs.ErrorCode + " " + runs.Message);
            Assert.AreEqual(3, runs.Value.Count, "窗口走查应归档单件一轮与双件两轮");
            TraceRunSummary singleRun = runs.Value.SingleOrDefault(item => string.Equals(item.Id, singleRunId, StringComparison.Ordinal));
            Assert.IsNotNull(singleRun, "未找到单件成功归档轮次");
            OperationResult<TraceRunRecord> singleDetail = await archive.LoadRunDetailAsync(singleRun, CancellationToken.None);
            Assert.IsTrue(singleDetail.IsSuccess, singleDetail.ErrorCode + " " + singleDetail.Message);
            Assert.AreEqual(27, singleDetail.Value.Rows.Count);
            Assert.IsTrue(singleDetail.Value.Rows.All(row => row.Pass), "单件 good 归档应 27 孔全通过");
            Assert.IsTrue(File.Exists(Path.Combine(traceRoot, singleRun.Folder, "result.json")));
            AssertPathEqual(package.IsolatedPackagePath, singleDetail.Value.Project, "窗口单件归档工程来源");

            var dualRunIds = new HashSet<string>(StringComparer.Ordinal)
            {
                live.Session.Left.RunId,
                live.Session.Right.RunId
            };
            Assert.IsFalse(dualRunIds.Contains(singleRunId), "单件与双件轮次不得共用 RunId");
            var dualRuns = runs.Value.Where(item => dualRunIds.Contains(item.Id)).ToList();
            Assert.AreEqual(2, dualRuns.Count, "双件左右件应各归档一轮");
            Assert.AreEqual(2, dualRuns.Select(item => item.Serial).Distinct(StringComparer.Ordinal).Count(), "双件左右件序列号应不同");
            foreach (TraceRunSummary summary in dualRuns)
            {
                OperationResult<TraceRunRecord> detail = await archive.LoadRunDetailAsync(summary, CancellationToken.None);
                Assert.IsTrue(detail.IsSuccess, detail.ErrorCode + " " + detail.Message);
                Assert.AreEqual(27, detail.Value.Rows.Count);
                Assert.IsTrue(File.Exists(Path.Combine(traceRoot, summary.Folder, "result.json")));
                AssertPathEqual(package.IsolatedPackagePath, detail.Value.Project, "窗口双件归档工程来源");
            }

            Assert.AreEqual(1, Directory.GetFiles(package.IsolatedDirectory).Length, "窗口走查后隔离目录仍只能有单一 .VY");
            Assert.IsFalse(Directory.Exists(package.SourceDirectory), "窗口走查后源资产副本仍不可用");

            return new JObject
            {
                ["test"] = "OfflineIsolatedWindow_LoadsVy_ShowsMissingManifestPrompt_AndCapturesResults",
                ["completedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                ["isolatedPackage"] = package.IsolatedPackagePath,
                ["isolatedPackageSha256"] = package.PackageSha256,
                ["isolatedDirectory"] = package.IsolatedDirectory,
                ["sourceDirectoryRemoved"] = !Directory.Exists(package.SourceDirectory),
                ["window"] = "MainWindow 1280x800，Left=-4000，Top=-3000，ShowInTaskbar=false，ShowActivated=false",
                ["source"] = "OfflineManifestSource（真实隔离检测子进程）",
                ["loadProjectPath"] = "LiveRunViewModel.LoadAsync（与产线打开工程 .VY 对话框回调同一入口）",
                ["missingManifestMessage"] = missingMessage,
                ["missingManifestScreenshot"] = missingScreenshot,
                ["singleManifest"] = external.LeftManifestPath,
                ["singleVerdict"] = "Pass",
                ["singleMessage"] = "全部通过",
                ["singleScreenshot"] = singleScreenshot,
                ["dualManifests"] = new JArray(external.LeftManifestPath, external.RightManifestPath),
                ["dualVerdict"] = "Fail（mixed 右件按黄金结果 23 孔 NG）",
                ["dualMessage"] = "未通过 23 孔",
                ["dualCompletedHoles"] = 54,
                ["dualPassedHoles"] = 31,
                ["dualFailedHoles"] = 23,
                ["dualScreenshot"] = dualScreenshot,
                ["dualRunIds"] = new JArray(live.Session.Left.RunId, live.Session.Right.RunId),
                ["dualRunFolders"] = new JArray(live.Session.Left.RunFolder, live.Session.Right.RunFolder),
                ["progressCompletedEvents"] = completedEvents.Count,
                ["archiveRunCount"] = runs.Value.Count,
                ["screenshots"] = new JArray(missingScreenshot, singleScreenshot, dualScreenshot)
            };
        }

        private static void StartByButton(LiveRunViewModel live, Button startButton)
        {
            Assert.IsNotNull(startButton.Command, "开始检测按钮未绑定命令");
            Assert.IsTrue(startButton.Command.CanExecute(startButton.CommandParameter), "开始检测命令不可执行：" + live.Message);
            // 按钮点击在真实 UI 中由 OnClick 触发命令；直接 RaiseEvent(Click) 不会进入 Command 管线，故按按钮绑定的命令执行。
            startButton.Command.Execute(startButton.CommandParameter);
        }

        private static async Task VerifySideAsync(
            string partSlot,
            GoldenSide golden,
            string manifestPath,
            StationCycleSummary summary,
            Dictionary<string, StationCycleProgressEvent> events,
            Dictionary<string, TraceRunSummary> summariesBySerial,
            TraceArchiveService archive,
            string traceRoot,
            string isolatedPackagePath,
            JObject archiveEvidence)
        {
            Assert.IsTrue(summariesBySerial.ContainsKey(golden.Serial), "归档缺少序列号 " + golden.Serial);
            TraceRunSummary listedSummary = summariesBySerial[golden.Serial];
            Assert.AreEqual(summary.RunId, listedSummary.Id, golden.Name + " RunId 与归档索引不一致");
            Assert.AreEqual(summary.RunFolder, listedSummary.Folder, golden.Name + " RunFolder 与归档索引不一致");
            Assert.AreEqual(golden.Product, listedSummary.Product, golden.Name + " 产品标签");
            Assert.AreEqual(golden.Carrier, listedSummary.Carrier, golden.Name + " 载具");
            bool allPass = golden.Rows.All(row => (bool)row["Pass"]);
            Assert.AreEqual(allPass ? "OK" : "NG", listedSummary.Verdict, golden.Name + " 归档判定");
            Assert.AreEqual(ExpectedFailedText(golden), listedSummary.Failed, golden.Name + " 归档异常孔位摘要");

            OperationResult<TraceRunRecord> detailResult = await archive.LoadRunDetailAsync(listedSummary, CancellationToken.None);
            Assert.IsTrue(detailResult.IsSuccess, detailResult.ErrorCode + " " + detailResult.Message);
            TraceRunRecord record = detailResult.Value;
            Assert.AreEqual(27, record.Rows.Count, golden.Name + " 归档明细孔数");
            Assert.AreEqual(golden.Product, record.Product, golden.Name + " result.json 产品");
            Assert.AreEqual(golden.Serial, record.Serial, golden.Name + " result.json 序列号");
            Assert.AreEqual(golden.Carrier, record.Carrier, golden.Name + " result.json 载具");
            AssertPathEqual(isolatedPackagePath, record.Project, golden.Name + " 归档工程来源必须是隔离 .VY 副本");
            AssertPathEqual(manifestPath, record.Manifest, golden.Name + " 归档清单来源必须是外部双件清单");

            string runFolderPath = Path.Combine(traceRoot, record.Folder);
            Assert.IsTrue(Directory.Exists(runFolderPath), golden.Name + " 归档目录不存在：" + runFolderPath);
            Assert.IsTrue(File.Exists(Path.Combine(runFolderPath, "result.json")), golden.Name + " 缺少 result.json");

            int afterStages = 0;
            for (int index = 0; index < golden.Rows.Count; index++)
            {
                JObject expected = golden.Rows[index];
                string key = (string)expected["Key"];
                string tag = golden.Name + "/" + key;

                Assert.IsTrue(events.ContainsKey(key), tag + " 缺少隔离进程完成事件");
                StationCycleProgressEvent progress = events[key];
                AssertProgressMatchesGolden(tag + ".progress", expected, progress);
                Assert.AreEqual(summary.RunId, progress.RunId, tag + " 进度 RunId");
                Assert.AreEqual(summary.RunFolder, progress.RunFolder, tag + " 进度 RunFolder");
                Assert.AreEqual(partSlot, progress.PartSlot, tag + " 进度 PartSlot");
                Assert.AreEqual(golden.Serial, progress.PartSerial, tag + " 进度序列号");
                Assert.AreEqual(golden.Carrier, progress.CarrierId, tag + " 进度载具");
                AssertProgressFiles(traceRoot, index, expected, progress, tag);

                TraceHoleRecord archived = record.Rows[index];
                Assert.AreEqual(key, archived.Key, tag + " 归档行顺序与点表不一致");
                AssertArchiveMatchesGolden(tag + ".archive", expected, archived);
                AssertArchiveFiles(runFolderPath, index, expected, archived, tag);
                AssertArchiveLimits(tag + ".limits", expected, archived);

                if (!string.Equals((string)expected["After"], "SKIP", StringComparison.Ordinal))
                {
                    afterStages++;
                }
            }

            int expectedFileCount = (27 + afterStages) * 2 + 1;
            Assert.AreEqual(expectedFileCount, Directory.GetFiles(runFolderPath).Length,
                golden.Name + " 归档文件数（每阶段 PNG/JPG 成对 + result.json）");
            archiveEvidence[golden.Name] = new JObject
            {
                ["serial"] = golden.Serial,
                ["runId"] = record.Id,
                ["runFolder"] = record.Folder,
                ["verdict"] = record.Verdict,
                ["rows"] = record.Rows.Count,
                ["afterStages"] = afterStages,
                ["archiveFileCount"] = expectedFileCount
            };
        }

        private static void AssertProgressMatchesGolden(string label, JObject expected, StationCycleProgressEvent actual)
        {
            Assert.AreEqual((string)expected["Key"], actual.HoleKey, label + " Key");
            Assert.AreEqual((string)expected["Request"], actual.RequestId, label + " Request");
            Assert.AreEqual(ExpectedColor((string)expected["Color"]), actual.TargetColor, label + " Color");
            Assert.AreEqual((string)expected["Before"], actual.BeforeStatus, label + " Before");
            Assert.AreEqual((string)expected["After"], actual.AfterStatus, label + " After (Detail=" + actual.Detail + ")");
            Assert.AreEqual((string)expected["Detail"], actual.Detail, label + " Detail");
            Assert.AreEqual((bool)expected["Pass"], actual.IsPass, label + " Pass");
            AssertGoldenNumber(label + ".pre.Distance", expected.SelectToken("pre.Distance"), actual.HoleDistancePx);
            AssertGoldenNumber(label + ".pre.DeltaX", expected.SelectToken("pre.DeltaX"), actual.HoleDeltaXPx);
            AssertGoldenNumber(label + ".pre.DeltaY", expected.SelectToken("pre.DeltaY"), actual.HoleDeltaYPx);
            AssertGoldenNumber(label + ".post.Distance", expected.SelectToken("post.Distance"), actual.HeadDistancePx);
            AssertGoldenNumber(label + ".post.DeltaX", expected.SelectToken("post.DeltaX"), actual.HeadDeltaXPx);
            AssertGoldenNumber(label + ".post.DeltaY", expected.SelectToken("post.DeltaY"), actual.HeadDeltaYPx);
            AssertGoldenNumber(label + ".Mean", expected["Mean"], actual.LumaMean);
            AssertGoldenNumber(label + ".Max", expected["Max"], actual.LumaMax);
            AssertGoldenNumber(label + ".Area", expected["Area"], actual.LumaValidAreaPx);
            Assert.IsNotNull(actual.AppliedLimits, label + " 进度事件缺少生效阈值快照");
        }

        private static void AssertArchiveMatchesGolden(string label, JObject expected, TraceHoleRecord actual)
        {
            Assert.AreEqual((string)expected["Key"], actual.Key, label + " Key");
            Assert.AreEqual((string)expected["Request"], actual.Request, label + " Request");
            Assert.AreEqual((string)expected["Color"], actual.Target, label + " Target");
            Assert.AreEqual((string)expected["Before"], actual.Before, label + " Before");
            Assert.AreEqual((string)expected["After"], actual.After, label + " After");
            Assert.AreEqual((string)expected["Detail"], actual.Detail, label + " Detail");
            Assert.AreEqual((bool)expected["Pass"], actual.Pass, label + " Pass");
            AssertGoldenNumber(label + ".pre.Distance", expected.SelectToken("pre.Distance"), actual.Pre);
            AssertGoldenNumber(label + ".pre.DeltaX", expected.SelectToken("pre.DeltaX"), actual.HoleDeltaXPx);
            AssertGoldenNumber(label + ".pre.DeltaY", expected.SelectToken("pre.DeltaY"), actual.HoleDeltaYPx);
            AssertGoldenNumber(label + ".post.Distance", expected.SelectToken("post.Distance"), actual.Post);
            AssertGoldenNumber(label + ".post.DeltaX", expected.SelectToken("post.DeltaX"), actual.HeadDeltaXPx);
            AssertGoldenNumber(label + ".post.DeltaY", expected.SelectToken("post.DeltaY"), actual.HeadDeltaYPx);
            AssertGoldenNumber(label + ".Mean", expected["Mean"], actual.Mean);
            AssertGoldenNumber(label + ".Max", expected["Max"], actual.Max);
            AssertGoldenNumber(label + ".Area", expected["Area"], actual.LumaValidAreaPx);
        }

        private static void AssertProgressFiles(string traceRoot, int index, JObject expected, StationCycleProgressEvent progress, string label)
        {
            string stem = (index + 1).ToString("D4", CultureInfo.InvariantCulture) + ((bool)expected["Pass"] ? "_OK" : "_NG");
            string folder = Path.Combine(traceRoot, progress.RunFolder);
            Assert.AreEqual(stem + "_before.jpg", progress.PreAnnotatedFile, label + " PreAnnotatedFile");
            Assert.AreEqual(stem + "_before.png", progress.PreRawFile, label + " PreRawFile");
            AssertStageFiles(folder, stem + "_before", label + " 进度锁前图");
            if (string.Equals((string)expected["After"], "SKIP", StringComparison.Ordinal))
            {
                Assert.IsNull(progress.PostAnnotatedFile, label + " SKIP 后不得有后标注图");
                Assert.IsNull(progress.PostRawFile, label + " SKIP 后不得有后原图");
            }
            else
            {
                Assert.AreEqual(stem + "_after.jpg", progress.PostAnnotatedFile, label + " PostAnnotatedFile");
                Assert.AreEqual(stem + "_after.png", progress.PostRawFile, label + " PostRawFile");
                AssertStageFiles(folder, stem + "_after", label + " 进度锁后图");
            }
        }

        private static void AssertArchiveFiles(string runFolderPath, int index, JObject expected, TraceHoleRecord archived, string label)
        {
            string stem = (index + 1).ToString("D4", CultureInfo.InvariantCulture) + ((bool)expected["Pass"] ? "_OK" : "_NG");
            Assert.AreEqual(stem + "_before", archived.Left, label + " 归档锁前文件主干");
            AssertStageFiles(runFolderPath, archived.Left, label + " 归档锁前图");
            if (string.Equals((string)expected["After"], "SKIP", StringComparison.Ordinal))
            {
                Assert.IsNull(archived.Right, label + " 归档 SKIP 后不得有锁后图");
            }
            else
            {
                Assert.AreEqual(stem + "_after", archived.Right, label + " 归档锁后文件主干");
                AssertStageFiles(runFolderPath, archived.Right, label + " 归档锁后图");
            }
        }

        private static void AssertStageFiles(string folder, string stem, string label)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(stem), label + " 文件主干为空");
            string png = Path.Combine(folder, stem + ".png");
            string jpg = Path.Combine(folder, stem + ".jpg");
            Assert.IsTrue(File.Exists(png), label + " 缺少 PNG：" + png);
            Assert.IsTrue(File.Exists(jpg), label + " 缺少 JPG：" + jpg);
            Assert.IsTrue(new FileInfo(png).Length > 100, label + " PNG 过小：" + png);
            Assert.IsTrue(new FileInfo(jpg).Length > 100, label + " JPG 过小：" + jpg);
        }

        private static void AssertArchiveLimits(string label, JObject expected, TraceHoleRecord archived)
        {
            Assert.IsNotNull(archived.AppliedLimits, label + " result.json 缺少生效阈值快照");
            Assert.AreEqual(3.0, archived.AppliedLimits.PreOffsetLimitPx, label + " PreOffsetLimitPx");
            Assert.AreEqual(3.0, archived.AppliedLimits.PostOffsetLimitPx, label + " PostOffsetLimitPx");
            Assert.AreEqual(80.0, archived.AppliedLimits.BlackMeanUpperLimit, label + " BlackMeanUpperLimit");
            Assert.AreEqual(135.0, archived.AppliedLimits.SilverMeanLowerLimit, label + " SilverMeanLowerLimit");
            Assert.AreEqual(250.0, archived.AppliedLimits.GlareMaxLowerLimit, label + " GlareMaxLowerLimit");
            Assert.AreEqual(2.0, archived.AppliedLimits.EmptyHoleRadiusTolerancePx, label + " EmptyHoleRadiusTolerancePx");
            Assert.AreEqual(ExpectedColor((string)expected["Color"]), archived.AppliedLimits.TargetColor, label + " TargetColor");
        }

        private static void AssertGoldenNumber(string label, JToken expected, double? actual)
        {
            if (expected == null || expected.Type == JTokenType.Null)
            {
                Assert.IsFalse(actual.HasValue, label + " 期望 null，实际 " + (actual.HasValue ? actual.Value.ToString("R", CultureInfo.InvariantCulture) : "null"));
                return;
            }

            Assert.IsTrue(actual.HasValue, label + " 期望非空");
            double expectedValue = (double)expected;
            double error = Math.Abs(expectedValue - actual.Value);
            Assert.IsTrue(error <= GoldenTolerance,
                string.Format(CultureInfo.InvariantCulture, "{0}: expected={1:G17}, actual={2:G17}, err={3:E6}", label, expectedValue, actual.Value, error));
        }

        private static ScrewColor ExpectedColor(string text)
        {
            if (string.Equals(text, "银色", StringComparison.Ordinal))
            {
                return ScrewColor.Silver;
            }

            if (string.Equals(text, "黑色", StringComparison.Ordinal))
            {
                return ScrewColor.Black;
            }

            Assert.Fail("黄金结果包含未知钉色：" + text);
            return ScrewColor.Silver;
        }

        private static string ExpectedFailedText(GoldenSide golden)
        {
            return string.Join(", ", golden.Rows.Where(row => !(bool)row["Pass"]).Select(row => (string)row["Key"]));
        }

        private static GoldenSide LoadGoldenSide(string truthName)
        {
            string path = Path.Combine(GoldenResultsDir, truthName + ".json");
            JObject root = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
            JArray rows = (JArray)root["rows"];
            Assert.IsNotNull(rows, truthName + " 黄金结果缺少 rows");
            Assert.AreEqual(27, rows.Count, truthName + " 黄金结果孔数");
            return new GoldenSide(
                truthName,
                (string)root["product"],
                (string)root["serial"],
                (string)root["carrier"],
                rows.Cast<JObject>().ToList());
        }

        private static IsolatedCarrierPackage BuildIsolatedCarrierVy(string runDirectory)
        {
            string sourceDirectory = Path.Combine(runDirectory, "源工程 中文");
            string modelsDirectory = Path.Combine(sourceDirectory, "models");
            Directory.CreateDirectory(modelsDirectory);
            string sourceJson = Path.Combine(sourceDirectory, "双件载具.rvproj.json");
            File.Copy(Path.Combine(MigratedDir, "carrier-54.rvproj.json"), sourceJson);

            ProjectDocument<StationData> legacy = ProjectJson.ReadFile<StationData>(sourceJson);
            List<string> modelPaths = FlowNodeIdentity.WalkNodes(legacy.Flows.Single().Nodes)
                .Where(node => !string.IsNullOrWhiteSpace(node.ModelPath))
                .Select(node => node.ModelPath)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            Assert.AreEqual(2, modelPaths.Count, "carrier-54 应引用两个模板模型");

            var modelHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string modelPath in modelPaths)
            {
                string fileName = Path.GetFileName(modelPath);
                string sourceModel = Path.Combine(MigratedDir, "models", fileName);
                string targetModel = Path.Combine(modelsDirectory, fileName);
                File.Copy(sourceModel, targetModel);
                modelHashes[fileName] = Sha256Hex(File.ReadAllBytes(targetModel));
            }

            File.WriteAllBytes(Path.Combine(modelsDirectory, "未引用.shm"), new byte[] { 9, 9, 9 });
            Directory.CreateDirectory(Path.Combine(sourceDirectory, "history"));
            File.WriteAllBytes(Path.Combine(sourceDirectory, "history", "history.db"), new byte[] { 5, 5, 5 });

            ProjectDocument<StationData> upgraded = ProjectJson.ReadFile<StationData>(sourceJson);
            ProjectIdentityMigration.Upgrade(upgraded, new[] { new Station6418ProjectReferenceExtension() });
            Assert.AreEqual(3, upgraded.SchemaVersion, "升级后应为节点永久 ID 的 schemaVersion 3");
            ProjectFlow<StationData> upgradedFlow = upgraded.Flows.Single();
            List<ProjectNode> nodes = FlowNodeIdentity.WalkNodes(upgradedFlow.Nodes).ToList();
            string layoutNodeId = nodes[0].Id;
            StudioLayoutService.SetNodeLayout(upgraded, upgradedFlow, layoutNodeId, 33.5, -12.25, false);
            StudioLayoutService.SetViewport(upgraded, upgradedFlow, -4.0, 6.5, 1.35);

            string upgradedJson = Path.Combine(sourceDirectory, "升级 双件.rvproj.json");
            ProjectJson.WriteFile(upgradedJson, upgraded);

            var extensions = new IProjectPackageExtension[] { new Station6418ProjectPackageExtension() };
            string packageDirectory = Path.Combine(runDirectory, "交付 目录");
            Directory.CreateDirectory(packageDirectory);
            string packagePath = Path.Combine(packageDirectory, "双件 载具 方案.VY");
            using (var session = new ProjectSession<StationData>(PackageOptions(runDirectory), extensions))
            {
                OperationResult opened = session.Open(upgradedJson);
                Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                OperationResult saved = session.SaveAs(packagePath);
                Assert.IsTrue(saved.IsSuccess, saved.ErrorCode + " " + saved.Message);
            }

            Assert.IsTrue(File.Exists(packagePath), "未生成 .VY 工程包");
            List<string> entries = ReadZipEntryNames(packagePath);
            CollectionAssert.Contains(entries, ProjectPackageFormat.ManifestEntryName);
            CollectionAssert.Contains(entries, ProjectPackageFormat.ProjectEntryName);
            foreach (string fileName in modelHashes.Keys)
            {
                CollectionAssert.Contains(entries, "models/" + fileName);
            }

            Assert.IsFalse(entries.Any(entry => entry.Contains("未引用") || entry.Contains("history")
                || entry.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)
                || entry.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                || entry.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)),
                "工程包不得包含未引用模型、历史归档、运行清单或生产图片");
            Assert.IsTrue(entries.All(entry => entry == ProjectPackageFormat.ManifestEntryName
                || entry == ProjectPackageFormat.ProjectEntryName
                || entry.StartsWith("models/", StringComparison.Ordinal)),
                "工程包条目超出预期：" + string.Join(", ", entries));

            string packageSha = Sha256Hex(File.ReadAllBytes(packagePath));

            string isolatedDirectory = Path.Combine(runDirectory, "隔离 中文目录");
            Directory.CreateDirectory(isolatedDirectory);
            string isolatedPackagePath = Path.Combine(isolatedDirectory, "唯一 双件.VY");
            File.Copy(packagePath, isolatedPackagePath);
            Assert.AreEqual(1, Directory.GetFiles(isolatedDirectory).Length, "隔离目录必须只有单一 .VY");

            // 场景要求：源工程目录（含模型副本与工程 JSON）彻底删除，后续只能依赖隔离 .VY 与外部清单图片。
            Directory.Delete(sourceDirectory, true);
            Assert.IsFalse(Directory.Exists(sourceDirectory), "源资产副本删除失败");
            Assert.IsFalse(Directory.Exists(Path.Combine(runDirectory, "源工程 中文")));

            // 工程师会话复开验证：ID、布局、配方、模型摘要均来自单一 .VY，关闭后解包根释放。
            string extractedRoot;
            using (var session = new ProjectSession<StationData>(PackageOptions(runDirectory), extensions))
            {
                OperationResult opened = session.Open(isolatedPackagePath);
                Assert.IsTrue(opened.IsSuccess, opened.ErrorCode + " " + opened.Message);
                extractedRoot = session.ResourceRoot;
                Assert.IsTrue(session.OwnsResourceRoot, "打开 .VY 后会话必须拥有解包资源根");
                ProjectDocument<StationData> reopened = session.Document;
                Assert.AreEqual(3, reopened.SchemaVersion);
                ProjectFlow<StationData> reopenedFlow = reopened.Flows.Single();
                Assert.AreEqual(27, reopenedFlow.Station.Recipe.Points.Count, "主配方 27 孔点表必须随包保留");
                Assert.IsTrue(FlowNodeIdentity.WalkNodes(reopenedFlow.Nodes).All(node => NodeIds.IsValid(node.Id)), "节点 ID 必须保持合法");
                Assert.IsTrue(FlowNodeIdentity.WalkNodes(reopenedFlow.Nodes).Any(node => node.Id == layoutNodeId), "布局引用的节点 ID 必须保留");
                NodeLayoutEntry layout;
                Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, reopenedFlow.Name, layoutNodeId, out layout));
                Assert.AreEqual(33.5, layout.X, 1e-9);
                Assert.AreEqual(-12.25, layout.Y, 1e-9);
                ViewportLayoutEntry viewport;
                Assert.IsTrue(StudioLayoutService.TryGetViewport(reopened, reopenedFlow.Name, out viewport));
                Assert.AreEqual(-4.0, viewport.OffsetX, 1e-9);
                Assert.AreEqual(6.5, viewport.OffsetY, 1e-9);
                Assert.AreEqual(1.35, viewport.Zoom, 1e-9);

                foreach (KeyValuePair<string, string> pair in modelHashes)
                {
                    string extractedModel = Path.Combine(extractedRoot, "models", pair.Key);
                    Assert.IsTrue(File.Exists(extractedModel), "解包资源根缺少声明模型：" + pair.Key);
                    Assert.AreEqual(pair.Value, Sha256Hex(File.ReadAllBytes(extractedModel)), "解包模型摘要不一致：" + pair.Key);
                }

                Assert.IsFalse(File.Exists(Path.Combine(extractedRoot, "models", "未引用.shm")), "未引用模型不得随包");
                Assert.IsFalse(Directory.Exists(Path.Combine(extractedRoot, "history")), "历史归档不得随包");
                session.Close();
                Assert.IsFalse(Directory.Exists(extractedRoot), "会话关闭后应释放独占资源根");
            }

            Assert.AreEqual(1, Directory.GetFiles(isolatedDirectory).Length, "隔离目录中始终只能存在单一 .VY");
            return new IsolatedCarrierPackage(
                runDirectory,
                sourceDirectory,
                isolatedDirectory,
                isolatedPackagePath,
                packageSha,
                entries.ToArray());
        }

        private static ExternalPairFixtures CreateExternalPairFixtures(string runDirectory)
        {
            string externalDirectory = Path.Combine(runDirectory, "外部 双件 清单图片");
            string imagesDirectory = Path.Combine(externalDirectory, "图像");
            Directory.CreateDirectory(imagesDirectory);
            var copied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string leftManifest = WriteExternalManifest(
                Path.Combine(PairDir, "good.tsv"),
                Path.Combine(externalDirectory, "左件 清单.tsv"),
                imagesDirectory,
                copied);
            string rightManifest = WriteExternalManifest(
                Path.Combine(PairDir, "mixed.tsv"),
                Path.Combine(externalDirectory, "右件 清单.tsv"),
                imagesDirectory,
                copied);
            Assert.AreEqual(108, copied.Count, "左右两份 27 孔清单应有 108 张唯一外部图片");
            Assert.AreEqual(2, Directory.GetFiles(externalDirectory, "*.tsv").Length);
            Assert.IsFalse(ContainsIgnoreCase(File.ReadAllText(leftManifest, Encoding.UTF8), GoldenRoot),
                "左件清单必须引用外部复制图片目录，不得依赖黄金基线原路径");
            Assert.IsFalse(ContainsIgnoreCase(File.ReadAllText(rightManifest, Encoding.UTF8), GoldenRoot),
                "右件清单必须引用外部复制图片目录，不得依赖黄金基线原路径");
            return new ExternalPairFixtures(leftManifest, rightManifest, copied.Count, imagesDirectory);
        }

        private static string WriteExternalManifest(
            string sourceManifest,
            string targetManifest,
            string imagesDirectory,
            HashSet<string> copied)
        {
            string[] lines = File.ReadAllLines(sourceManifest, Encoding.UTF8);
            Assert.IsTrue(lines.Length > 1, "源清单为空：" + sourceManifest);
            var output = new List<string>(lines.Length) { lines[0] };
            for (int index = 1; index < lines.Length; index++)
            {
                string[] columns = lines[index].Split('\t');
                Assert.AreEqual(7, columns.Length, "源清单列数不符：" + sourceManifest + " 第 " + index + " 行");
                columns[5] = CopyExternalImage(columns[5], imagesDirectory, copied);
                columns[6] = CopyExternalImage(columns[6], imagesDirectory, copied);
                output.Add(string.Join("\t", columns));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetManifest));
            File.WriteAllLines(targetManifest, output, new UTF8Encoding(false));
            return Path.GetFullPath(targetManifest);
        }

        private static string CopyExternalImage(string originalPath, string imagesDirectory, HashSet<string> copied)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(originalPath), "清单图像路径为空");
            string source = originalPath;
            if (!File.Exists(source))
            {
                Assert.Fail("源清单引用的图像不存在：" + originalPath);
            }

            string fileName = Path.GetFileName(source);
            string target = Path.Combine(imagesDirectory, fileName);
            if (copied.Add(fileName))
            {
                File.Copy(source, target, false);
            }
            else
            {
                Assert.IsTrue(File.Exists(target), "外部图像重复登记但目标缺失：" + target);
            }

            return "图像\\" + fileName;
        }

        private static VyPackageOptions PackageOptions(string workDirectory)
        {
            return new VyPackageOptions { WorkRootDirectory = Path.Combine(workDirectory, "vy-work") };
        }

        private static void AssertPathEqual(string expected, string actual, string message)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(expected), message + " 期望路径为空");
            Assert.IsFalse(string.IsNullOrWhiteSpace(actual), message + " 实际路径为空");
            Assert.IsTrue(
                string.Equals(Path.GetFullPath(expected), Path.GetFullPath(actual), StringComparison.OrdinalIgnoreCase),
                message + "，期望=" + expected + "，实际=" + actual);
        }

        private static bool ContainsIgnoreCase(string text, string value)
        {
            return !string.IsNullOrEmpty(text)
                && !string.IsNullOrEmpty(value)
                && text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static List<string> ReadZipEntryNames(string packagePath)
        {
            using (var stream = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                return archive.Entries.Select(entry => entry.FullName).ToList();
            }
        }

        private static string Sha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes ?? Array.Empty<byte>());
                var builder = new StringBuilder(hash.Length * 2);
                foreach (byte value in hash)
                {
                    builder.Append(value.ToString("X2", CultureInfo.InvariantCulture));
                }

                return builder.ToString();
            }
        }

        private static string NewRunDirectory(string prefix)
        {
            string directory = Path.Combine(
                EvidenceRoot,
                prefix + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(directory);
            return directory;
        }

        private static void WriteJson(string path, JObject content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content.ToString(Formatting.Indented), new UTF8Encoding(false));
        }

        private static void CaptureWindowPng(MainWindow host, string path, string label)
        {
            host.UpdateLayout();
            var root = (FrameworkElement)host.Content;
            Assert.IsNotNull(root, label + " 窗口缺少内容根");
            double hostWidth = host.ActualWidth > 0 ? host.ActualWidth : host.Width;
            double hostHeight = host.ActualHeight > 0 ? host.ActualHeight : host.Height;
            Assert.IsTrue(hostWidth >= 1000 && hostHeight >= 600, label + " 窗口尺寸异常：" + hostWidth + "x" + hostHeight);
            int width = (int)Math.Round(hostWidth);
            int height = (int)Math.Round(hostHeight);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            // 仅渲染本测试离屏窗口自身的视觉树，不调用桌面抓屏，不读取或覆盖用户已有窗口。
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.SlateGray, null, new Rect(0, 0, host.ActualWidth, host.ActualHeight));
                double side = (host.ActualWidth - root.ActualWidth) / 2;
                var brush = new VisualBrush(root)
                {
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(root.RenderSize)
                };
                dc.DrawRectangle(brush, null, new Rect(
                    side,
                    host.ActualHeight - root.ActualHeight - side,
                    root.ActualWidth,
                    root.ActualHeight));
            }

            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (FileStream file = File.Create(path))
            {
                encoder.Save(file);
            }

            Assert.IsTrue(File.Exists(path), label + " 截图未写入：" + path);
            Assert.IsTrue(new FileInfo(path).Length > 1024, label + " 截图文件过小：" + path);
        }

        private static void AssertPngNonBlank(string path, string label)
        {
            using (FileStream stream = File.OpenRead(path))
            {
                BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Assert.AreEqual(1, decoder.Frames.Count, label + " 帧数");
                BitmapSource frame = decoder.Frames[0];
                Assert.IsTrue(frame.PixelWidth >= 1000 && frame.PixelHeight >= 600, label + " 分辨率异常：" + frame.PixelWidth + "x" + frame.PixelHeight);
                var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                int stride = converted.PixelWidth * 4;
                byte[] pixels = new byte[stride * converted.PixelHeight];
                converted.CopyPixels(pixels, stride, 0);
                var distinct = new HashSet<int>();
                for (int offset = 0; offset < pixels.Length && distinct.Count < 32; offset += 4)
                {
                    int color = (pixels[offset] << 24) | (pixels[offset + 1] << 16) | (pixels[offset + 2] << 8) | pixels[offset + 3];
                    distinct.Add(color);
                }

                Assert.IsTrue(distinct.Count >= 16, label + " 画面疑似空白，仅 " + distinct.Count + " 种颜色");
            }
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            if (parent == null)
            {
                yield break;
            }

            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int index = 0; index < count; index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (DependencyObject descendant in Descendants(child))
                {
                    yield return descendant;
                }
            }
        }

        private static async Task<bool> WaitUntilAsync(Func<bool> ready, int timeoutMs)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                if (timer.ElapsedMilliseconds >= timeoutMs)
                {
                    return ready();
                }

                await Task.Delay(20);
            }

            return true;
        }

        private static async Task UntilAsync(Func<bool> ready, string label, int timeoutMs)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                Assert.IsTrue(timer.ElapsedMilliseconds < timeoutMs,
                    "等待超时（" + timeoutMs + " ms）：" + label);
                await Task.Delay(20);
            }
        }

        private sealed class GoldenSide
        {
            public GoldenSide(string name, string product, string serial, string carrier, List<JObject> rows)
            {
                Name = name;
                Product = product;
                Serial = serial;
                Carrier = carrier;
                Rows = rows;
            }

            public string Name { get; }

            public string Product { get; }

            public string Serial { get; }

            public string Carrier { get; }

            public List<JObject> Rows { get; }
        }

        private sealed class IsolatedCarrierPackage
        {
            public IsolatedCarrierPackage(
                string runDirectory,
                string sourceDirectory,
                string isolatedDirectory,
                string isolatedPackagePath,
                string packageSha256,
                string[] packageEntries)
            {
                RunDirectory = runDirectory;
                SourceDirectory = sourceDirectory;
                IsolatedDirectory = isolatedDirectory;
                IsolatedPackagePath = isolatedPackagePath;
                PackageSha256 = packageSha256;
                PackageEntries = packageEntries;
            }

            public string RunDirectory { get; }

            public string SourceDirectory { get; }

            public string IsolatedDirectory { get; }

            public string IsolatedPackagePath { get; }

            public string PackageSha256 { get; }

            public string[] PackageEntries { get; }
        }

        private sealed class ExternalPairFixtures
        {
            public ExternalPairFixtures(string leftManifestPath, string rightManifestPath, int copiedImageCount, string imagesDirectory)
            {
                LeftManifestPath = leftManifestPath;
                RightManifestPath = rightManifestPath;
                CopiedImageCount = copiedImageCount;
                ImagesDirectory = imagesDirectory;
            }

            public string LeftManifestPath { get; }

            public string RightManifestPath { get; }

            public int CopiedImageCount { get; }

            public string ImagesDirectory { get; }
        }
    }
}
