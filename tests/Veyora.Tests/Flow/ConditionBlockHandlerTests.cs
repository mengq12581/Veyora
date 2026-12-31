using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Flow;

namespace Veyora.Tests.Flow
{
    [TestClass]
    public sealed class ConditionBlockHandlerTests
    {
        [TestMethod]
        public async Task SingleConditionTrue_ExecutesThenOnlyAndSkipsElse()
        {
            var thenHandler = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request => OperationResult.Ok());
            var elseHandler = DelegateNodeHandler.Sync(ToolTypeIds.PositionCorrection, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(SourceHandler(2.0), thenHandler, elseHandler);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Condition("条件0",
                FlowTestKit.LegacyConditionParams("源:Value", "大于", "1"),
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Matching, "然后") },
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.PositionCorrection, "否则") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(1, thenHandler.Invocations);
                Assert.AreEqual(0, elseHandler.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("条件0", out NodeExecutionReport condition));
                Assert.IsTrue(condition.Result.IsSuccess);
                Assert.AreEqual(true, condition.ConditionOutcome);
                Assert.IsTrue(result.Value.TryGetNodeReport("然后", out NodeExecutionReport thenReport));
                Assert.IsTrue(thenReport.WasExecuted);
                Assert.IsTrue(result.Value.TryGetNodeReport("否则", out NodeExecutionReport elseReport));
                Assert.IsFalse(elseReport.WasExecuted);
                Assert.IsTrue(executor.DataBus.TryGet<bool>("条件0", "Result", out bool stored));
                Assert.IsTrue(stored);
            }
        }

        [TestMethod]
        public async Task SingleConditionFalse_IsSuccessTrueWithFalseOutcomeAndRunsElse()
        {
            var thenHandler = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request => OperationResult.Ok());
            var elseHandler = DelegateNodeHandler.Sync(ToolTypeIds.PositionCorrection, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(SourceHandler(0.0), thenHandler, elseHandler);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Condition("条件0",
                FlowTestKit.LegacyConditionParams("源:Value", "大于", "1"),
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Matching, "然后") },
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.PositionCorrection, "否则") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(0, thenHandler.Invocations);
                Assert.AreEqual(1, elseHandler.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("条件0", out NodeExecutionReport condition));
                Assert.IsTrue(condition.Result.IsSuccess);
                Assert.AreEqual(false, condition.ConditionOutcome);
                Assert.IsTrue(executor.DataBus.TryGet<bool>("条件0", "Result", out bool stored));
                Assert.IsFalse(stored);
                Assert.IsTrue(result.Value.TryGetNodeReport("然后", out NodeExecutionReport thenReport));
                Assert.IsFalse(thenReport.WasExecuted);
            }
        }

        [TestMethod]
        public async Task DualConditionAnd_RequiresBothClausesTrue()
        {
            JObject parameters = FlowTestKit.LegacyConditionParams("源:Value", "大于", "5", "源:Value2", "小于", "20");

            NodeExecutionReport bothTrue = await EvaluateConditionAsync(parameters, 10.0, null, 15.0);
            Assert.IsTrue(bothTrue.Result.IsSuccess);
            Assert.AreEqual(true, bothTrue.ConditionOutcome);

            NodeExecutionReport secondFalse = await EvaluateConditionAsync(parameters, 10.0, null, 25.0);
            Assert.IsTrue(secondFalse.Result.IsSuccess);
            Assert.AreEqual(false, secondFalse.ConditionOutcome);

            NodeExecutionReport firstFalse = await EvaluateConditionAsync(parameters, 1.0, null, 15.0);
            Assert.IsTrue(firstFalse.Result.IsSuccess);
            Assert.AreEqual(false, firstFalse.ConditionOutcome);
        }

        [TestMethod]
        public async Task NumericComparisons_RespectStrictBoundarySemantics()
        {
            var cases = new[]
            {
                new { Op = "大于", Right = "10", Expected = false },
                new { Op = "大于", Right = "9.999999", Expected = true },
                new { Op = "大于等于", Right = "10", Expected = true },
                new { Op = "大于等于", Right = "10.000001", Expected = false },
                new { Op = "小于", Right = "10", Expected = false },
                new { Op = "小于", Right = "10.000001", Expected = true },
                new { Op = "小于等于", Right = "10", Expected = true },
                new { Op = "小于等于", Right = "9.999999", Expected = false }
            };

            foreach (var item in cases)
            {
                JObject parameters = FlowTestKit.LegacyConditionParams("源:Value", item.Op, item.Right);
                NodeExecutionReport report = await EvaluateConditionAsync(parameters, 10.0);
                Assert.IsTrue(report.Result.IsSuccess, item.Op + " " + item.Right);
                Assert.AreEqual(item.Expected, report.ConditionOutcome, item.Op + " " + item.Right);
            }
        }

        [TestMethod]
        public async Task NumericComparison_UsesRawDoublePrecisionAtOneUlp()
        {
            double one = 1.0;
            double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(one) + 1);

            NodeExecutionReport greater = await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Value", "大于", "1"), next);
            Assert.IsTrue(greater.Result.IsSuccess);
            Assert.AreEqual(true, greater.ConditionOutcome);

            NodeExecutionReport lessOrEqual = await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Value", "小于等于", "1"), next);
            Assert.IsTrue(lessOrEqual.Result.IsSuccess);
            Assert.AreEqual(false, lessOrEqual.ConditionOutcome);

            double left = 1.0000001;
            double right = 1.0000002;
            Assert.AreEqual(left.ToString("F6"), right.ToString("F6"));
            NodeExecutionReport below = await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Value", "小于", "1.0000002"), left);
            Assert.IsTrue(below.Result.IsSuccess);
            Assert.AreEqual(true, below.ConditionOutcome);
        }

        [TestMethod]
        public async Task TextComparisons_IgnoreCaseForAllTextOperators()
        {
            const string text = "Hello World";
            Assert.AreEqual(true, (await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Text", "等于", "HELLO WORLD"), 0.0, text)).ConditionOutcome);
            Assert.AreEqual(false, (await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Text", "等于", "hello"), 0.0, text)).ConditionOutcome);
            Assert.AreEqual(false, (await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Text", "不等于", "hello world"), 0.0, text)).ConditionOutcome);
            Assert.AreEqual(true, (await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Text", "不等于", "other"), 0.0, text)).ConditionOutcome);
            Assert.AreEqual(true, (await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Text", "包含", "WORLD"), 0.0, text)).ConditionOutcome);
            Assert.AreEqual(true, (await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Text", "不包含", "xyz"), 0.0, text)).ConditionOutcome);
            Assert.AreEqual(false, (await EvaluateConditionAsync(
                FlowTestKit.LegacyConditionParams("源:Text", "不包含", "hello"), 0.0, text)).ConditionOutcome);
        }

        [TestMethod]
        public async Task Condition_MissingOrInvalidExpressionsReturnAlgorithmFailed()
        {
            var missing = FlowTestKit.LegacyConditionParams("数据链接", "大于", "1");
            OperationResult<FlowRunReport> missingResult = await RunSingleConditionAsync(missing);
            Assert.IsFalse(missingResult.IsSuccess);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, missingResult.FailureKind);
            Assert.AreEqual("CONDITION_MISSING", missingResult.ErrorCode);
            Assert.IsTrue(missingResult.Value.TryGetNodeReport("条件0", out NodeExecutionReport missingReport));
            Assert.AreEqual("CONDITION_MISSING", missingReport.Result.ErrorCode);

            var invalidLink = FlowTestKit.LegacyConditionParams("不存在节点:Value", "大于", "1");
            OperationResult<FlowRunReport> linkResult = await RunSingleConditionAsync(invalidLink);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, linkResult.FailureKind);
            Assert.AreEqual("CONDITION_INVALID_LINK", linkResult.ErrorCode);

            var invalidOperand = FlowTestKit.LegacyConditionParams("源:Value", "大于", "abc");
            OperationResult<FlowRunReport> operandResult = await RunSingleConditionAsync(invalidOperand, 3.0);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, operandResult.FailureKind);
            Assert.AreEqual("CONDITION_INVALID_OPERAND", operandResult.ErrorCode);

            var empty = FlowTestKit.Condition("条件0", new JObject(), new List<ProjectNode>(), new List<ProjectNode>());
            OperationResult<FlowRunReport> emptyResult = await RunConditionNodeAsync(empty);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, emptyResult.FailureKind);
            Assert.AreEqual("CONDITION_MISSING", emptyResult.ErrorCode);
        }

        [TestMethod]
        public async Task NestedCondition_OuterFalseSkipsInnerWithWasExecutedFalse()
        {
            var innerProbe = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request => OperationResult.Ok());
            var elseProbe = DelegateNodeHandler.Sync(ToolTypeIds.PositionCorrection, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(SourceHandler(5.0, "ABC"), innerProbe, elseProbe);

            ConditionBlockNode inner = FlowTestKit.Condition("如果1",
                FlowTestKit.LegacyConditionParams("源:Text", "等于", "abc"),
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Matching, "内层步骤") },
                new List<ProjectNode>());
            ConditionBlockNode outer = FlowTestKit.Condition("如果0",
                FlowTestKit.LegacyConditionParams("源:Value", "大于", "10"),
                new List<ProjectNode> { inner },
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.PositionCorrection, "外层否则") });

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(outer);

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(0, innerProbe.Invocations);
                Assert.AreEqual(1, elseProbe.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("如果1", out NodeExecutionReport innerReport));
                Assert.IsFalse(innerReport.WasExecuted);
                Assert.IsNull(innerReport.ConditionOutcome);
                Assert.IsTrue(result.Value.TryGetNodeReport("内层步骤", out NodeExecutionReport innerStep));
                Assert.IsFalse(innerStep.WasExecuted);
            }
        }

        [TestMethod]
        public async Task NestedCondition_OuterTrueEvaluatesInnerBranch()
        {
            var innerProbe = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request => OperationResult.Ok());
            var elseProbe = DelegateNodeHandler.Sync(ToolTypeIds.PositionCorrection, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(SourceHandler(20.0, "ABC"), innerProbe, elseProbe);

            ConditionBlockNode inner = FlowTestKit.Condition("如果1",
                FlowTestKit.LegacyConditionParams("源:Text", "等于", "abc"),
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Matching, "内层步骤") },
                new List<ProjectNode>());
            ConditionBlockNode outer = FlowTestKit.Condition("如果0",
                FlowTestKit.LegacyConditionParams("源:Value", "大于", "10"),
                new List<ProjectNode> { inner },
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.PositionCorrection, "外层否则") });

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(outer);

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(1, innerProbe.Invocations);
                Assert.AreEqual(0, elseProbe.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("如果0", out NodeExecutionReport outerReport));
                Assert.AreEqual(true, outerReport.ConditionOutcome);
                Assert.IsTrue(result.Value.TryGetNodeReport("如果1", out NodeExecutionReport innerReport));
                Assert.IsTrue(innerReport.WasExecuted);
                Assert.AreEqual(true, innerReport.ConditionOutcome);
            }
        }

        [TestMethod]
        public async Task Condition_BranchFailurePropagatesAndStopsFollowingNodes()
        {
            var failHandler = DelegateNodeHandler.Sync(ToolTypeIds.Matching,
                request => OperationResult.Fail(OperationFailureKind.DeviceFault, "BRANCH_BOOM", "分支设备故障"));
            var tailHandler = DelegateNodeHandler.Sync(ToolTypeIds.PositionCorrection, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(SourceHandler(5.0), failHandler, tailHandler);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Condition("条件0",
                FlowTestKit.LegacyConditionParams("源:Value", "大于", "1"),
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Matching, "分支失败节点") },
                new List<ProjectNode>()));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.PositionCorrection, "尾部节点"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual("BRANCH_BOOM", result.ErrorCode);
                Assert.AreEqual(0, tailHandler.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("条件0", out NodeExecutionReport condition));
                Assert.AreEqual(OperationFailureKind.DeviceFault, condition.Result.FailureKind);
                Assert.AreEqual(true, condition.ConditionOutcome);
                Assert.IsTrue(result.Value.TryGetNodeReport("尾部节点", out NodeExecutionReport tail));
                Assert.IsFalse(tail.WasExecuted);
            }
        }

        [TestMethod]
        public async Task Condition_WritesResultPortForDownstreamNodes()
        {
            bool? observed = null;
            var probeHandler = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request =>
            {
                bool value;
                if (request.DataBus.TryGet<bool>("条件0", "Result", out value))
                {
                    observed = value;
                }

                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(SourceHandler(3.0), probeHandler);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Condition("条件0",
                FlowTestKit.LegacyConditionParams("源:Value", "小于", "1"),
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Matching, "然后") },
                new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Matching, "否则") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(false, observed);
                Assert.AreEqual(1, probeHandler.Invocations);
            }
        }

        [TestMethod]
        public async Task Condition_NumericLiteralsPreserveOneUlpFromJsonAndOverrides()
        {
            double three = 3.0;
            double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(three) + 1);
            Assert.AreNotEqual(three, next);

            // JSON 数值右操作数：3.0 > (3.0+1ULP) 必须为 false（G15 截断成 "3" 会误判为 true）。
            var jsonParameters = new JObject
            {
                ["left"] = "源:Value",
                ["operator"] = "大于",
                ["right"] = next
            };
            NodeExecutionReport jsonReport = await EvaluateConditionAsync(jsonParameters, three);
            Assert.IsTrue(jsonReport.Result.IsSuccess);
            Assert.AreEqual(false, jsonReport.ConditionOutcome);

            // 反向：左端口 (3.0+1ULP) > JSON 数值 3.0 必须为 true。
            var reverseParameters = new JObject
            {
                ["left"] = "源:Value",
                ["operator"] = "大于",
                ["right"] = three
            };
            NodeExecutionReport reverseReport = await EvaluateConditionAsync(reverseParameters, next);
            Assert.IsTrue(reverseReport.Result.IsSuccess);
            Assert.AreEqual(true, reverseReport.ConditionOutcome);

            // 运行期覆盖 right 为原始 double（节点参数为字符串 "3"）同样保持 1-ULP 精度。
            JObject legacyParameters = FlowTestKit.LegacyConditionParams("源:Value", "大于", "3");
            var overrides = new FlowRunOverrides(new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                ["条件0"] = new Dictionary<string, object> { ["right"] = next }
            }, null);
            NodeExecutionReport overrideReport = await EvaluateConditionAsync(legacyParameters, three, null, null, overrides);
            Assert.IsTrue(overrideReport.Result.IsSuccess);
            Assert.AreEqual(false, overrideReport.ConditionOutcome);
        }

        private static FlowNodeHandlerRegistry CreateRegistry(params DelegateNodeHandler[] handlers)
        {
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            foreach (DelegateNodeHandler handler in handlers)
            {
                registry.Register(handler);
            }

            return registry;
        }

        private static DelegateNodeHandler SourceHandler(double value, string text = null, double? secondValue = null)
        {
            return DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("源", "Value", value);
                if (text != null)
                {
                    request.DataBus.Set<string>("源", "Text", text);
                }

                if (secondValue.HasValue)
                {
                    request.DataBus.Set<double>("源", "Value2", secondValue.Value);
                }

                return OperationResult.Ok();
            });
        }

        private static async Task<NodeExecutionReport> EvaluateConditionAsync(
            JObject conditionParameters,
            double value,
            string text = null,
            double? secondValue = null,
            FlowRunOverrides overrides = null)
        {
            FlowNodeHandlerRegistry registry = CreateRegistry(SourceHandler(value, text, secondValue));
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Condition("条件0", conditionParameters, new List<ProjectNode>(), new List<ProjectNode>()));
            var options = new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, overrides);

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, options, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, "条件执行失败: " + result.ErrorCode + " " + result.Message);
                Assert.IsTrue(result.Value.TryGetNodeReport("条件0", out NodeExecutionReport report));
                return report;
            }
        }

        private static async Task<OperationResult<FlowRunReport>> RunSingleConditionAsync(JObject conditionParameters, double value = 0.0)
        {
            ConditionBlockNode condition = FlowTestKit.Condition("条件0", conditionParameters,
                new List<ProjectNode>(), new List<ProjectNode>());
            FlowNodeHandlerRegistry registry = CreateRegistry(SourceHandler(value));
            var flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(condition);
            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                return await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
            }
        }

        private static async Task<OperationResult<FlowRunReport>> RunConditionNodeAsync(ConditionBlockNode condition)
        {
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            var flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(condition);
            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                return await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
            }
        }
    }
}
