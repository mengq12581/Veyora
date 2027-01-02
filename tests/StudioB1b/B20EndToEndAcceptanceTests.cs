using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Platform;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Controls;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2.0 总装端到端验收测试：真实 StudioWindowViewModel + OperatorEditorHostControl + 协调器/事务会话/草稿试算 + 组合根工厂注册表，
    /// 端到端覆盖双击复用草稿、非法校验首错聚焦、合法原子提交标脏、取消/X/Esc 脏询问零脏写、草稿前缀试算隔离与迟到回调过滤、
    /// TBD-07 子草稿仅写二级草稿、只读保护拦截与无工厂优雅降级、以及切流程/切工程/主流程运行/关窗前脏确认与试算排空。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B20EndToEndAcceptanceTests
    {
        [TestMethod, Timeout(60000)]
        public void E2E_01_DoubleClickSameNode_ReusesActiveDraft_WithoutLosingEdits()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("e2e-01.VY", withSecondFlow: false));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                    Assert.IsTrue(h.Vm.HasActiveEditor);
                    var firstHost = h.Vm.ActiveEditorHost as StudioOperatorEditorHostViewModel;
                    Assert.IsNotNull(firstHost);
                    Assert.AreEqual(1, h.ComputeFactory.CreateCalls, "首次打开仅创建一次编辑器实例");
                    ControlledEditor firstEditor = h.ComputeFactory.Editors[0];
                    Assert.IsFalse(firstHost.IsReadOnly);
                    Assert.IsFalse(firstHost.IsReadOnlyFallback);
                    Assert.IsTrue(firstHost.Tabs.Count >= 2, "编辑器页签必须映射到宿主页签集合");

                    firstEditor.SetExpression("2 + 3");
                    h.AssertDraftDirty(h.Vm, firstHost, "首次修改草稿后");
                    OperatorEditorSession firstSession = firstHost.Session;

                    // 再次双击同一节点：协调器复用活跃会话，不覆盖未提交草稿、不重新调用工厂。
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var secondHost = h.Vm.ActiveEditorHost as StudioOperatorEditorHostViewModel;
                    Assert.IsNotNull(secondHost);
                    Assert.IsTrue(h.Vm.IsParameterPopupVisible, "复用草稿时浮窗保持可见");
                    Assert.AreEqual(1, h.ComputeFactory.CreateCalls, "双击同节点不得重新创建编辑器或重置草稿");
                    Assert.AreSame(firstSession, secondHost.Session, "必须复用同一个二级事务会话");
                    Assert.AreSame(firstEditor, secondHost.Session.Editor, "编辑器实例保持唯一");
                    Assert.IsTrue(secondHost.IsDirty, "已修改草稿状态必须保留");
                    Assert.AreEqual("2 + 3", ControlReadExpression(firstSession.DraftNode), "草稿修改不得丢失");
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "原节点保持零改动");
                    Assert.IsFalse(h.Vm.IsDirty, "未提交前工程不得标脏");

                    // 关闭（无脏草稿保护：需要确认放弃）→ 放弃后原节点零改动。
                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                    Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                    Assert.IsFalse(h.Vm.HasActiveEditor);
                    Assert.AreEqual(1, firstEditor.DisposeCalls);
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node));
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_02_Confirm_WithInvalidInput_BlocksCommit_ShowsAndFocusesFirstError_LeavesNodeUntouched()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("e2e-02.VY", withSecondFlow: false));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    ControlledEditor editor = h.ComputeFactory.Editors[0];
                    editor.SetExpression("!bad");
                    h.AssertDraftDirty(h.Vm, host, "非法输入修改草稿后");

                    // 真实宿主控件离屏渲染：非法点击「确定」后校验首错条可见且文案正确。
                    var hostControl = new OperatorEditorHostControl { DataContext = host };
                    Window window = null;
                    try
                    {
                        window = B20VisualTestSurface.ShowOffscreen(hostControl, 800, 600);
                        host.SelectedTab = host.Tabs[1];
                        StudioStaHelper.Pump(window);
                        Button confirm = hostControl.FindName("ConfirmButton") as Button;
                        Assert.IsNotNull(confirm);
                        B20VisualTestSurface.InvokeButton(confirm);
                        StudioStaHelper.Pump(window);

                        var validationBar = hostControl.FindName("ValidationBar") as Border;
                        var summaryText = hostControl.FindName("ValidationSummaryText") as TextBlock;
                        Assert.IsNotNull(validationBar);
                        Assert.IsNotNull(summaryText);
                        Assert.AreEqual(Visibility.Visible, validationBar.Visibility, "非法输入提交后必须展示首错汇总条");
                        Assert.AreEqual("表达式非法：!bad", summaryText.Text);
                        Assert.AreEqual(1, editor.ValidateCalls, "点击确定必须执行全量校验");
                    }
                    finally
                    {
                        if (window != null)
                        {
                            window.Close();
                        }
                    }

                    Assert.IsTrue(host.HasValidationErrors);
                    Assert.AreEqual("表达式非法：!bad", host.FirstValidationErrorSummary);
                    Assert.AreEqual("basic", host.SelectedTab.TabKey, "定位首错必须切回出错字段所在页签");
                    Assert.AreEqual(1, editor.FocusCalls, "定位首错必须尝试聚焦首个出错字段");
                    Assert.AreEqual("expression", editor.FocusedFieldKey);
                    Assert.IsTrue(h.Vm.IsParameterPopupVisible, "校验失败不得关闭编辑器");
                    Assert.AreSame(host, h.Vm.ActiveEditorHost);
                    Assert.IsTrue(host.IsDirty);
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "非法输入原节点零改动");
                    Assert.IsFalse(h.Vm.IsDirty, "非法输入不得标脏工程");
                    Assert.AreEqual("!bad", ControlReadExpression(host.Session.DraftNode), "草稿保留用户非法输入供修正");
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_03_Confirm_WithValidInput_CommitsAtomically_MarksProjectDirty()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("e2e-03.VY", withSecondFlow: false));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    ControlledEditor editor = h.ComputeFactory.Editors[0];
                    editor.SetExpression("2 + 3");
                    h.AssertDraftDirty(h.Vm, host, "合法输入修改草稿后");
                    Assert.IsFalse(h.Vm.IsDirty);

                    host.ConfirmCommand.Execute(null);

                    Assert.AreEqual("2 + 3", ControlReadExpression(node.Node), "合法草稿必须原子写回原节点");
                    Assert.IsTrue(h.Vm.IsDirty, "提交成功后工程必须标脏");
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible, "提交成功后编辑器浮窗关闭");
                    Assert.IsFalse(h.Vm.HasActiveEditor);
                    Assert.IsNull(h.Vm.ActiveEditorHost);
                    Assert.AreEqual(1, editor.DisposeCalls, "提交关闭后编辑器资源必须释放");
                    Assert.IsTrue(h.Vm.LogHistory.Any(line => line.Contains("已提交参数修改")), "提交必须记录事件日志");
                    Assert.IsFalse(h.Dialogs.DiscardEditorDraftRequests.Count > 0, "已提交的干净会话关闭不得再弹脏草稿确认");
                    Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count);
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_04_DirtyDraft_CancelCloseButtonAndEsc_Prompt_KeepOrDiscard_WithZeroWrite()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("e2e-04.VY", withSecondFlow: false));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    MainWindow window = ShowOffscreenWindow(h.Vm, 1280, 800);
                    try
                    {
                        h.Vm.OpenNodeParametersCommand.Execute(node);
                        StudioStaHelper.Pump(window);
                        var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                        ControlledEditor editor = h.ComputeFactory.Editors[0];
                        editor.SetExpression("3 + 4");
                        h.AssertDraftDirty(h.Vm, host, "修改草稿后");
                        var hostControl = FindDescendant<OperatorEditorHostControl>(window);
                        Assert.IsNotNull(hostControl, "真实主窗口浮窗内必须挂载 OperatorEditorHostControl");

                        // 1) 取消按钮：选「继续编辑」保留草稿与原节点零改动。
                        Button cancelButton = hostControl.FindName("CancelButton") as Button;
                        Assert.IsNotNull(cancelButton);
                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(false);
                        B20VisualTestSurface.InvokeButton(cancelButton);
                        StudioStaHelper.Pump(window);
                        Assert.AreEqual(1, h.Dialogs.DiscardEditorDraftRequests.Count, "脏草稿点取消必须弹确认");
                        Assert.IsTrue(h.Vm.IsParameterPopupVisible, "选继续编辑必须保留编辑器与草稿");
                        Assert.IsTrue(host.IsDirty);
                        Assert.AreEqual("3 + 4", ControlReadExpression(host.Session.DraftNode));
                        Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "原节点零改动");

                        // 2) X 关闭按钮：选继续编辑保留；再点选放弃则关闭且原节点零改动。
                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(false);
                        h.Vm.CloseParameterPopupCommand.Execute(null);
                        Assert.AreEqual(2, h.Dialogs.DiscardEditorDraftRequests.Count, "脏草稿点 X 必须弹确认");
                        Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                        h.Vm.CloseParameterPopupCommand.Execute(null);
                        Assert.AreEqual(3, h.Dialogs.DiscardEditorDraftRequests.Count);
                        Assert.IsFalse(h.Vm.IsParameterPopupVisible, "选放弃后编辑器关闭");
                        Assert.AreEqual(1, editor.DisposeCalls);
                        Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "放弃草稿后原节点零改动");
                        Assert.IsFalse(h.Vm.IsDirty, "放弃草稿不得标脏工程");

                        // 3) Esc 按键：重新打开并改脏，Esc 优先走编辑器关闭流程并弹确认。
                        h.Vm.OpenNodeParametersCommand.Execute(node);
                        StudioStaHelper.Pump(window);
                        var host2 = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                        ControlledEditor editor2 = h.ComputeFactory.Editors[1];
                        editor2.SetExpression("5 + 6");
                        h.AssertDraftDirty(h.Vm, host2, "二次打开修改草稿后");
                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(false);
                        B20VisualTestSurface.RaisePreviewKey(window, Key.Escape);
                        StudioStaHelper.Pump(window);
                        Assert.AreEqual(4, h.Dialogs.DiscardEditorDraftRequests.Count, "脏草稿按 Esc 必须弹确认");
                        Assert.IsTrue(h.Vm.IsParameterPopupVisible, "Esc 选继续编辑保留草稿");
                        Assert.AreEqual("5 + 6", ControlReadExpression(host2.Session.DraftNode));
                        Assert.AreEqual("1 + 1", ControlReadExpression(node.Node));

                        h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                        B20VisualTestSurface.RaisePreviewKey(window, Key.Escape);
                        StudioStaHelper.Pump(window);
                        Assert.AreEqual(5, h.Dialogs.DiscardEditorDraftRequests.Count);
                        Assert.IsFalse(h.Vm.IsParameterPopupVisible, "Esc 选放弃后编辑器关闭");
                        Assert.AreEqual(1, editor2.DisposeCalls);
                        Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "Esc 放弃后原节点零改动");
                        Assert.IsFalse(h.Vm.IsDirty);
                    }
                    finally
                    {
                        h.Vm.Dispose();
                        window.Close();
                    }
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_05_DraftTrial_DoesNotPolluteNodeOrHistory_LateCallbackFiltered_GuardsZero()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("e2e-05.VY", withSecondFlow: false));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    StudioRunHistoryEntry mainEntry = AwaitBounded(h.Vm.RunFlowAsync(), 20000, "主流程首次运行");
                    Assert.IsNotNull(mainEntry);
                    Assert.AreEqual(1, h.Vm.RunHistory.Count, "主流程运行后历史应有一条记录");
                    string historyBeforeTrials = string.Join("|", h.Vm.RunHistory.Select(item => item.FlowName + "#" + item.OverallState));
                    string documentBeforeTrials = ProjectJson.Write(h.Vm.Session.Document);

                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    ControlledEditor editor = h.ComputeFactory.Editors[0];
                    editor.SetExpression("2 + 3");
                    h.AssertDraftDirty(h.Vm, host, "试算前修改草稿");
                    long mainGenerationBefore = h.MainDebugSession.CurrentGenerationId;

                    // 第一次试算：在闸门处挂起（内部已产出显示帧，等待返回）。
                    h.TrialSession.ArmFirstRunGate();
                    host.TrialRunCommand.Execute(null);
                    WaitUntil(() => host.IsTrialRunning, 5000, "首次草稿试算进入进行中状态");
                    Assert.IsTrue(h.TrialSession.Entered.Wait(8000), "首次草稿试算必须进入闸门");

                    // 第二次点击执行试算：取消前一次并由递增代际号过滤迟到结果。
                    host.TrialRunCommand.Execute(null);
                    h.TrialSession.ReleaseFirstRunGate();

                    WaitUntil(() => !host.IsTrialRunning, 15000, "连续试算收敛完成");
                    Assert.AreEqual(2, h.TrialSession.RunCallCount, "连续试算必须分别执行两次调试运行");
                    Assert.IsTrue(host.TrialStatusText.StartsWith("试算完成", StringComparison.Ordinal), "试算状态文案：" + host.TrialStatusText);
                    Assert.IsFalse(string.IsNullOrEmpty(host.TrialElapsedText), "试算完成必须显示耗时");
                    Assert.IsTrue(host.TrialElapsedText.EndsWith("ms", StringComparison.Ordinal) || host.TrialElapsedText.EndsWith("s", StringComparison.Ordinal));

                    OperatorEditorTrialSnapshot last = host.LastTrialSnapshot;
                    Assert.IsNotNull(last, "第二次试算结果必须被接受并保留");
                    Assert.AreEqual(2, last.GenerationId, "仅接受最新代际号结果");
                    Assert.AreEqual(StudioNodeRunState.Ok, last.NodeState);
                    Assert.AreEqual(5.0, (double)last.NodePortValues["Result"], "试算必须使用草稿表达式 2 + 3");
                    Assert.AreEqual(1, editor.AppliedTrialGenerations.Count, "迟到回调不得进入编辑器");
                    Assert.AreEqual(2, editor.AppliedTrialGenerations[0], "编辑器只接受最新代际号试算结果");
                    Assert.IsNotNull(last.RunResult);
                    Assert.AreEqual(0, last.RunResult.RemainingBusGuardCount, "试算结束 ActiveGuards == 0");
                    Assert.IsNotNull(h.TrialSession.FirstResult, "首次试算应产出过结果");
                    Assert.IsTrue(h.TrialSession.FirstResult.RawOutputs.IsDisposed, "迟到试算回调的显示帧必须当场释放");
                    Assert.AreEqual(0, h.TrialSession.FirstResult.RemainingBusGuardCount, "迟到结果同样满足 ActiveGuards == 0");
                    Assert.AreEqual(2, h.TrialSession.CurrentGenerationId);

                    // 主流程与原节点零污染：主调试会话未被试算使用，历史与文档不变。
                    Assert.AreEqual(mainGenerationBefore, h.MainDebugSession.CurrentGenerationId, "草稿试算不得触发主流程调试会话");
                    Assert.AreEqual(historyBeforeTrials, string.Join("|", h.Vm.RunHistory.Select(item => item.FlowName + "#" + item.OverallState)), "草稿试算不得写入主流程 StudioRunHistoryStore");
                    Assert.AreEqual(documentBeforeTrials, ProjectJson.Write(h.Vm.Session.Document), "草稿试算不得修改工程文档");
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "草稿试算不得修改原节点");

                    // 关闭编辑器释放保留的试算快照显示帧。
                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                    Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                    Assert.IsTrue(last.IsDisposed, "关闭编辑器必须释放保留的试算快照");
                    Assert.IsNull(last.RunResult);
                    Assert.IsFalse(h.Vm.HasPendingWork, "关闭后无草稿试算残留");
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_06_Tbd07_ApplySubDraft_OnlyMutatesSecondaryDraft_NotDocument()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("e2e-06.VY", withSecondFlow: false));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    OperatorEditorSession session = host.Session;
                    ControlledEditor editor = h.ComputeFactory.Editors[0];
                    string documentBefore = ProjectJson.Write(h.Vm.Session.Document);
                    string pendingModelPath = Path.Combine(h.WorkDirectory, "models", "demo.shm");

                    session.ApplySubDraft(draft =>
                    {
                        draft.Parameters["expression"] = "7 * 7";
                        draft.ModelPath = pendingModelPath;
                    }, pendingModelPath);

                    Assert.AreEqual("7 * 7", ControlReadExpression(session.DraftNode), "子草稿必须写入二级草稿");
                    Assert.IsTrue(session.IsDirty, "ApplySubDraft 必须标脏二级草稿");
                    Assert.AreEqual(1, session.PendingModelInvalidationPaths.Count, "待失效模型路径必须登记在事务槽位");
                    Assert.AreEqual(pendingModelPath, session.PendingModelInvalidationPaths[0]);
                    Assert.IsTrue(editor.ReloadCalls >= 1, "ApplySubDraft 必须刷新编辑器界面");
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "原节点保持零改动");
                    Assert.IsFalse(File.Exists(pendingModelPath), "TBD-07 不得写入或覆盖磁盘模型文件");
                    Assert.AreEqual(documentBefore, ProjectJson.Write(h.Vm.Session.Document), "TBD-07 不得修改工程文档");
                    Assert.IsFalse(h.Vm.IsDirty, "TBD-07 不得标脏工程");

                    host.RefreshFromSession();
                    Assert.IsTrue(host.IsDirty, "宿主视图必须感知子草稿标脏");

                    // 仅当二级会话「确定」后才原子写回原节点。
                    Assert.IsTrue(host.Confirm());
                    Assert.AreEqual("7 * 7", ControlReadExpression(node.Node));
                    Assert.AreEqual(pendingModelPath, node.Node.ModelPath);
                    Assert.IsTrue(h.Vm.IsDirty, "二级确定后工程标脏");
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_07_ReadOnlyProjectBlocksEditing_AndMissingFactoryDegradesGracefully()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    // A. 只读保护工程（含未安装扩展 ScrewResult 与工站数据）：有工厂的工具同样强制只读、禁止写入。
                    string legacyPath = FixtureDocuments.WriteDomainLegacyV2File(h.WorkDirectory, "protected.rvproj.json");
                    h.Dialogs.ImportPaths.Enqueue(legacyPath);
                    h.Vm.ImportLegacyProjectCommand.Execute(null);
                    Assert.IsTrue(h.Vm.IsReadOnlyProtected, "前置：受保护工程必须进入只读保护");
                    FlowNodeViewModel cameraNode = h.NodeByName("图像采集0");
                    h.Vm.OpenNodeParametersCommand.Execute(cameraNode);
                    var cameraHost = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    Assert.IsTrue(cameraHost.IsReadOnly, "只读保护工程无论是否注册工厂都必须只读打开");
                    Assert.IsFalse(cameraHost.IsReadOnlyFallback);
                    Assert.IsTrue(cameraHost.ReadOnlyReason.Contains("禁止"), "只读原因应说明工程只读保护与禁止编辑：" + cameraHost.ReadOnlyReason);
                    Assert.IsFalse(cameraHost.ConfirmCommand.CanExecute(null), "只读保护下确定必须不可用");
                    Assert.IsFalse(cameraHost.ResetDraftCommand.CanExecute(null), "只读保护下重置必须不可用");
                    Assert.IsFalse(cameraHost.TrialRunCommand.CanExecute(null), "只读保护下执行试算必须不可用");
                    Assert.IsFalse(cameraHost.Confirm(), "只读保护下强制提交必须被拒绝");
                    string liveBefore = ControlReadExpression(cameraNode.Node);
                    Assert.ThrowsException<InvalidOperationException>(() => cameraHost.Session.ApplySubDraft(draft => draft.Parameters["mImageSource"] = "篡改"));
                    Assert.AreEqual(liveBefore, ControlReadExpression(cameraNode.Node), "只读保护下原节点零改动");
                    Assert.IsTrue(cameraHost.CancelCommand.CanExecute(null), "只读保护下取消/关闭仍可用");
                    Assert.IsTrue(cameraHost.CancelAsync().GetAwaiter().GetResult());
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible);

                    // B. 受保护工程中未注册工厂的扩展工具：降级只读兜底不崩溃，同时保持工程只读。
                    FlowNodeViewModel screwNode = h.NodeByName("锁付判定0");
                    h.Vm.OpenNodeParametersCommand.Execute(screwNode);
                    var screwHost = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    Assert.IsTrue(screwHost.IsReadOnlyFallback, "未注册工厂的扩展工具必须降级只读兜底");
                    Assert.IsTrue(screwHost.IsReadOnly);
                    Assert.AreEqual(2, screwHost.Tabs.Count, "只读兜底提供参数与输出端口两个只读页签");
                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                    Assert.IsTrue(h.Vm.RequestCloseActiveEditor());
                    Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count, "只读/降级路径不得弹错误框");

                    // C. 可编辑通用工程中无工厂工具：优雅降级只读视图不崩溃。
                    using (var h2 = new E2EHarness())
                    {
                        h2.OpenCleanProject(h2.CreateMixedToolProjectFile("e2e-07-mixed.VY"));
                        FlowNodeViewModel delayNode = h2.NodeByName("延时0");
                        h2.Vm.OpenNodeParametersCommand.Execute(delayNode);
                        var fallbackHost = (StudioOperatorEditorHostViewModel)h2.Vm.ActiveEditorHost;
                        Assert.IsTrue(fallbackHost.IsReadOnlyFallback, "无工厂工具必须降级为只读兜底视图");
                        Assert.IsTrue(fallbackHost.IsReadOnly, "只读兜底视图禁止写入");
                        Assert.IsTrue(fallbackHost.ReadOnlyReason.Contains("未注册"), "降级原因应说明未注册可视化编辑器：" + fallbackHost.ReadOnlyReason);
                        Assert.AreEqual(2, fallbackHost.Tabs.Count);
                        Assert.AreEqual("parameters", fallbackHost.Tabs[0].TabKey);
                        Assert.AreEqual("outputs", fallbackHost.Tabs[1].TabKey);
                        Assert.IsTrue(fallbackHost.Tabs[0].Content is FrameworkElement, "只读兜底参数页签必须提供可渲染 WPF 内容");
                        Assert.IsTrue(fallbackHost.Tabs[1].Content is FrameworkElement, "只读兜底输出页签必须提供可渲染 WPF 内容");
                        Assert.IsFalse(fallbackHost.ConfirmCommand.CanExecute(null));
                        Assert.IsFalse(fallbackHost.TrialRunCommand.CanExecute(null));
                        string delayDocBefore = ProjectJson.Write(h2.Vm.Session.Document);
                        Assert.IsTrue(h2.Vm.RequestCloseActiveEditor(), "只读兜底无脏改动可直接关闭");
                        Assert.AreEqual(delayDocBefore, ProjectJson.Write(h2.Vm.Session.Document));
                        Assert.AreEqual(0, h2.Dialogs.ErrorTitles.Count);

                        // 同一工程中已注册工厂的工具仍可正常编辑。
                        FlowNodeViewModel computeNode = h2.NodeByName("计算0");
                        h2.Vm.OpenNodeParametersCommand.Execute(computeNode);
                        var editableHost = (StudioOperatorEditorHostViewModel)h2.Vm.ActiveEditorHost;
                        Assert.IsFalse(editableHost.IsReadOnly);
                        Assert.IsFalse(editableHost.IsReadOnlyFallback);
                        Assert.IsTrue(editableHost.ConfirmCommand.CanExecute(null));
                    }
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_08a_FlowSwitch_DirtyPromptAndTrialDrain_KeepOrDiscard()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("e2e-08a.VY", withSecondFlow: true));
                    Assert.AreEqual(2, h.Vm.Flows.Count);
                    StudioFlowTabViewModel mainFlow = h.Vm.Flows[0];
                    StudioFlowTabViewModel secondaryFlow = h.Vm.Flows[1];
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    ControlledEditor editor = h.ComputeFactory.Editors[0];
                    editor.SetExpression("8 + 8");
                    h.AssertDraftDirty(h.Vm, host, "切流程前修改草稿");

                    // 同时存在在途草稿试算：切入闸门后触发切流程。
                    h.TrialSession.ArmFirstRunGate();
                    host.TrialRunCommand.Execute(null);
                    WaitUntil(() => host.IsTrialRunning, 5000, "草稿试算进入进行中状态");
                    Assert.IsTrue(h.TrialSession.Entered.Wait(8000), "草稿试算必须进入闸门");

                    // 选「继续编辑」：中止切流程，保留草稿；在途试算已先被取消并有界排空。
                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(false);
                    h.Vm.SelectFlowCommand.Execute(secondaryFlow);
                    Assert.AreEqual(1, h.Dialogs.DiscardEditorDraftRequests.Count, "切流程前必须弹脏草稿确认");
                    Assert.AreSame(mainFlow, h.Vm.SelectedFlow, "继续编辑必须中止切流程");
                    Assert.IsTrue(h.Vm.IsParameterPopupVisible, "继续编辑保留编辑器浮窗");
                    Assert.IsTrue(host.IsDirty);
                    Assert.AreEqual("8 + 8", ControlReadExpression(host.Session.DraftNode), "继续编辑保留未提交草稿");
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "原节点零改动");
                    WaitUntil(() => !host.IsTrialRunning, 8000, "切流程取消后在途试算必须有界排空");
                    Assert.IsNotNull(h.TrialSession.FirstResult);
                    Assert.IsTrue(h.TrialSession.FirstResult.RawOutputs.IsDisposed, "切流程排空时迟到试算显示帧必须释放");
                    Assert.AreEqual(0, h.TrialSession.FirstResult.RemainingBusGuardCount);

                    // 选「放弃修改」：关闭会话、丢弃草稿并完成切换，原节点零改动。
                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                    h.Vm.SelectFlowCommand.Execute(secondaryFlow);
                    Assert.AreEqual(2, h.Dialogs.DiscardEditorDraftRequests.Count);
                    Assert.AreSame(secondaryFlow, h.Vm.SelectedFlow, "放弃草稿后完成切流程");
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                    Assert.IsFalse(h.Vm.HasActiveEditor);
                    Assert.AreEqual(1, editor.DisposeCalls);
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "放弃草稿后原节点零改动");
                    Assert.IsFalse(h.Vm.IsDirty);
                    Assert.IsFalse(h.Vm.HasPendingWork, "切流程后无草稿试算残留");
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_08b_ProjectSwitch_DirtyPrompt_KeepOrDiscard()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    string pathA = h.CreateDataComputeProjectFile("e2e-08b-A.VY", withSecondFlow: false);
                    string pathB = h.CreateDataComputeProjectFile("e2e-08b-B.VY", withSecondFlow: false);
                    h.OpenCleanProject(pathA);
                    int openRequestsBefore = h.Dialogs.OpenDialogRequests;
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    ControlledEditor editor = h.ComputeFactory.Editors[0];
                    editor.SetExpression("9 + 9");
                    h.AssertDraftDirty(h.Vm, host, "切工程前修改草稿");

                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(false);
                    h.Vm.OpenProjectCommand.Execute(null);
                    Assert.AreEqual(1, h.Dialogs.DiscardEditorDraftRequests.Count, "切工程前必须弹脏草稿确认");
                    Assert.AreEqual(openRequestsBefore, h.Dialogs.OpenDialogRequests, "继续编辑必须中止切工程且不打开文件选择器");
                    Assert.IsTrue(h.Vm.IsParameterPopupVisible, "继续编辑保留编辑器与草稿");
                    Assert.AreEqual("9 + 9", ControlReadExpression(host.Session.DraftNode));
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node));
                    Assert.AreEqual(0, h.Dialogs.SaveChangesRequests.Count);

                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                    h.Dialogs.OpenPaths.Enqueue(pathB);
                    h.Vm.OpenProjectCommand.Execute(null);
                    Assert.AreEqual(2, h.Dialogs.DiscardEditorDraftRequests.Count);
                    Assert.AreEqual(openRequestsBefore + 1, h.Dialogs.OpenDialogRequests, "放弃草稿后继续打开新工程");
                    Assert.AreEqual("e2e-08b-B.VY", h.Vm.ProjectChipName);
                    Assert.AreEqual(1, editor.DisposeCalls);
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                    Assert.IsFalse(h.Vm.HasActiveEditor);
                    Assert.IsFalse(h.Vm.IsDirty);
                    Assert.AreEqual(0, h.Dialogs.SaveChangesRequests.Count, "编辑器草稿不是工程改动，不得弹工程保存询问");
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_08c_MainFlowRun_DirtyPrompt_KeepOrDiscard_WithZeroDraftWrite()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("e2e-08c.VY", withSecondFlow: false));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    ControlledEditor editor = h.ComputeFactory.Editors[0];
                    editor.SetExpression("11 + 11");
                    h.AssertDraftDirty(h.Vm, host, "运行前修改草稿");

                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(false);
                    StudioRunHistoryEntry refused = AwaitBounded(h.Vm.RunFlowAsync(), 15000, "继续编辑后的运行请求");
                    Assert.IsNull(refused, "选择继续编辑必须中止主流程运行");
                    Assert.AreEqual(1, h.Dialogs.DiscardEditorDraftRequests.Count);
                    Assert.IsTrue(h.Vm.IsParameterPopupVisible, "继续编辑保留编辑器与草稿");
                    Assert.AreEqual("11 + 11", ControlReadExpression(host.Session.DraftNode));
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "未提交草稿不得进入主流程运行");
                    Assert.AreEqual(0, h.Vm.RunHistory.Count);

                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                    StudioRunHistoryEntry entry = AwaitBounded(h.Vm.RunFlowAsync(), 20000, "放弃草稿后的主流程运行");
                    Assert.AreEqual(2, h.Dialogs.DiscardEditorDraftRequests.Count);
                    Assert.IsNotNull(entry, "放弃草稿后主流程应正常运行");
                    Assert.AreEqual(StudioNodeRunState.Ok, entry.OverallState);
                    Assert.AreEqual(1, h.Vm.RunHistory.Count);
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                    Assert.IsFalse(h.Vm.HasActiveEditor);
                    Assert.AreEqual(1, editor.DisposeCalls);
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "放弃草稿后原节点零改动");
                    Assert.IsFalse(h.Vm.IsDirty, "主流程运行不得标脏工程");
                }
            });
        }

        [TestMethod, Timeout(60000)]
        public void E2E_08d_WindowClose_DirtyPromptAndTrialDrain_KeepOrDiscard()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new E2EHarness())
                {
                    h.OpenCleanProject(h.CreateDataComputeProjectFile("e2e-08d.VY", withSecondFlow: false));
                    FlowNodeViewModel node = h.NodeByName("计算0");
                    h.Vm.OpenNodeParametersCommand.Execute(node);
                    var host = (StudioOperatorEditorHostViewModel)h.Vm.ActiveEditorHost;
                    ControlledEditor editor = h.ComputeFactory.Editors[0];
                    editor.SetExpression("12 + 12");
                    h.AssertDraftDirty(h.Vm, host, "关闭前修改草稿");

                    // 选「继续编辑」：TryCloseAsync 拒绝关闭并在 finally 复位关闭冻结。
                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(false);
                    bool refused = AwaitBounded(h.Vm.TryCloseAsync(), 10000, "继续编辑关闭窗口");
                    Assert.IsFalse(refused, "脏草稿选继续编辑必须阻止关闭");
                    Assert.IsFalse(h.Vm.IsClosing, "取消关闭后必须复位关闭冻结标记");
                    Assert.AreEqual(1, h.Dialogs.DiscardEditorDraftRequests.Count);
                    Assert.IsTrue(h.Vm.IsParameterPopupVisible, "继续编辑保留编辑器与草稿");
                    Assert.AreEqual("12 + 12", ControlReadExpression(host.Session.DraftNode));
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node));

                    // 在途试算 + 脏草稿 + 选放弃：关窗前先取消并有界排空试算，再丢弃草稿，原节点零改动。
                    h.TrialSession.ArmFirstRunGate();
                    host.TrialRunCommand.Execute(null);
                    WaitUntil(() => host.IsTrialRunning, 5000, "关闭前草稿试算进入进行中状态");
                    Assert.IsTrue(h.Vm.HasPendingWork, "在途草稿试算必须计入待收敛工作");
                    Assert.IsTrue(h.TrialSession.Entered.Wait(8000), "关闭前草稿试算必须进入闸门");

                    h.Dialogs.DiscardEditorDraftChoices.Enqueue(true);
                    bool approved = AwaitBounded(h.Vm.TryCloseAsync(), 15000, "放弃草稿关闭窗口");
                    Assert.IsTrue(approved, "放弃草稿并排空试算后应允许关闭");
                    Assert.AreEqual(2, h.Dialogs.DiscardEditorDraftRequests.Count);
                    Assert.IsTrue(h.Vm.IsClosing, "放行关闭后保持关闭冻结直至窗口实际关闭");
                    Assert.IsFalse(h.Vm.IsParameterPopupVisible, "关闭前必须收起编辑器浮窗");
                    Assert.IsFalse(h.Vm.HasActiveEditor);
                    Assert.AreEqual(1, editor.DisposeCalls, "关闭前必须释放活跃编辑器会话");
                    Assert.AreEqual("1 + 1", ControlReadExpression(node.Node), "关闭放弃草稿后原节点零改动");
                    Assert.IsFalse(h.Vm.IsDirty);
                    Assert.IsFalse(h.Vm.HasPendingWork, "关闭批准时必须已排空在途试算");
                    Assert.IsNotNull(h.TrialSession.FirstResult);
                    Assert.IsTrue(h.TrialSession.FirstResult.RawOutputs.IsDisposed, "关窗排空时迟到试算显示帧必须释放");
                    Assert.AreEqual(0, h.TrialSession.FirstResult.RemainingBusGuardCount, "关窗排空后 ActiveGuards == 0");
                    Assert.AreEqual(0, h.Dialogs.SaveChangesRequests.Count, "编辑器草稿丢弃不触发工程保存询问");
                    h.Vm.ResetClosingState();
                }
            });
        }

        private static string ControlReadExpression(ProjectNode node)
        {
            JToken token = node != null && node.Parameters != null ? node.Parameters["expression"] : null;
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return string.Empty;
            }

            return token.Type == JTokenType.String ? token.Value<string>() : token.ToString();
        }

        private static MainWindow ShowOffscreenWindow(StudioWindowViewModel vm, int width, int height)
        {
            var window = new MainWindow(vm)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4000,
                Top = -3000,
                Width = width,
                Height = height,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            window.Show();
            StudioStaHelper.Pump(window);
            return window;
        }

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null)
            {
                return null;
            }

            var self = root as T;
            if (self != null)
            {
                return self;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                T found = FindDescendant<T>(VisualTreeHelper.GetChild(root, i));
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static T AwaitBounded<T>(Task<T> task, int timeoutMs, string label)
        {
            Assert.IsNotNull(task, label + " 任务不能为空。");
            Assert.IsTrue(task.Wait(timeoutMs), label + " 超时（" + timeoutMs + " ms）");
            return task.Result;
        }

        private static void WaitUntil(Func<bool> condition, int timeoutMs, string label)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > timeoutMs)
                {
                    Assert.Fail(label + " 超时（" + timeoutMs + " ms）");
                }

                Thread.Sleep(10);
            }
        }

        /// <summary>端到端验收夹具：真实网关 + 真实视图模型 + 组合根工厂注册表 + 可闸门试算会话。</summary>
        private sealed class E2EHarness : IDisposable
        {
            private bool _disposed;

            public E2EHarness()
            {
                WorkDirectory = StudioTestEnv.CreateTempDirectory("b20-e2e");
                Dialogs = new FakeDialogService();
                Gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(WorkDirectory));
                Descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                // B-2.0 端到端验收使用可控工厂覆盖默认装配：显式传入空注册表保持原有降级与只读断言语义不变。
                Registry = new OperatorEditorFactoryRegistry();
                ComputeFactory = new ControlledOperatorEditorFactory(ToolTypeIds.DataCompute);
                CameraFactory = new ControlledOperatorEditorFactory(ToolTypeIds.Camera);
                Registry.Register(ComputeFactory);
                Registry.Register(CameraFactory);
                MainDebugSession = new StudioDebugSession();
                TrialSession = new GatedTrialDebugSession(new StudioDebugSession());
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

            public ControlledOperatorEditorFactory ComputeFactory { get; }

            public ControlledOperatorEditorFactory CameraFactory { get; }

            public StudioDebugSession MainDebugSession { get; }

            public GatedTrialDebugSession TrialSession { get; }

            public StudioWindowViewModel Vm { get; }

            public FlowNodeViewModel NodeByName(string name)
            {
                return Vm.Nodes.First(node => string.Equals(node.Name, name, StringComparison.Ordinal));
            }

            public void OpenCleanProject(string path)
            {
                Dialogs.OpenPaths.Enqueue(path);
                Vm.OpenProjectCommand.Execute(null);
                Assert.IsTrue(Vm.HasProject, "前置：工程必须成功打开");
                Assert.AreEqual(0, Dialogs.ErrorTitles.Count, "打开工程不应出现错误：" + string.Join("；", Dialogs.ErrorTitles));
                Assert.IsFalse(Vm.IsDirty, "前置：新打开工程应为干净状态");
            }

            public void AssertDraftDirty(StudioWindowViewModel vm, StudioOperatorEditorHostViewModel host, string context)
            {
                Assert.IsTrue(host.IsDirty, context + "：草稿必须标脏");
                Assert.IsFalse(vm.IsDirty, context + "：未提交前工程不得标脏");
            }

            /// <summary>生成仅含 2 个 DataCompute 节点的干净 v3 .VY 工程文件（可选追加第二流程）。</summary>
            public string CreateDataComputeProjectFile(string fileName, bool withSecondFlow)
            {
                return CreateProjectFile(fileName, withSecondFlow, false);
            }

            /// <summary>生成含 DataCompute 节点与未注册工厂 Delay 节点的混合可编辑工程。</summary>
            public string CreateMixedToolProjectFile(string fileName)
            {
                return CreateProjectFile(fileName, false, true);
            }

            private string CreateProjectFile(string fileName, bool withSecondFlow, bool includeDelayNode)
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
                    if (includeDelayNode)
                    {
                        mainFlow.Nodes.Add(new ProjectNode
                        {
                            Id = NodeIds.AllocateNextId(document),
                            ToolTypeId = ToolTypeIds.Delay,
                            Name = "延时0",
                            Parameters = new JObject { ["durationMs"] = 1 }
                        });
                    }

                    if (withSecondFlow)
                    {
                        var secondary = new ProjectFlow<JObject> { Name = "副流程" };
                        secondary.Nodes.Add(new ProjectNode
                        {
                            Id = NodeIds.AllocateNextId(document),
                            ToolTypeId = ToolTypeIds.DataCompute,
                            Name = "副计算0",
                            Parameters = new JObject { ["expression"] = "2 + 2" }
                        });
                        document.Flows.Add(secondary);
                    }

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
        }

        /// <summary>可控算子编辑器工厂：按工具类型创建受控编辑器并记录创建次数与实例。</summary>
        private sealed class ControlledOperatorEditorFactory : IStudioOperatorEditorFactory
        {
            public ControlledOperatorEditorFactory(string toolTypeId)
            {
                ToolTypeId = toolTypeId;
            }

            public string ToolTypeId { get; }

            public int CreateCalls { get; private set; }

            public List<ControlledEditor> Editors { get; } = new List<ControlledEditor>();

            public object CreateEditor(ProjectNode node)
            {
                return null;
            }

            public IStudioOperatorEditor CreateStudioEditor(OperatorEditorContext context)
            {
                CreateCalls++;
                var editor = new ControlledEditor(context);
                Editors.Add(editor);
                return editor;
            }
        }

        /// <summary>可控二级编辑器：双页签（basic/run）、可改草稿、默认校验表达式、记录聚焦与试算回调。</summary>
        private sealed class ControlledEditor : IStudioOperatorEditor
        {
            private readonly OperatorEditorContext _context;
            private readonly IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
            private int _validateCalls;
            private int _reloadCalls;
            private int _disposeCalls;

            public ControlledEditor(OperatorEditorContext context)
            {
                _context = context;
                _tabs = new List<OperatorEditorTabDescriptor>
                {
                    new OperatorEditorTabDescriptor("basic", "基本参数", B20TestFixtures.CreateSampleTabContent("基本参数")),
                    new OperatorEditorTabDescriptor("run", "运行参数", B20TestFixtures.CreateSampleTabContent("运行参数"))
                };
            }

            public string ToolTypeId => _context.ToolTypeId;

            public bool IsReadOnlyFallback => false;

            public IReadOnlyList<OperatorEditorTabDescriptor> Tabs => _tabs;

            public int ValidateCalls => _validateCalls;

            public int ReloadCalls => _reloadCalls;

            public int DisposeCalls => _disposeCalls;

            public int FocusCalls { get; private set; }

            public string FocusedTabKey { get; private set; } = string.Empty;

            public string FocusedFieldKey { get; private set; } = string.Empty;

            public List<long> AppliedTrialGenerations { get; } = new List<long>();

            public List<StudioNodeRunState> AppliedTrialStates { get; } = new List<StudioNodeRunState>();

            public void SetExpression(string expression)
            {
                _context.DraftNode.Parameters["expression"] = expression;
                _context.NotifyDraftMutated();
            }

            public OperatorEditorValidationSummary ValidateAndSyncToDraft(ProjectNode draftNode)
            {
                _validateCalls++;
                string expression = ControlReadExpression(draftNode);
                if (string.IsNullOrWhiteSpace(expression))
                {
                    return new OperatorEditorValidationSummary(new[]
                    {
                        OperatorEditorValidationIssue.Error("expression", "basic", "EMPTY_EXPR", "表达式不能为空")
                    });
                }

                if (expression.StartsWith("!", StringComparison.Ordinal))
                {
                    return new OperatorEditorValidationSummary(new[]
                    {
                        OperatorEditorValidationIssue.Error("expression", "basic", "INVALID_EXPR", "表达式非法：" + expression)
                    });
                }

                return OperatorEditorValidationSummary.Valid;
            }

            public void ReloadFromDraft(ProjectNode draftNode)
            {
                _reloadCalls++;
            }

            public void OnTrialResultApplied(OperatorEditorTrialSnapshot trialSnapshot)
            {
                AppliedTrialGenerations.Add(trialSnapshot.GenerationId);
                AppliedTrialStates.Add(trialSnapshot.NodeState);
            }

            public bool TryFocusField(string tabKey, string fieldKey)
            {
                FocusCalls++;
                FocusedTabKey = tabKey ?? string.Empty;
                FocusedFieldKey = fieldKey ?? string.Empty;
                return true;
            }

            public void Dispose()
            {
                _disposeCalls++;
            }
        }

        /// <summary>可闸门试算调试会话：首次运行在内部产出结果后按闸门或取消令牌释放，用于验证迟到回调过滤与有界排空。</summary>
        private sealed class GatedTrialDebugSession : IStudioDebugSession
        {
            private readonly IStudioDebugSession _inner;
            private readonly object _sync = new object();
            private TaskCompletionSource<bool> _gate;
            private TaskCompletionSource<bool> _entered;
            private bool _gateFirstRun;
            private int _runCallCount;
            private int _disposed;

            public GatedTrialDebugSession(IStudioDebugSession inner)
            {
                _inner = inner;
            }

            public StudioDebugRunResult FirstResult { get; private set; }

            public int RunCallCount => _runCallCount;

            public bool IsRunning => _inner.IsRunning;

            public long CurrentGenerationId => _inner.CurrentGenerationId;

            public Task Entered
            {
                get
                {
                    lock (_sync)
                    {
                        return _entered == null ? Task.FromResult(true) : _entered.Task;
                    }
                }
            }

            public void ArmFirstRunGate()
            {
                lock (_sync)
                {
                    _gateFirstRun = true;
                    _gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            public void ReleaseFirstRunGate()
            {
                TaskCompletionSource<bool> gate;
                lock (_sync)
                {
                    gate = _gate;
                }

                if (gate != null)
                {
                    gate.TrySetResult(true);
                }
            }

            public async Task<StudioDebugRunResult> RunOnceAsync(
                ProjectFlow<JObject> flow,
                StudioDebugRunOptions options,
                CancellationToken cancellationToken)
            {
                int call = Interlocked.Increment(ref _runCallCount);
                cancellationToken.ThrowIfCancellationRequested();
                StudioDebugRunResult result = await _inner.RunOnceAsync(flow, options, cancellationToken).ConfigureAwait(false);
                if (call == 1)
                {
                    FirstResult = result;
                }

                TaskCompletionSource<bool> gate = null;
                TaskCompletionSource<bool> entered = null;
                lock (_sync)
                {
                    if (call == 1 && _gateFirstRun)
                    {
                        gate = _gate;
                        entered = _entered;
                    }
                }

                if (gate != null)
                {
                    entered.TrySetResult(true);
                    var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (cancellationToken.Register(() => canceled.TrySetResult(true)))
                    {
                        await Task.WhenAny(gate.Task, canceled.Task).ConfigureAwait(false);
                    }
                }

                return result;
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
    }
}
