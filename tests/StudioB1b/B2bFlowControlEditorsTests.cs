using System;
using System.Collections.Generic;
using System.Globalization;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.Assign;
using Veyora.Studio.Wpf.Editors.Condition;
using Veyora.Studio.Wpf.Editors.DataCompute;
using Veyora.Studio.Wpf.Editors.Delay;
using Veyora.Studio.Wpf.Editors.Loop;
using Veyora.Wpf.Common.Models;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2b 03-flow-ctrl 定向测试：DataCompute、Delay、Condition、Loop、Assign 五个流控/数据类算子参数编辑器。
    /// 覆盖：
    /// 1. 规范 JSON 键读写往返、未知历史键原位保留与重新打开无损；
    /// 2. Delay 写回清理冲突旧别名 mDelayTime / delayMs / duration（防止 BindDelay 被旧别名遮蔽）；
    /// 3. Condition 8 种中文比较符与历史 0..7/英文别名兼容、双条件 AND 开关与键移除；
    /// 4. Loop 模式兼容加载、零次循环与无限无上限非阻断 Warning、安全上限校验；
    /// 5. DataCompute 公式词法校验（括号/引号/v3 旧名称引用/函数白名单）、mChar_Info 只读保留与快捷插入端口/变量；
    /// 6. Assign 强类型校验与原生 JSON 类型落盘（double/long/bool/string）、Auto 推断与链接模式；
    /// 7. 全部 5 编辑器：只读保护零脏写、试算快照只更新界面不写草稿/历史、TryFocusField 严格页签过滤、
    ///    离屏 420/960 宽度下窄浮窗无裁切。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B2bFlowControlEditorsTests
    {
        private const string FlowName = "测试流程";

        // =====================================================================================
        // DataCompute
        // =====================================================================================

        [TestMethod]
        public void DataCompute_ReadWriteRoundTrip_PreservesUnknownKeys_AndLegacySummary()
        {
            StudioStaHelper.Run(() =>
            {
                var legacy = new JArray
                {
                    new JObject { ["Link1"] = "a", ["Link2"] = "b", ["CharType"] = "加" },
                    new JObject { ["Link1"] = "c", ["Link2"] = "d", ["CharType"] = "乘" }
                };
                var nested = new JObject { ["nested"] = 42, ["text"] = "保留" };
                var node = Node("n_0001", ToolTypeIds.DataCompute, "数据计算0", new JObject
                {
                    ["expression"] = "Abs(@n_0001:Result) + 1",
                    ["output"] = "Total",
                    ["mChar_Info"] = legacy.DeepClone(),
                    ["mLegacyKeep"] = "keep-me",
                    ["mLegacyObj"] = nested.DeepClone()
                });

                var factory = new DataComputeOperatorEditorFactory(() => new[] { "Total", "Offset" });
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    Assert.IsFalse(vm.IsReadOnly);
                    Assert.AreEqual(1, vm.Tabs.Count);
                    Assert.AreEqual("basic", vm.Tabs[0].TabKey);
                    Assert.IsFalse(session.IsDirty, "仅打开不得标脏");
                    Assert.AreEqual("Abs(@n_0001:Result) + 1", vm.Expression);
                    Assert.AreEqual("Total", vm.OutputVariable);
                    Assert.IsTrue(vm.HasLegacyOperations, "历史 mChar_Info 必须被识别并只读保留");
                    StringAssert.Contains(vm.LegacyOperationsSummary, "共 2 条");
                    StringAssert.Contains(vm.LegacyOperationsSummary, "a + b");
                    StringAssert.Contains(vm.LegacyOperationsSummary, "c × d");
                    Assert.AreEqual(2, vm.FlowVariableNames.Count);
                    Assert.AreEqual("Total", vm.FlowVariableNames[0]);
                    Assert.AreEqual("Offset", vm.FlowVariableNames[1]);
                    StringAssert.Contains(vm.SyntaxHintText, "Abs");

                    vm.Expression = "Round($Offset, 2) * 3";
                    vm.OutputVariable = "Result2";
                    Assert.IsTrue(session.IsDirty, "修改后必须标脏");
                    OperatorEditorValidationSummary draftCheck = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(draftCheck.IsValid, DescribeIssues(draftCheck));

                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.IsTrue(validation.IsValid);

                    Assert.AreEqual("Round($Offset, 2) * 3", (string)node.Parameters["expression"]);
                    Assert.AreEqual("Result2", (string)node.Parameters["output"]);
                    Assert.IsTrue(JToken.DeepEquals(legacy, node.Parameters["mChar_Info"]), "历史 mChar_Info 必须原位保留不丢失");
                    Assert.AreEqual("keep-me", (string)node.Parameters["mLegacyKeep"]);
                    Assert.IsTrue(JToken.DeepEquals(nested, node.Parameters["mLegacyObj"]));

                    DataComputeNodeParams bound = NodeParameterBinder.BindDataCompute(node).Value;
                    Assert.AreEqual("Round($Offset, 2) * 3", bound.Expression);
                    Assert.AreEqual("Result2", bound.OutputVariable);
                    Assert.AreEqual(2, bound.LegacyOperations.Count);
                }

                using (var reopened = OpenSession(node, factory, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    Assert.AreEqual("Round($Offset, 2) * 3", vm.Expression);
                    Assert.AreEqual("Result2", vm.OutputVariable);
                    Assert.IsTrue(vm.HasLegacyOperations);
                    Assert.IsFalse(reopened.IsDirty);
                }
            });
        }

        [TestMethod]
        public void DataCompute_Validation_ExpressionSyntaxAndOutput()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0001", ToolTypeIds.DataCompute, "数据计算0", new JObject { ["expression"] = "1 + 1" });
                var factory = new DataComputeOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;

                    AssertExpressionError(vm, session, string.Empty, "DATA_COMPUTE_EXPRESSION_REQUIRED");
                    AssertExpressionError(vm, session, new string('1', DataComputeOperatorEditorViewModel.MaxExpressionLength + 1), "DATA_COMPUTE_EXPRESSION_TOO_LONG");
                    AssertExpressionError(vm, session, "1 + (2 * 3", "DATA_COMPUTE_PAREN_UNBALANCED");
                    AssertExpressionError(vm, session, "1 + 2)", "DATA_COMPUTE_PAREN_UNBALANCED");
                    AssertExpressionError(vm, session, "'@n_0001:Result", "DATA_COMPUTE_QUOTE_UNCLOSED");
                    AssertExpressionError(vm, session, "node0:Result + 1", "DATA_COMPUTE_LEGACY_REF_FORBIDDEN");
                    AssertExpressionError(vm, session, "'node0:Result'", "DATA_COMPUTE_LEGACY_REF_FORBIDDEN");
                    AssertExpressionError(vm, session, "@n_0001", "DATA_COMPUTE_NODE_REF_INVALID");
                    AssertExpressionError(vm, session, "@bad-id:Result", "DATA_COMPUTE_NODE_REF_INVALID");
                    AssertExpressionError(vm, session, "$1abc", "DATA_COMPUTE_VARIABLE_REF_INVALID");
                    AssertExpressionError(vm, session, "Foo(1)", "DATA_COMPUTE_FUNCTION_UNSUPPORTED");
                    AssertExpressionError(vm, session, "1 % 2", "DATA_COMPUTE_INVALID_CHARACTER");

                    // 合法公式：函数白名单、@节点ID:端口、$变量、单引号引用与科学计数法全部通过。
                    vm.OutputVariable = string.Empty;
                    vm.Expression = "Abs(@n_0001:Result) + Sqrt($Offset) * Round(Min('@n_0002:Score', 1e2), 2)";
                    OperatorEditorValidationSummary valid = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(valid.IsValid, DescribeIssues(valid));
                    Assert.IsFalse(vm.ExpressionHasError);
                    Assert.IsFalse(vm.OutputHasError);
                    StringAssert.Contains(vm.ExpressionLengthText, "/ 8192");

                    // 输出变量名校验：非法符号 / $ 前缀 / 数字开头全部拦截，中文与下划线合法。
                    vm.OutputVariable = "$Bad";
                    AssertOutputError(vm, session, "DATA_COMPUTE_OUTPUT_INVALID");
                    vm.OutputVariable = "1abc";
                    AssertOutputError(vm, session, "DATA_COMPUTE_OUTPUT_INVALID");
                    vm.OutputVariable = "a b";
                    AssertOutputError(vm, session, "DATA_COMPUTE_OUTPUT_INVALID");
                    vm.OutputVariable = "总数_1";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid, "中文与下划线变量名应合法");
                    Assert.IsFalse(vm.OutputHasError);

                    // 首错定位与聚焦。
                    vm.Expression = "node0:Result";
                    vm.OutputVariable = "a b";
                    OperatorEditorValidationSummary multi = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.AreEqual("expression", multi.FirstError.FieldKey, "首错必须为公式字段");
                    Assert.AreEqual("basic", multi.FirstError.TabKey);
                    Assert.IsTrue(HasIssue(multi, "output", "basic", "DATA_COMPUTE_OUTPUT_INVALID", false));
                    Assert.IsTrue(vm.TryFocusField("basic", "expression"), "公式字段应可聚焦");
                    Assert.IsTrue(vm.TryFocusField("basic", "output"), "输出变量字段应可聚焦");
                    Assert.IsFalse(vm.TryFocusField("other", "expression"), "页签过滤：错误页签必须返回 false");
                    Assert.IsFalse(vm.TryFocusField("basic", "notAField"), "未知字段必须返回 false");
                }
            });
        }

        [TestMethod]
        public void DataCompute_LegacyAndDefaultExpression_Rules()
        {
            StudioStaHelper.Run(() =>
            {
                var factory = new DataComputeOperatorEditorFactory();
                IStudioOperatorEditor editor;

                // 1) 仅保留历史 mChar_Info：公式可留空，提交不报必填错，且不以默认 0 遮蔽旧运算列表。
                var legacyOnly = Node("n_0001", ToolTypeIds.DataCompute, "数据计算0", new JObject
                {
                    ["mChar_Info"] = new JArray
                    {
                        new JObject { ["Link1"] = "x", ["Link2"] = "y", ["CharType"] = "减" }
                    }
                });
                using (var session = OpenSession(legacyOnly, factory, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    Assert.AreEqual(string.Empty, vm.Expression, "存在历史 mChar_Info 时不得以默认 0 遮蔽");
                    Assert.IsTrue(vm.HasLegacyOperations);
                    StringAssert.Contains(vm.LegacyOperationsSummary, "x − y");
                    OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(summary.IsValid, DescribeIssues(summary));
                    OperatorEditorValidationSummary commit;
                    Assert.IsTrue(session.TryCommitToTarget(legacyOnly, out commit), DescribeIssues(commit));
                    DataComputeNodeParams bound = NodeParameterBinder.BindDataCompute(legacyOnly).Value;
                    Assert.IsFalse(bound.HasExpression);
                    Assert.AreEqual(1, bound.LegacyOperations.Count);
                }

                // 2) 参数缺失且无历史列表：界面显示默认 0，校验通过。
                var emptyNode = Node("n_0002", ToolTypeIds.DataCompute, "数据计算1", new JObject());
                using (var session = OpenSession(emptyNode, factory, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    Assert.AreEqual("0", vm.Expression, "缺失时应显示默认公式 0");
                    Assert.IsFalse(vm.HasLegacyOperations);
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    OperatorEditorValidationSummary commit;
                    Assert.IsTrue(session.TryCommitToTarget(emptyNode, out commit), DescribeIssues(commit));
                    Assert.AreEqual("0", (string)emptyNode.Parameters["expression"]);
                    Assert.AreEqual(string.Empty, (string)emptyNode.Parameters["output"]);
                }

                // 3) 显式空公式且无历史列表：必须报必填错误并阻断提交。
                var clearedNode = Node("n_0003", ToolTypeIds.DataCompute, "数据计算2", new JObject { ["expression"] = string.Empty });
                using (var session = OpenSession(clearedNode, factory, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    Assert.AreEqual(string.Empty, vm.Expression);
                    OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsFalse(summary.IsValid);
                    Assert.IsTrue(HasIssue(summary, "expression", "basic", "DATA_COMPUTE_EXPRESSION_REQUIRED", false));
                }

                // 4) 畸形历史 mChar_Info（非数组 / 空数组）原位只读保留，不阻断公式校验。
                var malformed = Node("n_0004", ToolTypeIds.DataCompute, "数据计算3", new JObject
                {
                    ["mChar_Info"] = "legacy-raw-text"
                });
                using (var session = OpenSession(malformed, factory, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    Assert.IsFalse(vm.HasLegacyOperations);
                    Assert.AreEqual("0", vm.Expression);
                    StringAssert.Contains(vm.LegacyOperationsSummary, "不是运算列表数组");
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    OperatorEditorValidationSummary commit;
                    Assert.IsTrue(session.TryCommitToTarget(malformed, out commit), DescribeIssues(commit));
                    Assert.AreEqual("legacy-raw-text", (string)malformed.Parameters["mChar_Info"], "畸形历史键必须原位保留");
                }

                var emptyArray = Node("n_0005", ToolTypeIds.DataCompute, "数据计算4", new JObject
                {
                    ["mChar_Info"] = new JArray()
                });
                using (var session = OpenSession(emptyArray, factory, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    Assert.IsFalse(vm.HasLegacyOperations);
                    Assert.AreEqual("0", vm.Expression);
                    StringAssert.Contains(vm.LegacyOperationsSummary, "为空");
                }
            });
        }

        [TestMethod]
        public void DataCompute_QuickInsert_UsesPicker_InsertAtCaret_AndCancelNoOp()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0001", ToolTypeIds.DataCompute, "数据计算0", new JObject { ["expression"] = "1+" });
                var factory = new DataComputeOperatorEditorFactory(
                    () => new List<string> { "Offset", "Threshold", "Bad Name", "Offset", "1abc", "$Stray", "  " });
                Func<string, int, IReadOnlyList<object>> resolver = (portKey, phase) => new object[]
                {
                    DataLinkCandidate.NodePortById("n_0001", "视觉节点0", "Result", DataLinkValueKind.Number)
                };

                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, false, resolver, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    CollectionAssert.AreEqual(new[] { "Offset", "Threshold" }, new List<string>(vm.FlowVariableNames));
                    Assert.AreEqual(3, vm.LinkCandidates.Count, "候选应合并上游端口与流程变量");
                    Assert.AreEqual("@n_0001:Result", vm.LinkCandidates[0].Expression);
                    Assert.AreEqual("$Offset", vm.LinkCandidates[1].Expression);
                    Assert.AreEqual("$Threshold", vm.LinkCandidates[2].Expression);
                    CollectionAssert.Contains(new List<DataLinkValueKind>(vm.ExpectedNumberKinds), DataLinkValueKind.Number);
                    CollectionAssert.Contains(new List<DataLinkValueKind>(vm.ExpectedNumberKinds), DataLinkValueKind.Integer);

                    IReadOnlyList<DataLinkCandidate> pickedCandidates = null;
                    vm.LinkExpressionPicker = candidates =>
                    {
                        pickedCandidates = candidates;
                        return "@n_0001:Result";
                    };
                    Assert.IsTrue(vm.InsertLinkCommand.CanExecute(null));
                    vm.InsertLinkCommand.Execute(null);
                    Assert.IsNotNull(pickedCandidates);
                    Assert.AreEqual(3, pickedCandidates.Count);
                    Assert.AreEqual("1+@n_0001:Result", vm.Expression);
                    Assert.AreEqual("1+@n_0001:Result", (string)session.DraftNode.Parameters["expression"]);
                    Assert.IsTrue(session.IsDirty);

                    // 取消选择：零副作用。
                    string beforeCancel = vm.Expression;
                    vm.LinkExpressionPicker = candidates => null;
                    vm.InsertLinkCommand.Execute(null);
                    Assert.AreEqual(beforeCancel, vm.Expression, "取消选择不得改动公式");

                    // 按光标位置插入并在需要时自动补空格分隔。
                    vm.Expression = "@n_0001:Result*2";
                    vm.InsertionIndex = 0;
                    Assert.IsTrue(vm.InsertExpressionToken("$Scale"));
                    Assert.AreEqual("$Scale @n_0001:Result*2", vm.Expression);

                    vm.Expression = "1 + 2";
                    vm.InsertionIndex = 4;
                    Assert.IsTrue(vm.InsertExpressionToken("$Scale"));
                    Assert.AreEqual("1 + $Scale 2", vm.Expression);

                    vm.InsertionIndex = -1;
                    Assert.IsTrue(vm.InsertExpressionToken("@n_0002:Score"));
                    Assert.AreEqual("1 + $Scale 2 @n_0002:Score", vm.Expression);

                    Assert.IsFalse(vm.InsertExpressionToken("   "), "空白令牌必须拒绝");
                    Assert.IsFalse(vm.InsertExpressionToken(null), "空令牌必须拒绝");
                }

                // 只读会话：命令不可执行、插入拒绝、零改动。
                var baseline = (JObject)node.Parameters.DeepClone();
                using (var session = OpenSession(node, factory, true, resolver, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    Assert.IsFalse(vm.InsertLinkCommand.CanExecute(null), "只读会话快捷插入命令必须不可用");
                    vm.LinkExpressionPicker = candidates => "@n_0001:Result";
                    Assert.IsFalse(vm.InsertExpressionToken("$X"));
                    Assert.IsNull(vm.PickLinkExpression(), "只读会话不得打开选择器");
                    Assert.AreEqual("1+", vm.Expression, "只读会话不得改动公式原文");
                    Assert.IsTrue(JToken.DeepEquals(baseline, session.DraftNode.Parameters));
                }
            });
        }

        [TestMethod]
        public void DataCompute_TrialSnapshot_ShowsResultAndElapsed()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0001", ToolTypeIds.DataCompute, "数据计算0", new JObject { ["expression"] = "6 * 7" });
                var factory = new DataComputeOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (DataComputeOperatorEditorViewModel)editor;
                    Assert.AreEqual("—", vm.TrialResultText);
                    Assert.AreEqual("尚未试算", vm.TrialStatusText);

                    using (var snapshot = Snapshot(5, StudioNodeRunState.Ok, 3.0, string.Empty,
                        new Dictionary<string, object> { { "Result", 42.0 } }))
                    {
                        vm.OnTrialResultApplied(snapshot);
                    }

                    Assert.AreEqual("42", vm.TrialResultText);
                    Assert.AreEqual("试算完成", vm.TrialStatusText);
                    Assert.AreEqual("3 ms", vm.TrialElapsedText);
                    Assert.AreEqual(5, vm.LastTrialGenerationId);
                    Assert.AreEqual(StudioNodeRunState.Ok, vm.LastTrialNodeState);
                    Assert.IsFalse(session.IsDirty, "试算结果不得写入草稿");

                    using (var failed = Snapshot(6, StudioNodeRunState.AlgorithmFailed, 1200.0, "除零",
                        new Dictionary<string, object>()))
                    {
                        vm.OnTrialResultApplied(failed);
                    }

                    StringAssert.Contains(vm.TrialStatusText, "试算失败");
                    StringAssert.Contains(vm.TrialStatusText, "除零");
                    Assert.AreEqual("1.20 s", vm.TrialElapsedText);
                    Assert.AreEqual("—", vm.TrialResultText);
                }
            });
        }

        // =====================================================================================
        // Delay
        // =====================================================================================

        [TestMethod]
        public void Delay_ReadWriteRoundTrip_CleansAliases_AndPreservesUnknownKeys()
        {
            StudioStaHelper.Run(() =>
            {
                var nested = new JObject { ["nested"] = 7 };
                var node = Node("n_0002", ToolTypeIds.Delay, "延时0", new JObject
                {
                    ["mDelayTime"] = 250,
                    ["delayMs"] = 999,
                    ["duration"] = 300,
                    ["mExtra"] = "keep",
                    ["mNested"] = nested.DeepClone()
                });
                var factory = new DelayOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (DelayOperatorEditorViewModel)editor;
                    Assert.AreEqual("250", vm.DurationText, "读取必须遵循 BindDelay 优先级（mDelayTime 优先）");
                    Assert.AreEqual("ms", vm.UnitText);
                    Assert.AreEqual(1, vm.Tabs.Count);
                    Assert.IsFalse(session.IsDirty);

                    vm.DurationText = "1200";
                    Assert.IsTrue(session.IsDirty);
                    Assert.AreEqual(JTokenType.Integer, session.DraftNode.Parameters["durationMs"].Type);
                    Assert.AreEqual(1200, (int)session.DraftNode.Parameters["durationMs"]);
                    Assert.IsFalse(session.DraftNode.Parameters.ContainsKey("mDelayTime"), "写回必须移除旧别名 mDelayTime");
                    Assert.IsFalse(session.DraftNode.Parameters.ContainsKey("delayMs"));
                    Assert.IsFalse(session.DraftNode.Parameters.ContainsKey("duration"));
                    StringAssert.Contains(vm.DurationSummaryText, "1.2");
                    StringAssert.Contains(vm.CancellationHintText, "取消");

                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.AreEqual(JTokenType.Integer, node.Parameters["durationMs"].Type);
                    Assert.AreEqual(1200, (int)node.Parameters["durationMs"]);
                    Assert.IsFalse(node.Parameters.ContainsKey("mDelayTime"));
                    Assert.IsFalse(node.Parameters.ContainsKey("delayMs"));
                    Assert.IsFalse(node.Parameters.ContainsKey("duration"));
                    Assert.AreEqual("keep", (string)node.Parameters["mExtra"], "未知历史键必须原位保留");
                    Assert.IsTrue(JToken.DeepEquals(nested, node.Parameters["mNested"]));
                    Assert.AreEqual(1200, NodeParameterBinder.BindDelay(node).Value.DurationMs, "BindDelay 必须读到新值而非旧别名");
                }

                using (var reopened = OpenSession(node, factory, out editor))
                {
                    var vm = (DelayOperatorEditorViewModel)editor;
                    Assert.AreEqual("1200", vm.DurationText);
                    Assert.IsFalse(reopened.IsDirty);
                }
            });
        }

        [TestMethod]
        public void Delay_Validation_RejectsInvalidDurations_AndBlocksCommit()
        {
            StudioStaHelper.Run(() =>
            {
                // 缺失 durationMs：界面默认 100，提交写出规范键。
                var defaultNode = Node("n_0001", ToolTypeIds.Delay, "延时0", new JObject());
                var factory = new DelayOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(defaultNode, factory, out editor))
                {
                    var vm = (DelayOperatorEditorViewModel)editor;
                    Assert.AreEqual("100", vm.DurationText);
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    OperatorEditorValidationSummary commit;
                    Assert.IsTrue(session.TryCommitToTarget(defaultNode, out commit), DescribeIssues(commit));
                    Assert.AreEqual(100, (int)defaultNode.Parameters["durationMs"]);
                }

                // 缺必填 / 负数 / 非整数 / 小数 / 溢出全部拦截，原节点零改动。
                var node = Node("n_0002", ToolTypeIds.Delay, "延时1", new JObject
                {
                    ["durationMs"] = 50,
                    ["mLegacy"] = "untouched"
                });
                var baseline = (JObject)node.Parameters.DeepClone();
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (DelayOperatorEditorViewModel)editor;

                    vm.DurationText = string.Empty;
                    OperatorEditorValidationSummary empty = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(HasIssue(empty, "durationMs", "basic", "DELAY_DURATION_REQUIRED", false));
                    Assert.IsTrue(vm.DurationHasError);
                    StringAssert.Contains(vm.DurationErrorMessage, "ms");

                    string[] invalidTexts = { "-1", "abc", "1.5", "2147483648", "9999999999999", "1e3" };
                    foreach (string text in invalidTexts)
                    {
                        vm.DurationText = text;
                        OperatorEditorValidationSummary invalid = vm.ValidateAndSyncToDraft(session.DraftNode);
                        Assert.IsFalse(invalid.IsValid, "非法延时必须校验失败：" + text);
                        Assert.IsTrue(HasIssue(invalid, "durationMs", "basic", "DELAY_DURATION_INVALID", false),
                            "非法延时错误码不符：" + text + "；实际：" + DescribeIssues(invalid));
                        OperatorEditorValidationSummary commit;
                        Assert.IsFalse(session.TryCommitToTarget(node, out commit), "非法延时必须阻断提交：" + text);
                        Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "非法延时提交被拒后原节点零改动：" + text);
                    }

                    vm.DurationText = "0";
                    OperatorEditorValidationSummary zero = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(zero.IsValid, "0 ms 合法：" + DescribeIssues(zero));
                    Assert.IsFalse(vm.DurationHasError);
                    Assert.IsTrue(vm.TryFocusField("basic", "durationMs"));
                    Assert.IsTrue(vm.TryFocusField("basic", "mDelayTime"), "旧别名应映射到同一字段");
                    Assert.IsFalse(vm.TryFocusField("other", "durationMs"), "页签过滤：错误页签必须返回 false");

                    OperatorEditorValidationSummary ok;
                    Assert.IsTrue(session.TryCommitToTarget(node, out ok), DescribeIssues(ok));
                    Assert.AreEqual(0, (int)node.Parameters["durationMs"]);
                    Assert.AreEqual("untouched", (string)node.Parameters["mLegacy"]);
                }
            });
        }

        [TestMethod]
        public void Delay_TrialSnapshot_AppliedWithoutTouchingDraft()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0001", ToolTypeIds.Delay, "延时0", new JObject { ["durationMs"] = 20 });
                var factory = new DelayOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (DelayOperatorEditorViewModel)editor;
                    using (var snapshot = Snapshot(2, StudioNodeRunState.Ok, 12.5, string.Empty, new Dictionary<string, object>()))
                    {
                        vm.OnTrialResultApplied(snapshot);
                    }

                    Assert.AreEqual("试算完成", vm.TrialStatusText);
                    Assert.AreEqual("12.5 ms", vm.TrialElapsedText);
                    Assert.IsFalse(session.IsDirty, "试算快照不得改动草稿");
                }
            });
        }

        // =====================================================================================
        // Condition
        // =====================================================================================

        [TestMethod]
        public void Condition_ReadWriteRoundTrip_SingleClause_PreservesUnknownKeys()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0003", ToolTypeIds.Condition, "条件分支0", new JObject
                {
                    ["mFuncStr1"] = "10",
                    ["mFuncType1"] = 3,
                    ["mFuncData1"] = "@n_0001:Score",
                    ["mKeep"] = "v",
                    ["mNested"] = new JObject { ["x"] = 1 }
                });
                var nested = (JObject)node.Parameters["mNested"].DeepClone();
                var factory = new ConditionOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;
                    Assert.AreEqual(8, vm.ComparisonOptions.Count, "必须提供 8 种中文比较符");
                    Assert.AreEqual(1, vm.Tabs.Count);
                    Assert.IsFalse(session.IsDirty);
                    Assert.AreEqual(ParameterValueMode.Literal, vm.FirstLeftMode);
                    Assert.AreEqual("10", vm.FirstLeftLiteralText);
                    Assert.AreEqual(ConditionComparison.GreaterThanOrEqual, vm.FirstComparison, "历史数值 3 必须解析为大于等于");
                    Assert.AreEqual(ParameterValueMode.Link, vm.FirstRightMode);
                    Assert.AreEqual("@n_0001:Score", vm.FirstRightLinkExpression);
                    Assert.IsFalse(vm.HasSecondClause);
                    StringAssert.Contains(vm.ClauseSummaryText, "大于等于");

                    vm.FirstComparison = ConditionComparison.LessThan;
                    vm.FirstLeftLiteralText = "3.5";
                    vm.FirstRightMode = ParameterValueMode.Literal;
                    vm.FirstRightLiteralText = "8";
                    Assert.IsTrue(session.IsDirty);

                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.AreEqual("3.5", (string)node.Parameters["mFuncStr1"]);
                    Assert.AreEqual("小于", (string)node.Parameters["mFuncType1"], "比较符必须规范写为中文文本");
                    Assert.AreEqual("8", (string)node.Parameters["mFuncData1"]);
                    Assert.IsFalse(node.Parameters.ContainsKey("mFuncStr2"));
                    Assert.IsFalse(node.Parameters.ContainsKey("mFuncType2"));
                    Assert.IsFalse(node.Parameters.ContainsKey("mFuncData2"));
                    Assert.AreEqual("v", (string)node.Parameters["mKeep"], "未知历史键必须原位保留");
                    Assert.IsTrue(JToken.DeepEquals(nested, node.Parameters["mNested"]));

                    ConditionNodeParams bound = NodeParameterBinder.BindCondition(node).Value;
                    Assert.AreEqual("3.5", bound.First.LeftExpression);
                    Assert.AreEqual(ConditionComparison.LessThan, bound.First.Comparison);
                    Assert.AreEqual("8", bound.First.RightExpression);
                    Assert.IsFalse(bound.HasSecondClause);
                }

                using (var reopened = OpenSession(node, factory, out editor))
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;
                    Assert.AreEqual("3.5", vm.FirstLeftLiteralText);
                    Assert.AreEqual(ConditionComparison.LessThan, vm.FirstComparison);
                    Assert.AreEqual("8", vm.FirstRightLiteralText);
                    Assert.AreEqual(ParameterValueMode.Literal, vm.FirstRightMode);
                    Assert.IsFalse(reopened.IsDirty);
                }
            });
        }

        [TestMethod]
        public void Condition_LoadCompatibility_ComparisonAliases()
        {
            StudioStaHelper.Run(() =>
            {
                AssertConditionComparisonLoads(JToken.FromObject(0), ConditionComparison.Equals);
                AssertConditionComparisonLoads(JToken.FromObject(2), ConditionComparison.GreaterThan);
                AssertConditionComparisonLoads(JToken.FromObject(5), ConditionComparison.LessThanOrEqual);
                AssertConditionComparisonLoads(JToken.FromObject(7), ConditionComparison.NotContains);
                AssertConditionComparisonLoads(JToken.FromObject("7"), ConditionComparison.NotContains);
                AssertConditionComparisonLoads(JToken.FromObject("gt"), ConditionComparison.GreaterThan);
                AssertConditionComparisonLoads(JToken.FromObject(">= "), ConditionComparison.GreaterThanOrEqual);
                AssertConditionComparisonLoads(JToken.FromObject("le"), ConditionComparison.LessThanOrEqual);
                AssertConditionComparisonLoads(JToken.FromObject("<"), ConditionComparison.LessThan);
                AssertConditionComparisonLoads(JToken.FromObject("!="), ConditionComparison.NotEquals);
                AssertConditionComparisonLoads(JToken.FromObject("NOTCONTAINS"), ConditionComparison.NotContains);
                AssertConditionComparisonLoads(JToken.FromObject("包含"), ConditionComparison.Contains);
                AssertConditionComparisonLoads(JToken.FromObject("大于等于"), ConditionComparison.GreaterThanOrEqual);
                AssertConditionComparisonLoads(JToken.FromObject("unrecognized"), ConditionComparison.Equals);

                // 第二条件比较符别名同样兼容。
                var node = Node("n_0009", ToolTypeIds.Condition, "条件分支1", new JObject
                {
                    ["mFuncStr1"] = "1",
                    ["mFuncType1"] = "ge",
                    ["mFuncData1"] = "0",
                    ["mFuncStr2"] = "2",
                    ["mFuncType2"] = "ne",
                    ["mFuncData2"] = "3"
                });
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, new ConditionOperatorEditorFactory(), out editor))
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;
                    Assert.IsTrue(vm.HasSecondClause);
                    Assert.AreEqual(ConditionComparison.GreaterThanOrEqual, vm.FirstComparison);
                    Assert.AreEqual(ConditionComparison.NotEquals, vm.SecondComparison);
                    Assert.AreEqual("2", vm.SecondLeftLiteralText);
                    Assert.AreEqual("3", vm.SecondRightLiteralText);
                }
            });
        }

        [TestMethod]
        public void Condition_SecondClause_ToggleWritesAndRemovesKeys()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0004", ToolTypeIds.Condition, "条件分支0", new JObject
                {
                    ["mFuncStr1"] = "1",
                    ["mFuncType1"] = "等于",
                    ["mFuncData1"] = "1",
                    ["mFuncStr2"] = "2",
                    ["mFuncType2"] = ">",
                    ["mFuncData2"] = "3"
                });
                var factory = new ConditionOperatorEditorFactory();
                IStudioOperatorEditor editor;

                // 加载双条件：HasSecondClause == true；修改并提交。
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;
                    Assert.IsTrue(vm.HasSecondClause);
                    Assert.AreEqual("2", vm.SecondLeftLiteralText);
                    Assert.AreEqual(ConditionComparison.GreaterThan, vm.SecondComparison);
                    Assert.AreEqual(ParameterValueMode.Literal, vm.SecondRightMode);
                    Assert.AreEqual("3", vm.SecondRightLiteralText);
                    StringAssert.Contains(vm.ClauseSummaryText, "AND");

                    vm.SecondComparison = ConditionComparison.LessThanOrEqual;
                    vm.SecondLeftLiteralText = "4";
                    vm.SecondRightLiteralText = "5";
                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.AreEqual("4", (string)node.Parameters["mFuncStr2"]);
                    Assert.AreEqual("小于等于", (string)node.Parameters["mFuncType2"]);
                    Assert.AreEqual("5", (string)node.Parameters["mFuncData2"]);

                    ConditionNodeParams bound = NodeParameterBinder.BindCondition(node).Value;
                    Assert.IsTrue(bound.HasSecondClause);
                    Assert.AreEqual(ConditionComparison.LessThanOrEqual, bound.Second.Comparison);
                    Assert.AreEqual("4", bound.Second.LeftExpression);
                    Assert.AreEqual("5", bound.Second.RightExpression);
                }

                // 关闭第二条件：从草稿移除 3 键，BindCondition 返回 HasSecondClause == false。
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;
                    Assert.IsTrue(vm.HasSecondClause);
                    vm.HasSecondClause = false;
                    Assert.IsTrue(session.IsDirty);
                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.IsFalse(node.Parameters.ContainsKey("mFuncStr2"), "关闭第二条件必须移除 mFuncStr2");
                    Assert.IsFalse(node.Parameters.ContainsKey("mFuncType2"), "关闭第二条件必须移除 mFuncType2");
                    Assert.IsFalse(node.Parameters.ContainsKey("mFuncData2"), "关闭第二条件必须移除 mFuncData2");
                    Assert.AreEqual("1", (string)node.Parameters["mFuncStr1"]);
                    Assert.AreEqual("等于", (string)node.Parameters["mFuncType1"]);
                    Assert.IsFalse(NodeParameterBinder.BindCondition(node).Value.HasSecondClause);
                }

                // 第二条件左操作数为占位“数据链接”：按绑定器规则视为未启用第二条件。
                var sentinelSecond = Node("n_0005", ToolTypeIds.Condition, "条件分支1", new JObject
                {
                    ["mFuncStr1"] = "1",
                    ["mFuncData1"] = "1",
                    ["mFuncStr2"] = "数据链接",
                    ["mFuncType2"] = "等于",
                    ["mFuncData2"] = "2"
                });
                using (var session = OpenSession(sentinelSecond, factory, out editor))
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;
                    Assert.IsFalse(vm.HasSecondClause, "左操作数为占位文本时不得视为启用第二条件");
                }
            });
        }

        [TestMethod]
        public void Condition_Validation_SingleAndSecondClauses()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0006", ToolTypeIds.Condition, "条件分支0", new JObject());
                var baseline = (JObject)node.Parameters.DeepClone();
                var factory = new ConditionOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;

                    // 第一条件左操作数必填；文本比较下右操作数允许为空。
                    OperatorEditorValidationSummary emptyLeft = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(HasIssue(emptyLeft, "mFuncStr1", "basic", "CONDITION_LEFT1_REQUIRED", false), DescribeIssues(emptyLeft));
                    Assert.AreEqual("mFuncStr1", emptyLeft.FirstError.FieldKey);
                    Assert.IsTrue(vm.FirstLeftHasError);

                    // 占位文本禁止作为左操作数。
                    vm.FirstLeftLiteralText = "数据链接";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mFuncStr1", "basic", "CONDITION_LEFT1_REQUIRED", false));

                    // 文本比较（等于/包含）：字面量文本合法，右操作数可为空串。
                    vm.FirstLeftLiteralText = "hello world";
                    vm.FirstComparison = ConditionComparison.Contains;
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    vm.FirstRightMode = ParameterValueMode.Literal;
                    vm.FirstRightLiteralText = "world";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);

                    // 链接模式：非法链接与空链接拦截。
                    vm.FirstLeftMode = ParameterValueMode.Link;
                    vm.FirstLeftLinkExpression = string.Empty;
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mFuncStr1", "basic", "CONDITION_LEFT1_REQUIRED", false));
                    vm.FirstLeftLinkExpression = "not a link";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mFuncStr1", "basic", "CONDITION_LEFT1_LINK_INVALID", false));
                    vm.FirstLeftLinkExpression = "@n_0001:Result";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);

                    vm.FirstRightMode = ParameterValueMode.Link;
                    vm.FirstRightLinkExpression = string.Empty;
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mFuncData1", "basic", "CONDITION_RIGHT1_LINK_INVALID", false));
                    vm.FirstRightLinkExpression = "bad link";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mFuncData1", "basic", "CONDITION_RIGHT1_LINK_INVALID", false));
                    vm.FirstRightLinkExpression = "$Threshold";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);

                    // 数值比较：左右直接值均须为有限数值。
                    vm.FirstComparison = ConditionComparison.GreaterThan;
                    vm.FirstLeftMode = ParameterValueMode.Literal;
                    vm.FirstLeftLiteralText = "abc";
                    vm.FirstRightMode = ParameterValueMode.Literal;
                    vm.FirstRightLiteralText = "x";
                    OperatorEditorValidationSummary numeric = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(HasIssue(numeric, "mFuncStr1", "basic", "CONDITION_LEFT1_NUMERIC_INVALID", false), DescribeIssues(numeric));
                    Assert.IsTrue(HasIssue(numeric, "mFuncData1", "basic", "CONDITION_RIGHT1_NUMERIC_INVALID", false), DescribeIssues(numeric));

                    vm.FirstLeftLiteralText = "1.5";
                    vm.FirstRightLiteralText = string.Empty;
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mFuncData1", "basic", "CONDITION_RIGHT1_NUMERIC_INVALID", false));

                    vm.FirstRightLiteralText = "2";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid, "数值比较字面量合法时应通过");

                    // 第二条件开启后规则同第一条件；首错顺序为 mFuncStr1 → mFuncData1 → mFuncStr2。
                    vm.HasSecondClause = true;
                    vm.FirstLeftLiteralText = "abc";
                    vm.FirstRightLiteralText = "xyz";
                    vm.SecondComparison = ConditionComparison.GreaterThan;
                    OperatorEditorValidationSummary both = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.AreEqual("mFuncStr1", both.FirstError.FieldKey, "首错必须为第一条件左操作数");
                    Assert.IsTrue(HasIssue(both, "mFuncData1", "basic", "CONDITION_RIGHT1_NUMERIC_INVALID", false));
                    Assert.IsTrue(HasIssue(both, "mFuncStr2", "basic", "CONDITION_LEFT2_REQUIRED", false), DescribeIssues(both));

                    OperatorEditorValidationSummary blocked;
                    Assert.IsFalse(session.TryCommitToTarget(node, out blocked), "非法条件必须阻断提交");
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "非法提交后原节点零改动");

                    vm.FirstLeftLiteralText = "1";
                    vm.FirstRightLiteralText = "2";
                    vm.SecondLeftLiteralText = "3";
                    vm.SecondRightLiteralText = "4";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid, "补全第二条件后应通过");
                    Assert.IsFalse(vm.FirstLeftHasError);
                    Assert.IsFalse(vm.SecondLeftHasError);
                    Assert.IsFalse(vm.FirstRightHasError);
                    Assert.IsFalse(vm.SecondRightHasError);

                    // 数值比较下第二条件文字比较允许右操作数为空串。
                    vm.SecondComparison = ConditionComparison.Equals;
                    vm.SecondRightLiteralText = string.Empty;
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);

                    OperatorEditorValidationSummary ok;
                    Assert.IsTrue(session.TryCommitToTarget(node, out ok), DescribeIssues(ok));
                }
            });
        }

        [TestMethod]
        public void Condition_TrialTruth_AndFocusFiltering()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0007", ToolTypeIds.Condition, "条件分支0", new JObject
                {
                    ["mFuncStr1"] = "1",
                    ["mFuncType1"] = "等于",
                    ["mFuncData1"] = "1",
                    ["mFuncStr2"] = "2",
                    ["mFuncType2"] = "等于",
                    ["mFuncData2"] = "2"
                });
                var factory = new ConditionOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;
                    Assert.IsTrue(vm.HasSecondClause);
                    Assert.AreEqual("试算真值：尚未试算", vm.TrialTruthSummaryText);
                    Assert.AreEqual("—", vm.TrialResultText);

                    using (var trueSnapshot = Snapshot(9, StudioNodeRunState.Ok, 1.5, string.Empty,
                        new Dictionary<string, object> { { "Result", true } }))
                    {
                        vm.OnTrialResultApplied(trueSnapshot);
                    }

                    Assert.AreEqual("真", vm.TrialResultText);
                    StringAssert.Contains(vm.TrialTruthSummaryText, "真");
                    StringAssert.Contains(vm.TrialTruthSummaryText, "Then");
                    Assert.AreEqual("试算完成", vm.TrialStatusText);
                    Assert.IsFalse(session.IsDirty, "试算快照不得写入草稿");

                    using (var falseSnapshot = Snapshot(10, StudioNodeRunState.Ok, 1.5, string.Empty,
                        new Dictionary<string, object> { { "Result", false } }))
                    {
                        vm.OnTrialResultApplied(falseSnapshot);
                    }

                    Assert.AreEqual("假", vm.TrialResultText);
                    StringAssert.Contains(vm.TrialTruthSummaryText, "Else");

                    Assert.IsTrue(vm.TryFocusField("basic", "mFuncStr1"));
                    Assert.IsTrue(vm.TryFocusField("basic", "mFuncType1"));
                    Assert.IsTrue(vm.TryFocusField("basic", "mFuncData1"));
                    Assert.IsTrue(vm.TryFocusField("basic", "mFuncStr2"));
                    Assert.IsTrue(vm.TryFocusField("basic", "mFuncType2"));
                    Assert.IsTrue(vm.TryFocusField("basic", "mFuncData2"));
                    Assert.IsFalse(vm.TryFocusField("other", "mFuncStr1"), "页签过滤：错误页签必须返回 false");
                    Assert.IsFalse(vm.TryFocusField("basic", "unknownField"), "未知字段必须返回 false");
                }
            });
        }

        [TestMethod]
        public void Condition_DisableSecondClause_ClearsLegacyAliasKeys_AndBinderSeesSingleClause()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0007b", ToolTypeIds.Condition, "条件分支_别名", new JObject
                {
                    ["mFuncStr1"] = "10",
                    ["mFuncType1"] = "大于",
                    ["mFuncData1"] = "5",
                    ["left2"] = "20",
                    ["operand2"] = "20",
                    ["source2"] = "20",
                    ["operator2"] = "等于",
                    ["comparison2"] = "等于",
                    ["type2"] = "等于",
                    ["right2"] = "20",
                    ["value2"] = "20",
                    ["mLegacyKeep"] = "keep_me"
                });
                var factory = new ConditionOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;
                    Assert.IsTrue(vm.HasSecondClause, "历史别名键表达的第二条件应识别为启用");

                    vm.HasSecondClause = false;
                    OperatorEditorValidationSummary summary;
                    Assert.IsTrue(session.TryCommitToTarget(node, out summary), DescribeIssues(summary));

                    string[] clearedKeys =
                    {
                        "mFuncStr2", "left2", "operand2", "source2",
                        "mFuncType2", "operator2", "comparison2", "type2",
                        "mFuncData2", "right2", "value2"
                    };
                    foreach (string key in clearedKeys)
                    {
                        Assert.IsNull(node.Parameters[key], "关闭第二条件后必须清理遗留键：" + key);
                    }

                    Assert.AreEqual("keep_me", (string)node.Parameters["mLegacyKeep"], "无关历史键必须原位保留");
                    ConditionNodeParams bound = NodeParameterBinder.BindCondition(node).Value;
                    Assert.IsFalse(bound.HasSecondClause, "运行期绑定必须看到 HasSecondClause == false");
                }
            });
        }

        // =====================================================================================
        // Loop
        // =====================================================================================

        [TestMethod]
        public void Loop_ReadWriteRoundTrip_PreservesUnknownKeys()
        {
            StudioStaHelper.Run(() =>
            {
                var nested = new JObject { ["nested"] = 2 };
                var node = new LoopBlockNode
                {
                    Id = "n_0008",
                    Name = "循环块0",
                    Parameters = new JObject
                    {
                        ["mForMode"] = 1,
                        ["mStarStr"] = "5",
                        ["mOverStr"] = "$End",
                        ["maxIterations"] = 10,
                        ["mKeep"] = "k",
                        ["mNested"] = nested.DeepClone()
                    }
                };
                var factory = new LoopOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    Assert.AreEqual(3, vm.ModeOptions.Count);
                    Assert.AreEqual("递增", vm.ModeOptions[0].CanonicalText);
                    Assert.AreEqual("+1", vm.ModeOptions[0].StepText);
                    Assert.AreEqual("递减", vm.ModeOptions[1].CanonicalText);
                    Assert.AreEqual("-1", vm.ModeOptions[1].StepText);
                    Assert.AreEqual("无限", vm.ModeOptions[2].CanonicalText);
                    Assert.AreEqual(1, vm.Tabs.Count);
                    Assert.IsFalse(session.IsDirty);

                    Assert.AreEqual(LoopMode.Decrement, vm.SelectedMode, "历史数值 1 必须解析为递减");
                    Assert.AreEqual(LoopMode.Decrement, vm.SelectedModeOption.Mode);
                    StringAssert.Contains(vm.StepHintText, "-1");
                    StringAssert.Contains(vm.StepHintText, "递减");
                    Assert.IsTrue(vm.IsBoundsEnabled);
                    Assert.AreEqual(ParameterValueMode.Literal, vm.StartMode);
                    Assert.AreEqual("5", vm.StartLiteralText);
                    Assert.AreEqual(ParameterValueMode.Link, vm.EndMode);
                    Assert.AreEqual("$End", vm.EndLinkExpression);
                    Assert.AreEqual("10", vm.MaxIterationsText);
                    StringAssert.Contains(vm.LoopSummaryText, "递减");
                    StringAssert.Contains(vm.LoopSummaryText, "链接");

                    vm.SelectedMode = LoopMode.Infinite;
                    Assert.IsFalse(vm.IsBoundsEnabled, "无限模式下起止边界不参与计算");
                    vm.MaxIterationsText = "100";
                    Assert.IsTrue(session.IsDirty);
                    Assert.AreEqual("无限", (string)session.DraftNode.Parameters["mForMode"]);
                    Assert.AreEqual(100, (int)session.DraftNode.Parameters["maxIterations"]);

                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.AreEqual("无限", (string)node.Parameters["mForMode"]);
                    Assert.AreEqual(100, (int)node.Parameters["maxIterations"]);
                    Assert.AreEqual("5", (string)node.Parameters["mStarStr"]);
                    Assert.AreEqual("$End", (string)node.Parameters["mOverStr"]);
                    Assert.AreEqual("k", (string)node.Parameters["mKeep"], "未知历史键必须原位保留");
                    Assert.IsTrue(JToken.DeepEquals(nested, node.Parameters["mNested"]));

                    LoopNodeParams bound = NodeParameterBinder.BindLoop(node).Value;
                    Assert.AreEqual(LoopMode.Infinite, bound.Mode);
                    Assert.AreEqual(100, bound.MaxIterations);
                }

                using (var reopened = OpenSession(node, factory, out editor))
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    Assert.AreEqual(LoopMode.Infinite, vm.SelectedMode);
                    Assert.AreEqual("100", vm.MaxIterationsText);
                    Assert.IsFalse(reopened.IsDirty);
                }
            });
        }

        [TestMethod]
        public void Loop_LoadCompatibility_ModeAliases()
        {
            StudioStaHelper.Run(() =>
            {
                AssertLoopModeLoads(JToken.FromObject(0), LoopMode.Increment);
                AssertLoopModeLoads(JToken.FromObject(2), LoopMode.Infinite);
                AssertLoopModeLoads(JToken.FromObject("1"), LoopMode.Decrement);
                AssertLoopModeLoads(JToken.FromObject("0"), LoopMode.Increment);
                AssertLoopModeLoads(JToken.FromObject("递增"), LoopMode.Increment);
                AssertLoopModeLoads(JToken.FromObject("递减"), LoopMode.Decrement);
                AssertLoopModeLoads(JToken.FromObject("无限"), LoopMode.Infinite);
                AssertLoopModeLoads(JToken.FromObject("inc"), LoopMode.Increment);
                AssertLoopModeLoads(JToken.FromObject("DECREMENT"), LoopMode.Decrement);
                AssertLoopModeLoads(JToken.FromObject("infinite"), LoopMode.Infinite);
                AssertLoopModeLoads(JToken.FromObject("inf"), LoopMode.Infinite);
                AssertLoopModeLoads(JToken.FromObject("weird"), LoopMode.Increment);
            });
        }

        [TestMethod]
        public void Loop_Validation_BoundsAndMaxIterations()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0009", ToolTypeIds.Loop, "循环块0", new JObject
                {
                    ["mForMode"] = "递增",
                    ["mStarStr"] = "1",
                    ["mOverStr"] = "5",
                    ["maxIterations"] = 0
                });
                var baseline = (JObject)node.Parameters.DeepClone();
                var factory = new LoopOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    OperatorEditorValidationSummary initial = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(initial.IsValid, DescribeIssues(initial));
                    Assert.AreEqual(0, initial.Issues.Count, "合法 1..5 递增且不设上限不应有任何问题");
                    Assert.IsFalse(vm.HasAnyWarning);
                    StringAssert.Contains(vm.LoopSummaryText, "5 次");

                    // 递增模式：起始必填 / 有限数 / 合法链接。
                    vm.StartLiteralText = string.Empty;
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mStarStr", "basic", "LOOP_START_REQUIRED", false));
                    vm.StartLiteralText = "abc";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mStarStr", "basic", "LOOP_START_INVALID", false));
                    Assert.IsTrue(vm.StartHasError);
                    vm.StartMode = ParameterValueMode.Link;
                    vm.StartLinkExpression = "bad link";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mStarStr", "basic", "LOOP_START_LINK_INVALID", false));
                    vm.StartLinkExpression = string.Empty;
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mStarStr", "basic", "LOOP_START_REQUIRED", false));
                    vm.StartLinkExpression = "@n_0001:Result";
                    vm.StartLiteralText = "1";

                    // 结束边界校验。
                    vm.EndLiteralText = string.Empty;
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mOverStr", "basic", "LOOP_END_REQUIRED", false));
                    vm.EndLiteralText = "xyz";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mOverStr", "basic", "LOOP_END_INVALID", false));
                    vm.EndMode = ParameterValueMode.Link;
                    vm.EndLinkExpression = "bad link";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mOverStr", "basic", "LOOP_END_LINK_INVALID", false));
                    Assert.IsTrue(vm.EndHasError);

                    // 安全上限校验。
                    vm.EndLinkExpression = "$End";
                    vm.MaxIterationsText = string.Empty;
                    OperatorEditorValidationSummary maxEmpty = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(HasIssue(maxEmpty, "maxIterations", "basic", "LOOP_MAX_ITERATIONS_REQUIRED", false));
                    Assert.IsTrue(vm.MaxIterationsHasError);
                    Assert.IsFalse(maxEmpty.IsValid);

                    string[] invalidMax = { "-1", "abc", "1.5", "2147483648" };
                    foreach (string text in invalidMax)
                    {
                        vm.MaxIterationsText = text;
                        OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                        Assert.IsTrue(HasIssue(summary, "maxIterations", "basic", "LOOP_MAX_ITERATIONS_INVALID", false),
                            "安全上限非法输入必须报错：" + text + "；实际：" + DescribeIssues(summary));
                    }

                    OperatorEditorValidationSummary blocked;
                    Assert.IsFalse(session.TryCommitToTarget(node, out blocked), "非法参数必须阻断提交");
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "阻断提交后原节点零改动");

                    // 无限模式：起止边界可留空（非必填），不产生边界错误。
                    vm.SelectedMode = LoopMode.Infinite;
                    vm.StartMode = ParameterValueMode.Literal;
                    vm.StartLiteralText = string.Empty;
                    vm.EndMode = ParameterValueMode.Literal;
                    vm.EndLiteralText = string.Empty;
                    vm.MaxIterationsText = "5";
                    OperatorEditorValidationSummary infinite = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(infinite.IsValid, "无限模式不校验起止边界：" + DescribeIssues(infinite));
                    Assert.IsFalse(vm.StartHasError);
                    Assert.IsFalse(vm.EndHasError);
                    Assert.IsFalse(vm.HasAnyWarning);
                    StringAssert.Contains(vm.LoopSummaryText, "安全上限");
                    StringAssert.Contains(vm.LoopSummaryText, "5");
                }
            });
        }

        [TestMethod]
        public void Loop_ZeroIteration_NonBlockingWarning()
        {
            StudioStaHelper.Run(() =>
            {
                var factory = new LoopOperatorEditorFactory();
                IStudioOperatorEditor editor;

                // 递增 start > end：执行 0 次，仅非阻断 Warning，提交仍成功。
                var incrementNode = Node("n_0010", ToolTypeIds.Loop, "循环块0", new JObject
                {
                    ["mForMode"] = "递增",
                    ["mStarStr"] = "5",
                    ["mOverStr"] = "1",
                    ["maxIterations"] = 0
                });
                using (var session = OpenSession(incrementNode, factory, out editor))
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    Assert.IsTrue(vm.HasZeroIterationWarning, "递增起始大于结束时界面应实时显示零次循环 Warning");
                    StringAssert.Contains(vm.ZeroIterationWarningText, "0 次");
                    StringAssert.Contains(vm.ZeroIterationWarningText, "跳过循环体");
                    Assert.IsFalse(vm.HasInfiniteWarning);
                    Assert.IsTrue(vm.HasAnyWarning);
                    StringAssert.Contains(vm.LoopSummaryText, "0 次");

                    OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(summary.IsValid, "零次循环 Warning 不得阻断合法提交：" + DescribeIssues(summary));
                    Assert.IsTrue(HasIssue(summary, "mStarStr", "basic", "LOOP_ZERO_ITERATIONS", true), DescribeIssues(summary));
                    StringAssert.Contains(summary.Issues[0].Message, "0 次");
                    StringAssert.Contains(summary.Issues[0].Message, "跳过循环体");

                    OperatorEditorValidationSummary commit;
                    Assert.IsTrue(session.TryCommitToTarget(incrementNode, out commit), DescribeIssues(commit));
                    Assert.AreEqual("5", (string)incrementNode.Parameters["mStarStr"]);
                    Assert.AreEqual("1", (string)incrementNode.Parameters["mOverStr"]);
                }

                // 递减 end < start：同样 0 次 Warning；递减 end >= start 无 Warning 且迭代次数正确。
                var decrementNode = Node("n_0011", ToolTypeIds.Loop, "循环块1", new JObject
                {
                    ["mForMode"] = "递减",
                    ["mStarStr"] = "5",
                    ["mOverStr"] = "1",
                    ["maxIterations"] = 0
                });
                using (var session = OpenSession(decrementNode, factory, out editor))
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    Assert.IsTrue(vm.HasZeroIterationWarning, "递减结束小于开始时界面应显示零次循环 Warning");
                    StringAssert.Contains(vm.ZeroIterationWarningText, "递减");
                    StringAssert.Contains(vm.ZeroIterationWarningText, "0 次");
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "mStarStr", "basic", "LOOP_ZERO_ITERATIONS", true));

                    vm.StartLiteralText = "1";
                    vm.EndLiteralText = "5";
                    Assert.IsFalse(vm.HasZeroIterationWarning, "递减 end >= start 不应警告");
                    OperatorEditorValidationSummary valid = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.AreEqual(0, valid.Issues.Count, "递减 1..5 合法且无警告：" + DescribeIssues(valid));
                    StringAssert.Contains(vm.LoopSummaryText, "5 次");
                }

                // 边界相等：仅执行 1 次，无 Warning。
                var equalNode = Node("n_0012", ToolTypeIds.Loop, "循环块2", new JObject
                {
                    ["mForMode"] = "递增",
                    ["mStarStr"] = "3",
                    ["mOverStr"] = "3",
                    ["maxIterations"] = 0
                });
                using (var session = OpenSession(equalNode, factory, out editor))
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    Assert.IsFalse(vm.HasZeroIterationWarning);
                    OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.AreEqual(0, summary.Issues.Count, DescribeIssues(summary));
                    StringAssert.Contains(vm.LoopSummaryText, "1 次");
                }

                // 边界为链接：编辑器不预判零次循环。
                var linkNode = Node("n_0013", ToolTypeIds.Loop, "循环块3", new JObject
                {
                    ["mForMode"] = "递增",
                    ["mStarStr"] = "$Start",
                    ["mOverStr"] = "1",
                    ["maxIterations"] = 0
                });
                using (var session = OpenSession(linkNode, factory, out editor))
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    Assert.IsFalse(vm.HasZeroIterationWarning, "链接边界不得误报零次循环");
                    OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.AreEqual(0, summary.Issues.Count, DescribeIssues(summary));
                }
            });
        }

        [TestMethod]
        public void Loop_InfiniteWithoutLimit_NonBlockingWarning()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0014", ToolTypeIds.Loop, "循环块0", new JObject
                {
                    ["mForMode"] = "无限",
                    ["mStarStr"] = "0",
                    ["mOverStr"] = "0",
                    ["maxIterations"] = 0
                });
                var factory = new LoopOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    Assert.AreEqual(LoopMode.Infinite, vm.SelectedMode);
                    Assert.IsTrue(vm.HasInfiniteWarning, "无限循环且上限为 0 时界面应实时显示 Warning");
                    StringAssert.Contains(vm.InfiniteIterationWarningText, "安全上限");
                    StringAssert.Contains(vm.InfiniteIterationWarningText, "maxIterations = 0");
                    StringAssert.Contains(vm.LoopSummaryText, "未设置安全上限");

                    OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(summary.IsValid, "无限无上限 Warning 不得阻断提交：" + DescribeIssues(summary));
                    Assert.IsTrue(HasIssue(summary, "maxIterations", "basic", "LOOP_INFINITE_NO_LIMIT", true), DescribeIssues(summary));

                    OperatorEditorValidationSummary commit;
                    Assert.IsTrue(session.TryCommitToTarget(node, out commit), DescribeIssues(commit));
                    Assert.AreEqual("无限", (string)node.Parameters["mForMode"]);
                    Assert.AreEqual(0, (int)node.Parameters["maxIterations"]);

                    vm.MaxIterationsText = "10";
                    Assert.IsFalse(vm.HasInfiniteWarning, "设置正数安全上限后 Warning 应消失");
                    OperatorEditorValidationSummary bounded = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.AreEqual(0, bounded.Issues.Count, DescribeIssues(bounded));
                    StringAssert.Contains(vm.LoopSummaryText, "10 次");

                    vm.SelectedMode = LoopMode.Increment;
                    vm.StartLiteralText = "1";
                    vm.EndLiteralText = "3";
                    vm.MaxIterationsText = "0";
                    Assert.IsFalse(vm.HasInfiniteWarning, "切回递增后不得残留无限 Warning");
                    Assert.AreEqual(0, vm.ValidateAndSyncToDraft(session.DraftNode).Issues.Count);
                }
            });
        }

        [TestMethod]
        public void Loop_TrialSnapshot_AndFocusFiltering()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0015", ToolTypeIds.Loop, "循环块0", new JObject
                {
                    ["mForMode"] = "递增",
                    ["mStarStr"] = "1",
                    ["mOverStr"] = "3",
                    ["maxIterations"] = 5
                });
                var factory = new LoopOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    Assert.AreEqual("—", vm.TrialIndexText);
                    Assert.AreEqual("—", vm.TrialResultText);

                    using (var snapshot = Snapshot(4, StudioNodeRunState.Ok, 8.0, string.Empty,
                        new Dictionary<string, object> { { "Index", 3.0 }, { "Result", 3.0 } }))
                    {
                        vm.OnTrialResultApplied(snapshot);
                    }

                    Assert.AreEqual("3", vm.TrialIndexText);
                    Assert.AreEqual("3", vm.TrialResultText);
                    Assert.AreEqual("试算完成", vm.TrialStatusText);
                    Assert.AreEqual("8 ms", vm.TrialElapsedText);
                    Assert.IsFalse(session.IsDirty, "试算快照不得写入草稿");

                    Assert.IsTrue(vm.TryFocusField("basic", "mForMode"));
                    Assert.IsTrue(vm.TryFocusField("basic", "mStarStr"));
                    Assert.IsTrue(vm.TryFocusField("basic", "mOverStr"));
                    Assert.IsTrue(vm.TryFocusField("basic", "maxIterations"));
                    Assert.IsFalse(vm.TryFocusField("other", "mForMode"), "页签过滤：错误页签必须返回 false");
                    Assert.IsFalse(vm.TryFocusField("basic", "unknownField"), "未知字段必须返回 false");
                }
            });
        }

        // =====================================================================================
        // Assign
        // =====================================================================================

        [TestMethod]
        public void Assign_StrongTypedLiteral_Writeback_AndRoundTrip()
        {
            StudioStaHelper.Run(() =>
            {
                var factory = new AssignOperatorEditorFactory(() => new[] { "Count", "Index", "FlagA", "Label" });
                AssertAssignLiteralWriteback(factory, "Count", AssignValueKind.Number, "12.5", JTokenType.Float, 12.5, "Number");
                AssertAssignLiteralWriteback(factory, "Index", AssignValueKind.Integer, "42", JTokenType.Integer, 42L, "Integer");
                AssertAssignLiteralWriteback(factory, "FlagA", AssignValueKind.Flag, "true", JTokenType.Boolean, true, "Flag");
                AssertAssignLiteralWriteback(factory, "FlagA", AssignValueKind.Flag, "FALSE", JTokenType.Boolean, false, "Flag");
                AssertAssignLiteralWriteback(factory, "Label", AssignValueKind.Text, "hello 123", JTokenType.String, "hello 123", "Text");
                AssertAssignLiteralWriteback(factory, "Label", AssignValueKind.Text, "  前后空格保留  ", JTokenType.String, "  前后空格保留  ", "Text");
            });
        }

        [TestMethod]
        public void Assign_AutoLiteral_InfersNativeJsonType()
        {
            StudioStaHelper.Run(() =>
            {
                var factory = new AssignOperatorEditorFactory();
                AssertAssignLiteralWriteback(factory, "V", AssignValueKind.Auto, "42", JTokenType.Integer, 42L, "Auto");
                AssertAssignLiteralWriteback(factory, "V", AssignValueKind.Auto, "-7", JTokenType.Integer, -7L, "Auto");
                AssertAssignLiteralWriteback(factory, "V", AssignValueKind.Auto, "3.25", JTokenType.Float, 3.25, "Auto");
                AssertAssignLiteralWriteback(factory, "V", AssignValueKind.Auto, "1e3", JTokenType.Float, 1000.0, "Auto");
                AssertAssignLiteralWriteback(factory, "V", AssignValueKind.Auto, "true", JTokenType.Boolean, true, "Auto");
                AssertAssignLiteralWriteback(factory, "V", AssignValueKind.Auto, "False", JTokenType.Boolean, false, "Auto");
                AssertAssignLiteralWriteback(factory, "V", AssignValueKind.Auto, "abc", JTokenType.String, "abc", "Auto");
                AssertAssignLiteralWriteback(factory, "V", AssignValueKind.Auto, "总数", JTokenType.String, "总数", "Auto");
            });
        }

        [TestMethod]
        public void Assign_LinkMode_ValidationAndWriteback()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0016", ToolTypeIds.Assign, "变量赋值0", new JObject
                {
                    ["target"] = "Out",
                    ["valueType"] = "Number",
                    ["value"] = "@n_0001:Result",
                    ["mKeep"] = "keep"
                });
                var baseline = (JObject)node.Parameters.DeepClone();
                var factory = new AssignOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (AssignOperatorEditorViewModel)editor;
                    Assert.AreEqual("Out", vm.Target);
                    Assert.AreEqual(AssignValueKind.Number, vm.ValueType);
                    Assert.AreEqual(ParameterValueMode.Link, vm.ValueMode);
                    Assert.AreEqual("@n_0001:Result", vm.ValueLinkExpression);
                    Assert.AreEqual(string.Empty, vm.ValueLiteralText);
                    Assert.IsFalse(session.IsDirty);
                    StringAssert.Contains(vm.ValueTypeHintText, "链接模式");
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "@n_0001:Result");

                    // 空链接与非法链接拦截。
                    vm.ValueLinkExpression = string.Empty;
                    OperatorEditorValidationSummary emptyLink = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(HasIssue(emptyLink, "value", "basic", "ASSIGN_VALUE_REQUIRED", false), DescribeIssues(emptyLink));
                    Assert.IsTrue(vm.ValueHasError);

                    vm.ValueLinkExpression = "not a link";
                    OperatorEditorValidationSummary badLink = vm.ValidateAndSyncToDraft(session.DraftNode);
                    Assert.IsTrue(HasIssue(badLink, "value", "basic", "ASSIGN_VALUE_LINK_INVALID", false), DescribeIssues(badLink));
                    OperatorEditorValidationSummary blocked;
                    Assert.IsFalse(session.TryCommitToTarget(node, out blocked));
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), "非法链接提交被拒后原节点零改动");

                    // 合法变量链接与 @节点ID:端口 链接均可提交，且绑定器可读回。
                    vm.ValueLinkExpression = "$Var";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    vm.ValueLinkExpression = "@n_0002:Score";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    vm.Target = "Out2";
                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(node, out validation), DescribeIssues(validation));
                    Assert.AreEqual("Out2", (string)node.Parameters["target"]);
                    Assert.AreEqual("@n_0002:Score", (string)node.Parameters["value"]);
                    Assert.AreEqual(JTokenType.String, node.Parameters["value"].Type);
                    Assert.AreEqual("Number", (string)node.Parameters["valueType"]);
                    Assert.AreEqual("keep", (string)node.Parameters["mKeep"], "未知历史键必须原位保留");
                    AssignNodeParams bound = NodeParameterBinder.BindAssign(node).Value;
                    Assert.AreEqual("Out2", bound.Target);
                    Assert.AreEqual("@n_0002:Score", bound.ValueExpression);
                }
            });
        }

        [TestMethod]
        public void Assign_LoadLegacyValues_AndTolerantValueType()
        {
            StudioStaHelper.Run(() =>
            {
                var factory = new AssignOperatorEditorFactory();
                AssertAssignLegacyLoad(factory, new JObject { ["target"] = "A", ["value"] = 5, ["valueType"] = "int" },
                    AssignValueKind.Integer, ParameterValueMode.Literal, "5", string.Empty);
                AssertAssignLegacyLoad(factory, new JObject { ["target"] = "A", ["value"] = 12.5, ["valueType"] = "double" },
                    AssignValueKind.Number, ParameterValueMode.Literal, "12.5", string.Empty);
                AssertAssignLegacyLoad(factory, new JObject { ["target"] = "A", ["value"] = true, ["valueType"] = "bool" },
                    AssignValueKind.Flag, ParameterValueMode.Literal, "true", string.Empty);
                AssertAssignLegacyLoad(factory, new JObject { ["target"] = "A", ["value"] = "abc", ["valueType"] = "文本" },
                    AssignValueKind.Text, ParameterValueMode.Literal, "abc", string.Empty);
                AssertAssignLegacyLoad(factory, new JObject { ["target"] = "A", ["value"] = "abc", ["valueType"] = "数值" },
                    AssignValueKind.Number, ParameterValueMode.Literal, "abc", string.Empty);
                AssertAssignLegacyLoad(factory, new JObject { ["target"] = "A", ["value"] = "abc", ["valueType"] = "bogus" },
                    AssignValueKind.Auto, ParameterValueMode.Literal, "abc", string.Empty);
                AssertAssignLegacyLoad(factory, new JObject { ["target"] = "A", ["value"] = "node0:Result" },
                    AssignValueKind.Auto, ParameterValueMode.Link, string.Empty, "node0:Result");
                AssertAssignLegacyLoad(factory, new JObject { ["target"] = "A" },
                    AssignValueKind.Auto, ParameterValueMode.Literal, "0", string.Empty);
                AssertAssignLegacyLoad(factory, new JObject { ["target"] = "A", ["value"] = "数据链接" },
                    AssignValueKind.Auto, ParameterValueMode.Literal, string.Empty, string.Empty);

                // 旧别名键（variable / kind / expression）可读取；提交写回规范键并保留旧别名。
                var aliasNode = Node("n_0017", ToolTypeIds.Assign, "变量赋值0", new JObject
                {
                    ["variable"] = "LegacyVar",
                    ["kind"] = "flag",
                    ["expression"] = "TRUE"
                });
                IStudioOperatorEditor editor;
                using (var session = OpenSession(aliasNode, factory, out editor))
                {
                    var vm = (AssignOperatorEditorViewModel)editor;
                    Assert.AreEqual("LegacyVar", vm.Target);
                    Assert.AreEqual(AssignValueKind.Flag, vm.ValueType);
                    Assert.AreEqual(ParameterValueMode.Literal, vm.ValueMode);
                    Assert.AreEqual("TRUE", vm.ValueLiteralText);
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    OperatorEditorValidationSummary validation;
                    Assert.IsTrue(session.TryCommitToTarget(aliasNode, out validation), DescribeIssues(validation));
                    Assert.AreEqual("LegacyVar", (string)aliasNode.Parameters["target"]);
                    Assert.AreEqual("Flag", (string)aliasNode.Parameters["valueType"]);
                    Assert.AreEqual(JTokenType.Boolean, aliasNode.Parameters["value"].Type);
                    Assert.AreEqual(true, (bool)aliasNode.Parameters["value"]);
                    Assert.AreEqual("LegacyVar", (string)aliasNode.Parameters["variable"], "旧别名键必须原位保留");
                    Assert.AreEqual("flag", (string)aliasNode.Parameters["kind"]);
                }
            });
        }

        [TestMethod]
        public void Assign_TargetValidation_AndFlowVariableCandidates()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0018", ToolTypeIds.Assign, "变量赋值0", new JObject
                {
                    ["target"] = "Counter",
                    ["value"] = "1"
                });
                var provider = new List<string> { "Counter", "Total_1", "总数", "Bad Name", "1abc", "Counter", "$Stray", "  " };
                var factory = new AssignOperatorEditorFactory(() => provider);
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (AssignOperatorEditorViewModel)editor;
                    CollectionAssert.AreEqual(new[] { "Counter", "Total_1", "总数" }, new List<string>(vm.FlowVariableNames),
                        "流程变量候选必须去重并过滤非法名");
                    Assert.AreEqual(5, vm.ValueTypeOptions.Count);
                    Assert.AreEqual("Auto", vm.ValueTypeOptions[0].CanonicalText);
                    Assert.AreEqual("Number", vm.ValueTypeOptions[1].CanonicalText);
                    Assert.AreEqual("Integer", vm.ValueTypeOptions[2].CanonicalText);
                    Assert.AreEqual("Flag", vm.ValueTypeOptions[3].CanonicalText);
                    Assert.AreEqual("Text", vm.ValueTypeOptions[4].CanonicalText);
                    Assert.AreEqual(3, vm.ValueCandidates.Count, "无端口解析器时链接候选来自流程变量");
                    Assert.AreEqual("$Counter", vm.ValueCandidates[0].Expression);

                    string[] invalidTargets = { string.Empty, "1abc", "a b", "$Counter", "a:b", "a@b", "a+b" };
                    foreach (string target in invalidTargets)
                    {
                        vm.Target = target;
                        OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                        string expectedCode = target.Length == 0 ? "ASSIGN_TARGET_REQUIRED" : "ASSIGN_TARGET_INVALID";
                        Assert.IsTrue(HasIssue(summary, "target", "basic", expectedCode, false),
                            "非法目标变量必须报错：" + target + "；实际：" + DescribeIssues(summary));
                        Assert.IsTrue(vm.TargetHasError);
                    }

                    string[] validTargets = { "Counter", "总数_1", "_private", "变量A2" };
                    foreach (string target in validTargets)
                    {
                        vm.Target = target;
                        OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
                        Assert.IsTrue(summary.IsValid, "合法目标变量应通过：" + target + "；实际：" + DescribeIssues(summary));
                        Assert.IsFalse(vm.TargetHasError);
                    }

                    Assert.IsTrue(vm.TryFocusField("basic", "target"));
                    Assert.IsTrue(vm.TryFocusField("basic", "valueType"));
                    Assert.IsTrue(vm.TryFocusField("basic", "value"));
                    Assert.IsFalse(vm.TryFocusField("other", "target"), "页签过滤：错误页签必须返回 false");
                    Assert.IsFalse(vm.TryFocusField("basic", "unknownField"));
                }
            });
        }

        [TestMethod]
        public void Assign_LiteralValidation_AndPreviewText()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0019", ToolTypeIds.Assign, "变量赋值0", new JObject
                {
                    ["target"] = "Count",
                    ["value"] = "1"
                });
                var baseline = (JObject)node.Parameters.DeepClone();
                var factory = new AssignOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (AssignOperatorEditorViewModel)editor;

                    // Number 严格校验。
                    vm.ValueType = AssignValueKind.Number;
                    vm.ValueLiteralText = "abc";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "value", "basic", "ASSIGN_VALUE_NUMBER_INVALID", false));
                    vm.ValueLiteralText = "NaN";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "value", "basic", "ASSIGN_VALUE_NUMBER_INVALID", false));
                    vm.ValueLiteralText = "12.5";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "浮点 (double)");

                    // Integer 严格校验。
                    vm.ValueType = AssignValueKind.Integer;
                    vm.ValueLiteralText = "1.5";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "value", "basic", "ASSIGN_VALUE_INTEGER_INVALID", false));
                    vm.ValueLiteralText = "99999999999999999999";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "value", "basic", "ASSIGN_VALUE_INTEGER_INVALID", false));
                    vm.ValueLiteralText = "42";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "整数 (long)");

                    // Flag 严格校验（true/false，不接受 yes/1）。
                    vm.ValueType = AssignValueKind.Flag;
                    vm.ValueLiteralText = "yes";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "value", "basic", "ASSIGN_VALUE_FLAG_INVALID", false));
                    vm.ValueLiteralText = "1";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "value", "basic", "ASSIGN_VALUE_FLAG_INVALID", false));
                    vm.ValueLiteralText = "TRUE";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "布尔 (bool)");
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "true");

                    // 必填空值与 Text / Auto 校验。
                    vm.ValueType = AssignValueKind.Text;
                    vm.ValueLiteralText = string.Empty;
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "value", "basic", "ASSIGN_VALUE_REQUIRED", false));
                    vm.ValueLiteralText = "   ";
                    Assert.IsTrue(HasIssue(vm.ValidateAndSyncToDraft(session.DraftNode), "value", "basic", "ASSIGN_VALUE_REQUIRED", false));
                    vm.ValueLiteralText = "abc";
                    Assert.IsTrue(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "文本 (string)");

                    vm.ValueType = AssignValueKind.Auto;
                    vm.ValueLiteralText = "42";
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "整数 (long)");
                    vm.ValueLiteralText = "3.5";
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "浮点 (double)");
                    vm.ValueLiteralText = "true";
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "布尔 (bool)");
                    vm.ValueLiteralText = "abc";
                    StringAssert.Contains(vm.ResolvedValuePreviewText, "文本 (string)");
                    StringAssert.Contains(vm.ValueTypeHintText, "Auto");

                    // 非法字面量不得覆盖草稿中原值：草稿仍保留上一次合法提交/同步值。
                    vm.ValueType = AssignValueKind.Number;
                    vm.ValueLiteralText = "not-a-number";
                    Assert.IsFalse(vm.ValidateAndSyncToDraft(session.DraftNode).IsValid);
                    Assert.AreEqual("abc", (string)session.DraftNode.Parameters["value"], "非法直接值不得写入草稿");
                    OperatorEditorValidationSummary blocked;
                    Assert.IsFalse(session.TryCommitToTarget(node, out blocked));
                    Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters));
                }
            });
        }

        [TestMethod]
        public void Assign_TrialSnapshot_AppliedWithoutTouchingDraft()
        {
            StudioStaHelper.Run(() =>
            {
                var node = Node("n_0020", ToolTypeIds.Assign, "变量赋值0", new JObject
                {
                    ["target"] = "Count",
                    ["value"] = 7
                });
                var factory = new AssignOperatorEditorFactory();
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    var vm = (AssignOperatorEditorViewModel)editor;
                    using (var snapshot = Snapshot(8, StudioNodeRunState.Ok, 2.0, string.Empty,
                        new Dictionary<string, object> { { "Result", 7.0 } }))
                    {
                        vm.OnTrialResultApplied(snapshot);
                    }

                    Assert.AreEqual("7", vm.TrialResultText);
                    Assert.AreEqual("试算完成", vm.TrialStatusText);
                    Assert.AreEqual("2 ms", vm.TrialElapsedText);
                    Assert.IsFalse(session.IsDirty, "试算快照不得写入草稿");
                }
            });
        }

        // =====================================================================================
        // 五算子横向：工厂契约、离屏窄浮窗无裁切、只读保护与试算零历史
        // =====================================================================================

        [TestMethod]
        public void AllFiveFactories_Contract_AndFactoriesWorkWithoutOptionalProvider()
        {
            StudioStaHelper.Run(() =>
            {
                var factories = BuildAllFactories();
                foreach (KeyValuePair<string, IStudioOperatorEditorFactory> pair in factories)
                {
                    Assert.AreEqual(pair.Key, pair.Value.ToolTypeId, "工厂 ToolTypeId 必须匹配：" + pair.Key);
                    AssertThrows<ArgumentNullException>(() => pair.Value.CreateEditor(null), pair.Key + " CreateEditor(null)");
                    AssertThrows<ArgumentNullException>(() => pair.Value.CreateStudioEditor(null), pair.Key + " CreateStudioEditor(null)");

                    var node = Node("n_0100", pair.Key, "节点0", new JObject());
                    object created = pair.Value.CreateEditor(node);
                    var editor = created as IStudioOperatorEditor;
                    Assert.IsNotNull(editor, pair.Key + " 旧式入口必须返回 IStudioOperatorEditor");
                    Assert.AreEqual(pair.Key, editor.ToolTypeId);
                    Assert.IsFalse(editor.IsReadOnlyFallback);
                    Assert.AreEqual(1, editor.Tabs.Count, pair.Key + " 必须提供 1 个页签");
                    Assert.AreEqual("basic", editor.Tabs[0].TabKey);
                    Assert.AreEqual("基本参数", editor.Tabs[0].Title);
                    var view = editor.Tabs[0].Content as System.Windows.FrameworkElement;
                    Assert.IsNotNull(view, pair.Key + " 页签内容必须为 WPF 视图元素");
                    Assert.AreSame(editor, view.DataContext, pair.Key + " 视图 DataContext 必须绑定到视图模型");
                    editor.Dispose();
                    editor.Dispose();
                }
            });
        }

        [TestMethod]
        public void AllFiveEditors_OffscreenViews_NarrowAndWide_NoClipping()
        {
            StudioStaHelper.Run(() =>
            {
                AssertOffscreenNoClipping(ToolTypeIds.DataCompute, new JObject { ["expression"] = "Abs(@n_0001:Result) + 1", ["output"] = "Total" },
                    new[] { "ExpressionBox", "InsertLinkButton", "ExpressionLengthTextBlock", "OutputCombo" }, "DataCompute");
                AssertOffscreenNoClipping(ToolTypeIds.Delay, new JObject { ["durationMs"] = 1200 },
                    new[] { "DurationBox", "DurationSummaryTextBlock", "CancellationHintTextBlock" }, "Delay");
                AssertOffscreenNoClipping(ToolTypeIds.Condition, new JObject
                    {
                        ["mFuncStr1"] = "10",
                        ["mFuncType1"] = "大于等于",
                        ["mFuncData1"] = "8"
                    },
                    new[] { "FirstLeftEditor", "FirstComparisonCombo", "FirstRightEditor", "SecondClauseCheckBox", "ClauseSummaryTextBlock" }, "Condition");
                AssertOffscreenNoClipping(ToolTypeIds.Loop, new JObject
                    {
                        ["mForMode"] = "递增",
                        ["mStarStr"] = "1",
                        ["mOverStr"] = "5",
                        ["maxIterations"] = 10
                    },
                    new[] { "ModeCombo", "StartEditor", "EndEditor", "MaxIterationsBox", "LoopSummaryTextBlock" }, "Loop");
                AssertOffscreenNoClipping(ToolTypeIds.Assign, new JObject
                    {
                        ["target"] = "Counter",
                        ["valueType"] = "Number",
                        ["value"] = 12.5
                    },
                    new[] { "TargetCombo", "ValueTypeCombo", "ValueEditor", "ResolvedValuePreviewTextBlock" }, "Assign");
            });
        }

        [TestMethod]
        public void AllFiveEditors_ReadOnly_BlocksWrite_AndZeroDirty()
        {
            StudioStaHelper.Run(() =>
            {
                var cases = BuildReadOnlyCases();
                foreach (ReadOnlyCase item in cases)
                {
                    var node = Node("n_0200", item.ToolTypeId, "节点0", (JObject)item.Parameters.DeepClone());
                    var baseline = (JObject)node.Parameters.DeepClone();
                    var factory = new OperatorEditorFactoryProxy(item.ToolTypeId, BuildAllFactories());
                    IStudioOperatorEditor editor;
                    using (var session = OpenSession(node, factory, true, null, out editor))
                    {
                        Assert.IsTrue(editor is IStudioOperatorEditor);
                        AssertReadOnlyState(editor, item.ToolTypeId);

                        item.Mutate(editor);
                        OperatorEditorValidationSummary summary = editor.ValidateAndSyncToDraft(session.DraftNode);
                        Assert.IsTrue(summary.IsValid, item.ToolTypeId + " 只读会话不得产生校验错误：" + DescribeIssues(summary));
                        Assert.IsTrue(JToken.DeepEquals(baseline, session.DraftNode.Parameters),
                            item.ToolTypeId + " 只读保护下不得写入草稿（零脏写）");
                        Assert.IsFalse(session.IsDirty, item.ToolTypeId + " 只读保护下不得标脏");

                        OperatorEditorValidationSummary commit;
                        Assert.IsFalse(session.TryCommitToTarget(node, out commit), item.ToolTypeId + " 只读必须拒绝提交");
                        Assert.AreEqual("OPERATOR_EDITOR_READ_ONLY", commit.FirstError.ErrorCode);
                        Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), item.ToolTypeId + " 只读提交被拒后原节点零改动");
                    }
                }
            });
        }

        [TestMethod]
        public void AllFiveEditors_TrialSnapshot_UpdatesUiOnly_NoDraftOrHistoryWrites()
        {
            StudioStaHelper.Run(() =>
            {
                var cases = BuildTrialCases();
                foreach (TrialCase item in cases)
                {
                    var node = Node("n_0300", item.ToolTypeId, "节点0", (JObject)item.Parameters.DeepClone());
                    var baseline = (JObject)node.Parameters.DeepClone();
                    var factory = new OperatorEditorFactoryProxy(item.ToolTypeId, BuildAllFactories());
                    IStudioOperatorEditor editor;
                    using (var session = OpenSession(node, factory, out editor))
                    {
                        using (var snapshot = Snapshot(11, StudioNodeRunState.Ok, 5.0, string.Empty, item.Ports))
                        {
                            editor.OnTrialResultApplied(snapshot);
                        }

                        Assert.IsFalse(session.IsDirty, item.ToolTypeId + " 试算快照不得改动草稿或写入历史");
                        Assert.IsTrue(JToken.DeepEquals(baseline, node.Parameters), item.ToolTypeId + " 试算快照不得改动原节点");
                        item.AssertApplied(editor);
                    }
                }
            });
        }

        // =====================================================================================
        // 辅助方法
        // =====================================================================================

        private static ProjectNode Node(string id, string toolTypeId, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = toolTypeId,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
        }

        private static OperatorEditorSession OpenSession(
            ProjectNode node,
            IStudioOperatorEditorFactory factory,
            out IStudioOperatorEditor editor)
        {
            return OpenSession(node, factory, false, null, out editor);
        }

        private static OperatorEditorSession OpenSession(
            ProjectNode node,
            IStudioOperatorEditorFactory factory,
            bool isReadOnly,
            Func<string, int, IReadOnlyList<object>> resolver,
            out IStudioOperatorEditor editor)
        {
            var session = new OperatorEditorSession(FlowName, node, isReadOnly, isReadOnly ? "只读工程" : null, null, resolver);
            editor = factory.CreateStudioEditor(session.Context);
            session.AttachEditor(editor);
            return session;
        }

        private static OperatorEditorTrialSnapshot Snapshot(
            long generationId,
            StudioNodeRunState state,
            double elapsedMs,
            string message,
            Dictionary<string, object> ports)
        {
            return new OperatorEditorTrialSnapshot(
                generationId,
                "n_target",
                state,
                elapsedMs,
                string.Empty,
                message ?? string.Empty,
                ports ?? new Dictionary<string, object>(),
                null);
        }

        private static bool HasIssue(
            OperatorEditorValidationSummary summary,
            string fieldKey,
            string tabKey,
            string errorCode,
            bool isWarning)
        {
            if (summary == null)
            {
                return false;
            }

            for (int i = 0; i < summary.Issues.Count; i++)
            {
                OperatorEditorValidationIssue issue = summary.Issues[i];
                if (issue == null)
                {
                    continue;
                }

                if (string.Equals(issue.FieldKey, fieldKey, StringComparison.Ordinal)
                    && string.Equals(issue.TabKey, tabKey, StringComparison.Ordinal)
                    && string.Equals(issue.ErrorCode, errorCode, StringComparison.Ordinal)
                    && issue.IsWarning == isWarning)
                {
                    return true;
                }
            }

            return false;
        }

        private static string DescribeIssues(OperatorEditorValidationSummary summary)
        {
            if (summary == null)
            {
                return "（校验结果为 null）";
            }

            var parts = new List<string>();
            for (int i = 0; i < summary.Issues.Count; i++)
            {
                OperatorEditorValidationIssue issue = summary.Issues[i];
                if (issue == null)
                {
                    continue;
                }

                parts.Add((issue.IsWarning ? "[WARN]" : "[ERR]") + issue.FieldKey + "@" + issue.TabKey + " "
                    + issue.ErrorCode + ": " + issue.Message);
            }

            return parts.Count == 0 ? "（无问题）" : string.Join(" | ", parts);
        }

        private static void AssertThrows<TException>(Action action, string label) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException)
            {
                return;
            }
            catch (Exception ex)
            {
                Assert.Fail(label + " 应抛出 " + typeof(TException).Name + "，实际抛出 " + ex.GetType().Name);
            }

            Assert.Fail(label + " 应抛出 " + typeof(TException).Name + "，但未抛出");
        }

        // ---------------- DataCompute 辅助 ----------------

        private static void AssertExpressionError(
            DataComputeOperatorEditorViewModel vm,
            OperatorEditorSession session,
            string expression,
            string expectedCode)
        {
            vm.Expression = expression;
            OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(summary.IsValid, "公式应校验失败：" + expectedCode);
            Assert.IsTrue(HasIssue(summary, "expression", "basic", expectedCode, false),
                "期望错误码 " + expectedCode + "，实际：" + DescribeIssues(summary));
            Assert.IsTrue(vm.ExpressionHasError);
            Assert.IsTrue(vm.ExpressionErrorMessage.Length > 0, "应记录公式字段错误文案");
        }

        private static void AssertOutputError(
            DataComputeOperatorEditorViewModel vm,
            OperatorEditorSession session,
            string expectedCode)
        {
            OperatorEditorValidationSummary summary = vm.ValidateAndSyncToDraft(session.DraftNode);
            Assert.IsFalse(summary.IsValid, "输出变量应校验失败：" + expectedCode);
            Assert.IsTrue(HasIssue(summary, "output", "basic", expectedCode, false),
                "期望错误码 " + expectedCode + "，实际：" + DescribeIssues(summary));
            Assert.IsTrue(vm.OutputHasError);
        }

        // ---------------- Condition 辅助 ----------------

        private static void AssertConditionComparisonLoads(JToken typeToken, ConditionComparison expected)
        {
            var node = Node("n_0098", ToolTypeIds.Condition, "条件分支0", new JObject
            {
                ["mFuncStr1"] = "1",
                ["mFuncType1"] = typeToken,
                ["mFuncData1"] = "1"
            });
            IStudioOperatorEditor editor;
            using (var session = OpenSession(node, new ConditionOperatorEditorFactory(), out editor))
            {
                var vm = (ConditionOperatorEditorViewModel)editor;
                Assert.AreEqual(expected, vm.FirstComparison, "比较符加载不符：" + typeToken.ToString(Newtonsoft.Json.Formatting.None));
            }
        }

        // ---------------- Loop 辅助 ----------------

        private static void AssertLoopModeLoads(JToken modeToken, LoopMode expected)
        {
            var node = Node("n_0099", ToolTypeIds.Loop, "循环块0", new JObject
            {
                ["mForMode"] = modeToken,
                ["mStarStr"] = "0",
                ["mOverStr"] = "0",
                ["maxIterations"] = 0
            });
            IStudioOperatorEditor editor;
            using (var session = OpenSession(node, new LoopOperatorEditorFactory(), out editor))
            {
                var vm = (LoopOperatorEditorViewModel)editor;
                Assert.AreEqual(expected, vm.SelectedMode, "循环模式加载不符：" + modeToken.ToString(Newtonsoft.Json.Formatting.None));
            }
        }

        // ---------------- Assign 辅助 ----------------

        private static void AssertAssignLiteralWriteback(
            AssignOperatorEditorFactory factory,
            string target,
            AssignValueKind valueType,
            string literalText,
            JTokenType expectedTokenType,
            object expectedValue,
            string expectedCanonicalValueType)
        {
            var nested = new JObject { ["nested"] = 1 };
            var node = Node("n_0097", ToolTypeIds.Assign, "变量赋值0", new JObject
            {
                ["target"] = "Placeholder",
                ["mKeep"] = "keep",
                ["mNested"] = nested.DeepClone()
            });
            IStudioOperatorEditor editor;
            using (var session = OpenSession(node, factory, out editor))
            {
                var vm = (AssignOperatorEditorViewModel)editor;
                Assert.AreEqual(ParameterValueMode.Literal, vm.ValueMode);
                vm.Target = target;
                vm.ValueType = valueType;
                vm.ValueLiteralText = literalText;
                OperatorEditorValidationSummary validation;
                Assert.IsTrue(session.TryCommitToTarget(node, out validation),
                    "合法赋值应提交成功（" + valueType + " / " + literalText + "）：" + DescribeIssues(validation));

                Assert.AreEqual(expectedCanonicalValueType, (string)node.Parameters["valueType"]);
                Assert.AreEqual(target, (string)node.Parameters["target"]);
                Assert.AreEqual(expectedTokenType, node.Parameters["value"].Type,
                    "落盘 JSON 原生类型不符：" + valueType + " / " + literalText);
                Assert.AreEqual(expectedValue, ConvertToComparable(node.Parameters["value"], expectedValue),
                    "落盘值不符：" + valueType + " / " + literalText);
                Assert.AreEqual("keep", (string)node.Parameters["mKeep"], "未知历史键必须原位保留");
                Assert.IsTrue(JToken.DeepEquals(nested, node.Parameters["mNested"]));

                AssignNodeParams bound = NodeParameterBinder.BindAssign(node).Value;
                Assert.AreEqual(target, bound.Target);
                Assert.AreEqual(valueType, bound.DeclaredKind);
                Assert.IsTrue(bound.HasValue);
            }

            // 重新打开：值类型与直接值文本无损往返。
            using (var reopened = OpenSession(node, factory, out editor))
            {
                var vm = (AssignOperatorEditorViewModel)editor;
                Assert.IsFalse(reopened.IsDirty);
                Assert.AreEqual(target, vm.Target);
                Assert.AreEqual(valueType, vm.ValueType);
                Assert.AreEqual(ParameterValueMode.Literal, vm.ValueMode);
                string expectedText;
                if (expectedTokenType == JTokenType.Boolean)
                {
                    expectedText = ((bool)expectedValue) ? "true" : "false";
                }
                else if (expectedTokenType == JTokenType.Float)
                {
                    expectedText = ((double)expectedValue).ToString("R", CultureInfo.InvariantCulture);
                }
                else if (expectedTokenType == JTokenType.Integer)
                {
                    expectedText = ((long)expectedValue).ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    expectedText = literalText;
                }

                Assert.AreEqual(expectedText, vm.ValueLiteralText, "重开后直接值文本应无损往返");
            }
        }

        private static object ConvertToComparable(JToken token, object expectedValue)
        {
            if (expectedValue is double)
            {
                return (double)token;
            }

            if (expectedValue is long)
            {
                return (long)token;
            }

            if (expectedValue is bool)
            {
                return (bool)token;
            }

            return (string)token;
        }

        private static void AssertAssignLegacyLoad(
            AssignOperatorEditorFactory factory,
            JObject parameters,
            AssignValueKind expectedKind,
            ParameterValueMode expectedMode,
            string expectedLiteral,
            string expectedLink)
        {
            var node = Node("n_0096", ToolTypeIds.Assign, "变量赋值0", (JObject)parameters.DeepClone());
            IStudioOperatorEditor editor;
            using (var session = OpenSession(node, factory, out editor))
            {
                var vm = (AssignOperatorEditorViewModel)editor;
                Assert.AreEqual(expectedKind, vm.ValueType, "旧值类型解析不符：" + parameters.ToString(Newtonsoft.Json.Formatting.None));
                Assert.AreEqual(expectedMode, vm.ValueMode, "旧值模式推断不符：" + parameters.ToString(Newtonsoft.Json.Formatting.None));
                Assert.AreEqual(expectedLiteral, vm.ValueLiteralText);
                Assert.AreEqual(expectedLink, vm.ValueLinkExpression);
            }
        }

        // ---------------- 横向辅助 ----------------

        private static Dictionary<string, IStudioOperatorEditorFactory> BuildAllFactories()
        {
            return new Dictionary<string, IStudioOperatorEditorFactory>(StringComparer.Ordinal)
            {
                { ToolTypeIds.DataCompute, new DataComputeOperatorEditorFactory() },
                { ToolTypeIds.Delay, new DelayOperatorEditorFactory() },
                { ToolTypeIds.Condition, new ConditionOperatorEditorFactory() },
                { ToolTypeIds.Loop, new LoopOperatorEditorFactory() },
                { ToolTypeIds.Assign, new AssignOperatorEditorFactory() }
            };
        }

        private static void AssertOffscreenNoClipping(
            string toolTypeId,
            JObject parameters,
            string[] keyElementNames,
            string label)
        {
            int[] widths = { 420, 960 };
            foreach (int width in widths)
            {
                var node = Node("n_0050", toolTypeId, label + "0", parameters);
                var factory = new OperatorEditorFactoryProxy(toolTypeId, BuildAllFactories());
                IStudioOperatorEditor editor;
                using (var session = OpenSession(node, factory, out editor))
                {
                    System.Collections.Generic.IReadOnlyList<OperatorEditorTabDescriptor> tabs = editor.Tabs;
                    var view = tabs[0].Content as System.Windows.FrameworkElement;
                    Assert.IsNotNull(view, label + " 页签内容必须为视图元素");
                    System.Windows.Window window = B20VisualTestSurface.ShowOffscreen(view, width, 1000);
                    try
                    {
                        Assert.IsTrue(view.ActualWidth > 0 && view.ActualHeight > 0,
                            label + " 视图必须完成布局（宽度 " + width + "）");
                        foreach (string name in keyElementNames)
                        {
                            var element = view.FindName(name) as System.Windows.FrameworkElement;
                            Assert.IsNotNull(element, label + " 缺少命名控件：" + name);
                            B20VisualTestSurface.AssertWithinBounds(element, view, label + "." + name + "（宽 " + width + "）");
                        }
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
        }

        private static List<ReadOnlyCase> BuildReadOnlyCases()
        {
            var cases = new List<ReadOnlyCase>();
            cases.Add(new ReadOnlyCase(
                ToolTypeIds.DataCompute,
                new JObject { ["expression"] = "1 + 1", ["output"] = "A" },
                editor => ((DataComputeOperatorEditorViewModel)editor).Expression = "2 + 2"));
            cases.Add(new ReadOnlyCase(
                ToolTypeIds.Delay,
                new JObject { ["durationMs"] = 100 },
                editor => ((DelayOperatorEditorViewModel)editor).DurationText = "999"));
            cases.Add(new ReadOnlyCase(
                ToolTypeIds.Condition,
                new JObject { ["mFuncStr1"] = "1", ["mFuncType1"] = "等于", ["mFuncData1"] = "1" },
                editor =>
                {
                    var vm = (ConditionOperatorEditorViewModel)editor;
                    vm.FirstLeftLiteralText = "9";
                    vm.HasSecondClause = true;
                }));
            cases.Add(new ReadOnlyCase(
                ToolTypeIds.Loop,
                new JObject { ["mForMode"] = "递增", ["mStarStr"] = "1", ["mOverStr"] = "3", ["maxIterations"] = 0 },
                editor =>
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    vm.StartLiteralText = "9";
                    vm.MaxIterationsText = "5";
                }));
            cases.Add(new ReadOnlyCase(
                ToolTypeIds.Assign,
                new JObject { ["target"] = "A", ["valueType"] = "Number", ["value"] = 1.5 },
                editor =>
                {
                    var vm = (AssignOperatorEditorViewModel)editor;
                    vm.Target = "B";
                    vm.ValueLiteralText = "999";
                }));
            return cases;
        }

        private static void AssertReadOnlyState(IStudioOperatorEditor editor, string toolTypeId)
        {
            Assert.AreEqual(toolTypeId, editor.ToolTypeId);
            var dataCompute = editor as DataComputeOperatorEditorViewModel;
            if (dataCompute != null)
            {
                Assert.IsTrue(dataCompute.IsReadOnly);
                Assert.IsFalse(dataCompute.CanEdit);
                Assert.IsFalse(dataCompute.IsEditable);
                Assert.IsFalse(dataCompute.InsertLinkCommand.CanExecute(null));
                Assert.IsFalse(dataCompute.InsertExpressionToken("$X"));
                return;
            }

            var delay = editor as DelayOperatorEditorViewModel;
            if (delay != null)
            {
                Assert.IsTrue(delay.IsReadOnly);
                Assert.IsFalse(delay.CanEdit);
                Assert.IsFalse(delay.IsEditable);
                return;
            }

            var condition = editor as ConditionOperatorEditorViewModel;
            if (condition != null)
            {
                Assert.IsTrue(condition.IsReadOnly);
                Assert.IsFalse(condition.CanEdit);
                Assert.IsFalse(condition.IsEditable);
                return;
            }

            var loop = editor as LoopOperatorEditorViewModel;
            if (loop != null)
            {
                Assert.IsTrue(loop.IsReadOnly);
                Assert.IsFalse(loop.CanEdit);
                Assert.IsFalse(loop.IsEditable);
                return;
            }

            var assign = editor as AssignOperatorEditorViewModel;
            Assert.IsNotNull(assign, "未知编辑器类型：" + toolTypeId);
            Assert.IsTrue(assign.IsReadOnly);
            Assert.IsFalse(assign.CanEdit);
            Assert.IsFalse(assign.IsEditable);
        }

        private static List<TrialCase> BuildTrialCases()
        {
            var cases = new List<TrialCase>();
            cases.Add(new TrialCase(
                ToolTypeIds.DataCompute,
                new JObject { ["expression"] = "1 + 1" },
                new Dictionary<string, object> { { "Result", 2.0 } },
                editor => Assert.AreEqual("2", ((DataComputeOperatorEditorViewModel)editor).TrialResultText)));
            cases.Add(new TrialCase(
                ToolTypeIds.Delay,
                new JObject { ["durationMs"] = 100 },
                new Dictionary<string, object>(),
                editor => Assert.AreEqual("试算完成", ((DelayOperatorEditorViewModel)editor).TrialStatusText)));
            cases.Add(new TrialCase(
                ToolTypeIds.Condition,
                new JObject { ["mFuncStr1"] = "1", ["mFuncType1"] = "等于", ["mFuncData1"] = "1" },
                new Dictionary<string, object> { { "Result", true } },
                editor => Assert.AreEqual("真", ((ConditionOperatorEditorViewModel)editor).TrialResultText)));
            cases.Add(new TrialCase(
                ToolTypeIds.Loop,
                new JObject { ["mForMode"] = "递增", ["mStarStr"] = "1", ["mOverStr"] = "3", ["maxIterations"] = 5 },
                new Dictionary<string, object> { { "Index", 1.0 }, { "Result", 1.0 } },
                editor =>
                {
                    var vm = (LoopOperatorEditorViewModel)editor;
                    Assert.AreEqual("1", vm.TrialIndexText);
                    Assert.AreEqual("1", vm.TrialResultText);
                }));
            cases.Add(new TrialCase(
                ToolTypeIds.Assign,
                new JObject { ["target"] = "A", ["value"] = 3 },
                new Dictionary<string, object> { { "Result", 3.0 } },
                editor => Assert.AreEqual("3", ((AssignOperatorEditorViewModel)editor).TrialResultText)));
            return cases;
        }

        private sealed class ReadOnlyCase
        {
            public ReadOnlyCase(string toolTypeId, JObject parameters, Action<IStudioOperatorEditor> mutate)
            {
                ToolTypeId = toolTypeId;
                Parameters = parameters;
                Mutate = mutate;
            }

            public string ToolTypeId { get; }

            public JObject Parameters { get; }

            public Action<IStudioOperatorEditor> Mutate { get; }
        }

        private sealed class TrialCase
        {
            public TrialCase(
                string toolTypeId,
                JObject parameters,
                Dictionary<string, object> ports,
                Action<IStudioOperatorEditor> assertApplied)
            {
                ToolTypeId = toolTypeId;
                Parameters = parameters;
                Ports = ports;
                AssertApplied = assertApplied;
            }

            public string ToolTypeId { get; }

            public JObject Parameters { get; }

            public Dictionary<string, object> Ports { get; }

            public Action<IStudioOperatorEditor> AssertApplied { get; }
        }

        /// <summary>按工具类型路由到对应工厂的测试代理（验证只读与试算横向语义，不修改任何共享注册表）。</summary>
        private sealed class OperatorEditorFactoryProxy : IStudioOperatorEditorFactory
        {
            private readonly Dictionary<string, IStudioOperatorEditorFactory> _factories;
            private readonly string _toolTypeId;

            public OperatorEditorFactoryProxy(string toolTypeId, Dictionary<string, IStudioOperatorEditorFactory> factories)
            {
                _toolTypeId = toolTypeId;
                _factories = factories;
            }

            public string ToolTypeId
            {
                get { return _toolTypeId; }
            }

            public object CreateEditor(ProjectNode node)
            {
                return _factories[_toolTypeId].CreateEditor(node);
            }

            public IStudioOperatorEditor CreateStudioEditor(OperatorEditorContext context)
            {
                return _factories[_toolTypeId].CreateStudioEditor(context);
            }
        }
    }
}
