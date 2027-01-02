using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Flow;
using Veyora.Platform.Projects;
using Veyora.Studio.B1b.Tests;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.StudioB1b.Verification
{
    /// <summary>12 次工程重载压测的汇总结果（含遥测证据路径、门禁结果与收尾清理核对值）。</summary>
    internal sealed class StudioReloadStressSummary
    {
        /// <summary>实际完成的被测轮次数。</summary>
        public int CompletedCycles { get; set; }

        /// <summary>本次压测全部采样点（基线 + 逐轮 + 收尾）。</summary>
        public IReadOnlyList<StudioResourceSample> Samples { get; set; }

        /// <summary>G-08 资源门禁评估结果。</summary>
        public StudioTelemetryGateResult GateResult { get; set; }

        /// <summary>遥测 CSV 证据路径。</summary>
        public string TelemetryCsvPath { get; set; }

        /// <summary>遥测 JSON 证据路径。</summary>
        public string TelemetryJsonPath { get; set; }

        /// <summary>压测收尾后仍残留的 .VY 解压资源根数量（期望 0）。</summary>
        public int RemainingExtractionRootCount { get; set; }

        /// <summary>压测收尾后仍活跃的 HALCON 守卫数（期望 0）。</summary>
        public int FinalActiveGuards { get; set; }
    }

    /// <summary>
    /// B-1 出关验证基座：12 次连续工程重载压测。
    /// 基于真实 <see cref="StudioProjectSessionGateway"/> + <see cref="StudioWindowViewModel"/>：
    /// 连续 12 次把验收线 A 合成工程 .VY 重新载入同一工作台（打开新包时旧会话与解压资源根必须释放）→
    /// 切换流程页签 → 释放并 GC 采样 WorkingSet/PrivateMemory/句柄/GDI/USER/ActiveGuards →
    /// 落盘 CSV/JSON 到本次 StudioTestEnv.RunRoot 并执行 G-08 量化门禁断言。
    /// 预留 <c>onCycleAction</c> 钩子，总装步可一键在其内接入真实流程运行与画布帧显示。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class StudioReloadStressTests
    {
        private const int ExpectedAcceptanceTopLevelNodes = 5;
        private const int ExpectedAuxiliaryFlowNodes = 1;

        /// <summary>
        /// 无窗口基线压测：连续 12 次重载验收线 A 工程 .VY 并切换流程页签，
        /// 断言解压资源根逐轮保持 1→0、收尾活跃守卫归零，并输出 reload-telemetry.csv/json 证据。
        /// </summary>
        [TestMethod]
        public async Task TwelveReloadCycles_HeadlessOpenSwitchClose_EmitsTelemetryAndPassesGates()
        {
            StudioReloadStressSummary summary = await RunReloadStressAsync("reload-telemetry", null);

            Assert.AreEqual(StudioResourceTelemetry.ReloadCycleCount, summary.CompletedCycles);
            Assert.AreEqual(0, summary.RemainingExtractionRootCount, "重载压测收尾后解压资源根必须清零");
            Assert.AreEqual(0, summary.FinalActiveGuards, "重载压测收尾后活跃 HALCON 守卫必须清零");
            Assert.IsNotNull(summary.GateResult);
            Assert.IsTrue(summary.GateResult.Passed, "重载压测资源门禁未通过：" + string.Join("；", summary.GateResult.Failures));

            AssertTelemetryArtifacts(summary, "reload-telemetry");
        }

        /// <summary>
        /// 钩子接线压测：确认预留的 <c>onCycleAction</c> 在全部 12 轮均被调用且拿到已打开验收线 A 工程的 ViewModel，
        /// 供总装步在其内一键接入真实运行与画布帧显示。
        /// </summary>
        [TestMethod]
        public async Task TwelveReloadCycles_WithCycleHook_InvokesHookEveryCycleWithOpenedProject()
        {
            int hookInvocations = 0;
            StudioReloadStressSummary summary = await RunReloadStressAsync(
                "reload-telemetry-hook",
                vm =>
                {
                    hookInvocations++;
                    Assert.IsTrue(vm.HasProject, "钩子调用时工程必须已打开");
                    Assert.AreEqual(2, vm.Flows.Count, "钩子调用时工程必须包含 2 个流程");
                    Assert.AreEqual(ExpectedAcceptanceTopLevelNodes, vm.Nodes.Count, "钩子调用时顶层节点数必须为验收线 A 的 5 个算子");
                    Assert.IsFalse(vm.IsDirty, "刚打开的重载工程不应为脏状态");
                    Assert.IsNull(vm.SelectedNode, "重载后不应残留上一轮选中节点");
                    return Task.CompletedTask;
                });

            Assert.AreEqual(StudioResourceTelemetry.ReloadCycleCount, hookInvocations, "钩子必须在每轮重载后都执行一次");
            Assert.IsTrue(summary.GateResult.Passed, "重载压测资源门禁未通过：" + string.Join("；", summary.GateResult.Failures));
            AssertTelemetryArtifacts(summary, "reload-telemetry-hook");
        }

        /// <summary>
        /// 门禁评估器自检：确认守卫泄漏、GDI/USER 增量超限、后 6 轮句柄净增超限都会被判为未通过，
        /// 避免门禁断言出现“假绿灯”。
        /// </summary>
        [TestMethod]
        public void TelemetryGateEvaluator_FlagsGuardLeakAndResourceGrowth()
        {
            List<StudioResourceSample> healthy = BuildSyntheticSamples(12, 0, 0, 0);
            StudioTelemetryGateResult healthyResult = StudioResourceTelemetry.EvaluateGates(healthy, 12);
            Assert.IsTrue(healthyResult.Passed, "健康样本应通过门禁：" + string.Join("；", healthyResult.Failures));
            Assert.IsTrue(healthyResult.ActiveGuardsAllZero);
            Assert.AreEqual(0, healthyResult.GdiDelta);
            Assert.AreEqual(0, healthyResult.UserDelta);
            Assert.AreEqual(0, healthyResult.TailHandleNetIncrease);

            List<StudioResourceSample> guardLeak = BuildSyntheticSamples(12, 0, 0, 0);
            guardLeak[5].ActiveGuards = 1;
            StudioTelemetryGateResult guardResult = StudioResourceTelemetry.EvaluateGates(guardLeak, 12);
            Assert.IsFalse(guardResult.Passed, "任一轮残留活跃守卫都必须判失败");
            Assert.IsFalse(guardResult.ActiveGuardsAllZero);

            List<StudioResourceSample> gdiGrowth = BuildSyntheticSamples(12, 6, 0, 0);
            StudioTelemetryGateResult gdiResult = StudioResourceTelemetry.EvaluateGates(gdiGrowth, 12);
            Assert.IsFalse(gdiResult.Passed, "GDI 增量超过 5 必须判失败");
            Assert.AreEqual(6, gdiResult.GdiDelta);

            List<StudioResourceSample> userGrowth = BuildSyntheticSamples(12, 0, 6, 0);
            StudioTelemetryGateResult userResult = StudioResourceTelemetry.EvaluateGates(userGrowth, 12);
            Assert.IsFalse(userResult.Passed, "USER 增量超过 5 必须判失败");
            Assert.AreEqual(6, userResult.UserDelta);

            List<StudioResourceSample> handleGrowth = BuildSyntheticSamples(12, 0, 0, 11);
            StudioTelemetryGateResult handleResult = StudioResourceTelemetry.EvaluateGates(handleGrowth, 12);
            Assert.IsFalse(handleResult.Passed, "后 6 轮进程句柄净增超过 10 必须判失败");
            Assert.AreEqual(11, handleResult.TailHandleNetIncrease);
            Assert.AreEqual(6, handleResult.TailStartCycle);

            List<StudioResourceSample> warmupOnlyGdi = BuildSyntheticSamples(12, 0, 0, 0);
            warmupOnlyGdi[0].GdiObjectCount += 50;
            warmupOnlyGdi[1].GdiObjectCount += 50;
            StudioTelemetryGateResult warmupResult = StudioResourceTelemetry.EvaluateGates(warmupOnlyGdi, 12);
            Assert.IsTrue(warmupResult.Passed, "第 1 轮预热基线内的 GDI 初始分配不应算作泄漏增量：" + string.Join("；", warmupResult.Failures));
        }

        /// <summary>
        /// 执行连续工程重载压测并输出遥测证据；总装步可在 <paramref name="onCycleAction"/> 内接入真实运行与画布帧显示。
        /// </summary>
        /// <param name="reportBaseName">本次遥测 CSV/JSON 基础文件名（落在 StudioTestEnv.RunRoot 下）。</param>
        /// <param name="onCycleAction">每轮打开 .VY 后、切换流程前执行的可选钩子；为 null 时仅执行工作台重载与流程切换。</param>
        /// <param name="activeGuardsProvider">可选活跃 HALCON 守卫计数提供器（总装步接入运行会话后可注入守卫跟踪服务）。</param>
        /// <param name="cycleCount">被测轮次数，默认 12。</param>
        internal static async Task<StudioReloadStressSummary> RunReloadStressAsync(
            string reportBaseName,
            Func<StudioWindowViewModel, Task> onCycleAction = null,
            Func<int> activeGuardsProvider = null,
            int cycleCount = StudioResourceTelemetry.ReloadCycleCount)
        {
            if (cycleCount <= StudioResourceTelemetry.TailWindowRounds)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(cycleCount),
                    "重载压测轮次数必须大于尾部窗口轮数 " + StudioResourceTelemetry.TailWindowRounds + "。");
            }

            IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
            string workDirectory = StudioTestEnv.CreateTempDirectory("reload-stress");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            try
            {
                string vyPath = Path.Combine(workDirectory, "project", "B1ExitReloadStress.VY");
                Directory.CreateDirectory(Path.GetDirectoryName(vyPath));
                string seedVyWorkRoot = Path.Combine(workDirectory, "seed-vy-work");
                string vyWorkRoot = Path.Combine(workDirectory, "vy-work");
                var samples = new List<StudioResourceSample>();
                int remainingExtractionRoots;
                int finalActiveGuards;

                using (var fixture = new B1ExitSyntheticFixture())
                {
                    using (var seedGateway = new StudioProjectSessionGateway(new VyPackageOptions { WorkRootDirectory = seedVyWorkRoot }))
                    {
                        StudioProjectSessionData seedSession = fixture.CreateGatewaySession(seedGateway, true);
                        seedGateway.Save(seedSession, vyPath);
                    }

                    Assert.IsTrue(File.Exists(vyPath), "重载压测 .VY 工程包未成功生成：" + vyPath);
                    Assert.AreEqual(0, CountExtractionRoots(seedVyWorkRoot), "种子 .VY 保存后临时解压资源根必须已释放");

                    gateway = new StudioProjectSessionGateway(new VyPackageOptions { WorkRootDirectory = vyWorkRoot });
                    var dialogs = new FakeDialogService();
                    vm = new StudioWindowViewModel(gateway, dialogs, descriptors);

                    samples.Add(StudioResourceTelemetry.Sample(0, "baseline", ResolveGuards(activeGuardsProvider), 0.0));

                    for (int cycle = 1; cycle <= cycleCount; cycle++)
                    {
                        var watch = Stopwatch.StartNew();
                        dialogs.OpenPaths.Enqueue(vyPath);
                        vm.OpenProjectCommand.Execute(null);

                        Assert.IsTrue(
                            vm.HasProject,
                            "第 " + cycle + " 轮重载 .VY 失败：" + string.Join(" | ", dialogs.ErrorMessages));
                        Assert.AreEqual(2, vm.Flows.Count, "第 " + cycle + " 轮重载后流程数不符");
                        Assert.AreEqual(ExpectedAcceptanceTopLevelNodes, vm.Nodes.Count, "第 " + cycle + " 轮重载后顶层节点数不符");
                        Assert.IsFalse(vm.IsDirty, "第 " + cycle + " 轮刚打开的工程不应为脏状态");
                        Assert.AreEqual(
                            1,
                            CountExtractionRoots(vyWorkRoot),
                            "第 " + cycle + " 轮重载后必须只保留当前会话 1 个解压资源根（上一轮旧资源根需已释放）");

                        if (onCycleAction != null)
                        {
                            await onCycleAction(vm);
                        }

                        vm.SelectFlowCommand.Execute(vm.Flows[1]);
                        Assert.AreEqual(ExpectedAuxiliaryFlowNodes, vm.Nodes.Count, "第 " + cycle + " 轮切换到辅助流程后节点数不符");
                        vm.SelectFlowCommand.Execute(vm.Flows[0]);
                        Assert.AreEqual(ExpectedAcceptanceTopLevelNodes, vm.Nodes.Count, "第 " + cycle + " 轮切回验收线 A 流程后节点数不符");

                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        watch.Stop();
                        samples.Add(StudioResourceTelemetry.Sample(
                            cycle,
                            "post-cycle",
                            ResolveGuards(activeGuardsProvider),
                            watch.Elapsed.TotalMilliseconds));
                    }
                }

                // 关闭最后一个工程会话（释放最后一个解压资源根），并释放工作台资源引用后做收尾采样。
                DisposeViewModelIfSupported(vm);
                vm = null;
                gateway.Dispose();
                gateway = null;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                remainingExtractionRoots = CountExtractionRoots(vyWorkRoot);
                finalActiveGuards = ResolveGuards(activeGuardsProvider);
                samples.Add(StudioResourceTelemetry.Sample(cycleCount + 1, "post-close", finalActiveGuards, 0.0));

                Assert.AreEqual(0, remainingExtractionRoots, "重载压测收尾后 .VY 解压资源根必须清零");
                Assert.AreEqual(0, finalActiveGuards, "重载压测收尾后活跃 HALCON 守卫必须为 0");

                StudioTelemetryGateResult gateResult = StudioResourceTelemetry.EvaluateGates(samples, cycleCount);
                StudioTelemetryArtifacts artifacts = StudioResourceTelemetry.WriteReport(reportBaseName, samples, gateResult);
                StudioResourceTelemetry.AssertGates(samples, cycleCount);

                return new StudioReloadStressSummary
                {
                    CompletedCycles = cycleCount,
                    Samples = samples.AsReadOnly(),
                    GateResult = gateResult,
                    TelemetryCsvPath = artifacts.CsvPath,
                    TelemetryJsonPath = artifacts.JsonPath,
                    RemainingExtractionRootCount = remainingExtractionRoots,
                    FinalActiveGuards = finalActiveGuards
                };
            }
            finally
            {
                DisposeViewModelIfSupported(vm);
                if (gateway != null)
                {
                    gateway.Dispose();
                }

                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        private static void AssertTelemetryArtifacts(StudioReloadStressSummary summary, string expectedBaseName)
        {
            Assert.IsTrue(File.Exists(summary.TelemetryCsvPath), "缺少遥测 CSV 证据：" + summary.TelemetryCsvPath);
            Assert.IsTrue(File.Exists(summary.TelemetryJsonPath), "缺少遥测 JSON 证据：" + summary.TelemetryJsonPath);
            string runRoot = StudioTestEnv.RunRoot;
            Assert.IsTrue(
                summary.TelemetryCsvPath.StartsWith(runRoot + "\\", StringComparison.OrdinalIgnoreCase),
                "遥测 CSV 必须位于本次运行根下：" + summary.TelemetryCsvPath);
            Assert.IsTrue(
                summary.TelemetryJsonPath.StartsWith(runRoot + "\\", StringComparison.OrdinalIgnoreCase),
                "遥测 JSON 必须位于本次运行根下：" + summary.TelemetryJsonPath);
            Assert.AreEqual(expectedBaseName + ".csv", Path.GetFileName(summary.TelemetryCsvPath));
            Assert.AreEqual(expectedBaseName + ".json", Path.GetFileName(summary.TelemetryJsonPath));

            string[] csvLines = File.ReadAllLines(summary.TelemetryCsvPath);
            Assert.AreEqual(
                StudioResourceTelemetry.ReloadCycleCount + 3,
                csvLines.Length,
                "CSV 应包含 1 行表头 + 基线 + 12 轮逐轮采样 + 1 行收尾采样");
            StringAssert.Contains(File.ReadAllText(summary.TelemetryJsonPath), "\"passed\": true");
        }

        private static List<StudioResourceSample> BuildSyntheticSamples(
            int cycleCount,
            int gdiGrowth,
            int userGrowth,
            int tailHandleGrowth)
        {
            var samples = new List<StudioResourceSample>
            {
                new StudioResourceSample
                {
                    Cycle = 0,
                    Phase = "baseline",
                    Timestamp = DateTimeOffset.Now,
                    WorkingSetBytes = 100L * 1024 * 1024,
                    PrivateMemoryBytes = 80L * 1024 * 1024,
                    ManagedHeapBytes = 10L * 1024 * 1024,
                    HandleCount = 1000,
                    GdiObjectCount = 20,
                    UserObjectCount = 40,
                    ActiveGuards = 0
                }
            };

            int tailStart = cycleCount - StudioResourceTelemetry.TailWindowRounds;
            for (int cycle = 1; cycle <= cycleCount; cycle++)
            {
                int gdi = 20 + (cycle == 1 ? 0 : gdiGrowth);
                int user = 40 + (cycle == 1 ? 0 : userGrowth);
                int handle = 1000 + (cycle > tailStart ? tailHandleGrowth : 0);
                samples.Add(new StudioResourceSample
                {
                    Cycle = cycle,
                    Phase = "post-cycle",
                    Timestamp = DateTimeOffset.Now,
                    WorkingSetBytes = 100L * 1024 * 1024,
                    PrivateMemoryBytes = 80L * 1024 * 1024,
                    ManagedHeapBytes = 10L * 1024 * 1024,
                    HandleCount = handle,
                    GdiObjectCount = gdi,
                    UserObjectCount = user,
                    ActiveGuards = 0,
                    CycleElapsedMs = 1.0
                });
            }

            return samples;
        }

        private static int CountExtractionRoots(string vyWorkRoot)
        {
            if (string.IsNullOrWhiteSpace(vyWorkRoot) || !Directory.Exists(vyWorkRoot))
            {
                return 0;
            }

            return Directory.GetDirectories(vyWorkRoot).Length;
        }

        private static int ResolveGuards(Func<int> activeGuardsProvider)
        {
            return activeGuardsProvider == null ? 0 : activeGuardsProvider();
        }

        /// <summary>
        /// 若总装步为 ViewModel 补齐了 IDisposable（释放运行会话/帧快照），在此统一触发；
        /// 基线阶段 ViewModel 尚未实现 IDisposable 时安全跳过。
        /// </summary>
        private static void DisposeViewModelIfSupported(StudioWindowViewModel vm)
        {
            if (vm == null)
            {
                return;
            }

            object boxed = vm;
            IDisposable disposable = boxed as IDisposable;
            if (disposable != null)
            {
                disposable.Dispose();
            }
        }
    }
}
