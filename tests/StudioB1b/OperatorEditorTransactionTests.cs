using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Studio.B1b.Tests;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2.0 02-transaction 编辑器事务定向测试（纯逻辑与真实独立调试会话，无实窗）：
    /// 深拷贝草稿隔离与脏检测、三级子草稿 ApplySubDraft（TBD-07）、全量校验拦错零脏写（TBD-29 确定）、
    /// 双击同节点复用、切节点/关闭脏询问与取消零脏写、只读保护拦截、无工厂/工厂异常优雅降级只读兜底、
    /// 试算前缀克隆不改原流、连续试算取消前一次与迟到回调释放显示帧（ActiveGuards == 0）与有界排空。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class OperatorEditorTransactionTests
    {
        private static readonly VisionToolDescriptor ComputeDescriptor = new VisionToolDescriptor(
            ToolTypeIds.DataCompute,
            "数据",
            "数据计算",
            null,
            null,
            new[] { new PortDescriptor("Result", "结果", ToolPortValueKind.Number) },
            null);

        [TestMethod]
        public void Session_DraftIsolation_DirtyTracking_ResetAndCommit()
        {
            ProjectNode target = ComputeNode("n_0001", "计算0", "1 + 1");
            target.ModelPath = "models/a.shm";
            target.CalibrationRef = "calib_0";
            target.IsEnabled = true;

            var session = new OperatorEditorSession("流程甲", target, descriptor: ComputeDescriptor);
            var editor = new StubEditor(session.Context);
            session.AttachEditor(editor);

            Assert.AreEqual("流程甲", session.FlowName);
            Assert.AreEqual("n_0001", session.NodeId);
            Assert.AreEqual(ToolTypeIds.DataCompute, session.ToolTypeId);
            Assert.IsFalse(session.IsReadOnly);
            Assert.AreEqual(string.Empty, session.ReadOnlyReason);
            Assert.AreSame(session.DraftNode, session.Context.DraftNode);
            Assert.AreNotSame(target, session.DraftNode);
            Assert.AreNotSame(target.Parameters, session.DraftNode.Parameters);
            Assert.IsTrue(JToken.DeepEquals(target.Parameters, session.DraftNode.Parameters));
            Assert.IsFalse(session.IsDirty);
            Assert.IsFalse(session.RefreshDirtyState());
            Assert.IsTrue(session.LastValidation.IsValid);
            Assert.AreEqual(0, session.PendingModelInvalidationPaths.Count);

            // 草稿改动与原节点严格隔离，通知后标脏。
            session.DraftNode.Parameters["expression"] = "2 + 3";
            Assert.AreEqual("1 + 1", (string)target.Parameters["expression"]);
            Assert.IsFalse(session.IsDirty, "未通知前脏状态不自动刷新");
            session.Context.NotifyDraftMutated();
            Assert.IsTrue(session.IsDirty);
            Assert.IsTrue(session.RefreshDirtyState());

            // 嵌套结构参数同样按 JToken.DeepEquals 精确比对。
            session.DraftNode.Parameters["mNested"] = new JObject { ["x"] = 1 };
            Assert.IsTrue(session.RefreshDirtyState());
            ((JObject)session.DraftNode.Parameters["mNested"])["x"] = 2;
            Assert.IsTrue(session.RefreshDirtyState());

            // 重置草稿回到基线并通知编辑器重载。
            session.ResetDraft();
            Assert.IsFalse(session.IsDirty);
            Assert.AreEqual("1 + 1", (string)session.DraftNode.Parameters["expression"]);
            Assert.IsFalse(session.DraftNode.Parameters.ContainsKey("mNested"));
            Assert.AreEqual(1, editor.ReloadCalls);

            // 核心字段逐项纳入脏检测。
            session.DraftNode.ModelPath = "models/b.shm";
            Assert.IsTrue(session.RefreshDirtyState());
            session.ResetDraft();
            session.DraftNode.CalibrationRef = "calib_1";
            Assert.IsTrue(session.RefreshDirtyState());
            session.ResetDraft();
            session.DraftNode.IsEnabled = false;
            Assert.IsTrue(session.RefreshDirtyState());
            session.ResetDraft();
            Assert.IsFalse(session.IsDirty);

            // 校验通过后原子写回原节点，基线对齐使脏状态清零。
            session.DraftNode.Parameters["expression"] = "6 * 7";
            session.Context.NotifyDraftMutated();
            Assert.IsTrue(session.IsDirty);
            OperatorEditorValidationSummary validation;
            Assert.IsTrue(session.TryCommitToTarget(target, out validation));
            Assert.IsTrue(validation.IsValid);
            Assert.AreSame(validation, session.LastValidation);
            Assert.AreEqual(1, editor.ValidateCalls);
            Assert.AreEqual("6 * 7", (string)target.Parameters["expression"]);
            Assert.AreNotSame(session.DraftNode.Parameters, target.Parameters);
            Assert.IsFalse(session.IsDirty);

            // 提交后继续编辑草稿不得影响已写回的原节点。
            session.DraftNode.Parameters["expression"] = "99";
            session.Context.NotifyDraftMutated();
            Assert.AreEqual("6 * 7", (string)target.Parameters["expression"]);
            Assert.IsTrue(session.RefreshDirtyState());

            // 丢弃草稿幂等释放编辑器且原节点零改动。
            session.Discard();
            Assert.AreEqual(1, editor.DisposeCalls);
            Assert.AreEqual("6 * 7", (string)target.Parameters["expression"]);
            Assert.IsFalse(session.IsDirty);
            session.Discard();
            session.Dispose();
            Assert.AreEqual(1, editor.DisposeCalls);
        }

        [TestMethod]
        public void Session_ApplySubDraft_Tbd07_OnlyMutatesDraft_AndRegistersPendingPaths()
        {
            ProjectNode target = ComputeNode("n_0001", "匹配0", "1 + 1");
            target.ModelPath = "models/old.shm";
            var session = new OperatorEditorSession("流程甲", target, descriptor: ComputeDescriptor);
            var editor = new StubEditor(session.Context);
            session.AttachEditor(editor);

            session.ApplySubDraft(
                draft =>
                {
                    draft.ModelPath = "models/new.shm";
                    draft.Parameters["mMinScore"] = 0.8;
                },
                "models/new.shm");

            Assert.AreEqual("models/old.shm", target.ModelPath);
            Assert.AreEqual("1 + 1", (string)target.Parameters["expression"]);
            Assert.IsFalse(target.Parameters.ContainsKey("mMinScore"));
            Assert.AreEqual("models/new.shm", session.DraftNode.ModelPath);
            Assert.AreEqual(0.8, (double)session.DraftNode.Parameters["mMinScore"]);
            Assert.IsTrue(session.IsDirty);
            Assert.AreEqual(1, session.PendingModelInvalidationPaths.Count);
            Assert.AreEqual("models/new.shm", session.PendingModelInvalidationPaths[0]);
            Assert.AreEqual(1, editor.ReloadCalls);

            // 相同模型路径去重，不同路径按登记顺序追加。
            session.ApplySubDraft(draft => draft.Parameters["mMinScore"] = 0.7, "  models/new.shm  ");
            session.ApplySubDraft(draft => draft.Parameters["mMinScore"] = 0.6, "models/other.shm");
            Assert.AreEqual(2, session.PendingModelInvalidationPaths.Count);
            Assert.AreEqual("models/new.shm", session.PendingModelInvalidationPaths[0]);
            Assert.AreEqual("models/other.shm", session.PendingModelInvalidationPaths[1]);

            // 重置草稿同时撤销未提交的待失效路径登记。
            session.ResetDraft();
            Assert.AreEqual(0, session.PendingModelInvalidationPaths.Count);
            Assert.IsFalse(session.IsDirty);
            Assert.AreEqual("models/old.shm", session.DraftNode.ModelPath);
            Assert.AreEqual("models/old.shm", target.ModelPath);

            Assert.ThrowsException<ArgumentNullException>(() => session.ApplySubDraft(null));

            // 只读会话禁止任何子草稿写入。
            var readOnlySession = new OperatorEditorSession("流程甲", target, true, "只读保护");
            readOnlySession.AttachEditor(new StubEditor(readOnlySession.Context));
            Assert.ThrowsException<InvalidOperationException>(
                () => readOnlySession.ApplySubDraft(draft => draft.Parameters["expression"] = "bad"));
            Assert.AreEqual("1 + 1", (string)readOnlySession.DraftNode.Parameters["expression"]);
            Assert.IsFalse(readOnlySession.IsDirty);
            readOnlySession.Dispose();
            session.Dispose();
        }

        [TestMethod]
        public void Session_TryCommit_InvalidValidation_BlocksWrite_AndLeavesTargetUntouched()
        {
            ProjectNode target = ComputeNode("n_0001", "计算0", "1 + 1");
            target.ModelPath = "models/a.shm";
            target.CalibrationRef = "calib_0";
            string parametersBefore = target.Parameters.ToString(Formatting.None);

            var session = new OperatorEditorSession("流程甲", target, descriptor: ComputeDescriptor);
            var editor = new StubEditor(session.Context);
            session.AttachEditor(editor);

            // 编辑器在校验同步时改写草稿并返回错误：必须阻断写回，原节点三字段零改动。
            editor.ValidateAction = draft => draft.Parameters["expression"] = "bad";
            editor.ValidateHandler = draft => new OperatorEditorValidationSummary(new[]
            {
                OperatorEditorValidationIssue.Warning("mMinScore", "run", "LOW_SCORE", "阈值偏低"),
                OperatorEditorValidationIssue.Error("expression", "basic", "INVALID_EXPR", "表达式非法")
            });

            OperatorEditorValidationSummary validation;
            Assert.IsFalse(session.TryCommitToTarget(target, out validation));
            Assert.IsFalse(validation.IsValid);
            Assert.AreEqual(2, validation.Issues.Count);
            Assert.IsNotNull(validation.FirstError);
            Assert.AreEqual("INVALID_EXPR", validation.FirstError.ErrorCode);
            Assert.AreEqual("expression", validation.FirstError.FieldKey);
            Assert.AreEqual("basic", validation.FirstError.TabKey);
            Assert.IsFalse(validation.FirstError.IsWarning);
            Assert.AreSame(validation, session.LastValidation);
            Assert.AreEqual(parametersBefore, target.Parameters.ToString(Formatting.None));
            Assert.AreEqual("models/a.shm", target.ModelPath);
            Assert.AreEqual("calib_0", target.CalibrationRef);
            Assert.AreEqual("bad", (string)session.DraftNode.Parameters["expression"], "校验失败保留草稿供用户修正");
            Assert.IsTrue(session.IsDirty);
            Assert.AreEqual(1, editor.ValidateCalls);

            // 编辑器返回 null 校验结果同样按失败处理，绝不放行写回。
            editor.ValidateAction = null;
            editor.ValidateHandler = draft => null;
            Assert.IsFalse(session.TryCommitToTarget(target, out validation));
            Assert.IsFalse(validation.IsValid);
            Assert.AreEqual("OPERATOR_EDITOR_VALIDATION_NULL", validation.FirstError.ErrorCode);
            Assert.AreEqual(parametersBefore, target.Parameters.ToString(Formatting.None));

            // 仅含警告时视为有效并允许提交。
            editor.ValidateHandler = draft => new OperatorEditorValidationSummary(new[]
            {
                OperatorEditorValidationIssue.Warning("mMinScore", "run", "LOW_SCORE", "阈值偏低")
            });
            Assert.IsTrue(session.TryCommitToTarget(target, out validation));
            Assert.IsTrue(validation.IsValid);
            Assert.IsNull(validation.FirstError);
            Assert.AreEqual(1, validation.Issues.Count);
            Assert.IsTrue(validation.Issues[0].IsWarning);
            Assert.AreEqual("bad", (string)target.Parameters["expression"]);

            // 目标节点身份不一致时拒绝写回。
            ProjectNode wrongTarget = ComputeNode("n_9999", "其它0", "0");
            Assert.IsFalse(session.TryCommitToTarget(wrongTarget, out validation));
            Assert.AreEqual("OPERATOR_EDITOR_TARGET_MISMATCH", validation.FirstError.ErrorCode);
            Assert.AreEqual("0", (string)wrongTarget.Parameters["expression"]);

            Assert.ThrowsException<ArgumentNullException>(() => session.TryCommitToTarget(null, out validation));
            session.Dispose();
        }

        [TestMethod]
        public void Session_ReadOnly_RejectsCommit_WithoutValidatingOrTouchingTarget()
        {
            ProjectNode target = ComputeNode("n_0001", "计算0", "1 + 1");
            var session = new OperatorEditorSession("流程甲", target, true, "工程处于只读保护", ComputeDescriptor);
            var editor = new StubEditor(session.Context);
            session.AttachEditor(editor);

            Assert.IsTrue(session.IsReadOnly);
            Assert.AreEqual("工程处于只读保护", session.ReadOnlyReason);
            Assert.IsTrue(session.Context.IsReadOnly);

            OperatorEditorValidationSummary validation;
            Assert.IsFalse(session.TryCommitToTarget(target, out validation));
            Assert.IsFalse(validation.IsValid);
            Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", validation.FirstError.ErrorCode);
            Assert.AreEqual(0, editor.ValidateCalls);
            Assert.AreEqual("1 + 1", (string)target.Parameters["expression"]);
            session.Dispose();
        }

        [TestMethod]
        public async Task Coordinator_DoubleClickSameNode_ReusesActiveSession_WithoutLosingDraft()
        {
            var prompt = new DiscardPrompt();
            var factory = new RecordingFactory(ToolTypeIds.DataCompute);
            var registry = new OperatorEditorFactoryRegistry();
            registry.Register(factory);
            using (var coordinator = new OperatorEditorCoordinator(
                registry,
                new[] { ComputeDescriptor },
                null,
                prompt.Confirm))
            {
                ProjectNode target = ComputeNode("n_0001", "计算0", "1 + 1");
                OperatorEditorSession first = await coordinator.OpenAsync("流程甲", target);
                Assert.IsNotNull(first);
                Assert.AreSame(first, coordinator.ActiveSession);
                Assert.IsTrue(coordinator.HasActiveSession);
                Assert.IsFalse(first.IsReadOnly);
                Assert.IsInstanceOfType(first.Editor, typeof(StubEditor));
                StubEditor firstEditor = factory.LastEditor;
                Assert.AreEqual(1, factory.CreateCalls);
                Assert.IsTrue(JToken.DeepEquals(target.Parameters, first.DraftNode.Parameters));

                first.DraftNode.Parameters["expression"] = "7 * 7";
                first.Context.NotifyDraftMutated();
                Assert.IsTrue(first.IsDirty);

                ProjectNode reopenedNode = ComputeNode("n_0001", "计算0", "1 + 1");
                OperatorEditorSession second = await coordinator.OpenAsync("流程甲", reopenedNode);
                Assert.AreSame(first, second, "双击同 (FlowName, NodeId) 必须复用活跃会话");
                Assert.AreEqual(1, factory.CreateCalls);
                Assert.AreEqual(0, prompt.Calls, "同节点复用不得触发丢弃确认");
                Assert.AreEqual("7 * 7", (string)second.DraftNode.Parameters["expression"]);
                Assert.AreEqual("1 + 1", (string)target.Parameters["expression"]);
                Assert.AreEqual(0, factory.LastEditor.DisposeCalls);

                // 不同流程的同 ID 节点视为不同会话，需先走关闭确认。
                prompt.Result = false;
                OperatorEditorSession otherFlow = await coordinator.OpenAsync("流程乙", reopenedNode);
                Assert.IsNull(otherFlow);
                Assert.AreSame(first, coordinator.ActiveSession);
                Assert.AreEqual(1, prompt.Calls);
                Assert.AreEqual("计算0", prompt.NodeNames[0]);

                prompt.Result = true;
                OperatorEditorSession switched = await coordinator.OpenAsync("流程乙", reopenedNode);
                Assert.IsNotNull(switched);
                Assert.AreSame(switched, coordinator.ActiveSession);
                Assert.AreEqual("流程乙", switched.FlowName);
                Assert.AreEqual(1, firstEditor.DisposeCalls);
                Assert.AreEqual(2, prompt.Calls);
                StubEditor secondEditor = factory.LastEditor;
                Assert.AreNotSame(firstEditor, secondEditor);
                Assert.AreSame(switched.Editor, secondEditor);
            }
        }

        [TestMethod]
        public async Task Coordinator_DirtyPrompt_OnSwitchAndClose_KeepsDraftOrDiscards()
        {
            var prompt = new DiscardPrompt();
            var factory = new RecordingFactory(ToolTypeIds.DataCompute);
            var registry = new OperatorEditorFactoryRegistry();
            registry.Register(factory);
            ProjectNode targetA = ComputeNode("n_0001", "计算0", "1 + 1");
            ProjectNode targetB = ComputeNode("n_0002", "计算1", "2 + 2");
            using (var coordinator = new OperatorEditorCoordinator(
                registry,
                new[] { ComputeDescriptor },
                null,
                prompt.Confirm))
            {
                OperatorEditorSession sessionA = await coordinator.OpenAsync("流程甲", targetA);
                StubEditor editorA = factory.LastEditor;
                sessionA.DraftNode.Parameters["expression"] = "3 * 3";
                sessionA.Context.NotifyDraftMutated();

                // 用户选择「继续编辑」：中止切换，草稿与编辑器保持原样。
                prompt.Result = false;
                Assert.IsNull(await coordinator.OpenAsync("流程甲", targetB));
                Assert.AreSame(sessionA, coordinator.ActiveSession);
                Assert.AreEqual("3 * 3", (string)sessionA.DraftNode.Parameters["expression"]);
                Assert.AreEqual(0, editorA.DisposeCalls);
                Assert.AreEqual("计算0", prompt.NodeNames[0]);

                // 再次选择「继续编辑」：关闭被中止。
                Assert.IsFalse(await coordinator.CloseAsync());
                Assert.AreSame(sessionA, coordinator.ActiveSession);
                Assert.AreEqual(2, prompt.Calls);
                Assert.AreEqual(0, editorA.DisposeCalls);
                Assert.AreEqual("1 + 1", (string)targetA.Parameters["expression"]);

                // 用户选择「放弃修改」：放行切换，旧草稿丢弃且原节点零改动。
                prompt.Result = true;
                OperatorEditorSession sessionB = await coordinator.OpenAsync("流程甲", targetB);
                Assert.IsNotNull(sessionB);
                Assert.AreSame(sessionB, coordinator.ActiveSession);
                Assert.AreEqual("n_0002", sessionB.NodeId);
                Assert.AreEqual(3, prompt.Calls);
                Assert.AreEqual(1, editorA.DisposeCalls);
                Assert.AreEqual("1 + 1", (string)((JObject)targetA.Parameters)["expression"]);
                Assert.IsNull(targetA.ModelPath);

                // 未改动时关闭不询问并直接释放。
                StubEditor editorB = factory.LastEditor;
                int callsBefore = prompt.Calls;
                Assert.IsTrue(await coordinator.CloseAsync());
                Assert.AreEqual(callsBefore, prompt.Calls);
                Assert.IsNull(coordinator.ActiveSession);
                Assert.AreEqual(1, editorB.DisposeCalls);
                Assert.IsFalse(coordinator.HasActiveSession);

                // 关闭后再次打开同节点创建全新会话。
                OperatorEditorSession reopened = await coordinator.OpenAsync("流程甲", targetA);
                Assert.AreNotSame(sessionA, reopened);
                Assert.AreEqual(3, factory.CreateCalls);
            }
        }

        [TestMethod]
        public async Task Coordinator_WithoutConfirmCallback_NeverSilentlyDiscardsDirtyDraft()
        {
            var factory = new RecordingFactory(ToolTypeIds.DataCompute);
            var registry = new OperatorEditorFactoryRegistry();
            registry.Register(factory);
            using (var coordinator = new OperatorEditorCoordinator(registry, new[] { ComputeDescriptor }))
            {
                ProjectNode target = ComputeNode("n_0001", "计算0", "1 + 1");
                OperatorEditorSession session = await coordinator.OpenAsync("流程甲", target);
                session.DraftNode.Parameters["expression"] = "42";
                session.Context.NotifyDraftMutated();

                Assert.IsFalse(await coordinator.CloseAsync());
                Assert.AreSame(session, coordinator.ActiveSession);
                Assert.AreEqual("42", (string)session.DraftNode.Parameters["expression"]);
                Assert.AreEqual(0, factory.LastEditor.DisposeCalls);
            }
        }

        [TestMethod]
        public async Task Coordinator_ReadOnlyProtectedProject_ForcesReadOnly_AndBlocksWritesAndTrial()
        {
            var factory = new RecordingFactory(ToolTypeIds.DataCompute);
            var registry = new OperatorEditorFactoryRegistry();
            registry.Register(factory);
            using (var coordinator = new OperatorEditorCoordinator(registry, new[] { ComputeDescriptor }))
            {
                ProjectNode target = ComputeNode("n_0001", "计算0", "1 + 1");
                OperatorEditorSession session = await coordinator.OpenAsync(
                    "流程甲",
                    target,
                    true,
                    "工程包含未安装扩展的数据，只读保护");
                Assert.IsNotNull(session);
                Assert.IsTrue(session.IsReadOnly);
                Assert.AreEqual("工程包含未安装扩展的数据，只读保护", session.ReadOnlyReason);
                Assert.IsTrue(session.Context.IsReadOnly);
                Assert.AreEqual("工程包含未安装扩展的数据，只读保护", session.Context.ReadOnlyReason);
                Assert.IsInstanceOfType(session.Editor, typeof(StubEditor));
                var editor = (StubEditor)session.Editor;

                OperatorEditorValidationSummary validation;
                Assert.IsFalse(session.TryCommitToTarget(target, out validation));
                Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", validation.FirstError.ErrorCode);
                Assert.AreEqual(0, editor.ValidateCalls);
                Assert.AreEqual("1 + 1", (string)target.Parameters["expression"]);
                Assert.ThrowsException<InvalidOperationException>(
                    () => session.ApplySubDraft(draft => draft.Parameters["expression"] = "bad"));

                ProjectFlow<JObject> flow = NewFlow("流程甲", target);
                await Assert.ThrowsExceptionAsync<InvalidOperationException>(
                    () => coordinator.RunActiveDraftTrialAsync(flow, new StudioDebugRunOptions(), CancellationToken.None));
            }

            // 未显式提供原因时使用默认只读说明。
            using (var second = new OperatorEditorCoordinator(registry, new[] { ComputeDescriptor }))
            {
                ProjectNode target = ComputeNode("n_0002", "计算1", "2 + 2");
                OperatorEditorSession session = await second.OpenAsync("流程甲", target, true);
                Assert.IsTrue(session.IsReadOnly);
                Assert.AreEqual(OperatorEditorCoordinator.DefaultReadOnlyReason, session.ReadOnlyReason);
            }
        }

        [TestMethod]
        public async Task Coordinator_MissingOrBrokenFactory_DegradesToReadOnlyFallback_WithoutCrash()
        {
            ProjectNode target = ComputeNode("n_0001", "计算0", "2 + 3");
            target.Parameters["mMinScore"] = 0.8;
            target.Parameters["mNested"] = new JObject { ["a"] = 1 };

            // 情况 1：注册表为空（组合根默认空注册表）。
            using (var emptyCoordinator = new OperatorEditorCoordinator(new OperatorEditorFactoryRegistry(), new[] { ComputeDescriptor }))
            {
                OperatorEditorSession session = await emptyCoordinator.OpenAsync("流程甲", target);
                Assert.IsNotNull(session);
                Assert.IsTrue(session.IsReadOnly);
                Assert.AreEqual(OperatorEditorCoordinator.MissingFactoryReadOnlyReason, session.ReadOnlyReason);
                Assert.IsTrue(session.Context.IsReadOnly);
                var fallback = session.Editor as ReadOnlyFallbackOperatorEditor;
                Assert.IsNotNull(fallback, "无工厂时必须降级为只读兜底编辑器");
                Assert.IsTrue(fallback.IsReadOnlyFallback);
                Assert.AreEqual(ToolTypeIds.DataCompute, fallback.ToolTypeId);
                Assert.AreEqual(2, fallback.Tabs.Count);
                Assert.AreEqual("parameters", fallback.Tabs[0].TabKey);
                Assert.AreEqual("outputs", fallback.Tabs[1].TabKey);

                IReadOnlyList<ReadOnlyFallbackParameterEntry> parameterRows =
                    (IReadOnlyList<ReadOnlyFallbackParameterEntry>)fallback.Tabs[0].Content;
                Assert.AreEqual(3, parameterRows.Count);
                Assert.AreEqual("expression", parameterRows[0].Key);
                Assert.AreEqual("2 + 3", parameterRows[0].Value);
                Assert.AreEqual("mMinScore", parameterRows[1].Key);
                Assert.AreEqual("0.8", parameterRows[1].Value);
                Assert.AreEqual("mNested", parameterRows[2].Key);
                Assert.AreEqual("{\"a\":1}", parameterRows[2].Value);

                IReadOnlyList<ReadOnlyFallbackPortEntry> portRows =
                    (IReadOnlyList<ReadOnlyFallbackPortEntry>)fallback.Tabs[1].Content;
                Assert.AreEqual(1, portRows.Count);
                Assert.AreEqual("Result", portRows[0].Name);
                Assert.AreEqual("结果", portRows[0].DisplayName);
                Assert.AreEqual(ToolPortValueKind.Number, portRows[0].ValueKind);
                Assert.AreEqual("数值", portRows[0].ValueKindText);

                OperatorEditorValidationSummary validation;
                Assert.IsFalse(session.TryCommitToTarget(target, out validation));
                Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", validation.FirstError.ErrorCode);
                Assert.AreEqual("2 + 3", (string)target.Parameters["expression"]);
                Assert.ThrowsException<InvalidOperationException>(
                    () => session.ApplySubDraft(draft => draft.Parameters["expression"] = "9"));
                Assert.IsTrue(fallback.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                Assert.IsFalse(fallback.TryFocusField("parameters", "expression"));

                // 兜底编辑器支持重载草稿与接收试算结果（仅记录纯值）。
                var nextDraft = ComputeNode("n_0001", "计算0", "8 * 8");
                fallback.ReloadFromDraft(nextDraft);
                Assert.AreEqual("8 * 8", parameterRows[0].Value);
                Assert.AreSame(parameterRows, fallback.Tabs[0].Content);
                using (var trial = new OperatorEditorTrialSnapshot(
                    7,
                    "n_0001",
                    StudioNodeRunState.Ok,
                    12.5,
                    string.Empty,
                    "试算通过",
                    null,
                    null))
                {
                    fallback.OnTrialResultApplied(trial);
                    Assert.AreEqual(7, fallback.LastTrialGenerationId);
                    Assert.AreEqual(StudioNodeRunState.Ok, fallback.LastTrialNodeState);
                    Assert.AreEqual("试算通过", fallback.LastTrialMessage);
                }

                Assert.ThrowsException<ArgumentNullException>(() => fallback.OnTrialResultApplied(null));
                fallback.Dispose();
                fallback.Dispose();
            }

            // 情况 2：仅实现纯 C# IOperatorEditorFactory（非 WPF 强类型工厂）→ 降级只读兜底。
            var plainRegistry = new OperatorEditorFactoryRegistry();
            plainRegistry.Register(new PlainFlowOnlyFactory(ToolTypeIds.DataCompute));
            using (var plainCoordinator = new OperatorEditorCoordinator(plainRegistry, new[] { ComputeDescriptor }))
            {
                OperatorEditorSession session = await plainCoordinator.OpenAsync("流程甲", target);
                Assert.IsTrue(session.IsReadOnly);
                Assert.IsInstanceOfType(session.Editor, typeof(ReadOnlyFallbackOperatorEditor));
            }

            // 情况 3：工厂返回 null → 降级只读兜底。
            var nullFactory = new RecordingFactory(ToolTypeIds.DataCompute)
            {
                CreateHandler = context => null
            };
            var nullRegistry = new OperatorEditorFactoryRegistry();
            nullRegistry.Register(nullFactory);
            using (var nullCoordinator = new OperatorEditorCoordinator(nullRegistry, new[] { ComputeDescriptor }))
            {
                OperatorEditorSession session = await nullCoordinator.OpenAsync("流程甲", target);
                Assert.IsTrue(session.IsReadOnly);
                Assert.IsInstanceOfType(session.Editor, typeof(ReadOnlyFallbackOperatorEditor));
                Assert.AreEqual(1, nullFactory.CreateCalls);
            }

            // 情况 4：工厂抛出异常 → 不崩溃并降级只读兜底。
            var throwingFactory = new RecordingFactory(ToolTypeIds.DataCompute)
            {
                CreateHandler = context => throw new InvalidOperationException("模拟工厂初始化失败")
            };
            var throwingRegistry = new OperatorEditorFactoryRegistry();
            throwingRegistry.Register(throwingFactory);
            using (var throwingCoordinator = new OperatorEditorCoordinator(throwingRegistry, new[] { ComputeDescriptor }))
            {
                OperatorEditorSession session = await throwingCoordinator.OpenAsync("流程甲", target);
                Assert.IsNotNull(session);
                Assert.IsTrue(session.IsReadOnly);
                Assert.IsInstanceOfType(session.Editor, typeof(ReadOnlyFallbackOperatorEditor));
                Assert.AreEqual(1, throwingFactory.CreateCalls);
                OperatorEditorValidationSummary validation;
                Assert.IsFalse(session.TryCommitToTarget(target, out validation));
                Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", validation.FirstError.ErrorCode);
            }
        }

        [TestMethod]
        public void BuildTrialFlow_ClonesPrefixToTarget_AndNeverMutatesSourceFlow()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "试算流程",
                ComputeNode("n_0001", "计算0", "1 + 1"),
                ComputeNode("n_0002", "计算1", "2 + 2"),
                ComputeNode("n_0003", "计算2", "3 + 3"));
            flow.Variables.Numbers["x"] = 1.5;
            flow.Variables.Integers["n"] = 7;
            flow.Variables.Flags["flag"] = true;
            flow.Variables.Text["name"] = "abc";
            flow.Station = new JObject { ["stationKey"] = "stationValue" };

            ProjectNode draft = ComputeNode("n_0002", "计算1", "5 * 5");
            draft.ModelPath = "models/m.shm";
            draft.CalibrationRef = "calib_9";
            draft.IsEnabled = false;

            ProjectFlow<JObject> trial = OperatorDraftTrialService.BuildTrialFlow(flow, "n_0002", draft);

            Assert.AreNotSame(flow, trial);
            Assert.AreEqual("试算流程", trial.Name);
            Assert.AreEqual(2, trial.Nodes.Count, "试算流只保留到目标节点为止的前缀");
            Assert.AreEqual("n_0001", trial.Nodes[0].Id);
            Assert.AreEqual("n_0002", trial.Nodes[1].Id);

            ProjectNode trialTarget = trial.Nodes[1];
            Assert.AreNotSame(draft, trialTarget);
            Assert.AreNotSame(draft.Parameters, trialTarget.Parameters);
            Assert.AreEqual("5 * 5", (string)trialTarget.Parameters["expression"]);
            Assert.AreEqual("models/m.shm", trialTarget.ModelPath);
            Assert.AreEqual("calib_9", trialTarget.CalibrationRef);
            Assert.IsFalse(trialTarget.IsEnabled);

            // 克隆节点与草稿、原流程严格隔离。
            trialTarget.Parameters["expression"] = "changed";
            Assert.AreEqual("5 * 5", (string)draft.Parameters["expression"]);
            Assert.AreEqual("2 + 2", (string)flow.Nodes[1].Parameters["expression"]);
            ((JObject)trial.Nodes[0].Parameters)["expression"] = "changed-prefix";
            Assert.AreEqual("1 + 1", (string)flow.Nodes[0].Parameters["expression"]);

            // 原流程结构、变量表与工站段零改动。
            Assert.AreEqual(3, flow.Nodes.Count);
            Assert.IsNull(flow.Nodes[1].ModelPath);
            Assert.AreEqual(1.5, trial.Variables.Numbers["x"]);
            Assert.AreEqual(7, trial.Variables.Integers["n"]);
            Assert.IsTrue(trial.Variables.Flags["flag"]);
            Assert.AreEqual("abc", trial.Variables.Text["name"]);
            trial.Variables.Numbers["x"] = 99.0;
            Assert.AreEqual(1.5, flow.Variables.Numbers["x"]);
            Assert.AreNotSame(flow.Station, trial.Station);
            trial.Station["stationKey"] = "changed";
            Assert.AreEqual("stationValue", (string)flow.Station["stationKey"]);

            Assert.ThrowsException<ArgumentNullException>(() => OperatorDraftTrialService.BuildTrialFlow(null, "n_0001", draft));
            Assert.ThrowsException<ArgumentException>(() => OperatorDraftTrialService.BuildTrialFlow(flow, "  ", draft));
            Assert.ThrowsException<ArgumentNullException>(() => OperatorDraftTrialService.BuildTrialFlow(flow, "n_0001", null));
            Assert.ThrowsException<InvalidOperationException>(() => OperatorDraftTrialService.BuildTrialFlow(flow, "n_9999", draft));
        }

        [TestMethod]
        public void BuildTrialFlow_PreservesNestedConditionAndLoopPaths_AndTrimsSiblings()
        {
            // 目标位于条件块 Then 分支：保留前缀容器与 Then 前缀，裁剪 Else 与后序顶层节点。
            var conditionInThen = new ConditionBlockNode
            {
                Id = "n_0002",
                Name = "条件0",
                Parameters = new JObject { ["mFuncType1"] = "等于" }
            };
            conditionInThen.Then.Add(ComputeNode("n_0003", "计算3", "3 + 0"));
            conditionInThen.Then.Add(ComputeNode("n_0004", "计算4", "1 + 1"));
            conditionInThen.Then.Add(ComputeNode("n_0005", "计算5", "5 + 5"));
            conditionInThen.Else.Add(ComputeNode("n_0006", "计算6", "6 + 6"));
            conditionInThen.ElseMarker = new BranchInfo { Name = "否则", IsEnabled = true, Parameters = new JObject() };

            ProjectFlow<JObject> thenFlow = NewFlow(
                "条件流程",
                ComputeNode("n_0001", "计算1", "1 + 1"),
                conditionInThen,
                ComputeNode("n_0007", "计算7", "7 + 7"));

            ProjectNode thenDraft = ComputeNode("n_0004", "计算4", "40 + 4");
            ProjectFlow<JObject> thenTrial = OperatorDraftTrialService.BuildTrialFlow(thenFlow, "n_0004", thenDraft);

            Assert.AreEqual(2, thenTrial.Nodes.Count);
            var trialCondition = thenTrial.Nodes[1] as ConditionBlockNode;
            Assert.IsNotNull(trialCondition);
            Assert.AreEqual(2, trialCondition.Then.Count);
            Assert.AreEqual("n_0003", trialCondition.Then[0].Id);
            Assert.AreEqual("n_0004", trialCondition.Then[1].Id);
            Assert.AreEqual("40 + 4", (string)trialCondition.Then[1].Parameters["expression"]);
            Assert.AreEqual(0, trialCondition.Else.Count);
            Assert.AreEqual(3, conditionInThen.Then.Count);
            Assert.AreEqual(1, conditionInThen.Else.Count);
            Assert.AreEqual(3, thenFlow.Nodes.Count);
            Assert.AreEqual("1 + 1", (string)conditionInThen.Then[1].Parameters["expression"]);
            Assert.IsNotNull(trialCondition.ElseMarker, "条件块保留分支标记副本");

            // 目标位于 Else 分支：Then 清空、Else 保留到目标为止。
            ProjectNode elseDraft = ComputeNode("n_0006", "计算6", "60 + 6");
            ProjectFlow<JObject> elseTrial = OperatorDraftTrialService.BuildTrialFlow(thenFlow, "n_0006", elseDraft);
            var elseCondition = (ConditionBlockNode)elseTrial.Nodes[1];
            Assert.AreEqual(0, elseCondition.Then.Count);
            Assert.AreEqual(1, elseCondition.Else.Count);
            Assert.AreEqual("60 + 6", (string)elseCondition.Else[0].Parameters["expression"]);
            Assert.AreEqual(3, conditionInThen.Then.Count);
            Assert.AreEqual(1, conditionInThen.Else.Count);
            Assert.AreEqual("6 + 6", (string)conditionInThen.Else[0].Parameters["expression"]);

            // 目标位于循环体：保留循环容器与 Body 前缀，裁剪后序顶层节点。
            var loop = new LoopBlockNode { Id = "n_0012", Name = "循环0", Parameters = new JObject() };
            loop.Body.Add(ComputeNode("n_0013", "循环体0", "1"));
            loop.Body.Add(ComputeNode("n_0014", "循环体1", "2"));
            loop.Body.Add(ComputeNode("n_0015", "循环体2", "3"));
            ProjectFlow<JObject> loopFlow = NewFlow(
                "循环流程",
                ComputeNode("n_0011", "前置计算", "0"),
                loop,
                ComputeNode("n_0016", "后置计算", "9"));

            ProjectNode loopDraft = ComputeNode("n_0014", "循环体1", "20 + 2");
            ProjectFlow<JObject> loopTrial = OperatorDraftTrialService.BuildTrialFlow(loopFlow, "n_0014", loopDraft);
            Assert.AreEqual(2, loopTrial.Nodes.Count);
            var trialLoop = (LoopBlockNode)loopTrial.Nodes[1];
            Assert.AreEqual(2, trialLoop.Body.Count);
            Assert.AreEqual("n_0013", trialLoop.Body[0].Id);
            Assert.AreEqual("20 + 2", (string)trialLoop.Body[1].Parameters["expression"]);
            Assert.AreEqual(3, loop.Body.Count);
            Assert.AreEqual(3, loopFlow.Nodes.Count);
            Assert.AreEqual("2", (string)loop.Body[1].Parameters["expression"]);

            // 容器自身作为目标：用草稿整体替换容器并按前缀截断。
            var containerDraft = new ConditionBlockNode { Id = "n_0002", Name = "条件0", Parameters = new JObject { ["mFuncType1"] = "大于" } };
            ProjectFlow<JObject> containerTrial = OperatorDraftTrialService.BuildTrialFlow(thenFlow, "n_0002", containerDraft);
            Assert.AreEqual(2, containerTrial.Nodes.Count);
            var replaced = (ConditionBlockNode)containerTrial.Nodes[1];
            Assert.AreEqual("大于", (string)replaced.Parameters["mFuncType1"]);
            Assert.AreEqual(0, replaced.Then.Count);
            Assert.AreEqual(0, replaced.Else.Count);
            Assert.AreEqual("等于", (string)conditionInThen.Parameters["mFuncType1"]);
        }

        [TestMethod, Timeout(30000)]
        public async Task TrialService_RealDebugSession_RunsDraftPrefix_AndReleasesSnapshot()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("operator-trial-real");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 64, 12.0);
                ProjectFlow<JObject> sourceFlow = NewFlow(
                    "试算流程",
                    CameraNode("n_0001", "相机0", "images/sample.bmp"),
                    ComputeNode("n_0002", "计算0", "1 + 1"),
                    ComputeNode("n_0003", "计算1", "10 + 10"));
                ProjectNode draft = ComputeNode("n_0002", "计算0", "2 + 3");
                var options = new StudioDebugRunOptions(workDirectory);

                using (var inner = new StudioDebugSession())
                using (var service = new OperatorDraftTrialService(inner))
                {
                    Assert.AreEqual(0, service.CurrentGenerationId);
                    Assert.IsFalse(service.IsTrialRunning);

                    OperatorEditorTrialSnapshot snapshot = await service.RunDraftTrialAsync(
                        sourceFlow,
                        "n_0002",
                        draft,
                        options,
                        CancellationToken.None);

                    Assert.AreEqual(1, snapshot.GenerationId);
                    Assert.AreEqual(1, service.CurrentGenerationId);
                    Assert.AreEqual("n_0002", snapshot.TargetNodeId);
                    Assert.AreEqual(StudioNodeRunState.Ok, snapshot.NodeState);
                    Assert.AreEqual(string.Empty, snapshot.ErrorCode);
                    Assert.IsTrue(snapshot.ElapsedMs >= 0.0);
                    Assert.IsFalse(service.IsTrialRunning);
                    Assert.IsNotNull(snapshot.RunResult);
                    Assert.AreEqual(0, snapshot.RunResult.RemainingBusGuardCount, "试算结束必须保证 ActiveGuards == 0");
                    Assert.IsTrue(snapshot.RunResult.OverallResult.IsSuccess, snapshot.RunResult.OverallResult.Message);
                    Assert.AreEqual(2, snapshot.RunResult.NodeSnapshots.Count, "后序节点 n_0003 属于被裁剪的下游，不应执行");
                    Assert.IsFalse(snapshot.RunResult.NodeSnapshots.ContainsKey("n_0003"));
                    Assert.AreEqual(5.0, (double)snapshot.NodePortValues["Result"]);
                    Assert.AreEqual(1, snapshot.RunResult.RawOutputs.CapturedFrames.Count);
                    StudioCapturedFrameEntry frame = snapshot.RunResult.RawOutputs.CapturedFrames[0];
                    AssertSnapshotReadable(frame.Snapshot);

                    // 原流程与原节点零改动。
                    Assert.AreEqual(3, sourceFlow.Nodes.Count);
                    Assert.AreEqual("1 + 1", (string)sourceFlow.Nodes[1].Parameters["expression"]);

                    snapshot.Dispose();
                    Assert.IsTrue(snapshot.IsDisposed);
                    Assert.IsNull(snapshot.RunResult);
                    AssertSnapshotDisposed(frame.Snapshot);
                    snapshot.Dispose();
                    Assert.AreEqual(5.0, (double)snapshot.NodePortValues["Result"]);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task TrialService_ConsecutiveTrials_SupersedesPredecessor_AndDisposesLateResult()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("operator-trial-supersede");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 64, 12.0);
                ProjectFlow<JObject> sourceFlow = NewFlow(
                    "连续试算流程",
                    CameraNode("n_0001", "相机0", "images/sample.bmp"),
                    ComputeNode("n_0002", "计算0", "1 + 1"));
                var options = new StudioDebugRunOptions(workDirectory);

                using (var inner = new StudioDebugSession())
                {
                    var gated = new GatedDebugSession(inner);
                    gated.ArmFirstRunGate();
                    using (var service = new OperatorDraftTrialService(gated))
                    {
                        Task<OperatorEditorTrialSnapshot> firstTask = service.RunDraftTrialAsync(
                            sourceFlow,
                            "n_0002",
                            ComputeNode("n_0002", "计算0", "2 + 3"),
                            options,
                            CancellationToken.None);
                        await AwaitBounded(gated.Entered, 8000, "首次试算进入闸门");

                        // 第二次试算：必须先取消前一次并在前一次退出后由递增代际号过滤迟到结果。
                        Task<OperatorEditorTrialSnapshot> secondTask = service.RunDraftTrialAsync(
                            sourceFlow,
                            "n_0002",
                            ComputeNode("n_0002", "计算0", "4 * 5"),
                            options,
                            CancellationToken.None);
                        Assert.AreEqual(2, service.CurrentGenerationId);

                        gated.ReleaseFirstRunGate();

                        OperatorEditorTrialSnapshot superseded = await AwaitBounded(firstTask, 8000, "第一次试算返回（已被取代）");
                        OperatorEditorTrialSnapshot first = await AwaitBounded(secondTask, 8000, "第二次试算完成");
                        Assert.IsNotNull(superseded);
                        Assert.AreEqual(1, superseded.GenerationId);
                        Assert.AreEqual(StudioNodeRunState.Canceled, superseded.NodeState);
                        Assert.IsNull(superseded.RunResult, "迟到试算结果不得把显示帧交回调用方");
                        Assert.IsTrue(
                            superseded.ErrorCode == OperatorTrialErrorCodes.Superseded
                            || superseded.ErrorCode == OperatorTrialErrorCodes.Canceled,
                            "迟到试算应标记为被取代或已取消，实际：" + superseded.ErrorCode);

                        // 迟到的第一次结果必须当场 Dispose（显示帧已释放），不会进入正常快照。
                        Assert.IsTrue(gated.FirstResult.RawOutputs.IsDisposed, "迟到试算结果的显示帧必须当场释放");
                        Assert.AreEqual(0, gated.FirstResult.RemainingBusGuardCount, "迟到试算结果同样满足 ActiveGuards == 0");
                        Assert.IsFalse(service.IsTrialRunning);

                        Assert.IsNotNull(first);
                        Assert.AreEqual(2, first.GenerationId);
                        Assert.AreEqual(StudioNodeRunState.Ok, first.NodeState);
                        Assert.IsNotNull(first.RunResult);
                        Assert.IsFalse(first.RunResult.RawOutputs.IsDisposed);
                        Assert.AreEqual(0, first.RunResult.RemainingBusGuardCount);
                        Assert.AreEqual(20.0, (double)first.NodePortValues["Result"]);

                        first.Dispose();
                        Assert.IsTrue(first.RunResult == null);
                        Assert.IsTrue(gated.FirstResult.RawOutputs.IsDisposed);
                    }
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task TrialService_CancelRequest_AndBoundedDrain_WorkAsSpecified()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("operator-trial-cancel");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 64, 12.0);
                var options = new StudioDebugRunOptions(workDirectory);

                // 场景 A：真实延时流在途取消 → 快照为 Canceled，结果当场释放，随后排空成功。
                ProjectFlow<JObject> delayFlow = NewFlow("延时流程", DelayNode("n_0001", "延时0", 5000));
                using (var inner = new StudioDebugSession())
                using (var service = new OperatorDraftTrialService(inner))
                {
                    Task<OperatorEditorTrialSnapshot> trialTask = service.RunDraftTrialAsync(
                        delayFlow,
                        "n_0001",
                        DelayNode("n_0001", "延时0", 5000),
                        options,
                        CancellationToken.None);
                    await WaitUntilAsync(() => inner.IsRunning, 5000, "延时试算进入后台执行");
                    Assert.IsTrue(service.IsTrialRunning);

                    service.RequestCancelCurrent();
                    OperatorEditorTrialSnapshot canceled = await AwaitBounded(trialTask, 8000, "取消后的试算返回");
                    Assert.AreEqual(1, canceled.GenerationId);
                    Assert.AreEqual(StudioNodeRunState.Canceled, canceled.NodeState);
                    Assert.AreEqual(OperatorTrialErrorCodes.Canceled, canceled.ErrorCode);
                    Assert.IsNull(canceled.RunResult);
                    Assert.IsFalse(service.IsTrialRunning);
                    Assert.IsTrue(await service.CancelAndDrainAsync(3000));
                    Assert.IsFalse(inner.IsRunning);
                    canceled.Dispose();
                }

                // 场景 B：包装会话阻塞返回时，CancelAndDrainAsync 在超时内返回 false（有界），释放后迟到结果当场释放。
                ProjectFlow<JObject> flow = NewFlow(
                    "闸门流程",
                    CameraNode("n_0001", "相机0", "images/sample.bmp"),
                    ComputeNode("n_0002", "计算0", "1 + 1"));
                using (var inner = new StudioDebugSession())
                {
                    var gated = new GatedDebugSession(inner);
                    gated.ArmFirstRunGate();
                    using (var service = new OperatorDraftTrialService(gated))
                    {
                        Task<OperatorEditorTrialSnapshot> trialTask = service.RunDraftTrialAsync(
                            flow,
                            "n_0002",
                            ComputeNode("n_0002", "计算0", "3 + 3"),
                            options,
                            CancellationToken.None);
                        await AwaitBounded(gated.Entered, 8000, "首次试算进入闸门");

                        var watch = Stopwatch.StartNew();
                        bool drained = await service.CancelAndDrainAsync(300);
                        watch.Stop();
                        Assert.IsFalse(drained, "试算任务未退出时有界排空必须返回 false");
                        Assert.IsTrue(watch.ElapsedMilliseconds < 5000, "排空等待必须有界，不得无限阻塞");

                        gated.ReleaseFirstRunGate();
                        OperatorEditorTrialSnapshot snapshot = await AwaitBounded(trialTask, 8000, "释放闸门后的试算返回");
                        Assert.AreEqual(StudioNodeRunState.Canceled, snapshot.NodeState);
                        Assert.AreEqual(OperatorTrialErrorCodes.Canceled, snapshot.ErrorCode);
                        Assert.IsNull(snapshot.RunResult);
                        Assert.IsTrue(gated.FirstResult.RawOutputs.IsDisposed);
                        Assert.IsFalse(service.IsTrialRunning);
                        snapshot.Dispose();
                    }
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, Timeout(30000)]
        public async Task Coordinator_RunDraftTrial_SwitchDiscardsStaleResult_WhenSessionChanges()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("operator-coordinator-trial");
            try
            {
                CreateSyntheticBmp(Path.Combine(workDirectory, "images"), "sample.bmp", 64, 12.0);
                ProjectFlow<JObject> flow = NewFlow(
                    "试算流程",
                    CameraNode("n_0001", "相机0", "images/sample.bmp"),
                    ComputeNode("n_0002", "计算0", "1 + 1"));
                var options = new StudioDebugRunOptions(workDirectory);

                var prompt = new DiscardPrompt();
                var factory = new RecordingFactory(ToolTypeIds.DataCompute);
                factory.CreateHandler = context => new StubEditor(context);
                var registry = new OperatorEditorFactoryRegistry();
                registry.Register(factory);
                using (var inner = new StudioDebugSession())
                {
                    var gated = new GatedDebugSession(inner);
                    gated.ArmFirstRunGate();
                    using (var trialService = new OperatorDraftTrialService(gated))
                    using (var coordinator = new OperatorEditorCoordinator(
                        registry,
                        new[] { ComputeDescriptor },
                        trialService,
                        prompt.Confirm))
                    {
                        OperatorEditorSession sessionA = await coordinator.OpenAsync("试算流程", flow.Nodes[1]);
                        Assert.IsNotNull(sessionA);
                        sessionA.DraftNode.Parameters["expression"] = "2 + 3";
                        sessionA.Context.NotifyDraftMutated();

                        Task<OperatorEditorTrialSnapshot> trialTask = coordinator.RunActiveDraftTrialAsync(
                            flow,
                            options,
                            CancellationToken.None);
                        await AwaitBounded(gated.Entered, 8000, "草稿试算进入闸门");

                        // 切到另一个节点：需确认放弃草稿、取消并排空在途试算。
                        Task<OperatorEditorSession> switchTask = coordinator.OpenAsync("试算流程", flow.Nodes[0], false, null);
                        await Task.Delay(50);
                        gated.ReleaseFirstRunGate();
                        OperatorEditorSession switched = await AwaitBounded(switchTask, 8000, "切换会话完成");
                        Assert.IsNotNull(switched);
                        Assert.AreEqual("n_0001", switched.NodeId);
                        Assert.AreSame(switched, coordinator.ActiveSession);
                        Assert.AreEqual(1, prompt.Calls);

                        OperatorEditorTrialSnapshot stale = await AwaitBounded(trialTask, 8000, "旧会话试算返回");
                        Assert.IsNull(stale, "会话已切换后旧试算结果必须被协调器丢弃");
                        Assert.IsTrue(gated.FirstResult.RawOutputs.IsDisposed, "被协调器丢弃的结果同样要释放显示帧");
                        Assert.AreEqual("1 + 1", (string)flow.Nodes[1].Parameters["expression"]);
                    }
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        private static async Task<T> AwaitBounded<T>(Task<T> task, int timeoutMs, string description)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.AreSame(task, completed, "等待超时（" + timeoutMs + " ms）：" + description);
            return await task;
        }

        private static async Task AwaitBounded(Task task, int timeoutMs, string description)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs));
            Assert.AreSame(task, completed, "等待超时（" + timeoutMs + " ms）：" + description);
            await task;
        }

        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs, string description)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > timeoutMs)
                {
                    Assert.Fail("等待条件超时（" + timeoutMs + " ms）：" + description);
                }

                await Task.Delay(10);
            }
        }

        private static void AssertSnapshotReadable(VisionFrameSnapshot snapshot)
        {
            PropertyInfo imageProperty = ImageProperty();
            Assert.IsNotNull(imageProperty.GetValue(snapshot), "有效帧快照必须持有可读位图");
        }

        private static void AssertSnapshotDisposed(VisionFrameSnapshot snapshot)
        {
            PropertyInfo imageProperty = ImageProperty();
            TargetInvocationException failure = Assert.ThrowsException<TargetInvocationException>(() => imageProperty.GetValue(snapshot));
            Assert.IsInstanceOfType(failure.InnerException, typeof(ObjectDisposedException), "已释放帧快照不得再暴露位图");
        }

        private static PropertyInfo ImageProperty()
        {
            PropertyInfo property = typeof(VisionFrameSnapshot).GetProperty("Image", BindingFlags.Public | BindingFlags.Instance);
            Assert.IsNotNull(property, "VisionFrameSnapshot 必须公开 Image 属性");
            return property;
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

        private static ProjectNode DelayNode(string id, string name, int durationMs)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.Delay,
                Name = name,
                Parameters = new JObject { ["durationMs"] = durationMs }
            };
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

        private sealed class DiscardPrompt
        {
            private readonly List<string> _nodeNames = new List<string>();

            public int Calls { get; private set; }

            public bool Result { get; set; } = true;

            public IReadOnlyList<string> NodeNames
            {
                get { return _nodeNames; }
            }

            public bool Confirm(string nodeName)
            {
                Calls++;
                _nodeNames.Add(nodeName);
                return Result;
            }
        }

        private sealed class StubEditor : IStudioOperatorEditor
        {
            private readonly OperatorEditorContext _context;

            public StubEditor(OperatorEditorContext context)
            {
                _context = context;
                Tabs = new[] { new OperatorEditorTabDescriptor("basic", "基本参数", "stub") };
            }

            public string ToolTypeId
            {
                get { return _context.ToolTypeId; }
            }

            public bool IsReadOnlyFallback
            {
                get { return false; }
            }

            public IReadOnlyList<OperatorEditorTabDescriptor> Tabs { get; }

            public int ValidateCalls { get; private set; }

            public int ReloadCalls { get; private set; }

            public int DisposeCalls { get; private set; }

            public Action<ProjectNode> ValidateAction { get; set; }

            public Func<ProjectNode, OperatorEditorValidationSummary> ValidateHandler { get; set; }

            public Action<ProjectNode> ReloadHandler { get; set; }

            public OperatorEditorValidationSummary ValidateAndSyncToDraft(ProjectNode draftNode)
            {
                ValidateCalls++;
                if (ValidateAction != null)
                {
                    ValidateAction(draftNode);
                }

                return ValidateHandler != null ? ValidateHandler(draftNode) : OperatorEditorValidationSummary.Valid;
            }

            public void ReloadFromDraft(ProjectNode draftNode)
            {
                ReloadCalls++;
                if (ReloadHandler != null)
                {
                    ReloadHandler(draftNode);
                }
            }

            public void OnTrialResultApplied(OperatorEditorTrialSnapshot trialSnapshot)
            {
                LastTrialGenerationId = trialSnapshot.GenerationId;
            }

            public long LastTrialGenerationId { get; private set; }

            public bool TryFocusField(string tabKey, string fieldKey)
            {
                return false;
            }

            public void Dispose()
            {
                DisposeCalls++;
            }
        }

        private sealed class RecordingFactory : IStudioOperatorEditorFactory
        {
            public RecordingFactory(string toolTypeId)
            {
                ToolTypeId = toolTypeId;
            }

            public string ToolTypeId { get; }

            public int CreateCalls { get; private set; }

            public StubEditor LastEditor { get; private set; }

            public Func<OperatorEditorContext, IStudioOperatorEditor> CreateHandler { get; set; }

            public object CreateEditor(ProjectNode node)
            {
                return null;
            }

            public IStudioOperatorEditor CreateStudioEditor(OperatorEditorContext context)
            {
                CreateCalls++;
                if (CreateHandler != null)
                {
                    return CreateHandler(context);
                }

                var editor = new StubEditor(context);
                LastEditor = editor;
                return editor;
            }
        }

        private sealed class PlainFlowOnlyFactory : IOperatorEditorFactory
        {
            public PlainFlowOnlyFactory(string toolTypeId)
            {
                ToolTypeId = toolTypeId;
            }

            public string ToolTypeId { get; }

            public object CreateEditor(ProjectNode node)
            {
                return new object();
            }
        }

        private sealed class GatedDebugSession : IStudioDebugSession
        {
            private readonly IStudioDebugSession _inner;
            private readonly object _sync = new object();
            private TaskCompletionSource<bool> _gate;
            private TaskCompletionSource<bool> _entered;
            private bool _gateFirstRun;
            private int _runCallCount;
            private int _disposed;

            public GatedDebugSession(IStudioDebugSession inner)
            {
                _inner = inner;
            }

            public StudioDebugRunResult FirstResult { get; private set; }

            public bool IsRunning
            {
                get { return _inner.IsRunning; }
            }

            public long CurrentGenerationId
            {
                get { return _inner.CurrentGenerationId; }
            }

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
                int call = System.Threading.Interlocked.Increment(ref _runCallCount);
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
                    await gate.Task.ConfigureAwait(false);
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
                if (System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0)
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
