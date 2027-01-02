using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Platform.FlowAdapters;
using Veyora.Platform.Projects;
using Veyora.Studio.B1b.Tests;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Media;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;
using Veyora.StudioB1b.Media;
using Veyora.StudioB1b.Verification;

namespace Veyora.StudioB1b.Remediation
{
    /// <summary>
    /// B-1d 复核后 2 处极小并发边界回归测试：
    /// 1) 关闭排空/放行排队期间冻结外部新运行与新工程 I/O，二次关闭回调复查状态变化并撤销放行、重走安全排空与保存确认，取消后恢复接单；
    /// 2) 捕获帧成功后 DataBus.ResetCycle 自身抛错时，已捕获的原始帧仍被确定性释放且 ActiveGuards == 0。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class StudioB1dMicrofixTests
    {
        private const double HostWidth = 900.0;
        private const double HostHeight = 640.0;
        private const string ResetCycleFailureMessage = "模拟 DataBus.ResetCycle 自身抛错";

        #region 1. 关闭边界：冻结新运行/新 I/O + 二次关闭复查 + 取消恢复

        [TestMethod, Timeout(120000)]
        public async Task CloseBoundary_FreezesNewRunAndProjectIo_RechecksQueuedClose_AndRecoversAfterCancel()
        {
            // ---------- 阶段 A：视图模型层关闭冻结、超时中止与取消恢复 ----------
            string workDirectory = StudioTestEnv.CreateTempDirectory("microfix-close-freeze");
            StudioProjectSessionGateway gateway = null;
            StudioWindowViewModel vm = null;
            GatedCloseDebugSession session = null;
            try
            {
                IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                var dropService = new ToolNodeCreationService(descriptors);
                var dialogs = new FakeDialogService();
                session = new GatedCloseDebugSession();
                gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                vm = new StudioWindowViewModel(gateway, dialogs, descriptors, session);
                vm.NewProject();
                DropAndApply(vm, dropService, ToolTypeIds.DataCompute, 0);
                session.ForceRunning = true;
                session.GateDrain = true;
                Assert.IsTrue(vm.IsDirty, "新建并拖入节点后工程应为脏状态");
                Assert.IsTrue(vm.HasPendingWork, "替身会话报告在途运行时必须判定为存在待收敛工作");

                Task<bool> timedOutClose = vm.TryCloseAsync();
                Assert.IsTrue(vm.IsClosing, "进入异步关闭流程后应立即置位关闭冻结");
                Assert.IsFalse(vm.CanRunFlow, "关闭冻结期间不得允许发起运行");
                Assert.IsFalse(vm.RunFlowCommand.CanExecute(null), "关闭冻结期间运行命令必须禁用");
                Assert.IsFalse(vm.NewProjectCommand.CanExecute(null), "关闭冻结期间新建命令必须禁用");
                Assert.IsFalse(vm.OpenProjectCommand.CanExecute(null), "关闭冻结期间打开命令必须禁用");
                Assert.IsFalse(vm.ImportLegacyProjectCommand.CanExecute(null), "关闭冻结期间导入命令必须禁用");
                Assert.IsFalse(vm.SaveCommand.CanExecute(null), "关闭冻结期间保存命令必须禁用");
                Assert.IsFalse(vm.SaveAsCommand.CanExecute(null), "关闭冻结期间另存命令必须禁用");

                int openDialogBefore = dialogs.OpenDialogRequests;
                int importDialogBefore = dialogs.ImportDialogRequests;
                int saveAsBefore = dialogs.SaveAsRequests.Count;
                int saveChoiceBefore = dialogs.SaveChangesRequests.Count;
                StudioProjectSessionData sessionBefore = vm.Session;
                int flowCountBefore = vm.Flows.Count;

                Assert.IsNull(await vm.RunFlowAsync(), "关闭排空期间新运行请求必须被冻结拒绝");
                Assert.AreEqual(0, session.RunAttempts, "关闭冻结期间不得触达底层运行会话");
                StringAssert.Contains(vm.StatusMessage, "窗口正在关闭");
                Assert.AreEqual(StudioWindowViewModel.SaveOutcome.Failed, await vm.SaveAsync(), "关闭冻结期间异步保存入口必须拒绝");
                Assert.AreEqual(StudioWindowViewModel.SaveOutcome.Failed, await vm.SaveAsAsync(), "关闭冻结期间异步另存入口必须拒绝");
                await vm.OpenProjectAsync();
                await vm.ImportLegacyProjectAsync();
                await vm.NewProjectAsync();
                vm.NewProject();
                vm.OpenProject();
                vm.ImportLegacyProject();
                vm.Save();
                vm.SaveAs();

                Assert.AreEqual(openDialogBefore, dialogs.OpenDialogRequests, "关闭冻结期间不得弹出打开对话框");
                Assert.AreEqual(importDialogBefore, dialogs.ImportDialogRequests, "关闭冻结期间不得弹出导入对话框");
                Assert.AreEqual(saveAsBefore, dialogs.SaveAsRequests.Count, "关闭冻结期间不得弹出另存对话框");
                Assert.AreEqual(saveChoiceBefore, dialogs.SaveChangesRequests.Count, "关闭冻结期间不得触发未保存询问");
                Assert.AreSame(sessionBefore, vm.Session, "关闭冻结期间不得切换工程会话");
                Assert.AreEqual(flowCountBefore, vm.Flows.Count, "关闭冻结期间不得新建工程或流程");

                // 排空超时（返回 false）：暂不放行关闭，并在 finally 复位冻结标记。
                TaskCompletionSource<bool> firstGate = session.CurrentDrainGate;
                Assert.IsNotNull(firstGate, "关闭排空应先请求在途运行排空");
                firstGate.TrySetResult(false);
                Assert.IsFalse(await timedOutClose, "排空超时必须暂不放行关闭");
                Assert.IsFalse(vm.IsClosing, "排空超时中止关闭后必须复位关闭冻结");
                Assert.IsTrue(vm.RunFlowCommand.CanExecute(null), "排空中止后应恢复可接单（运行命令）");
                Assert.IsTrue(vm.NewProjectCommand.CanExecute(null), "排空中止后应恢复可接单（新建命令）");
                Assert.IsTrue(vm.SaveCommand.CanExecute(null), "排空中止后应恢复可接单（保存命令）");

                session.ForceRunning = false;
                Task<StudioRunHistoryEntry> resumedRun = vm.RunFlowAsync();
                Assert.IsTrue(vm.IsRunning, "排空中止后应可重新发起运行");
                session.CompletePendingRun();
                Assert.IsNull(await AwaitBounded(resumedRun, 5000, "恢复运行应正常收尾"), "替身返回空结果时运行应返回 null");
                Assert.IsFalse(vm.IsRunning, "恢复运行结束后应退出运行态");

                // 排空成功但用户取消关闭：finally 必须复位冻结，恢复可接单。
                session.ForceRunning = true;
                dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Cancel);
                Task<bool> canceledClose = vm.TryCloseAsync();
                Assert.IsTrue(vm.IsClosing, "第二次进入关闭流程应重新置位关闭冻结");
                TaskCompletionSource<bool> secondGate = session.CurrentDrainGate;
                Assert.IsNotNull(secondGate, "第二次关闭排空应再次请求在途运行排空");
                secondGate.TrySetResult(true);
                Assert.IsFalse(await canceledClose, "用户取消关闭不得放行");
                Assert.AreEqual(1, dialogs.SaveChangesRequests.Count, "排空成功后应进入未保存确认（内部确认路径不被冻结）");
                Assert.IsFalse(vm.IsClosing, "取消关闭后必须复位关闭冻结");
                StringAssert.Contains(vm.StatusMessage, "已取消关闭");
                Assert.IsTrue(vm.RunFlowCommand.CanExecute(null), "取消关闭后应恢复可接单（运行命令）");

                session.ForceRunning = false;
                Task<StudioRunHistoryEntry> resumedAfterCancel = vm.RunFlowAsync();
                Assert.IsTrue(vm.IsRunning, "取消关闭后应可重新发起运行");
                session.CompletePendingRun();
                Assert.IsNull(await AwaitBounded(resumedAfterCancel, 5000, "取消关闭后的恢复运行应正常收尾"));
                Assert.IsFalse(vm.IsRunning, "取消关闭后的恢复运行结束后应退出运行态");
            }
            finally
            {
                if (session != null)
                {
                    session.GateDrain = false;
                }

                if (vm != null)
                {
                    vm.Dispose();
                }

                if (gateway != null)
                {
                    gateway.Dispose();
                }

                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }

            // ---------- 阶段 B：主窗口二次关闭排队期间的新任务冻结与状态复查 ----------
            StudioStaHelper.Run(() =>
            {
                string windowWorkDirectory = StudioTestEnv.CreateTempDirectory("microfix-close-queued-recheck");
                var dialogs = new FakeDialogService();
                StudioProjectSessionGateway windowGateway = null;
                StudioWindowViewModel windowVm = null;
                MainWindow window = null;
                try
                {
                    IReadOnlyList<VisionToolDescriptor> descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                    var dropService = new ToolNodeCreationService(descriptors);
                    var windowSession = new SynchronousDrainDebugSession { ForceRunning = true };
                    windowGateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(windowWorkDirectory));
                    windowVm = new StudioWindowViewModel(windowGateway, dialogs, descriptors, windowSession);
                    windowVm.NewProject();
                    Assert.IsFalse(windowVm.IsDirty, "刚新建的工程应为干净状态");
                    // 新建工程的前置排空已收敛一次；重新置位在途运行以模拟关闭前仍有在途工作。
                    windowSession.ForceRunning = true;
                    Assert.IsTrue(windowVm.HasPendingWork, "替身会话报告在途运行时关闭必须先走异步排空路径");

                    window = new MainWindow(windowVm, dropService)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -4000,
                        Top = -3000,
                        Width = 1280,
                        Height = 800,
                        ShowInTaskbar = false,
                        ShowActivated = false
                    };
                    window.Show();
                    StudioStaHelper.Pump(window);

                    var dispatcher = Dispatcher.CurrentDispatcher;
                    var unhandled = new List<Exception>();
                    DispatcherUnhandledExceptionEventHandler tracker = (s, args) =>
                    {
                        unhandled.Add(args.Exception);
                        args.Handled = true;
                    };
                    dispatcher.UnhandledException += tracker;
                    try
                    {
                        // 第一次关闭：同步排空放行，二次关闭进入 Dispatcher 队列；回调执行前窗口保持可见且冻结保持置位。
                        window.Close();
                        Assert.IsTrue(window.IsVisible, "首次 Closing 应先取消并由调度器延后二次关闭");
                        Assert.IsTrue(windowVm.IsClosing, "排空放行后至二次关闭回调执行前必须保持关闭冻结");
                        Assert.IsTrue(windowVm.IsCloseApprovalStillValid(), "刚放行且无变化时关闭复查应判定快照仍一致");

                        // 排队窗口内尝试插入新运行与新工程 I/O：必须被关闭冻结拦截且不触达底层资源。
                        int openDialogBefore = dialogs.OpenDialogRequests;
                        int importDialogBefore = dialogs.ImportDialogRequests;
                        int saveAsBefore = dialogs.SaveAsRequests.Count;
                        int saveChoiceBefore = dialogs.SaveChangesRequests.Count;
                        StudioProjectSessionData sessionBefore = windowVm.Session;
                        Assert.IsFalse(windowVm.RunFlowCommand.CanExecute(null), "排队期间运行命令必须禁用");
                        Assert.IsFalse(windowVm.NewProjectCommand.CanExecute(null), "排队期间新建命令必须禁用");
                        Assert.IsFalse(windowVm.OpenProjectCommand.CanExecute(null), "排队期间打开命令必须禁用");
                        Assert.IsFalse(windowVm.SaveCommand.CanExecute(null), "排队期间保存命令必须禁用");
                        Assert.IsFalse(windowVm.SaveAsCommand.CanExecute(null), "排队期间另存命令必须禁用");
                        Assert.IsNull(windowVm.RunFlowAsync().GetAwaiter().GetResult(), "排队期间新运行必须被冻结拒绝");
                        Assert.AreEqual(0, windowSession.RunAttempts, "排队期间不得触达底层运行会话");
                        StringAssert.Contains(windowVm.StatusMessage, "窗口正在关闭");
                        Assert.AreEqual(
                            StudioWindowViewModel.SaveOutcome.Failed,
                            windowVm.SaveAsync().GetAwaiter().GetResult(),
                            "排队期间外部保存入口必须被冻结拒绝");
                        Assert.AreEqual(
                            StudioWindowViewModel.SaveOutcome.Failed,
                            windowVm.SaveAsAsync().GetAwaiter().GetResult(),
                            "排队期间外部另存入口必须被冻结拒绝");
                        windowVm.OpenProjectAsync().GetAwaiter().GetResult();
                        windowVm.ImportLegacyProjectAsync().GetAwaiter().GetResult();
                        windowVm.NewProjectAsync().GetAwaiter().GetResult();
                        windowVm.NewProject();
                        windowVm.OpenProject();
                        windowVm.ImportLegacyProject();
                        windowVm.Save();
                        windowVm.SaveAs();
                        Assert.AreEqual(openDialogBefore, dialogs.OpenDialogRequests, "排队期间不得弹出打开对话框");
                        Assert.AreEqual(importDialogBefore, dialogs.ImportDialogRequests, "排队期间不得弹出导入对话框");
                        Assert.AreEqual(saveAsBefore, dialogs.SaveAsRequests.Count, "排队期间不得弹出另存对话框");
                        Assert.AreEqual(saveChoiceBefore, dialogs.SaveChangesRequests.Count, "排队期间不得触发未保存询问");
                        Assert.AreSame(sessionBefore, windowVm.Session, "排队期间不得切换工程会话");

                        // 排队期间出现工程变更：复查必须判定放行失效，撤销放行并重走安全排空与未保存确认。
                        windowVm.AddFlow();
                        Assert.IsTrue(windowVm.IsDirty, "新增流程后工程应为脏状态");
                        Assert.IsFalse(windowVm.IsCloseApprovalStillValid(), "排队期间出现未保存变更时复查必须判定放行失效");
                        dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Cancel);
                        PumpUntil(() => dialogs.SaveChangesRequests.Count > saveChoiceBefore, 3000, "排队期间状态变化后应重走保存确认");
                        Assert.AreEqual(saveChoiceBefore + 1, dialogs.SaveChangesRequests.Count, "重走确认应触发一次未保存询问");
                        Assert.IsTrue(window.IsVisible, "重走的保存确认取消后窗口必须保持打开");
                        Assert.IsFalse(windowVm.IsClosing, "取消关闭后必须复位关闭冻结");
                        Assert.IsFalse(windowVm.IsDisposed, "取消关闭不得释放视图模型");
                        Assert.IsTrue(windowVm.IsDirty, "取消关闭后工程仍应保持脏状态");
                        Assert.IsTrue(windowVm.RunFlowCommand.CanExecute(null), "取消关闭后应恢复可接单");

                        // 第二次关闭：复查通过后经调度器完成最终关闭并释放视图模型。
                        dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                        window.Close();
                        PumpUntil(() => !window.IsVisible, 3000, "复查通过后应完成最终关闭");
                        Assert.IsFalse(window.IsVisible, "复查通过后窗口应完成关闭");
                        Assert.AreEqual(saveChoiceBefore + 2, dialogs.SaveChangesRequests.Count, "第二次关闭应重新执行未保存询问");
                        Assert.IsTrue(windowVm.IsDisposed, "最终关闭后必须释放视图模型");
                        Assert.AreEqual(0, unhandled.Count, "关闭复查与重走流程不得出现未处理异常：" + string.Join(" | ", unhandled.Select(item => item.GetType().Name + ":" + item.Message)));
                        Assert.AreEqual(0, dialogs.ErrorTitles.Count, "关闭复查与重走流程不得弹出错误对话框：" + string.Join(" | ", dialogs.ErrorTitles));
                    }
                    finally
                    {
                        dispatcher.UnhandledException -= tracker;
                    }
                }
                finally
                {
                    if (window != null && window.IsVisible)
                    {
                        dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                        window.Close();
                    }

                    if (windowGateway != null)
                    {
                        windowGateway.Dispose();
                    }

                    StudioTestEnv.DeleteDirectoryQuietly(windowWorkDirectory);
                }
            });
        }

        #endregion

        #region 2. ResetCycle 自身抛错时原始帧仍确定性释放

        [TestMethod, Timeout(60000)]
        public async Task ResetCycleThrow_DisposesCapturedRawOutputs_AndKeepsActiveGuardsZero()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("microfix-reset-throw");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 64, 12.0);
                var dependencies = new PlatformFlowDependencies();
                var modelCache = new HalconModelCache();
                var options = new StudioDebugRunOptions(workDirectory, NodeFailurePolicy.StopOnFailure, null, dependencies);
                const string probeToolId = "ResetCycleProbe";
                PlatformToolRegistry registry = PlatformToolRegistry.Create(dependencies, modelCache, workDirectory);
                var probeHandler = new OwnedThrowingDisposableProbeHandler(probeToolId);
                registry.RegisterTool(new VisionToolDescriptor(probeToolId, "测试", "复位抛错探针"), probeHandler);
                var executor = new FlowExecutor(registry.Handlers, null);

                using (var session = new StudioDebugSession())
                {
                    InjectEnvironmentWithObserver(session, workDirectory, dependencies, modelCache, registry, executor, out EnvironmentObservation observation);

                    ProjectFlow<JObject> flow = NewFlow(
                        "复位抛错流程",
                        CameraNode("n_0001", "相机0", "images/sample.bmp"),
                        ProbeNode("n_0002", "复位探针", probeToolId));

                    Exception failure = await CaptureRunExceptionAsync(session, flow, options);
                    Assert.IsInstanceOfType(failure, typeof(AggregateException), "ResetCycle 抛错应按聚合异常传播：" + (failure == null ? "(无异常)" : failure.GetType().Name));
                    var aggregate = (AggregateException)failure;
                    Assert.IsTrue(
                        aggregate.InnerExceptions.Any(inner => inner is InvalidOperationException && inner.Message.Contains(ResetCycleFailureMessage)),
                        "聚合异常应包含探针触发的重置失败原因");

                    Assert.IsNotNull(observation.CapturedOutputs, "捕获成功后应在总线重置前观察到原始输出");
                    Assert.IsNotNull(observation.CapturedFrameSnapshot, "捕获帧成功后应观察到已捕获的原始帧快照");
                    Assert.AreEqual(64, observation.CapturedFrameSnapshot.WidthPx, "捕获帧应为 64 像素宽样图");
                    Assert.IsTrue(observation.CapturedOutputs.IsDisposed, "ResetCycle 抛错时外层 finally 必须确定性释放已捕获的原始输出");
                    Assert.AreEqual(0, observation.CapturedOutputs.CapturedFrames.Count, "释放后原始输出不应再暴露任何帧条目");
                    MediaTestFrames.AssertFrameDisposed(observation.CapturedFrameSnapshot);

                    Assert.IsTrue(probeHandler.ProbeDisposed, "总线托管探针资源应已被 ResetCycle 尝试释放");
                    Assert.IsNotNull(probeHandler.CapturedGuard, "探针执行时应已读取到相机输出的图像守卫");
                    Assert.IsFalse(HalconGuardTracker.IsGuardActive(probeHandler.CapturedGuard), "ResetCycle 抛错后不得残留活跃 HALCON 守卫（ActiveGuards == 0）");
                    object remainingGuard;
                    Assert.IsFalse(executor.DataBus.TryGet<object>("n_0001", PlatformFlowPorts.Image, out remainingGuard), "重置后数据总线不得残留相机输出");
                    Assert.IsFalse(session.IsRunning, "异常退出后会话应恢复空闲");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        #endregion

        #region 辅助：环境注入、节点与流程构造

        private sealed class EnvironmentObservation
        {
            public StudioRawRunOutputs CapturedOutputs { get; set; }

            public VisionFrameSnapshot CapturedFrameSnapshot { get; set; }
        }

        private static void InjectEnvironmentWithObserver(
            StudioDebugSession session,
            string workDirectory,
            PlatformFlowDependencies dependencies,
            HalconModelCache modelCache,
            PlatformToolRegistry registry,
            FlowExecutor executor,
            out EnvironmentObservation observation)
        {
            Type environmentType = typeof(StudioDebugSession).GetNestedType("ExecutionEnvironment", BindingFlags.NonPublic);
            Assert.IsNotNull(environmentType, "StudioDebugSession.ExecutionEnvironment 私有类型缺失");
            ConstructorInfo environmentCtor = environmentType.GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[]
                {
                    typeof(string), typeof(PlatformFlowDependencies), typeof(HalconModelCache), typeof(PlatformToolRegistry), typeof(FlowExecutor)
                },
                null);
            Assert.IsNotNull(environmentCtor, "StudioDebugSession.ExecutionEnvironment 构造器缺失");
            object environment = environmentCtor.Invoke(new object[] { workDirectory, dependencies, modelCache, registry, executor });

            var captured = new EnvironmentObservation();
            PropertyInfo observerProperty = environmentType.GetProperty("RawOutputsCapturedObserver", BindingFlags.Instance | BindingFlags.Public);
            Assert.IsNotNull(observerProperty, "ExecutionEnvironment.RawOutputsCapturedObserver 观察点缺失");
            Action<StudioRawRunOutputs> observer = outputs =>
            {
                captured.CapturedOutputs = outputs;
                if (outputs != null && outputs.CapturedFrames.Count > 0)
                {
                    captured.CapturedFrameSnapshot = outputs.CapturedFrames[0].Snapshot;
                }
            };
            observerProperty.SetValue(environment, observer, null);
            observation = captured;

            FieldInfo environmentField = typeof(StudioDebugSession).GetField("_environment", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(environmentField, "StudioDebugSession._environment 字段缺失");
            environmentField.SetValue(session, environment);
        }

        private sealed class OwnedThrowingDisposableProbeHandler : IFlowNodeHandler
        {
            private readonly string _toolTypeId;

            public OwnedThrowingDisposableProbeHandler(string toolTypeId)
            {
                _toolTypeId = toolTypeId;
            }

            public string ToolTypeId => _toolTypeId;

            public object CapturedGuard { get; private set; }

            public bool ProbeDisposed { get; private set; }

            public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
            {
                object guard;
                if (request.DataBus.TryGet<object>("n_0001", PlatformFlowPorts.Image, out guard))
                {
                    CapturedGuard = guard;
                }

                var probe = new ThrowingOwnedDisposable(this);
                request.DataBus.Set(request.RuntimeNodeKey, "ProbeOwned", probe, takeOwnership: true);
                return Task.FromResult(OperationResult.Ok());
            }

            private sealed class ThrowingOwnedDisposable : IDisposable
            {
                private readonly OwnedThrowingDisposableProbeHandler _owner;

                public ThrowingOwnedDisposable(OwnedThrowingDisposableProbeHandler owner)
                {
                    _owner = owner;
                }

                public void Dispose()
                {
                    _owner.ProbeDisposed = true;
                    throw new InvalidOperationException(ResetCycleFailureMessage);
                }
            }
        }

        private static async Task<Exception> CaptureRunExceptionAsync(
            StudioDebugSession session,
            ProjectFlow<JObject> flow,
            StudioDebugRunOptions options)
        {
            try
            {
                StudioDebugRunResult result = await session.RunOnceAsync(flow, options, CancellationToken.None);
                result?.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        private static ProjectFlow<JObject> NewFlow(string name, params ProjectNode[] nodes)
        {
            var flow = new ProjectFlow<JObject> { Name = name };
            if (nodes != null)
            {
                flow.Nodes.AddRange(nodes);
            }

            return flow;
        }

        private static ProjectNode CameraNode(string id, string name, string imagePath)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.Camera,
                Name = name,
                Parameters = new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = imagePath,
                    ["mForRead"] = true
                }
            };
        }

        private static ProjectNode ProbeNode(string id, string name, string toolTypeId)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = toolTypeId,
                Name = name,
                Parameters = new JObject()
            };
        }

        private static DropSurface SurfaceAt(double x, double y)
        {
            return new DropSurface(x, y, HostWidth, HostHeight, 0.0, 0.0, 1.0);
        }

        private static FlowNodeViewModel DropAndApply(
            StudioWindowViewModel vm,
            ToolNodeCreationService dropService,
            string toolTypeId,
            int slot)
        {
            ToolDropResult result = dropService.CreateNode(
                vm.Session,
                vm.SelectedFlow.Flow,
                toolTypeId,
                SurfaceAt(220.0, 90.0 + slot * 72.0));
            Assert.IsTrue(result.IsCreated, "拖入创建节点失败（" + toolTypeId + "）：" + result.ErrorCode + " " + result.ErrorMessage);
            Assert.IsTrue(vm.ApplyDroppedNode(result), "视图模型未接受拖入创建结果：" + toolTypeId);
            return vm.Nodes.First(item => ReferenceEquals(item.Node, result.Node));
        }

        private static async Task<T> AwaitBounded<T>(Task<T> task, int timeoutMs, string message = null)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.AreSame(task, completed, "等待超时（" + timeoutMs + " ms）：" + message);
            return await task;
        }

        private static void PumpUntil(Func<bool> condition, int timeoutMs, string description)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > timeoutMs)
                {
                    Assert.Fail("等待条件超时（" + timeoutMs + " ms）：" + description);
                }

                PumpOnce();
                Thread.Sleep(5);
            }

            PumpOnce();
        }

        private static void PumpOnce()
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        /// <summary>纯托管写入 24 位未压缩 BMP 灰度圆斑样图（不依赖 HalconDotNet 编译引用）。</summary>
        private static void CreateSyntheticBmp(string directory, string fileName, int size, double radius)
        {
            Directory.CreateDirectory(directory);
            const int HeaderSize = 54;
            int rowBytes = ((size * 3) + 3) / 4 * 4;
            int pixelBytes = rowBytes * size;
            byte[] data = new byte[HeaderSize + pixelBytes];
            data[0] = (byte)'B';
            data[1] = (byte)'M';
            WriteInt32(data, 2, data.Length);
            WriteInt32(data, 10, HeaderSize);
            WriteInt32(data, 14, 40);
            WriteInt32(data, 18, size);
            WriteInt32(data, 22, size);
            WriteInt16(data, 26, 1);
            WriteInt16(data, 28, 24);
            WriteInt32(data, 34, pixelBytes);

            double center = (size - 1) / 2.0;
            for (int row = 0; row < size; row++)
            {
                int targetRow = size - 1 - row;
                int rowOffset = HeaderSize + (targetRow * rowBytes);
                for (int column = 0; column < size; column++)
                {
                    double dx = column - center;
                    double dy = row - center;
                    byte level = (byte)(Math.Sqrt((dx * dx) + (dy * dy)) <= radius ? 180 : 30);
                    int offset = rowOffset + (column * 3);
                    data[offset] = level;
                    data[offset + 1] = level;
                    data[offset + 2] = level;
                }
            }

            File.WriteAllBytes(Path.Combine(directory, fileName), data);
        }

        private static void WriteInt32(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static void WriteInt16(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
        }

        #endregion

        #region 辅助：关闭边界测试替身

        /// <summary>
        /// 可控挂起/完成的调试会话替身：运行请求挂起直到用例显式完成，排空请求由用例逐次放行（可模拟成功或超时），
        /// 用于验证关闭冻结期间拒绝新运行以及排空超时/取消后的恢复。
        /// </summary>
        private sealed class GatedCloseDebugSession : IStudioDebugSession
        {
            private readonly object _sync = new object();
            private TaskCompletionSource<StudioDebugRunResult> _pendingRun;
            private TaskCompletionSource<bool> _drainGate;
            private long _generation;
            private bool _forceRunning;

            public int RunAttempts { get; private set; }

            public bool GateDrain { get; set; }

            public bool ForceRunning
            {
                get { return Volatile.Read(ref _forceRunning); }
                set { _forceRunning = value; }
            }

            public TaskCompletionSource<bool> CurrentDrainGate
            {
                get
                {
                    lock (_sync)
                    {
                        return _drainGate;
                    }
                }
            }

            public bool IsRunning
            {
                get
                {
                    if (ForceRunning)
                    {
                        return true;
                    }

                    lock (_sync)
                    {
                        return _pendingRun != null;
                    }
                }
            }

            public long CurrentGenerationId
            {
                get { return Interlocked.Read(ref _generation); }
            }

            public Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                lock (_sync)
                {
                    RunAttempts++;
                    if (_pendingRun != null)
                    {
                        throw new InvalidOperationException(StudioDebugErrorCodes.AlreadyRunning);
                    }

                    var tcs = new TaskCompletionSource<StudioDebugRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pendingRun = tcs;
                    Interlocked.Increment(ref _generation);
                    return tcs.Task;
                }
            }

            public void CompletePendingRun()
            {
                TaskCompletionSource<StudioDebugRunResult> tcs;
                lock (_sync)
                {
                    tcs = _pendingRun;
                    _pendingRun = null;
                }

                Assert.IsNotNull(tcs, "当前没有挂起的在途运行");
                tcs.TrySetResult(null);
            }

            public void RequestCancelCurrent()
            {
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                if (!GateDrain)
                {
                    return Task.FromResult(true);
                }

                lock (_sync)
                {
                    var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _drainGate = gate;
                    return gate.Task;
                }
            }

            public void Dispose()
            {
            }
            public bool InvalidateModelCache(string path)
            {
                return false;
            }

        }

        /// <summary>同步完成排空的调试会话替身：使 TryCloseAsync 在 Closing 栈内同步完成，用于验证延后二次关闭与复查。</summary>
        private sealed class SynchronousDrainDebugSession : IStudioDebugSession
        {
            private bool _forceRunning;
            private bool _drained;

            public int RunAttempts { get; private set; }

            public bool ForceRunning
            {
                get { return Volatile.Read(ref _forceRunning); }
                set
                {
                    _forceRunning = value;
                    if (value)
                    {
                        // 重新置位“在途运行”时恢复未排空状态。
                        _drained = false;
                    }
                }
            }

            // 与真实会话契约一致：排空成功后不再报告运行中（ForceRunning 仍保持测试预置值不被篡改）。
            public bool IsRunning => ForceRunning && !_drained;

            public long CurrentGenerationId => 0;

            public Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                RunAttempts++;
                throw new NotSupportedException("本替身不执行真实运行。");
            }

            public void RequestCancelCurrent()
            {
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                _drained = true;
                return Task.FromResult(true);
            }

            public void Dispose()
            {
            }
            public bool InvalidateModelCache(string path)
            {
                return false;
            }

        }

        #endregion
    }
}
