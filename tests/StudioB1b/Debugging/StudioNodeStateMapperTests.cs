using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;

namespace Veyora.StudioB1b.Debugging
{
    /// <summary>
    /// 节点 7 态映射器单测：7 态判定优先级、嵌套条件/循环容器汇总、首错执行顺序与嵌套路径定位。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class StudioNodeStateMapperTests
    {
        private const string FailToolTypeId = "Test.FailureTool";

        [TestMethod]
        public void Enum_DefinesExactlySevenStates_InDocumentedOrder()
        {
            StudioNodeRunState[] expected =
            {
                StudioNodeRunState.NotRun,
                StudioNodeRunState.Disabled,
                StudioNodeRunState.Skipped,
                StudioNodeRunState.Ok,
                StudioNodeRunState.BusinessNg,
                StudioNodeRunState.AlgorithmFailed,
                StudioNodeRunState.Canceled
            };
            var actual = (StudioNodeRunState[])Enum.GetValues(typeof(StudioNodeRunState));
            CollectionAssert.AreEqual(expected, actual);
            Assert.AreEqual(0, (int)StudioNodeRunState.NotRun);
            Assert.AreEqual(6, (int)StudioNodeRunState.Canceled);
        }

        [TestMethod]
        public void MapRunState_Disabled_WinsOverEveryOtherInput()
        {
            Assert.AreEqual(StudioNodeRunState.Disabled,
                StudioNodeStateMapper.MapRunState(false, false, true, false, true, OperationFailureKind.None, null));
            Assert.AreEqual(StudioNodeRunState.Disabled,
                StudioNodeStateMapper.MapRunState(false, true, true, true, true, OperationFailureKind.None, true));
            Assert.AreEqual(StudioNodeRunState.Disabled,
                StudioNodeStateMapper.MapRunState(false, true, true, true, false, OperationFailureKind.AlgorithmFailed, null));
            Assert.AreEqual(StudioNodeRunState.Disabled,
                StudioNodeStateMapper.MapRunState(true, true, false, true, true, OperationFailureKind.None, null));
            Assert.AreEqual(StudioNodeRunState.Disabled,
                StudioNodeStateMapper.MapNodeState(new ProjectNode { IsEnabled = false }, null));
        }

        [TestMethod]
        public void MapRunState_NotRun_WhenEnabledWithoutReport()
        {
            Assert.AreEqual(StudioNodeRunState.NotRun,
                StudioNodeStateMapper.MapRunState(true, false, true, false, true, OperationFailureKind.None, null));
            Assert.AreEqual(StudioNodeRunState.NotRun,
                StudioNodeStateMapper.MapNodeState(new ProjectNode { IsEnabled = true }, null));
        }

        [TestMethod]
        public void MapRunState_Skipped_WhenEnabledButNotExecuted_IgnoresFailureFields()
        {
            Assert.AreEqual(StudioNodeRunState.Skipped,
                StudioNodeStateMapper.MapRunState(true, true, true, false, true, OperationFailureKind.None, null));
            Assert.AreEqual(StudioNodeRunState.Skipped,
                StudioNodeStateMapper.MapRunState(true, true, true, false, false, OperationFailureKind.AlgorithmFailed, null));
            Assert.AreEqual(StudioNodeRunState.Skipped,
                StudioNodeStateMapper.MapRunState(true, true, true, false, false, OperationFailureKind.UserCanceled, null));
        }

        [TestMethod]
        public void MapRunState_Canceled_WhenExecutedUserCanceledFailure()
        {
            Assert.AreEqual(StudioNodeRunState.Canceled,
                StudioNodeStateMapper.MapRunState(true, true, true, true, false, OperationFailureKind.UserCanceled, null));
        }

        [TestMethod]
        public void MapRunState_BusinessNg_WhenBusinessNgFailureOrConditionFalse()
        {
            Assert.AreEqual(StudioNodeRunState.BusinessNg,
                StudioNodeStateMapper.MapRunState(true, true, true, true, false, OperationFailureKind.BusinessNg, null));
            Assert.AreEqual(StudioNodeRunState.BusinessNg,
                StudioNodeStateMapper.MapRunState(true, true, true, true, true, OperationFailureKind.None, false));
        }

        [TestMethod]
        public void MapRunState_AlgorithmFailed_ForAlgorithmValidationAndDeviceFailures()
        {
            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed,
                StudioNodeStateMapper.MapRunState(true, true, true, true, false, OperationFailureKind.AlgorithmFailed, null));
            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed,
                StudioNodeStateMapper.MapRunState(true, true, true, true, false, OperationFailureKind.ValidationError, null));
            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed,
                StudioNodeStateMapper.MapRunState(true, true, true, true, false, OperationFailureKind.DeviceFault, null));
        }

        [TestMethod]
        public void MapRunState_Ok_WhenSuccessAndConditionNotFalse()
        {
            Assert.AreEqual(StudioNodeRunState.Ok,
                StudioNodeStateMapper.MapRunState(true, true, true, true, true, OperationFailureKind.None, null));
            Assert.AreEqual(StudioNodeRunState.Ok,
                StudioNodeStateMapper.MapRunState(true, true, true, true, true, OperationFailureKind.None, true));
        }

        [TestMethod]
        public void GetMoreSevere_FollowsDocumentedAggregationOrder()
        {
            // Canceled > AlgorithmFailed > BusinessNg > Ok > Skipped > Disabled > NotRun
            StudioNodeRunState[] order =
            {
                StudioNodeRunState.Canceled,
                StudioNodeRunState.AlgorithmFailed,
                StudioNodeRunState.BusinessNg,
                StudioNodeRunState.Ok,
                StudioNodeRunState.Skipped,
                StudioNodeRunState.Disabled,
                StudioNodeRunState.NotRun
            };
            for (int i = 0; i < order.Length; i++)
            {
                for (int j = 0; j < order.Length; j++)
                {
                    StudioNodeRunState expected = i <= j ? order[i] : order[j];
                    Assert.AreEqual(expected, StudioNodeStateMapper.GetMoreSevere(order[i], order[j]),
                        order[i] + " vs " + order[j]);
                }
            }
        }

        [TestMethod]
        public async Task MapFlow_AllOk_ProducesOkSnapshots_AndNoIssue()
        {
            var flow = new ProjectFlow<JObject> { Name = "主流程" };
            flow.Nodes.Add(NewNode("n_0001", ToolTypeIds.DataCompute, "计算0", new JObject { ["expression"] = "1 + 2" }));
            flow.Nodes.Add(NewNode("n_0002", ToolTypeIds.Delay, "延时0", new JObject { ["durationMs"] = 0 }));

            OperationResult<FlowRunReport> run = await ExecuteAsync(flow, NodeFailurePolicy.StopOnFailure);
            Assert.IsTrue(run.IsSuccess, run.Message);

            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, run.Value);

            Assert.AreEqual(2, mapping.NodeSnapshots.Count);
            Assert.AreEqual(2, mapping.ExecutedNodeCount);
            Assert.AreEqual(2, mapping.TotalNodeCount);
            Assert.AreEqual(StudioNodeRunState.Ok, mapping.OverallState);
            Assert.IsNull(mapping.FirstIssue);
            Assert.AreEqual("全部通过", mapping.FirstIssueSummary);

            StudioNodeRunSnapshot compute = mapping.NodeSnapshots["n_0001"];
            Assert.AreEqual("n_0001", compute.NodeKey);
            Assert.AreEqual("n_0001", compute.NodeId);
            Assert.AreEqual("计算0", compute.NodeName);
            Assert.AreEqual(ToolTypeIds.DataCompute, compute.ToolTypeId);
            Assert.AreEqual(StudioNodeRunState.Ok, compute.State);
            Assert.IsTrue(compute.WasExecuted);
            Assert.AreEqual(OperationFailureKind.None, compute.FailureKind);
            Assert.AreEqual(string.Empty, compute.ErrorCode);
            Assert.IsNull(compute.ConditionOutcome);
            Assert.IsTrue(compute.ElapsedMs >= 0.0);
        }

        [TestMethod]
        public async Task MapFlow_LegacyNodesWithoutIds_KeyFallsBackToNodeName()
        {
            var flow = new ProjectFlow<JObject> { Name = "旧流程" };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = "计算0",
                Parameters = new JObject { ["expression"] = "2 + 3" }
            });

            OperationResult<FlowRunReport> run = await ExecuteAsync(flow, NodeFailurePolicy.StopOnFailure);
            Assert.IsTrue(run.IsSuccess, run.Message);

            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, run.Value);

            Assert.IsTrue(mapping.NodeSnapshots.ContainsKey("计算0"));
            StudioNodeRunSnapshot snapshot = mapping.NodeSnapshots["计算0"];
            Assert.AreEqual("计算0", snapshot.NodeKey);
            Assert.AreEqual(string.Empty, snapshot.NodeId);
            Assert.AreEqual("计算0", snapshot.NodeName);
            Assert.AreEqual(StudioNodeRunState.Ok, snapshot.State);
            Assert.AreEqual(StudioNodeRunState.Ok, mapping.OverallState);
            Assert.AreEqual("全部通过", mapping.FirstIssueSummary);
        }

        [TestMethod]
        public async Task MapFlow_DisabledAndEnabledNodes_ReportDisabledAndOk()
        {
            var disabled = NewNode("n_0001", ToolTypeIds.DataCompute, "禁用0", new JObject { ["expression"] = "1" });
            disabled.IsEnabled = false;
            var flow = new ProjectFlow<JObject> { Name = "禁用流程" };
            flow.Nodes.Add(disabled);
            flow.Nodes.Add(NewNode("n_0002", ToolTypeIds.DataCompute, "计算0", new JObject { ["expression"] = "1 + 1" }));

            OperationResult<FlowRunReport> run = await ExecuteAsync(flow, NodeFailurePolicy.StopOnFailure);
            Assert.IsTrue(run.IsSuccess, run.Message);

            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, run.Value);

            Assert.AreEqual(StudioNodeRunState.Disabled, mapping.NodeSnapshots["n_0001"].State);
            Assert.IsFalse(mapping.NodeSnapshots["n_0001"].WasExecuted);
            Assert.AreEqual(0.0, mapping.NodeSnapshots["n_0001"].ElapsedMs);
            Assert.AreEqual(StudioNodeRunState.Ok, mapping.NodeSnapshots["n_0002"].State);
            Assert.AreEqual(StudioNodeRunState.Ok, mapping.OverallState);
            Assert.AreEqual(1, mapping.ExecutedNodeCount);
            Assert.AreEqual(2, mapping.TotalNodeCount);
            Assert.IsNull(mapping.FirstIssue);
        }

        [TestMethod]
        public void MapFlow_WithoutReport_NullMapsEnabledToNotRun_DisabledToDisabled()
        {
            var disabled = NewNode("n_0002", ToolTypeIds.DataCompute, "禁用0", new JObject());
            disabled.IsEnabled = false;
            var flow = new ProjectFlow<JObject> { Name = "未运行流程" };
            flow.Nodes.Add(NewNode("n_0001", ToolTypeIds.DataCompute, "计算0", new JObject()));
            flow.Nodes.Add(disabled);

            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, null, null);

            Assert.AreEqual(StudioNodeRunState.NotRun, mapping.NodeSnapshots["n_0001"].State);
            Assert.AreEqual(StudioNodeRunState.Disabled, mapping.NodeSnapshots["n_0002"].State);
            Assert.AreEqual(StudioNodeRunState.NotRun, mapping.OverallState);
            Assert.IsNull(mapping.FirstIssue);
            Assert.AreEqual(StudioNodeStateMapper.NotRunSummary, mapping.FirstIssueSummary);
            Assert.AreEqual(0, mapping.ExecutedNodeCount);
        }

        [TestMethod]
        public async Task MapFlow_ConditionFalse_MapsToBusinessNg_AndMarksSkippedBranch()
        {
            var condition = NewCondition("n_0002", "条件0", 5.0, "大于", 10.0,
                NewNode("n_0003", ToolTypeIds.Delay, "延时0", new JObject { ["durationMs"] = 0 }));
            var flow = new ProjectFlow<JObject> { Name = "条件流程" };
            flow.Nodes.Add(NewNode("n_0001", ToolTypeIds.DataCompute, "计算0", new JObject { ["expression"] = "1" }));
            flow.Nodes.Add(condition);

            OperationResult<FlowRunReport> run = await ExecuteAsync(flow, NodeFailurePolicy.StopOnFailure);
            Assert.IsTrue(run.IsSuccess, "条件为 false 时引擎侧仍视为成功：" + run.Message);

            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, run.Value);

            StudioNodeRunSnapshot conditionSnapshot = mapping.NodeSnapshots["n_0002"];
            Assert.AreEqual(StudioNodeRunState.BusinessNg, conditionSnapshot.State);
            Assert.IsTrue(conditionSnapshot.WasExecuted);
            Assert.AreEqual(false, conditionSnapshot.ConditionOutcome);
            Assert.AreEqual(OperationFailureKind.BusinessNg, conditionSnapshot.FailureKind);
            Assert.AreEqual(StudioNodeStateMapper.ConditionNotMetErrorCode, conditionSnapshot.ErrorCode);
            Assert.AreEqual(StudioNodeStateMapper.ConditionNotMetMessage, conditionSnapshot.Message);

            StudioNodeRunSnapshot skippedChild = mapping.NodeSnapshots["n_0003"];
            Assert.AreEqual(StudioNodeRunState.Skipped, skippedChild.State);
            Assert.IsFalse(skippedChild.WasExecuted);
            Assert.AreEqual(0.0, skippedChild.ElapsedMs);

            Assert.AreEqual(StudioNodeRunState.BusinessNg, mapping.OverallState);
            Assert.IsNotNull(mapping.FirstIssue);
            Assert.AreEqual("n_0002", mapping.FirstIssue.NodeId);
            Assert.AreEqual("条件0", mapping.FirstIssue.NodeName);
            Assert.AreEqual("n_0002", mapping.FirstIssue.TopLevelNodeId);
            Assert.AreEqual("条件0", mapping.FirstIssue.NodePathText);
            Assert.AreEqual(StudioNodeRunState.BusinessNg, mapping.FirstIssue.State);
            Assert.AreEqual(OperationFailureKind.BusinessNg, mapping.FirstIssue.FailureKind);
            Assert.AreEqual(StudioNodeStateMapper.ConditionNotMetErrorCode, mapping.FirstIssue.ErrorCode);
            StringAssert.Contains(mapping.FirstIssue.Message, "条件不满足");
            StringAssert.Contains(mapping.FirstIssueSummary, "条件0");
            StringAssert.Contains(mapping.FirstIssueSummary, "[" + StudioNodeStateMapper.ConditionNotMetErrorCode + "]");
            StringAssert.Contains(mapping.FirstIssueSummary, "条件不满足");
        }

        [TestMethod]
        public async Task MapFlow_NestedConditionChildFailure_AggregatesTopLevel_AndLocatesNestedPath()
        {
            var condition = NewCondition("n_0001", "条件0", 15.0, "大于", 10.0,
                NewNode("n_0002", FailToolTypeId, "亮度检查1", new JObject()));
            var flow = new ProjectFlow<JObject> { Name = "嵌套流程" };
            flow.Nodes.Add(condition);
            flow.Nodes.Add(NewNode("n_0003", ToolTypeIds.DataCompute, "计算1", new JObject { ["expression"] = "1" }));

            var failing = new FixedResultHandler(FailToolTypeId,
                OperationResult.Fail(OperationFailureKind.DeviceFault, "LUMA_FAILED", "亮度读取失败"));
            OperationResult<FlowRunReport> run = await ExecuteAsync(flow, NodeFailurePolicy.StopOnFailure, failing);
            Assert.IsFalse(run.IsSuccess);

            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, run.Value);

            StudioNodeRunSnapshot container = mapping.NodeSnapshots["n_0001"];
            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, container.State, "条件容器必须按子节点失败汇总为算法失败");
            Assert.IsTrue(container.WasExecuted);
            Assert.AreEqual(true, container.ConditionOutcome);
            Assert.AreEqual("条件0", container.NodeName);

            StudioNodeRunSnapshot child = mapping.NodeSnapshots["n_0002"];
            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, child.State);
            Assert.AreEqual(OperationFailureKind.DeviceFault, child.FailureKind);
            Assert.AreEqual("LUMA_FAILED", child.ErrorCode);
            Assert.AreEqual("亮度读取失败", child.Message);

            Assert.AreEqual(StudioNodeRunState.Skipped, mapping.NodeSnapshots["n_0003"].State);
            Assert.IsFalse(mapping.NodeSnapshots["n_0003"].WasExecuted);

            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, mapping.OverallState);
            Assert.IsNotNull(mapping.FirstIssue);
            Assert.AreEqual("n_0002", mapping.FirstIssue.NodeId, "首错必须定位到真实出错的嵌套子节点");
            Assert.AreEqual("亮度检查1", mapping.FirstIssue.NodeName);
            Assert.AreEqual("n_0001", mapping.FirstIssue.TopLevelNodeId, "顶层定位必须指向画布上的顶层容器");
            Assert.AreEqual("条件0 › 亮度检查1", mapping.FirstIssue.NodePathText);
            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, mapping.FirstIssue.State);
            Assert.AreEqual(OperationFailureKind.DeviceFault, mapping.FirstIssue.FailureKind);
            Assert.AreEqual("LUMA_FAILED", mapping.FirstIssue.ErrorCode);
            Assert.AreEqual("亮度读取失败", mapping.FirstIssue.Message);
            StringAssert.Contains(mapping.FirstIssueSummary, "条件0 › 亮度检查1");
            StringAssert.Contains(mapping.FirstIssueSummary, "[LUMA_FAILED]");
            StringAssert.Contains(mapping.FirstIssueSummary, "亮度读取失败");
            Assert.AreEqual(3, mapping.TotalNodeCount);
            Assert.AreEqual(2, mapping.ExecutedNodeCount);
        }

        [TestMethod]
        public async Task MapFlow_NestedConditionLegacyWithoutIds_UsesNodeNamesAsIssueIds()
        {
            var condition = new ConditionBlockNode
            {
                Name = "条件0",
                Parameters = new JObject
                {
                    ["mFuncStr1"] = 15.0,
                    ["mFuncType1"] = "大于",
                    ["mFuncData1"] = 10.0
                }
            };
            condition.Then.Add(new ProjectNode
            {
                ToolTypeId = FailToolTypeId,
                Name = "亮度检查1",
                Parameters = new JObject()
            });
            var flow = new ProjectFlow<JObject> { Name = "旧嵌套流程" };
            flow.Nodes.Add(condition);

            var failing = new FixedResultHandler(FailToolTypeId,
                OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "LUMA_ALG", "拟合失败"));
            OperationResult<FlowRunReport> run = await ExecuteAsync(flow, NodeFailurePolicy.StopOnFailure, failing);

            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, run.Value);

            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, mapping.NodeSnapshots["条件0"].State);
            Assert.IsNotNull(mapping.FirstIssue);
            Assert.AreEqual("亮度检查1", mapping.FirstIssue.NodeId);
            Assert.AreEqual("条件0", mapping.FirstIssue.TopLevelNodeId);
            Assert.AreEqual("条件0 › 亮度检查1", mapping.FirstIssue.NodePathText);
            Assert.AreEqual("LUMA_ALG", mapping.FirstIssue.ErrorCode);
        }

        [TestMethod]
        public async Task MapFlow_LoopContainer_SuccessAggregatesOk_AndFailureLocatesBodyPath()
        {
            var okLoop = new LoopBlockNode
            {
                Id = "n_0001",
                Name = "循环0",
                Parameters = new JObject { ["mStarStr"] = "0", ["mOverStr"] = "2" }
            };
            okLoop.Body.Add(NewNode("n_0002", ToolTypeIds.DataCompute, "计算0", new JObject { ["expression"] = "1 + 1" }));
            var okFlow = new ProjectFlow<JObject> { Name = "循环成功" };
            okFlow.Nodes.Add(okLoop);

            OperationResult<FlowRunReport> okRun = await ExecuteAsync(okFlow, NodeFailurePolicy.StopOnFailure);
            Assert.IsTrue(okRun.IsSuccess, okRun.Message);
            StudioFlowRunMapping okMapping = StudioNodeStateMapper.MapFlow(okFlow, okRun.Value);
            Assert.AreEqual(StudioNodeRunState.Ok, okMapping.NodeSnapshots["n_0001"].State);
            Assert.AreEqual(StudioNodeRunState.Ok, okMapping.NodeSnapshots["n_0002"].State);
            Assert.IsTrue(okMapping.NodeSnapshots["n_0002"].WasExecuted);
            Assert.AreEqual(StudioNodeRunState.Ok, okMapping.OverallState);
            Assert.IsNull(okMapping.FirstIssue);
            Assert.AreEqual("全部通过", okMapping.FirstIssueSummary);

            var failLoop = new LoopBlockNode
            {
                Id = "n_0011",
                Name = "循环1",
                Parameters = new JObject { ["mStarStr"] = "0", ["mOverStr"] = "2" }
            };
            failLoop.Body.Add(NewNode("n_0012", FailToolTypeId, "步骤0", new JObject()));
            var failFlow = new ProjectFlow<JObject> { Name = "循环失败" };
            failFlow.Nodes.Add(failLoop);

            var failing = new FixedResultHandler(FailToolTypeId,
                OperationResult.Fail(OperationFailureKind.BusinessNg, "STEP_NG", "步骤判定 NG"));
            OperationResult<FlowRunReport> failRun = await ExecuteAsync(failFlow, NodeFailurePolicy.StopOnFailure, failing);

            StudioFlowRunMapping failMapping = StudioNodeStateMapper.MapFlow(failFlow, failRun.Value);
            Assert.AreEqual(StudioNodeRunState.BusinessNg, failMapping.NodeSnapshots["n_0011"].State);
            Assert.AreEqual(StudioNodeRunState.BusinessNg, failMapping.NodeSnapshots["n_0012"].State);
            Assert.AreEqual(StudioNodeRunState.BusinessNg, failMapping.OverallState);
            Assert.IsNotNull(failMapping.FirstIssue);
            Assert.AreEqual("n_0012", failMapping.FirstIssue.NodeId);
            Assert.AreEqual("n_0011", failMapping.FirstIssue.TopLevelNodeId);
            Assert.AreEqual("循环1 › 步骤0", failMapping.FirstIssue.NodePathText);
            Assert.AreEqual(OperationFailureKind.BusinessNg, failMapping.FirstIssue.FailureKind);
            Assert.AreEqual("STEP_NG", failMapping.FirstIssue.ErrorCode);
        }

        [TestMethod]
        public async Task MapFlow_CanceledNode_BeatsSkippedAndDownstream_ReportsCanceledOverall()
        {
            var flow = new ProjectFlow<JObject> { Name = "取消流程" };
            flow.Nodes.Add(NewNode("n_0001", ToolTypeIds.DataCompute, "计算0", new JObject { ["expression"] = "1" }));
            flow.Nodes.Add(NewNode("n_0002", FailToolTypeId, "节点1", new JObject()));
            flow.Nodes.Add(NewNode("n_0003", ToolTypeIds.DataCompute, "计算2", new JObject { ["expression"] = "1" }));

            var canceling = new FixedResultHandler(FailToolTypeId, OperationResult.Canceled("运行被取消"));
            OperationResult<FlowRunReport> run = await ExecuteAsync(flow, NodeFailurePolicy.StopOnFailure, canceling);
            Assert.IsFalse(run.IsSuccess);
            Assert.AreEqual(OperationFailureKind.UserCanceled, run.FailureKind);

            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, run.Value);

            Assert.AreEqual(StudioNodeRunState.Ok, mapping.NodeSnapshots["n_0001"].State);
            Assert.AreEqual(StudioNodeRunState.Canceled, mapping.NodeSnapshots["n_0002"].State);
            Assert.AreEqual(StudioNodeRunState.Skipped, mapping.NodeSnapshots["n_0003"].State);
            Assert.IsFalse(mapping.NodeSnapshots["n_0003"].WasExecuted);
            Assert.AreEqual(StudioNodeRunState.Canceled, mapping.OverallState);
            Assert.IsNotNull(mapping.FirstIssue);
            Assert.AreEqual("n_0002", mapping.FirstIssue.NodeId);
            Assert.AreEqual("节点1", mapping.FirstIssue.NodeName);
            Assert.AreEqual(StudioNodeRunState.Canceled, mapping.FirstIssue.State);
            Assert.AreEqual(OperationFailureKind.UserCanceled, mapping.FirstIssue.FailureKind);
            Assert.AreEqual("USER_CANCELED", mapping.FirstIssue.ErrorCode);
            StringAssert.Contains(mapping.FirstIssueSummary, "节点1");
            StringAssert.Contains(mapping.FirstIssueSummary, "[USER_CANCELED]");
        }

        [TestMethod]
        public async Task MapFlow_ContinuePolicy_OverallReflectsFirstExecutedFailure()
        {
            var flow = new ProjectFlow<JObject> { Name = "继续裁决流程" };
            flow.Nodes.Add(NewNode("n_0001", FailToolTypeId, "失败甲", new JObject()));
            flow.Nodes.Add(NewNode("n_0002", FailToolTypeId, "失败乙", new JObject()));
            flow.Nodes.Add(NewNode("n_0003", ToolTypeIds.DataCompute, "计算0", new JObject { ["expression"] = "1 + 1" }));

            var failing = new FixedResultHandler(FailToolTypeId,
                OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "ALG_FAIL", "算法失败"));
            OperationResult<FlowRunReport> run = await ExecuteAsync(flow, NodeFailurePolicy.ContinueAlgorithmFailureForJudge, failing);
            Assert.IsTrue(run.IsSuccess, "ContinueAlgorithmFailureForJudge 下流程整体可成功结束");

            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, run.Value);

            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, mapping.NodeSnapshots["n_0001"].State);
            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, mapping.NodeSnapshots["n_0002"].State);
            Assert.AreEqual(StudioNodeRunState.Ok, mapping.NodeSnapshots["n_0003"].State);
            Assert.AreEqual(StudioNodeRunState.AlgorithmFailed, mapping.OverallState, "存在失败节点时整体结果不得显示 OK");
            Assert.AreEqual(3, mapping.ExecutedNodeCount);
            Assert.IsNotNull(mapping.FirstIssue);
            Assert.AreEqual("n_0001", mapping.FirstIssue.NodeId, "首错按执行顺序取第一个失败节点");
            Assert.AreEqual("失败甲", mapping.FirstIssue.NodePathText);
            Assert.AreEqual("ALG_FAIL", mapping.FirstIssue.ErrorCode);
        }

        [TestMethod]
        public void MapFlow_FlowLevelFailureWithoutNodeReport_ReportsOverallFailureAndNullIssue()
        {
            var flow = new ProjectFlow<JObject> { Name = "无报告流程" };
            flow.Nodes.Add(NewNode("n_0001", ToolTypeIds.DataCompute, "计算0", new JObject { ["expression"] = "1" }));

            OperationResult canceledOverall = OperationResult.Canceled("流程执行已取消。");
            StudioFlowRunMapping mapping = StudioNodeStateMapper.MapFlow(flow, null, canceledOverall);

            Assert.AreEqual(StudioNodeRunState.NotRun, mapping.NodeSnapshots["n_0001"].State);
            Assert.AreEqual(StudioNodeRunState.Canceled, mapping.OverallState);
            Assert.IsNull(mapping.FirstIssue);
            StringAssert.Contains(mapping.FirstIssueSummary, "[USER_CANCELED]");
        }

        private static ProjectNode NewNode(string id, string toolTypeId, string name, JObject parameters)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = toolTypeId,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
        }

        private static ConditionBlockNode NewCondition(
            string id,
            string name,
            double left,
            string comparison,
            double right,
            params ProjectNode[] thenNodes)
        {
            var condition = new ConditionBlockNode
            {
                Id = id,
                Name = name,
                Parameters = new JObject
                {
                    ["mFuncStr1"] = left,
                    ["mFuncType1"] = comparison,
                    ["mFuncData1"] = right
                }
            };
            if (thenNodes != null)
            {
                condition.Then.AddRange(thenNodes);
            }

            return condition;
        }

        private static async Task<OperationResult<FlowRunReport>> ExecuteAsync(
            ProjectFlow<JObject> flow,
            NodeFailurePolicy policy,
            params IFlowNodeHandler[] extraHandlers)
        {
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            if (extraHandlers != null)
            {
                foreach (IFlowNodeHandler handler in extraHandlers)
                {
                    registry.Register(handler);
                }
            }

            using (var executor = new FlowExecutor(registry, null))
            using (var cts = new CancellationTokenSource(10000))
            {
                return await executor.ExecuteFlowAsync(flow, new FlowExecutionOptions(policy), cts.Token);
            }
        }

        private sealed class FixedResultHandler : IFlowNodeHandler
        {
            private readonly OperationResult _result;

            public FixedResultHandler(string toolTypeId, OperationResult result)
            {
                ToolTypeId = toolTypeId;
                _result = result;
            }

            public string ToolTypeId { get; }

            public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
            {
                return Task.FromResult(_result);
            }
        }
    }
}
