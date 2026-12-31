using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    public sealed class LoopBlockHandlerTests
    {
        [TestMethod]
        public async Task IncrementLoop_ExecutesInclusiveRangeWithIndexAndResult()
        {
            var indices = new List<double>();
            var body = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                Assert.IsTrue(request.DataBus.TryGet<double>("循环0", "Index", out double index));
                Assert.IsTrue(request.DataBus.TryGet<double>("循环0", "Result", out double result));
                Assert.AreEqual(index, result);
                indices.Add(index);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(body);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Loop("循环0", new JObject
            {
                ["mForMode"] = "递增",
                ["mStarStr"] = "1",
                ["mOverStr"] = "3"
            }, new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Camera, "循环体") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                CollectionAssert.AreEqual(new[] { 1.0, 2.0, 3.0 }, indices);
                Assert.AreEqual(3, body.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("循环0", out NodeExecutionReport loopReport));
                Assert.IsTrue(loopReport.Result.IsSuccess);
                Assert.AreEqual(3.0, indices[indices.Count - 1]);
            }
        }

        [TestMethod]
        public async Task DecrementLoop_ExecutesFromEndDownToStartInclusive()
        {
            var indices = new List<double>();
            var body = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.TryGet<double>("循环0", "Index", out double index);
                indices.Add(index);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(body);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Loop("循环0", new JObject
            {
                ["mForMode"] = "递减",
                ["mStarStr"] = "1",
                ["mOverStr"] = "5"
            }, new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Camera, "循环体") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                CollectionAssert.AreEqual(new[] { 5.0, 4.0, 3.0, 2.0, 1.0 }, indices);
            }
        }

        [TestMethod]
        public async Task Loop_ZeroIterationsSkipsBodyAndRecordsSkippedReports()
        {
            var body = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(body);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Loop("循环0", new JObject
            {
                ["mode"] = "increment",
                ["start"] = "5",
                ["end"] = "1"
            }, new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Camera, "循环体") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(0, body.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("循环体", out NodeExecutionReport bodyReport));
                Assert.IsFalse(bodyReport.WasExecuted);
                Assert.IsTrue(result.Value.TryGetNodeReport("循环0", out NodeExecutionReport loopReport));
                Assert.IsTrue(loopReport.Result.IsSuccess);
            }
        }

        [TestMethod]
        public async Task InfiniteLoop_CancellationRespondsWithin100Ms()
        {
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Loop("循环0", new JObject { ["mode"] = "infinite" }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            using (var cts = new CancellationTokenSource())
            {
                Task<OperationResult<FlowRunReport>> run = executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, cts.Token);
                await Task.Delay(40);
                Stopwatch watch = Stopwatch.StartNew();
                cts.Cancel();
                OperationResult<FlowRunReport> result = await run;
                watch.Stop();

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
                Assert.IsTrue(watch.ElapsedMilliseconds < 100, "取消响应耗时 " + watch.ElapsedMilliseconds + " ms");
                Assert.IsTrue(result.Value.TryGetNodeReport("循环0", out NodeExecutionReport loopReport));
                Assert.AreEqual(OperationFailureKind.UserCanceled, loopReport.Result.FailureKind);
            }
        }

        [TestMethod]
        public async Task Loop_MaxIterationsStopsWithExplicitFailure()
        {
            var body = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(body);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Loop("循环0", new JObject
            {
                ["mode"] = "infinite",
                ["maxIterations"] = 3
            }, new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Camera, "循环体") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
                Assert.AreEqual("LOOP_MAX_ITERATIONS", result.ErrorCode);
                Assert.AreEqual(3, body.Invocations);
            }
        }

        [TestMethod]
        public async Task Loop_BodyFailureStopsLoopAndPropagatesFailure()
        {
            var body = DelegateNodeHandler.Sync(ToolTypeIds.Camera,
                request => OperationResult.Fail(OperationFailureKind.DeviceFault, "BODY_FAIL", "循环体设备故障"));
            FlowNodeHandlerRegistry registry = CreateRegistry(body);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Loop("循环0", new JObject
            {
                ["mode"] = "increment",
                ["start"] = "1",
                ["end"] = "5"
            }, new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Camera, "循环体") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual("BODY_FAIL", result.ErrorCode);
                Assert.AreEqual(1, body.Invocations);
            }
        }

        [TestMethod]
        public async Task Loop_BoundsCanComeFromVariablesAndLinks()
        {
            var indices = new List<double>();
            var body = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.TryGet<double>("循环0", "Index", out double index);
                indices.Add(index);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(body);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Variables.Numbers["from"] = 1.0;
            flow.Variables.Numbers["to"] = 3.0;
            flow.Nodes.Add(FlowTestKit.Loop("循环0", new JObject
            {
                ["mode"] = "increment",
                ["start"] = "$from",
                ["end"] = "to"
            }, new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Camera, "循环体") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                CollectionAssert.AreEqual(new[] { 1.0, 2.0, 3.0 }, indices);
                Assert.AreEqual(3.0, flow.Variables.Numbers["to"]);
            }
        }

        [TestMethod]
        public async Task Loop_InvalidBoundsReturnAlgorithmFailed()
        {
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Loop("循环0", new JObject
            {
                ["mode"] = "increment",
                ["start"] = "abc",
                ["end"] = "3"
            }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
                Assert.AreEqual("LOOP_INVALID_BOUNDS", result.ErrorCode);
            }
        }

        private static FlowNodeHandlerRegistry CreateRegistry(DelegateNodeHandler bodyHandler)
        {
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(bodyHandler);
            return registry;
        }
    }
}
