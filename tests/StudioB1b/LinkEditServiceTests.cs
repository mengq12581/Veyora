using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Editing.Links;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// 手动连线重排服务（<see cref="StudioLinkEditService"/>）的行为回归：
    /// 以 <c>ProjectDocument&lt;JObject&gt;</c>、流程与永久节点 ID 为公开接缝，
    /// 覆盖预检/应用允许路径、自环/跨流程/嵌套边界/数据依赖拒绝、失败零修改、
    /// 执行线不自动绑定参数，以及重排结果可经 ProjectJson 往返保存。
    /// 首轮仅产出测试源码，尚未构建或执行（待验证）。
    /// </summary>
    [TestClass]
    public sealed class LinkEditServiceTests
    {
        private readonly StudioLinkEditService _service = new StudioLinkEditService();

        [TestMethod]
        public void Precheck_LinkToLaterSibling_PlansMoveDirectlyAfterSourceWithoutMutation()
        {
            ProjectNode a = CameraNode("n_a", "采集A");
            ProjectNode b = DelayNode("n_b", "延时B");
            ProjectNode c = MatchingNode("n_c", "匹配C");
            ProjectFlow<JObject> flow = NewFlow("主流程", a, b, c);
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);

            StudioLinkPrecheckResult result = _service.Precheck(document, flow, "n_a", "n_c");

            Assert.IsTrue(result.CanApply, result.ErrorMessage);
            Assert.IsNull(result.ErrorCode);
            Assert.AreEqual(string.Empty, result.ErrorMessage);
            Assert.AreEqual(0, result.Conflicts.Count);
            Assert.IsNotNull(result.Plan);
            Assert.AreEqual("n_a", result.Plan.FromNodeId);
            Assert.AreEqual("采集A", result.Plan.FromNodeName);
            Assert.AreEqual("n_c", result.Plan.ToNodeId);
            Assert.AreEqual("匹配C", result.Plan.ToNodeName);
            Assert.AreEqual("n_c", result.Plan.MovedNodeId);
            Assert.AreEqual("Flow", result.Plan.ContainerPath);
            CollectionAssert.AreEqual(new[] { "n_a", "n_b", "n_c" }, result.Plan.SiblingIdsBefore.ToList());
            CollectionAssert.AreEqual(new[] { "n_a", "n_c", "n_b" }, result.Plan.SiblingIdsAfter.ToList());
            Assert.IsFalse(result.Plan.IsNoOp);
            CollectionAssert.AreEqual(new[] { "n_a", "n_b", "n_c" }, TopLevelIdsOf(flow), "预检不得改变流程顺序");
            Assert.AreEqual(before, ProjectJson.Write(document), "预检不得修改工程文档");
        }

        [TestMethod]
        public void Precheck_LinkToEarlierSibling_MovesTargetImmediatelyAfterSource()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"),
                DelayNode("n_c", "延时C"),
                MatchingNode("n_d", "匹配D"));
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);

            StudioLinkPrecheckResult result = _service.Precheck(document, flow, "n_c", "n_a");

            Assert.IsTrue(result.CanApply, result.ErrorMessage);
            CollectionAssert.AreEqual(new[] { "n_a", "n_b", "n_c", "n_d" }, result.Plan.SiblingIdsBefore.ToList());
            CollectionAssert.AreEqual(new[] { "n_b", "n_c", "n_a", "n_d" }, result.Plan.SiblingIdsAfter.ToList());
            Assert.AreEqual("n_a", result.Plan.MovedNodeId);
            Assert.IsFalse(result.Plan.IsNoOp);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void Precheck_TargetAlreadyDirectlyAfterSource_IsAllowedNoOp()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                MatchingNode("n_b", "匹配B"),
                DelayNode("n_c", "延时C"));
            ProjectDocument<JObject> document = NewDocument(flow);

            StudioLinkPrecheckResult result = _service.Precheck(document, flow, "n_a", "n_b");

            Assert.IsTrue(result.CanApply, result.ErrorMessage);
            Assert.IsNotNull(result.Plan);
            Assert.IsTrue(result.Plan.IsNoOp);
            CollectionAssert.AreEqual(new[] { "n_a", "n_b", "n_c" }, result.Plan.SiblingIdsBefore.ToList());
            CollectionAssert.AreEqual(new[] { "n_a", "n_b", "n_c" }, result.Plan.SiblingIdsAfter.ToList());
        }

        [TestMethod]
        public void Apply_ValidLink_ReordersInPlaceAndLeavesParametersAndLayoutUntouched()
        {
            ProjectNode a = CameraNode("n_a", "采集A");
            ProjectNode b = DelayNode("n_b", "延时B");
            ProjectNode c = MatchingNode("n_c", "匹配C", "数据链接");
            c.Parameters["mMinScore"] = 0.5;
            ProjectFlow<JObject> flow = NewFlow("主流程", a, b, c);
            ProjectDocument<JObject> document = NewDocument(flow);
            StudioLayoutService.SetNodeLayout(document, flow, "n_a", 10.0, 20.0);
            StudioLayoutService.SetNodeLayout(document, flow, "n_c", 30.0, 40.0);
            string parametersBefore = ParametersJsonOf(flow);
            string layoutBefore = document.Extensions[StudioLayoutService.ExtensionKey].ToString(Newtonsoft.Json.Formatting.None);
            List<ProjectNode> listInstance = flow.Nodes;

            StudioLinkPlan plan = _service.Apply(document, flow, "n_a", "n_c");

            Assert.IsFalse(plan.IsNoOp);
            CollectionAssert.AreEqual(new[] { "n_a", "n_c", "n_b" }, plan.SiblingIdsAfter.ToList());
            Assert.AreSame(listInstance, flow.Nodes, "必须原位重排既有节点列表，确保界面已有引用不失效");
            Assert.AreSame(a, flow.Nodes[0]);
            Assert.AreSame(c, flow.Nodes[1]);
            Assert.AreSame(b, flow.Nodes[2]);
            Assert.AreEqual(parametersBefore, ParametersJsonOf(flow), "执行线不自动绑定参数，也不得改动任何节点参数");
            Assert.AreEqual("数据链接", (string)c.Parameters["mImages"], "连线成功后目标节点不得被自动绑定上游输出");
            Assert.IsNull(c.Parameters["mImage"]);
            AssertLayout(document, flow.Name, "n_a", 10.0, 20.0);
            AssertLayout(document, flow.Name, "n_c", 30.0, 40.0);
            Assert.AreEqual(
                layoutBefore,
                document.Extensions[StudioLayoutService.ExtensionKey].ToString(Newtonsoft.Json.Formatting.None),
                "连线重排不得改写布局扩展（坐标/视口由界面按需处理）");
        }

        [TestMethod]
        public void Apply_NoOpLink_ReturnsNoOpPlanWithoutChangingListContent()
        {
            ProjectNode a = CameraNode("n_a", "采集A");
            ProjectNode b = DelayNode("n_b", "延时B");
            ProjectFlow<JObject> flow = NewFlow("主流程", a, b);
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);
            List<ProjectNode> listInstance = flow.Nodes;

            StudioLinkPlan plan = _service.Apply(document, flow, "n_a", "n_b");

            Assert.IsTrue(plan.IsNoOp);
            Assert.AreSame(listInstance, flow.Nodes);
            Assert.AreSame(a, flow.Nodes[0]);
            Assert.AreSame(b, flow.Nodes[1]);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void Apply_ReorderedDocument_RoundTripsThroughProjectJsonWithNewOrder()
        {
            ProjectNode a = CameraNode("n_a", "采集A");
            ProjectNode b = MatchingNode("n_b", "匹配B", "数据链接");
            ProjectNode c = DelayNode("n_c", "延时C");
            ProjectFlow<JObject> flow = NewFlow("主流程", a, b, c);
            ProjectDocument<JObject> document = NewDocument(flow);

            _service.Apply(document, flow, "n_a", "n_c");

            string json = ProjectJson.Write(document);
            ProjectDocument<JObject> reloaded = ProjectJson.Read<JObject>(json);
            Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, reloaded.SchemaVersion);
            Assert.AreEqual(1, reloaded.Flows.Count);
            CollectionAssert.AreEqual(new[] { "n_a", "n_c", "n_b" }, IdsOf(reloaded.Flows[0].Nodes));
            Assert.AreEqual("数据链接", (string)reloaded.Flows[0].Nodes[2].Parameters["mImages"]);
        }

        [TestMethod]
        public void Precheck_SelfLoop_RejectedWithoutChange()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedWithoutChange(_service, document, flow, "n_a", "n_a", StudioLinkErrorCodes.SelfLoop);
        }

        [TestMethod]
        public void Precheck_NodeInAnotherFlow_RejectedAsCrossFlow()
        {
            ProjectFlow<JObject> main = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"));
            ProjectFlow<JObject> other = NewFlow(
                "次流程",
                CameraNode("n_x", "采集X"),
                DelayNode("n_y", "延时Y"));
            ProjectDocument<JObject> document = NewDocument(main, other);

            AssertRejectedWithoutChange(_service, document, main, "n_a", "n_y", StudioLinkErrorCodes.CrossFlowNode);
            AssertRejectedWithoutChange(_service, document, main, "n_x", "n_a", StudioLinkErrorCodes.CrossFlowNode);
        }

        [TestMethod]
        public void Precheck_UnknownNodeId_RejectedAsNotFound()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedWithoutChange(_service, document, flow, "n_a", "n_missing", StudioLinkErrorCodes.NodeNotFound);
            AssertRejectedWithoutChange(_service, document, flow, "n_missing", "n_a", StudioLinkErrorCodes.NodeNotFound);
        }

        [TestMethod]
        public void Precheck_BlankNodeId_RejectedAsRequired()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedWithoutChange(_service, document, flow, null, "n_b", StudioLinkErrorCodes.NodeIdRequired);
            AssertRejectedWithoutChange(_service, document, flow, string.Empty, "n_b", StudioLinkErrorCodes.NodeIdRequired);
            AssertRejectedWithoutChange(_service, document, flow, "   ", "n_b", StudioLinkErrorCodes.NodeIdRequired);
            AssertRejectedWithoutChange(_service, document, flow, "n_a", null, StudioLinkErrorCodes.NodeIdRequired);
            AssertRejectedWithoutChange(_service, document, flow, "n_a", string.Empty, StudioLinkErrorCodes.NodeIdRequired);
            AssertRejectedWithoutChange(_service, document, flow, "n_a", "   ", StudioLinkErrorCodes.NodeIdRequired);
        }

        [TestMethod]
        public void Precheck_MalformedNodeId_RejectedAsInvalid()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedWithoutChange(_service, document, flow, "1abc", "n_b", StudioLinkErrorCodes.NodeIdInvalid);
            AssertRejectedWithoutChange(_service, document, flow, "n-a", "n_b", StudioLinkErrorCodes.NodeIdInvalid);
            AssertRejectedWithoutChange(_service, document, flow, "@n_a", "n_b", StudioLinkErrorCodes.NodeIdInvalid);
            AssertRejectedWithoutChange(_service, document, flow, " n_a", "n_b", StudioLinkErrorCodes.NodeIdInvalid);
            AssertRejectedWithoutChange(_service, document, flow, "n_a", "n_b ", StudioLinkErrorCodes.NodeIdInvalid);
        }

        [TestMethod]
        public void Precheck_LegacyV2Document_RejectedAsRequiresNodeIdMode()
        {
            var document = new ProjectDocument<JObject>
            {
                Metadata = new ProjectMetadata { Name = "旧版测试工程" }
            };
            var flow = new ProjectFlow<JObject> { Name = "旧流程" };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集0",
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Matching,
                Name = "模板匹配0",
                Parameters = new JObject { ["mImages"] = "图像采集0:Image" }
            });
            document.Flows.Add(flow);

            AssertRejectedWithoutChange(_service, document, flow, "图像采集0", "模板匹配0", StudioLinkErrorCodes.RequiresNodeIdMode);
        }

        [TestMethod]
        public void Precheck_FlowNotBelongingToDocument_Rejected()
        {
            ProjectFlow<JObject> registered = NewFlow("其他流程");
            ProjectFlow<JObject> external = NewFlow(
                "外部流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(registered);

            AssertRejectedWithoutChange(_service, document, external, "n_a", "n_b", StudioLinkErrorCodes.FlowNotInDocument);
        }

        [TestMethod]
        public void Precheck_DocumentWithUnknownExtensionKey_Rejected()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);
            document.Extensions = new Dictionary<string, JToken>
            {
                ["third.party"] = new JObject()
            };

            AssertRejectedWithoutChange(_service, document, flow, "n_a", "n_b", StudioLinkErrorCodes.UnsupportedExtensionData);
        }

        [TestMethod]
        public void Precheck_FlowWithStationData_Rejected()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"));
            flow.Station = new JObject
            {
                ["head"] = "@n_a:Image"
            };
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedWithoutChange(_service, document, flow, "n_a", "n_b", StudioLinkErrorCodes.UnsupportedStationData);
        }

        [TestMethod]
        public void Precheck_UnknownToolInFlow_RejectedAsUnsupportedTool()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                Node("n_s", "ScrewResult", "锁付判定S"),
                MatchingNode("n_b", "匹配B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedWithoutChange(_service, document, flow, "n_a", "n_b", StudioLinkErrorCodes.UnsupportedTool);
        }

        [TestMethod]
        public void Precheck_LinkAcrossNestingContainers_RejectedAsNestingBoundary()
        {
            ConditionBlockNode condition = ConditionNode(
                "n_c",
                "条件C",
                new ProjectNode[] { DelayNode("n_t1", "分支T1"), DelayNode("n_t2", "分支T2") },
                new ProjectNode[] { DelayNode("n_e1", "分支E1") });
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                condition,
                DelayNode("n_top", "顶层末"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedWithoutChange(_service, document, flow, "n_top", "n_t1", StudioLinkErrorCodes.NestingBoundary);
            AssertRejectedWithoutChange(_service, document, flow, "n_c", "n_t1", StudioLinkErrorCodes.NestingBoundary);
            AssertRejectedWithoutChange(_service, document, flow, "n_t1", "n_top", StudioLinkErrorCodes.NestingBoundary);
            AssertRejectedWithoutChange(_service, document, flow, "n_t1", "n_e1", StudioLinkErrorCodes.NestingBoundary);
        }

        [TestMethod]
        public void Apply_WithinSameNestedContainer_ReordersOnlyThatContainer()
        {
            ConditionBlockNode condition = ConditionNode(
                "n_c",
                "条件C",
                new ProjectNode[] { DelayNode("n_t1", "分支T1"), DelayNode("n_t2", "分支T2"), DelayNode("n_t3", "分支T3") },
                new ProjectNode[] { DelayNode("n_e1", "分支E1"), DelayNode("n_e2", "分支E2"), DelayNode("n_e3", "分支E3") });
            LoopBlockNode loop = LoopNode(
                "n_l",
                "循环L",
                new ProjectNode[] { DelayNode("n_b1", "循环体B1"), DelayNode("n_b2", "循环体B2"), DelayNode("n_b3", "循环体B3") });
            ProjectFlow<JObject> flow = NewFlow("主流程", CameraNode("n_a", "采集A"), condition, loop);
            ProjectDocument<JObject> document = NewDocument(flow);

            StudioLinkPrecheckResult thenPrecheck = _service.Precheck(document, flow, "n_t1", "n_t3");
            Assert.IsTrue(thenPrecheck.CanApply, thenPrecheck.ErrorMessage);
            Assert.AreEqual("Condition[n_c].Then", thenPrecheck.Plan.ContainerPath);
            CollectionAssert.AreEqual(new[] { "n_t1", "n_t2", "n_t3" }, thenPrecheck.Plan.SiblingIdsBefore.ToList());
            CollectionAssert.AreEqual(new[] { "n_t1", "n_t3", "n_t2" }, thenPrecheck.Plan.SiblingIdsAfter.ToList());

            StudioLinkPlan thenPlan = _service.Apply(document, flow, "n_t1", "n_t3");
            Assert.IsFalse(thenPlan.IsNoOp);
            CollectionAssert.AreEqual(new[] { "n_t1", "n_t3", "n_t2" }, IdsOf(condition.Then));
            CollectionAssert.AreEqual(new[] { "n_e1", "n_e2", "n_e3" }, IdsOf(condition.Else));
            CollectionAssert.AreEqual(new[] { "n_b1", "n_b2", "n_b3" }, IdsOf(loop.Body));
            CollectionAssert.AreEqual(new[] { "n_a", "n_c", "n_l" }, TopLevelIdsOf(flow));

            StudioLinkPlan elsePlan = _service.Apply(document, flow, "n_e3", "n_e1");
            Assert.AreEqual("Condition[n_c].Else", elsePlan.ContainerPath);
            CollectionAssert.AreEqual(new[] { "n_e2", "n_e3", "n_e1" }, IdsOf(condition.Else));

            StudioLinkPlan loopPlan = _service.Apply(document, flow, "n_b3", "n_b1");
            Assert.AreEqual("Loop[n_l].Body", loopPlan.ContainerPath);
            CollectionAssert.AreEqual(new[] { "n_b2", "n_b3", "n_b1" }, IdsOf(loop.Body));
            CollectionAssert.AreEqual(new[] { "n_t1", "n_t3", "n_t2" }, IdsOf(condition.Then), "循环体重排不得影响条件分支顺序");
            CollectionAssert.AreEqual(new[] { "n_e2", "n_e3", "n_e1" }, IdsOf(condition.Else), "循环体重排不得影响否则分支顺序");
            CollectionAssert.AreEqual(new[] { "n_a", "n_c", "n_l" }, TopLevelIdsOf(flow), "嵌套容器重排不得影响顶层顺序");
        }

        [TestMethod]
        public void Apply_LinkInvolvingBlock_MovesWholeSubtreeAndPreservesChildren()
        {
            LoopBlockNode inner = LoopNode(
                "n_inner",
                "内层循环",
                new ProjectNode[] { DelayNode("n_x1", "内层X1"), DelayNode("n_x2", "内层X2") });
            ConditionBlockNode condition = ConditionNode(
                "n_c",
                "条件C",
                new ProjectNode[] { inner, DelayNode("n_t2", "分支T2"), DelayNode("n_t3", "分支T3") },
                new ProjectNode[0]);
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                condition,
                DelayNode("n_top", "顶层末"));
            ProjectDocument<JObject> document = NewDocument(flow);

            StudioLinkPlan plan = _service.Apply(document, flow, "n_inner", "n_t3");

            Assert.AreEqual("Condition[n_c].Then", plan.ContainerPath);
            Assert.IsFalse(plan.IsNoOp);
            CollectionAssert.AreEqual(new[] { "n_inner", "n_t3", "n_t2" }, IdsOf(condition.Then));
            CollectionAssert.AreEqual(new[] { "n_x1", "n_x2" }, IdsOf(inner.Body), "移动块节点必须整体携带其子树且保持子树内部顺序");
            CollectionAssert.AreEqual(
                new[] { "n_a", "n_c", "n_inner", "n_x1", "n_x2", "n_t3", "n_t2", "n_top" },
                PreorderIdsOf(flow),
                "先序遍历必须反映新的执行顺序");
        }

        [TestMethod]
        public void Precheck_MoveProducerAfterConsumer_RejectedWithDependencyConflictDetails()
        {
            ProjectNode producer = CameraNode("n_p", "采集P");
            ProjectNode consumer = MatchingNode("n_c", "匹配C", "@n_p:Image");
            ProjectNode other = DelayNode("n_o", "延时O");
            ProjectFlow<JObject> flow = NewFlow("主流程", producer, consumer, other);
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);

            StudioLinkPrecheckResult precheck = _service.Precheck(document, flow, "n_c", "n_p");

            Assert.IsFalse(precheck.CanApply);
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, precheck.ErrorCode);
            Assert.IsNull(precheck.Plan);
            Assert.IsTrue(precheck.ErrorMessage.Contains("匹配C"), "拒绝原因应说明受影响的消费节点：" + precheck.ErrorMessage);
            Assert.AreEqual(1, precheck.Conflicts.Count);
            StudioLinkDependencyConflict conflict = precheck.Conflicts[0];
            Assert.AreEqual("n_c", conflict.ConsumerNodeId);
            Assert.AreEqual("匹配C", conflict.ConsumerNodeName);
            Assert.AreEqual("n_p", conflict.ProducerNodeId);
            Assert.AreEqual("采集P", conflict.ProducerNodeName);
            Assert.AreEqual("Parameters.mImages", conflict.ParameterPath);
            Assert.AreEqual("@n_p:Image", conflict.RawReference);
            Assert.AreEqual(before, ProjectJson.Write(document), "预检拒绝不得修改文档");

            StudioLinkEditException exception = Assert.ThrowsException<StudioLinkEditException>(() =>
            {
                _service.Apply(document, flow, "n_c", "n_p");
            });
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, exception.ErrorCode);
            Assert.IsNotNull(exception.PrecheckResult);
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, exception.PrecheckResult.ErrorCode);
            Assert.AreEqual(1, exception.PrecheckResult.Conflicts.Count);
            Assert.AreEqual(before, ProjectJson.Write(document), "应用拒绝不得修改文档");
            CollectionAssert.AreEqual(new[] { "n_p", "n_c", "n_o" }, TopLevelIdsOf(flow), "拒绝后节点顺序必须保持原样");
        }

        [TestMethod]
        public void Precheck_MoveConsumerBeforeProducer_RejectedWithDependencyConflict()
        {
            ProjectNode leading = DelayNode("n_x", "前置X");
            ProjectNode producer = CameraNode("n_p", "采集P");
            ProjectNode consumer = MatchingNode("n_c", "匹配C", "@n_p:Image");
            ProjectFlow<JObject> flow = NewFlow("主流程", leading, producer, consumer);
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);

            StudioLinkPrecheckResult precheck = _service.Precheck(document, flow, "n_x", "n_c");

            Assert.IsFalse(precheck.CanApply);
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, precheck.ErrorCode);
            Assert.AreEqual(1, precheck.Conflicts.Count);
            Assert.AreEqual("n_c", precheck.Conflicts[0].ConsumerNodeId);
            Assert.AreEqual("n_p", precheck.Conflicts[0].ProducerNodeId);
            Assert.AreEqual("Parameters.mImages", precheck.Conflicts[0].ParameterPath);
            Assert.AreEqual("@n_p:Image", precheck.Conflicts[0].RawReference);
            Assert.AreEqual(before, ProjectJson.Write(document));

            StudioLinkEditException exception = Assert.ThrowsException<StudioLinkEditException>(() =>
            {
                _service.Apply(document, flow, "n_x", "n_c");
            });
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, exception.ErrorCode);
            Assert.AreEqual(before, ProjectJson.Write(document));
            CollectionAssert.AreEqual(new[] { "n_x", "n_p", "n_c" }, TopLevelIdsOf(flow));
        }

        [TestMethod]
        public void Apply_RearrangementPreservingDependency_IsAllowed()
        {
            ProjectNode producer = CameraNode("n_p", "采集P");
            ProjectNode x = DelayNode("n_x", "延时X");
            ProjectNode y = DelayNode("n_y", "延时Y");
            ProjectNode consumer = MatchingNode("n_c", "匹配C", "@n_p:Image");
            ProjectFlow<JObject> flow = NewFlow("主流程", producer, x, y, consumer);
            ProjectDocument<JObject> document = NewDocument(flow);

            StudioLinkPrecheckResult precheck = _service.Precheck(document, flow, "n_y", "n_x");
            Assert.IsTrue(precheck.CanApply, precheck.ErrorMessage);
            Assert.AreEqual(0, precheck.Conflicts.Count);
            CollectionAssert.AreEqual(new[] { "n_p", "n_y", "n_x", "n_c" }, precheck.Plan.SiblingIdsAfter.ToList());

            StudioLinkPlan plan = _service.Apply(document, flow, "n_y", "n_x");
            Assert.IsFalse(plan.IsNoOp);
            CollectionAssert.AreEqual(new[] { "n_p", "n_y", "n_x", "n_c" }, TopLevelIdsOf(flow));
            Assert.AreEqual("@n_p:Image", (string)consumer.Parameters["mImages"]);

            StudioLinkPrecheckResult second = _service.Precheck(document, flow, "n_p", "n_c");
            Assert.IsTrue(second.CanApply, second.ErrorMessage);
            CollectionAssert.AreEqual(new[] { "n_p", "n_c", "n_y", "n_x" }, second.Plan.SiblingIdsAfter.ToList());
            StudioLinkPlan secondPlan = _service.Apply(document, flow, "n_p", "n_c");
            Assert.IsFalse(secondPlan.IsNoOp);
            CollectionAssert.AreEqual(new[] { "n_p", "n_c", "n_y", "n_x" }, TopLevelIdsOf(flow));
        }

        [TestMethod]
        public void Precheck_MovingBlockAcrossConsumerOfNestedProducer_Rejected()
        {
            ProjectNode x = CameraNode("n_x", "采集X");
            LoopBlockNode loop = LoopNode("n_l", "循环L", new ProjectNode[] { x });
            ProjectNode consumer = MatchingNode("n_c", "匹配C", "@n_x:Image");
            ProjectNode other = DelayNode("n_o", "延时O");
            ProjectFlow<JObject> flow = NewFlow("主流程", loop, consumer, other);
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);

            StudioLinkPrecheckResult precheck = _service.Precheck(document, flow, "n_c", "n_l");

            Assert.IsFalse(precheck.CanApply);
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, precheck.ErrorCode);
            Assert.AreEqual(1, precheck.Conflicts.Count);
            Assert.AreEqual("n_c", precheck.Conflicts[0].ConsumerNodeId);
            Assert.AreEqual("匹配C", precheck.Conflicts[0].ConsumerNodeName);
            Assert.AreEqual("n_x", precheck.Conflicts[0].ProducerNodeId);
            Assert.AreEqual("采集X", precheck.Conflicts[0].ProducerNodeName);
            Assert.AreEqual("Parameters.mImages", precheck.Conflicts[0].ParameterPath);
            Assert.AreEqual("@n_x:Image", precheck.Conflicts[0].RawReference);
            Assert.AreEqual(before, ProjectJson.Write(document));

            StudioLinkEditException exception = Assert.ThrowsException<StudioLinkEditException>(() =>
            {
                _service.Apply(document, flow, "n_c", "n_l");
            });
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, exception.ErrorCode);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void Precheck_MovingProducerAfterBlockContainingConsumer_Rejected()
        {
            ProjectNode producer = CameraNode("n_p", "采集P");
            ProjectNode other = DelayNode("n_o", "延时O");
            ProjectNode consumer = MatchingNode("n_c", "匹配C", "@n_p:Image");
            LoopBlockNode loop = LoopNode("n_l", "循环L", new ProjectNode[] { consumer });
            ProjectFlow<JObject> flow = NewFlow("主流程", producer, other, loop);
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);

            StudioLinkPrecheckResult precheck = _service.Precheck(document, flow, "n_l", "n_p");

            Assert.IsFalse(precheck.CanApply);
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, precheck.ErrorCode);
            Assert.AreEqual(1, precheck.Conflicts.Count);
            Assert.AreEqual("n_c", precheck.Conflicts[0].ConsumerNodeId);
            Assert.AreEqual("n_p", precheck.Conflicts[0].ProducerNodeId);
            Assert.AreEqual("Parameters.mImages", precheck.Conflicts[0].ParameterPath);
            Assert.AreEqual("@n_p:Image", precheck.Conflicts[0].RawReference);
            Assert.AreEqual(before, ProjectJson.Write(document));

            StudioLinkEditException exception = Assert.ThrowsException<StudioLinkEditException>(() =>
            {
                _service.Apply(document, flow, "n_l", "n_p");
            });
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, exception.ErrorCode);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void Precheck_BreaksExpressionReference_Rejected()
        {
            ProjectNode producer = CameraNode("n_p", "采集P");
            ProjectNode other = DelayNode("n_o", "延时O");
            ProjectNode compute = Node(
                "n_dc",
                ToolTypeIds.DataCompute,
                "数据计算DC",
                new JObject { ["expression"] = "@n_p:Score + 1" });
            ProjectFlow<JObject> flow = NewFlow("主流程", producer, other, compute);
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);

            StudioLinkPrecheckResult precheck = _service.Precheck(document, flow, "n_dc", "n_p");

            Assert.IsFalse(precheck.CanApply);
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, precheck.ErrorCode);
            Assert.AreEqual(1, precheck.Conflicts.Count);
            Assert.AreEqual("n_dc", precheck.Conflicts[0].ConsumerNodeId);
            Assert.AreEqual("n_p", precheck.Conflicts[0].ProducerNodeId);
            Assert.AreEqual("Parameters.expression", precheck.Conflicts[0].ParameterPath);
            Assert.AreEqual("@n_p:Score + 1", precheck.Conflicts[0].RawReference);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void Precheck_BreaksConditionOperandReference_Rejected()
        {
            ProjectNode producer = CameraNode("n_p", "采集P");
            ProjectNode other = DelayNode("n_o", "延时O");
            ConditionBlockNode condition = ConditionNode(
                "n_c",
                "条件C",
                new ProjectNode[] { DelayNode("n_t1", "分支T1") },
                new ProjectNode[0],
                new JObject { ["mFuncStr1"] = "@n_p:Score", ["mFuncData1"] = "1" });
            ProjectFlow<JObject> flow = NewFlow("主流程", producer, other, condition);
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);

            StudioLinkPrecheckResult precheck = _service.Precheck(document, flow, "n_c", "n_p");

            Assert.IsFalse(precheck.CanApply);
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, precheck.ErrorCode);
            Assert.AreEqual(1, precheck.Conflicts.Count);
            Assert.AreEqual("n_c", precheck.Conflicts[0].ConsumerNodeId);
            Assert.AreEqual("条件C", precheck.Conflicts[0].ConsumerNodeName);
            Assert.AreEqual("n_p", precheck.Conflicts[0].ProducerNodeId);
            Assert.AreEqual("采集P", precheck.Conflicts[0].ProducerNodeName);
            Assert.AreEqual("Parameters.mFuncStr1", precheck.Conflicts[0].ParameterPath);
            Assert.AreEqual("@n_p:Score", precheck.Conflicts[0].RawReference);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void Precheck_MultipleBrokenDependencies_ReportsAllConflictsDeterministically()
        {
            ProjectNode producer = CameraNode("n_p", "采集P");
            ProjectNode consumerA = Node(
                "n_a",
                ToolTypeIds.PositionCorrection,
                "位置修正A",
                new JObject { ["mImages"] = "@n_p:Image" });
            ProjectNode consumerB = MatchingNode("n_b", "匹配B", "@n_p:Image");
            ProjectFlow<JObject> flow = NewFlow("主流程", producer, consumerA, consumerB);
            ProjectDocument<JObject> document = NewDocument(flow);
            string before = ProjectJson.Write(document);

            StudioLinkPrecheckResult precheck = _service.Precheck(document, flow, "n_b", "n_p");

            Assert.IsFalse(precheck.CanApply);
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, precheck.ErrorCode);
            Assert.AreEqual(2, precheck.Conflicts.Count);
            Assert.AreEqual("n_a", precheck.Conflicts[0].ConsumerNodeId);
            Assert.AreEqual("n_b", precheck.Conflicts[1].ConsumerNodeId);
            Assert.AreEqual("n_p", precheck.Conflicts[0].ProducerNodeId);
            Assert.AreEqual("n_p", precheck.Conflicts[1].ProducerNodeId);
            Assert.IsTrue(precheck.ErrorMessage.Contains("2"), "拒绝原因应包含冲突数量：" + precheck.ErrorMessage);
            Assert.AreEqual(before, ProjectJson.Write(document));

            StudioLinkEditException exception = Assert.ThrowsException<StudioLinkEditException>(() =>
            {
                _service.Apply(document, flow, "n_b", "n_p");
            });
            Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, exception.ErrorCode);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void Precheck_UnlistedTextParameter_IsNotTreatedAsStructuredDependency()
        {
            ProjectNode producer = CameraNode("n_p", "采集P");
            ProjectNode consumer = MatchingNode("n_c", "匹配C", "数据链接");
            consumer.Parameters["mNote"] = "@n_p:Image";
            ProjectFlow<JObject> flow = NewFlow("主流程", producer, consumer);
            ProjectDocument<JObject> document = NewDocument(flow);

            StudioLinkPrecheckResult precheck = _service.Precheck(document, flow, "n_c", "n_p");

            Assert.IsTrue(precheck.CanApply, precheck.ErrorMessage);
            StudioLinkPlan plan = _service.Apply(document, flow, "n_c", "n_p");
            Assert.IsFalse(plan.IsNoOp);
            CollectionAssert.AreEqual(new[] { "n_c", "n_p" }, TopLevelIdsOf(flow));
            Assert.AreEqual("数据链接", (string)consumer.Parameters["mImages"]);
            Assert.AreEqual("@n_p:Image", (string)consumer.Parameters["mNote"], "非结构化文本参数必须原样保留，不做全局替换");
        }

        [TestMethod]
        public void Precheck_V3FlowWithMissingPermanentId_RejectedAsFlowInvalid()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                Node(null, ToolTypeIds.Delay, "缺ID节点"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedInvalidFlowWithoutChange(_service, document, flow, "n_a", "n_b");
        }

        [TestMethod]
        public void Precheck_V3FlowWithDuplicatePermanentId_RejectedAsFlowInvalid()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_a", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedInvalidFlowWithoutChange(_service, document, flow, "n_a", "n_a");
        }

        [TestMethod]
        public void Precheck_V3FlowWithDuplicateDisplayName_RejectedAsFlowInvalid()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "同名节点"),
                DelayNode("n_b", "同名节点"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedInvalidFlowWithoutChange(_service, document, flow, "n_a", "n_b");
        }

        [TestMethod]
        public void Precheck_V3FlowWithDisplayNameAtSign_RejectedAsFlowInvalid()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "@非法名"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedInvalidFlowWithoutChange(_service, document, flow, "n_a", "n_b");
        }

        [TestMethod]
        public void Precheck_V3FlowWithDisplayNameConflictingWithNodeId_RejectedAsFlowInvalid()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "n_b"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedInvalidFlowWithoutChange(_service, document, flow, "n_a", "n_b");
        }

        [TestMethod]
        public void Precheck_V3FlowWithMismatchedBlockType_RejectedAsFlowInvalid()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                Node("n_bad", ToolTypeIds.Condition, "伪条件节点"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            AssertRejectedInvalidFlowWithoutChange(_service, document, flow, "n_a", "n_b");
        }

        [TestMethod]
        public void PrecheckAndApply_NullDocumentOrFlow_ThrowArgumentNullException()
        {
            ProjectFlow<JObject> flow = NewFlow(
                "主流程",
                CameraNode("n_a", "采集A"),
                DelayNode("n_b", "延时B"));
            ProjectDocument<JObject> document = NewDocument(flow);

            Assert.ThrowsException<ArgumentNullException>(() =>
            {
                _service.Precheck(null, flow, "n_a", "n_b");
            });
            Assert.ThrowsException<ArgumentNullException>(() =>
            {
                _service.Precheck(document, null, "n_a", "n_b");
            });
            Assert.ThrowsException<ArgumentNullException>(() =>
            {
                _service.Apply(null, flow, "n_a", "n_b");
            });
            Assert.ThrowsException<ArgumentNullException>(() =>
            {
                _service.Apply(document, null, "n_a", "n_b");
            });
        }

        private static void AssertRejectedWithoutChange(
            StudioLinkEditService service,
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string fromNodeId,
            string toNodeId,
            string expectedErrorCode)
        {
            string documentBefore = ProjectJson.Write(document);
            string parametersBefore = ParametersJsonOf(flow);
            string topLevelBefore = string.Join(",", TopLevelIdsOf(flow));
            string preorderBefore = string.Join(",", PreorderIdsOf(flow));

            StudioLinkPrecheckResult precheck = service.Precheck(document, flow, fromNodeId, toNodeId);
            Assert.IsFalse(precheck.CanApply, "预检应以 " + expectedErrorCode + " 拒绝。");
            Assert.AreEqual(expectedErrorCode, precheck.ErrorCode);
            Assert.IsFalse(string.IsNullOrWhiteSpace(precheck.ErrorMessage), "拒绝结果必须携带可读原因。");
            Assert.IsNull(precheck.Plan, "拒绝结果不得给出可执行计划。");
            Assert.AreEqual(0, precheck.Conflicts.Count, "非依赖冲突的拒绝不应携带依赖冲突明细。");
            Assert.AreEqual(documentBefore, ProjectJson.Write(document), "预检拒绝不得修改工程文档。");

            StudioLinkEditException exception = Assert.ThrowsException<StudioLinkEditException>(() =>
            {
                service.Apply(document, flow, fromNodeId, toNodeId);
            });
            Assert.AreEqual(expectedErrorCode, exception.ErrorCode);
            Assert.IsNotNull(exception.PrecheckResult);
            Assert.AreEqual(expectedErrorCode, exception.PrecheckResult.ErrorCode);
            Assert.IsFalse(exception.PrecheckResult.CanApply);
            Assert.AreEqual(documentBefore, ProjectJson.Write(document), "应用拒绝不得修改工程文档。");
            Assert.AreEqual(parametersBefore, ParametersJsonOf(flow), "拒绝不得修改任何节点参数或结构。");
            Assert.AreEqual(topLevelBefore, string.Join(",", TopLevelIdsOf(flow)), "拒绝不得改变顶层节点顺序。");
            Assert.AreEqual(preorderBefore, string.Join(",", PreorderIdsOf(flow)), "拒绝不得改变先序执行顺序。");
        }

        private static void AssertRejectedInvalidFlowWithoutChange(
            StudioLinkEditService service,
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string fromNodeId,
            string toNodeId)
        {
            var beforeRefs = new List<ProjectNode>(flow.Nodes);
            string parametersBefore = ParametersJsonOf(flow);

            StudioLinkPrecheckResult precheck = service.Precheck(document, flow, fromNodeId, toNodeId);
            Assert.IsFalse(precheck.CanApply, "预检应拒绝结构无效的流程。");
            Assert.AreEqual(StudioLinkErrorCodes.FlowInvalid, precheck.ErrorCode);
            Assert.IsFalse(string.IsNullOrWhiteSpace(precheck.ErrorMessage));
            Assert.IsNull(precheck.Plan);
            Assert.AreEqual(0, precheck.Conflicts.Count);
            AssertSameReferences(beforeRefs, flow.Nodes);
            Assert.AreEqual(parametersBefore, ParametersJsonOf(flow));

            StudioLinkEditException exception = Assert.ThrowsException<StudioLinkEditException>(() =>
            {
                service.Apply(document, flow, fromNodeId, toNodeId);
            });
            Assert.AreEqual(StudioLinkErrorCodes.FlowInvalid, exception.ErrorCode);
            AssertSameReferences(beforeRefs, flow.Nodes);
            Assert.AreEqual(parametersBefore, ParametersJsonOf(flow));
        }

        private static void AssertSameReferences(IList<ProjectNode> expected, IList<ProjectNode> actual)
        {
            Assert.AreEqual(expected.Count, actual.Count, "节点数量不得变化");
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.AreSame(expected[i], actual[i], "节点引用顺序不得变化（索引 " + i + "）");
            }
        }

        private static void AssertLayout(ProjectDocument<JObject> document, string flowName, string nodeId, double expectedX, double expectedY)
        {
            NodeLayoutEntry entry;
            Assert.IsTrue(
                StudioLayoutService.TryGetNodeLayout(document, flowName, nodeId, out entry),
                "节点 " + nodeId + " 的布局条目必须保留");
            Assert.AreEqual(expectedX, entry.X, 1e-9);
            Assert.AreEqual(expectedY, entry.Y, 1e-9);
            Assert.IsFalse(entry.Collapsed);
        }

        private static ProjectNode Node(string id, string toolTypeId, string name, JObject parameters = null)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = toolTypeId,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
        }

        private static ProjectNode CameraNode(string id, string name, JObject parameters = null)
        {
            return Node(id, ToolTypeIds.Camera, name, parameters);
        }

        private static ProjectNode MatchingNode(string id, string name, string imageSource = null)
        {
            var parameters = new JObject();
            if (imageSource != null)
            {
                parameters["mImages"] = imageSource;
            }

            return Node(id, ToolTypeIds.Matching, name, parameters);
        }

        private static ProjectNode DelayNode(string id, string name, JObject parameters = null)
        {
            return Node(id, ToolTypeIds.Delay, name, parameters);
        }

        private static ConditionBlockNode ConditionNode(
            string id,
            string name,
            ProjectNode[] then,
            ProjectNode[] @else,
            JObject parameters = null)
        {
            var node = new ConditionBlockNode
            {
                Id = id,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
            if (then != null)
            {
                node.Then.AddRange(then);
            }

            if (@else != null)
            {
                node.Else.AddRange(@else);
            }

            return node;
        }

        private static LoopBlockNode LoopNode(string id, string name, ProjectNode[] body, JObject parameters = null)
        {
            var node = new LoopBlockNode
            {
                Id = id,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
            if (body != null)
            {
                node.Body.AddRange(body);
            }

            return node;
        }

        private static ProjectFlow<JObject> NewFlow(string name, params ProjectNode[] topLevelNodes)
        {
            var flow = new ProjectFlow<JObject> { Name = name };
            foreach (ProjectNode node in topLevelNodes)
            {
                flow.Nodes.Add(node);
            }

            return flow;
        }

        private static ProjectDocument<JObject> NewDocument(params ProjectFlow<JObject>[] flows)
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Metadata = new ProjectMetadata { Name = "连线重排测试工程" };
            foreach (ProjectFlow<JObject> flow in flows)
            {
                document.Flows.Add(flow);
            }

            return document;
        }

        private static List<string> IdsOf(IEnumerable<ProjectNode> nodes)
        {
            return nodes.Select(node => node == null ? string.Empty : (node.Id ?? string.Empty)).ToList();
        }

        private static List<string> TopLevelIdsOf(ProjectFlow<JObject> flow)
        {
            return IdsOf(flow.Nodes);
        }

        private static List<string> PreorderIdsOf(ProjectFlow<JObject> flow)
        {
            return FlowNodeIdentity.WalkNodes(flow.Nodes)
                .Select(node => node == null ? string.Empty : (node.Id ?? string.Empty))
                .ToList();
        }

        private static string ParametersJsonOf(ProjectFlow<JObject> flow)
        {
            // 按节点逐条序列化后按 Ordinal 排序，使快照与执行顺序无关：
            // 重排成功时只允许顺序变化，任何节点参数/显示名/启用态改动都会使快照不同。
            var entries = new List<string>();
            foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
            {
                if (node == null)
                {
                    continue;
                }

                var entry = new JObject
                {
                    ["id"] = node.Id ?? string.Empty,
                    ["toolTypeId"] = node.ToolTypeId ?? string.Empty,
                    ["name"] = node.Name ?? string.Empty,
                    ["isEnabled"] = node.IsEnabled,
                    ["parameters"] = node.Parameters == null ? JValue.CreateNull() : node.Parameters.DeepClone()
                };
                entries.Add(entry.ToString(Newtonsoft.Json.Formatting.None));
            }

            entries.Sort(StringComparer.Ordinal);
            return string.Join("\n", entries);
        }
    }
}
