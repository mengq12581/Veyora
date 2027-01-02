using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2.0 Standards 审查 4 项阻断（S-01 ～ S-04）定向回归测试：
    /// S-01 编辑器打开完成后 <c>ResolveLinkCandidates</c> 仍能解析真实候选（覆盖 ComputeInput 与 DisplayOverlay）；
    /// S-02 RunFlowAsync 与异步切工程入口在等待编辑器关闭让出期间置位关闭冻结后，恢复时中止且不启动新运行/新 I/O；
    /// S-03 试算排空超时时协调器保留活跃会话并返回 false，关窗路径拒绝放行关闭，放行复查显式要求在途工作为空；
    /// S-04 编辑器试算回调抛异常时新到达的试算快照确定性释放且 ActiveGuards 保持 0。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B20BlockerFixTests
    {
        private static readonly VisionToolDescriptor ComputeDescriptor = new VisionToolDescriptor(
            ToolTypeIds.DataCompute,
            "数据",
            "数据计算",
            null,
            null,
            new[] { new PortDescriptor("Result", "结果", ToolPortValueKind.Number) },
            null);

        [TestMethod, Timeout(60000)]
        public void S01_ResolveEditorLinkCandidates_AfterOpen_ReturnsRealCandidates_ForComputeInputAndDisplayOverlay()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new BlockerHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("s01-resolve.VY"));
                    // 选择后序节点「计算1」为目标：前序节点「计算0」应为必然可达上游，目标自身输出仅在展示期允许自绑定。
                    FlowNodeViewModel targetNode = h.NodeByName("计算1");
                    string targetNodeId = targetNode.Node.Id;
                    FlowNodeViewModel otherNode = h.NodeByName("计算0");
                    string otherNodeId = otherNode.Node.Id;

                    h.Vm.OpenNodeParametersCommand.Execute(targetNode);
                    Assert.IsTrue(h.Vm.IsParameterPopupVisible, "前置：参数编辑器浮窗必须打开完成");
                    Assert.IsTrue(h.Vm.HasActiveEditor, "前置：编辑器宿主必须已建立");
                    Assert.AreEqual(1, h.Factory.Contexts.Count, "前置：工厂必须创建一次编辑器上下文");

                    OperatorEditorContext context = h.Factory.Contexts[0];
                    Assert.IsNotNull(context, "编辑器上下文不得为空");
                    Assert.IsNotNull(context.ResolveLinkCandidates, "编辑器上下文必须注入选源候选解析委托");

                    // 打开完成后的任意时刻（临时打开字段已清空）调用解析委托，均须返回真实候选。
                    IReadOnlyList<object> computeInput = context.ResolveLinkCandidates("Value", (int)BindingPhase.ComputeInput);
                    IReadOnlyList<object> displayOverlay = context.ResolveLinkCandidates("Value", (int)BindingPhase.DisplayOverlay);
                    Assert.IsNotNull(computeInput, "ComputeInput 阶段候选集合不得为空引用");
                    Assert.IsNotNull(displayOverlay, "DisplayOverlay 阶段候选集合不得为空引用");
                    Assert.AreEqual(2, computeInput.Count, "应返回两个数据计算节点的输出端口候选");
                    Assert.AreEqual(2, displayOverlay.Count, "DisplayOverlay 阶段同样应返回两个候选");

                    DataLinkCandidate selfInCompute = FindCandidate(computeInput, "@" + targetNodeId + ":Result");
                    DataLinkCandidate upstreamInCompute = FindCandidate(computeInput, "@" + otherNodeId + ":Result");
                    DataLinkCandidate selfInOverlay = FindCandidate(displayOverlay, "@" + targetNodeId + ":Result");
                    DataLinkCandidate upstreamInOverlay = FindCandidate(displayOverlay, "@" + otherNodeId + ":Result");
                    Assert.IsNotNull(selfInCompute, "ComputeInput 必须包含目标节点自身输出候选");
                    Assert.IsNotNull(upstreamInCompute, "ComputeInput 必须包含另一节点输出候选");
                    Assert.IsNotNull(selfInOverlay, "DisplayOverlay 必须包含目标节点自身输出候选");
                    Assert.IsNotNull(upstreamInOverlay, "DisplayOverlay 必须包含另一节点输出候选");

                    Assert.AreEqual(DataLinkReachability.Unreachable, selfInCompute.Reachability, "ComputeInput 阶段自身输出应为不可达");
                    Assert.AreEqual(DataLinkReachability.SelfOutput, selfInOverlay.Reachability, "DisplayOverlay 阶段自身输出应为自身输出");
                    Assert.AreEqual(DataLinkReachability.Guaranteed, upstreamInCompute.Reachability, "前序上游节点输出应必然可达");
                    Assert.AreEqual(DataLinkReachability.Guaranteed, upstreamInOverlay.Reachability, "前序上游节点输出在展示阶段同样必然可达");
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void S02_RunFlowAsync_AbortsWhenClosingFreezeSetDuringEditorCloseYield()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new BlockerHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("s02-run.VY"));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    Assert.IsTrue(h.Vm.HasActiveEditor, "前置：编辑器必须已打开");
                    TestEditor editor = h.Factory.Editors[0];

                    h.TrialSession.ArmDrainGate();
                    Task<StudioRunHistoryEntry> runTask = h.Vm.RunFlowAsync();
                    Assert.IsFalse(runTask.IsCompleted, "前置：RunFlowAsync 必须在等待编辑器关闭排空处让出 UI 线程");

                    Task<bool> closeTask = h.Vm.TryCloseAsync();
                    Assert.IsTrue(h.Vm.IsClosing, "前置：TryCloseAsync 必须置位关闭冻结");
                    Assert.IsFalse(runTask.IsCompleted, "关闭冻结置位时运行请求仍在让出");

                    h.TrialSession.ReleaseDrainGate();
                    StudioRunHistoryEntry entry = AwaitBounded(runTask, 15000, "恢复后的 RunFlowAsync");
                    Assert.IsNull(entry, "关闭冻结置位后恢复的 RunFlowAsync 必须中止并返回 null");
                    Assert.AreEqual(0, h.Vm.RunHistory.Count, "不得启动新的主流程运行");
                    Assert.AreEqual(0, h.MainDebugSession.CurrentGenerationId, "主调试会话不得执行任何运行");
                    Assert.IsFalse(h.Vm.IsRunning, "不得进入运行态");
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible, "等待期间编辑器已按关闭路径收起");
                    Assert.IsFalse(h.Vm.HasActiveEditor, "关闭路径应释放编辑器宿主");
                    Assert.AreEqual(1, editor.DisposeCalls, "编辑器会话仅释放一次");

                    bool approved = AwaitBounded(closeTask, 15000, "恢复后的 TryCloseAsync");
                    Assert.IsTrue(approved, "无残留工作与未保存改动时应放行关闭");
                    Assert.IsFalse(h.Vm.HasPendingWork, "关闭批准时不得存在在途工作");
                    h.Vm.ResetClosingState();
                }
            });
        }

        [TestMethod, Timeout(90000)]
        public void S02_AsyncProjectEntries_AbortWhenClosingFreezeSetDuringEditorCloseYield()
        {
            StudioStaHelper.Run(() =>
            {
                VerifyProjectEntryAbortsWhenClosingFreezeSet("新建工程", h => h.Vm.NewProjectAsync());
                VerifyProjectEntryAbortsWhenClosingFreezeSet("打开工程", h => h.Vm.OpenProjectAsync());
                VerifyProjectEntryAbortsWhenClosingFreezeSet("导入旧工程", h => h.Vm.ImportLegacyProjectAsync());
            });
        }

        [TestMethod, Timeout(30000)]
        public async Task S03_Coordinator_CloseAsync_DrainTimeout_ReturnsFalse_AndKeepsActiveSession()
        {
            var promptCalls = new List<string>();
            var factory = new TestEditorFactory(ToolTypeIds.DataCompute);
            var registry = new OperatorEditorFactoryRegistry();
            registry.Register(factory);
            var trialSession = new ScriptedTrialDebugSession();
            using (var trialService = new OperatorDraftTrialService(trialSession))
            using (var coordinator = new OperatorEditorCoordinator(
                registry,
                new[] { ComputeDescriptor },
                trialService,
                name =>
                {
                    promptCalls.Add(name);
                    return true;
                }))
            {
                OperatorEditorSession session = await coordinator.OpenAsync("主流程", ComputeNode("n_0001", "计算0", "1 + 1"));
                Assert.IsNotNull(session, "前置：编辑器会话必须成功打开");
                TestEditor editor = factory.Editors[0];

                session.DraftNode.Parameters["expression"] = "2 + 2";
                session.Context.NotifyDraftMutated();
                Assert.IsTrue(session.IsDirty, "前置：修改草稿后会话必须标脏");

                // 打开完成后再切换为“排空超时”替身行为，验证关闭与切换路径对排空返回值的处理。
                trialSession.UseTimeoutDrain();
                bool closed = await coordinator.CloseAsync();
                Assert.IsFalse(closed, "试算排空超时时 CloseAsync 必须返回 false");
                Assert.IsTrue(coordinator.HasActiveSession, "试算排空超时时必须保留活跃会话");
                Assert.AreSame(session, coordinator.ActiveSession, "活跃会话引用保持不变");
                Assert.AreEqual(0, editor.DisposeCalls, "排空超时时不得丢弃或释放编辑器");
                Assert.AreEqual("2 + 2", (string)session.DraftNode.Parameters["expression"], "排空超时时不得重置草稿");
                Assert.AreEqual(1, promptCalls.Count, "脏草稿确认只应询问一次");
                Assert.IsTrue(trialSession.DrainCalls >= 1, "必须尝试试算有界排空");

                // 排空超时同样中止切节点：保留原活跃会话。
                OperatorEditorSession switched = await coordinator.OpenAsync("主流程", ComputeNode("n_0002", "计算1", "3 + 3"));
                Assert.IsNull(switched, "试算排空超时时切换节点必须中止");
                Assert.AreSame(session, coordinator.ActiveSession, "切节点中止后仍保留原会话");
                Assert.AreEqual(2, promptCalls.Count, "切节点前同样询问脏草稿确认");

                // 排空恢复成功后再次关闭应正常释放会话与编辑器。
                trialSession.UsePassthroughDrain();
                bool closedAfterDrain = await coordinator.CloseAsync();
                Assert.IsTrue(closedAfterDrain, "排空恢复后 CloseAsync 应返回 true");
                Assert.IsFalse(coordinator.HasActiveSession, "关闭成功后不得再有活跃会话");
                Assert.AreEqual(1, editor.DisposeCalls, "关闭成功后编辑器必须释放一次");
            }
        }

        [TestMethod, Timeout(60000)]
        public void S03_TryCloseAsync_WhenTrialDrainTimesOut_RefusesClose_AndKeepsActiveSession()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new BlockerHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("s03-timeout.VY"));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    Assert.IsNotNull(host, "前置：编辑器宿主必须已建立");
                    TestEditor editor = h.Factory.Editors[0];
                    h.TrialSession.UseTimeoutDrain();

                    bool approved = AwaitBounded(h.Vm.TryCloseAsync(), 15000, "排空超时关闭窗口");
                    Assert.IsFalse(approved, "试算排空超时时 TryCloseAsync 必须拒绝放行关闭");
                    Assert.IsFalse(h.Vm.IsClosing, "未放行关闭必须在 finally 复位关闭冻结");
                    Assert.IsFalse(h.Vm.IsCloseApprovalStillValid(), "未放行关闭时不得存在有效放行快照");
                    Assert.IsTrue(h.Vm.HasActiveEditor, "排空超时不得丢弃编辑器会话");
                    Assert.IsTrue(h.Vm.IsParameterPopupVisible, "排空超时不得收起参数浮窗");
                    Assert.AreSame(host, h.Vm.ActiveEditorHost, "宿主视图模型保持绑定原会话");
                    Assert.AreEqual(0, editor.DisposeCalls, "排空超时不得释放编辑器");
                    Assert.IsNotNull(host.Session.DraftNode, "会话草稿必须保持可用");

                    // 取消试算排空超时同样应反馈超时文案，不得误报已取消。
                    AwaitBounded(host.CancelTrialAsync(), 15000, "取消试算排空超时");
                    Assert.AreEqual("取消试算超时，草稿试算仍在运行", host.TrialStatusText, "排空超时必须给出显式超时提示");
                    Assert.IsTrue(h.Vm.HasActiveEditor, "取消试算超时不得关闭编辑器");

                    // 排空恢复后关闭应成功释放会话与编辑器。
                    h.TrialSession.UsePassthroughDrain();
                    Assert.IsTrue(h.Vm.RequestCloseActiveEditor(), "排空恢复后应可正常关闭编辑器");
                    Assert.IsFalse(h.Vm.HasActiveEditor, "关闭后不得保留编辑器宿主");
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible, "关闭后不得保留参数浮窗");
                    Assert.AreEqual(1, editor.DisposeCalls, "关闭后编辑器必须释放一次");
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void S03_IsCloseApprovalStillValid_ReturnsFalse_WhenPendingWorkRemains()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new BlockerHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("s03-approval.VY"));
                    h.MainDebugSession.ForceIsRunning = true;
                    Assert.IsTrue(h.Vm.HasPendingWork, "前置：主调试会话报告在途运行时必须计入待收敛工作");

                    bool approved = AwaitBounded(h.Vm.TryCloseAsync(), 15000, "在途工作仍存在时的关闭放行判定");
                    Assert.IsTrue(approved, "前置：本用例模拟排空返回成功但状态仍报告在途任务");
                    Assert.IsTrue(h.Vm.HasPendingWork, "前置：关闭批准瞬间仍报告在途任务");
                    Assert.IsTrue(h.Vm.IsClosing, "前置：关闭批准后保持关闭冻结");
                    Assert.IsFalse(h.Vm.IsCloseApprovalStillValid(), "仍有在途任务时绝不得放行关闭（禁止 true == true 通过复查）");

                    h.MainDebugSession.ForceIsRunning = false;
                    h.Vm.ResetClosingState();
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void S04_RunTrialAsync_WhenEditorCallbackThrows_DisposesSnapshot_AndLeavesZeroGuards()
        {
            StudioStaHelper.Run(() =>
            {
                // 场景 A：首次试算即抛异常，新到达的快照必须确定性释放。
                using (var h = new BlockerHarness(editor => editor.ThrowOnTrialResultApplied = true))
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("s04-first.VY"));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    Assert.IsNotNull(host, "前置：编辑器宿主必须已建立");
                    TestEditor editor = h.Factory.Editors[0];

                    OperatorEditorTrialSnapshot accepted = AwaitBounded(host.RunTrialAsync(), 20000, "首次试算（编辑器回调抛异常）");
                    Assert.IsNull(accepted, "编辑器回调抛异常时 RunTrialAsync 不得返回已接受快照");
                    Assert.AreEqual(1, editor.AppliedTrialCount, "编辑器回调必须被调用一次");
                    OperatorEditorTrialSnapshot snapshot = editor.LastAppliedSnapshot;
                    StudioDebugRunResult runResult = editor.LastAppliedRunResult;
                    Assert.IsNotNull(snapshot, "编辑器回调必须收到试算快照");
                    Assert.IsNotNull(runResult, "试算快照必须携带显示帧运行结果");
                    Assert.IsTrue(snapshot.IsDisposed, "编辑器回调抛异常时新到达的试算快照必须确定性 Dispose");
                    Assert.IsNull(snapshot.RunResult, "释放后快照不得再持有运行结果");
                    Assert.IsTrue(runResult.RawOutputs.IsDisposed, "释放快照必须释放其显示帧输出");
                    Assert.AreEqual(0, runResult.RemainingBusGuardCount, "异常路径释放后 ActiveGuards 必须为 0");
                    Assert.IsNull(host.LastTrialSnapshot, "未被接受的快照不得留在宿主");
                    Assert.IsFalse(host.IsTrialRunning, "异常后必须退出试算进行中状态");
                    StringAssert.Contains(host.TrialStatusText, "模拟编辑器处理试算结果异常", "应提示编辑器回调异常，实际：" + host.TrialStatusText);
                    Assert.IsFalse(h.Vm.HasPendingWork, "试算异常收尾后不得残留待收敛工作");
                }

                // 场景 B：已有保留快照时下一次回调抛异常，新快照被释放且旧快照仍安全保留、关闭时释放。
                using (var h = new BlockerHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("s04-second.VY"));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    Assert.IsNotNull(host, "前置：编辑器宿主必须已建立");
                    TestEditor editor = h.Factory.Editors[0];

                    OperatorEditorTrialSnapshot first = AwaitBounded(host.RunTrialAsync(), 20000, "首次试算成功");
                    Assert.IsNotNull(first, "首次试算应被接受");
                    Assert.IsFalse(first.IsDisposed, "被接受快照在宿主保留期间不得释放");
                    Assert.AreSame(first, host.LastTrialSnapshot, "宿主应保留首次试算快照");
                    Assert.AreEqual(0, first.RunResult.RemainingBusGuardCount, "正常试算结束 ActiveGuards 必须为 0");

                    editor.ThrowOnTrialResultApplied = true;
                    OperatorEditorTrialSnapshot second = AwaitBounded(host.RunTrialAsync(), 20000, "第二次试算（编辑器回调抛异常）");
                    Assert.IsNull(second, "第二次试算回调抛异常时不得返回已接受快照");
                    OperatorEditorTrialSnapshot secondSnapshot = editor.LastAppliedSnapshot;
                    StudioDebugRunResult secondRunResult = editor.LastAppliedRunResult;
                    Assert.IsNotNull(secondSnapshot, "第二次试算编辑器回调必须收到新快照");
                    Assert.AreNotSame(first, secondSnapshot, "第二次试算必须产出新快照");
                    Assert.IsTrue(secondSnapshot.IsDisposed, "抛异常的新试算快照必须确定性 Dispose");
                    Assert.IsNull(secondSnapshot.RunResult, "释放后新快照不得再持有运行结果");
                    Assert.IsNotNull(secondRunResult, "第二次试算快照必须携带显示帧运行结果");
                    Assert.IsTrue(secondRunResult.RawOutputs.IsDisposed, "释放新快照必须释放其显示帧输出");
                    Assert.AreEqual(0, secondRunResult.RemainingBusGuardCount, "异常路径释放后 ActiveGuards 必须为 0");
                    Assert.AreSame(first, host.LastTrialSnapshot, "旧快照仍由宿主安全保留且未被破坏");
                    Assert.IsFalse(first.IsDisposed, "重试失败不得波及已保留的旧快照");

                    Assert.IsTrue(h.Vm.RequestCloseActiveEditor(), "干净草稿会话应可直接关闭");
                    Assert.IsTrue(first.IsDisposed, "关闭编辑器必须释放保留的旧试算快照");
                }
            });
        }

        private static void VerifyProjectEntryAbortsWhenClosingFreezeSet(string label, Func<BlockerHarness, Task> startEntry)
        {
            using (var h = new BlockerHarness())
            {
                string path = h.CreateDataComputeProjectFile("s02-entry-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".VY");
                h.OpenCleanProject(path);
                StudioProjectSessionData sessionBefore = h.Vm.Session;
                string chipBefore = h.Vm.ProjectChipName;
                FlowNodeViewModel node = h.NodeByName("计算0");
                h.Vm.OpenNodeParametersCommand.Execute(node);
                Assert.IsTrue(h.Vm.HasActiveEditor, label + "：前置编辑器必须已打开");

                h.Dialogs.OpenPaths.Enqueue(path);
                h.Dialogs.ImportPaths.Enqueue(path);
                int openRequestsBefore = h.Dialogs.OpenDialogRequests;
                int importRequestsBefore = h.Dialogs.ImportDialogRequests;

                h.TrialSession.ArmDrainGate();
                Task entryTask = startEntry(h);
                Assert.IsFalse(entryTask.IsCompleted, label + "：入口必须在等待编辑器关闭排空处让出 UI 线程");

                Task<bool> closeTask = h.Vm.TryCloseAsync();
                Assert.IsTrue(h.Vm.IsClosing, label + "：TryCloseAsync 必须置位关闭冻结");
                Assert.IsFalse(entryTask.IsCompleted, label + "：关闭冻结置位时入口仍在让出");

                h.TrialSession.ReleaseDrainGate();
                AwaitBounded(entryTask, 15000, label + " 入口恢复");

                Assert.AreSame(sessionBefore, h.Vm.Session, label + "：恢复后不得启动新工程 I/O 或替换当前工程会话");
                Assert.AreEqual(chipBefore, h.Vm.ProjectChipName, label + "：恢复后工程名称不得变化");
                Assert.IsFalse(h.Vm.IsProjectBusy, label + "：不得进入工程忙碌态");
                Assert.AreEqual(openRequestsBefore, h.Dialogs.OpenDialogRequests, label + "：不得打开文件选择器");
                Assert.AreEqual(importRequestsBefore, h.Dialogs.ImportDialogRequests, label + "：不得打开导入选择器");
                Assert.AreEqual(1, h.Dialogs.OpenPaths.Count, label + "：预置打开路径不得被消费");
                Assert.AreEqual(1, h.Dialogs.ImportPaths.Count, label + "：预置导入路径不得被消费");
                Assert.AreEqual(0, h.Dialogs.SaveChangesRequests.Count, label + "：不得进入未保存改动确认");

                bool approved = AwaitBounded(closeTask, 15000, label + " 关闭窗口");
                Assert.IsTrue(approved, label + "：无残留工作且无未保存改动时应放行关闭");
                Assert.IsTrue(h.Vm.IsClosing, label + "：放行关闭后保持关闭冻结");
                Assert.IsFalse(h.Vm.HasPendingWork, label + "：关闭批准时不得存在在途工作");
                h.Vm.ResetClosingState();
            }
        }

        private static DataLinkCandidate FindCandidate(IReadOnlyList<object> candidates, string expression)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i] as DataLinkCandidate;
                if (candidate != null && string.Equals(candidate.Expression, expression, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static ProjectNode ComputeNode(string id, string name, string expression)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = name,
                Parameters = new JObject { ["expression"] = expression }
            };
        }

        private static T AwaitBounded<T>(Task<T> task, int timeoutMs, string label)
        {
            Assert.IsNotNull(task, label + " 任务不能为空。");
            Task completed = Task.WhenAny(task, Task.Delay(timeoutMs)).GetAwaiter().GetResult();
            Assert.AreSame(task, completed, label + " 超时（" + timeoutMs + " ms）");
            return task.GetAwaiter().GetResult();
        }

        private static void AwaitBounded(Task task, int timeoutMs, string label)
        {
            Assert.IsNotNull(task, label + " 任务不能为空。");
            Task completed = Task.WhenAny(task, Task.Delay(timeoutMs)).GetAwaiter().GetResult();
            Assert.AreSame(task, completed, label + " 超时（" + timeoutMs + " ms）");
            task.GetAwaiter().GetResult();
        }

        /// <summary>阻断修复测试夹具：真实网关 + 真实视图模型 + 组合根工厂注册表 + 可控主/试算调试会话。</summary>
        private sealed class BlockerHarness : IDisposable
        {
            private bool _disposed;

            public BlockerHarness(Action<TestEditor> configureEditor = null)
            {
                WorkDirectory = StudioTestEnv.CreateTempDirectory("b20-blocker-fix");
                Dialogs = new FakeDialogService();
                Gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(WorkDirectory));
                Descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                Registry = StudioAppComposition.CreateOperatorEditorFactoryRegistry();
                Factory = new TestEditorFactory(ToolTypeIds.DataCompute, configureEditor);
                Registry.Register(Factory);
                MainDebugSession = new ScriptedMainDebugSession();
                TrialSession = new ScriptedTrialDebugSession();
                Vm = new StudioWindowViewModel(
                    Gateway,
                    Dialogs,
                    Descriptors,
                    MainDebugSession,
                    session => new StudioDebugRunOptions(WorkDirectory, NodeFailurePolicy.StopOnFailure),
                    Registry,
                    TrialSession);
            }

            public string WorkDirectory { get; }

            public FakeDialogService Dialogs { get; }

            public StudioProjectSessionGateway Gateway { get; }

            public IReadOnlyList<VisionToolDescriptor> Descriptors { get; }

            public OperatorEditorFactoryRegistry Registry { get; }

            public TestEditorFactory Factory { get; }

            public ScriptedMainDebugSession MainDebugSession { get; }

            public ScriptedTrialDebugSession TrialSession { get; }

            public StudioWindowViewModel Vm { get; }

            public FlowNodeViewModel NodeByName(string name)
            {
                return FindNodeByName(name);
            }

            public void OpenCleanProject(string path)
            {
                Dialogs.OpenPaths.Enqueue(path);
                Vm.OpenProjectCommand.Execute(null);
                Assert.IsTrue(Vm.HasProject, "前置：工程必须成功打开");
                Assert.AreEqual(0, Dialogs.ErrorTitles.Count, "打开工程不应出现错误：" + string.Join("；", Dialogs.ErrorTitles));
                Assert.IsFalse(Vm.IsDirty, "前置：新打开工程应为干净状态");
            }

            /// <summary>生成仅含 2 个数据计算节点的干净 v3 .VY 工程文件。</summary>
            public string CreateDataComputeProjectFile(string fileName)
            {
                string path = Path.Combine(WorkDirectory, fileName);
                using (var seed = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(Path.Combine(WorkDirectory, "seed-" + Guid.NewGuid().ToString("N").Substring(0, 8)))))
                {
                    StudioProjectSessionData created = seed.CreateNew();
                    ProjectDocument<JObject> document = created.Document;
                    ProjectFlow<JObject> mainFlow = document.Flows[0];
                    mainFlow.Name = "主流程";
                    mainFlow.Nodes.Add(new ProjectNode
                    {
                        Id = NodeIds.AllocateNextId(document),
                        ToolTypeId = ToolTypeIds.DataCompute,
                        Name = "计算0",
                        Parameters = new JObject { ["expression"] = "1 + 1" }
                    });
                    mainFlow.Nodes.Add(new ProjectNode
                    {
                        Id = NodeIds.AllocateNextId(document),
                        ToolTypeId = ToolTypeIds.DataCompute,
                        Name = "计算1",
                        Parameters = new JObject { ["expression"] = "10 + 10" }
                    });
                    seed.Save(created, path);
                }

                return path;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                try
                {
                    Vm.Dispose();
                }
                finally
                {
                    Gateway.Dispose();
                    StudioTestEnv.DeleteDirectoryQuietly(WorkDirectory);
                }
            }

            private FlowNodeViewModel FindNodeByName(string name)
            {
                for (int i = 0; i < Vm.Nodes.Count; i++)
                {
                    if (string.Equals(Vm.Nodes[i].Name, name, StringComparison.Ordinal))
                    {
                        return Vm.Nodes[i];
                    }
                }

                return null;
            }
        }

        /// <summary>捕获编辑器上下文与实例的可控工厂（每个工具类型创建一个测试编辑器）。</summary>
        private sealed class TestEditorFactory : IStudioOperatorEditorFactory
        {
            private readonly Action<TestEditor> _configure;

            public TestEditorFactory(string toolTypeId, Action<TestEditor> configure = null)
            {
                ToolTypeId = toolTypeId;
                _configure = configure;
            }

            public string ToolTypeId { get; }

            public List<OperatorEditorContext> Contexts { get; } = new List<OperatorEditorContext>();

            public List<TestEditor> Editors { get; } = new List<TestEditor>();

            public object CreateEditor(ProjectNode node)
            {
                return null;
            }

            public IStudioOperatorEditor CreateStudioEditor(OperatorEditorContext context)
            {
                Contexts.Add(context);
                var editor = new TestEditor(context);
                if (_configure != null)
                {
                    _configure(editor);
                }

                Editors.Add(editor);
                return editor;
            }
        }

        /// <summary>测试用编辑器：可配置试算回调抛异常并记录收到的最新快照与运行结果。</summary>
        private sealed class TestEditor : IStudioOperatorEditor
        {
            private readonly OperatorEditorContext _context;
            private readonly IReadOnlyList<OperatorEditorTabDescriptor> _tabs;

            public TestEditor(OperatorEditorContext context)
            {
                _context = context;
                _tabs = new List<OperatorEditorTabDescriptor>
                {
                    new OperatorEditorTabDescriptor("basic", "基本参数", "stub")
                };
            }

            public string ToolTypeId
            {
                get { return _context.ToolTypeId; }
            }

            public bool IsReadOnlyFallback
            {
                get { return false; }
            }

            public IReadOnlyList<OperatorEditorTabDescriptor> Tabs
            {
                get { return _tabs; }
            }

            public int DisposeCalls { get; private set; }

            public int AppliedTrialCount { get; private set; }

            public bool ThrowOnTrialResultApplied { get; set; }

            public OperatorEditorTrialSnapshot LastAppliedSnapshot { get; private set; }

            public StudioDebugRunResult LastAppliedRunResult { get; private set; }

            public OperatorEditorValidationSummary ValidateAndSyncToDraft(ProjectNode draftNode)
            {
                return OperatorEditorValidationSummary.Valid;
            }

            public void ReloadFromDraft(ProjectNode draftNode)
            {
            }

            public void OnTrialResultApplied(OperatorEditorTrialSnapshot trialSnapshot)
            {
                AppliedTrialCount++;
                LastAppliedSnapshot = trialSnapshot;
                LastAppliedRunResult = trialSnapshot != null ? trialSnapshot.RunResult : null;
                if (ThrowOnTrialResultApplied)
                {
                    throw new InvalidOperationException("模拟编辑器处理试算结果异常");
                }
            }

            public bool TryFocusField(string tabKey, string fieldKey)
            {
                return false;
            }

            public void Dispose()
            {
                DisposeCalls++;
            }
        }

        /// <summary>可控主调试会话：可强制报告在途运行态以验证关闭放行复查的显式在途工作要求。</summary>
        private sealed class ScriptedMainDebugSession : IStudioDebugSession
        {
            private readonly StudioDebugSession _inner = new StudioDebugSession();
            private int _disposed;

            public bool ForceIsRunning { get; set; }

            public bool IsRunning
            {
                get { return ForceIsRunning || _inner.IsRunning; }
            }

            public long CurrentGenerationId
            {
                get { return _inner.CurrentGenerationId; }
            }

            public Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                return _inner.RunOnceAsync(flow, options, cancellationToken);
            }

            public void RequestCancelCurrent()
            {
                _inner.RequestCancelCurrent();
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                return _inner.StopAndDrainAsync(timeoutMs);
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                _inner.Dispose();
            }
            public bool InvalidateModelCache(string path)
            {
                return false;
            }

        }

        /// <summary>可控试算调试会话：支持正常直通、立即超时（返回 false）与门闸阻塞三种排空行为。</summary>
        private sealed class ScriptedTrialDebugSession : IStudioDebugSession
        {
            private readonly StudioDebugSession _inner = new StudioDebugSession();
            private readonly object _sync = new object();
            private DrainMode _mode = DrainMode.Passthrough;
            private TaskCompletionSource<bool> _gate;
            private int _drainCalls;
            private int _disposed;

            private enum DrainMode
            {
                Passthrough,
                Timeout,
                Gate
            }

            public int DrainCalls
            {
                get { return Volatile.Read(ref _drainCalls); }
            }

            public bool IsRunning
            {
                get { return _inner.IsRunning; }
            }

            public long CurrentGenerationId
            {
                get { return _inner.CurrentGenerationId; }
            }

            public void UseTimeoutDrain()
            {
                lock (_sync)
                {
                    _mode = DrainMode.Timeout;
                    _gate = null;
                }
            }

            public void UsePassthroughDrain()
            {
                lock (_sync)
                {
                    _mode = DrainMode.Passthrough;
                    _gate = null;
                }
            }

            public Task ArmDrainGate()
            {
                lock (_sync)
                {
                    _mode = DrainMode.Gate;
                    _gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    return _gate.Task;
                }
            }

            public void ReleaseDrainGate()
            {
                TaskCompletionSource<bool> gate;
                lock (_sync)
                {
                    gate = _gate;
                    _gate = null;
                    _mode = DrainMode.Passthrough;
                }

                if (gate != null)
                {
                    gate.TrySetResult(true);
                }
            }

            public Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                return _inner.RunOnceAsync(flow, options, cancellationToken);
            }

            public void RequestCancelCurrent()
            {
                _inner.RequestCancelCurrent();
            }

            public Task<bool> StopAndDrainAsync(int timeoutMs = 3000)
            {
                DrainMode mode;
                TaskCompletionSource<bool> gate;
                lock (_sync)
                {
                    Interlocked.Increment(ref _drainCalls);
                    mode = _mode;
                    gate = _gate;
                }

                if (mode == DrainMode.Timeout)
                {
                    return Task.FromResult(false);
                }

                if (mode == DrainMode.Gate && gate != null)
                {
                    return AwaitGateThenDrainAsync(gate.Task, timeoutMs);
                }

                return _inner.StopAndDrainAsync(timeoutMs);
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                _inner.Dispose();
            }

            private async Task<bool> AwaitGateThenDrainAsync(Task gateTask, int timeoutMs)
            {
                await gateTask.ConfigureAwait(false);
                return await _inner.StopAndDrainAsync(timeoutMs).ConfigureAwait(false);
            }
            public bool InvalidateModelCache(string path)
            {
                return false;
            }

        }
    }
}
