using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
    public sealed class FlowExecutorTests
    {
        [TestMethod]
        public async Task ExecuteFlow_RunsSequentiallyAndBuildsReports()
        {
            var order = new List<string>();
            var first = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                order.Add("A");
                return OperationResult.Ok();
            });
            var second = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request =>
            {
                order.Add("B");
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(first, second);

            ProjectFlow<object> flow = FlowTestKit.NewFlow("顺序流程");
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "节点A"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值0", new JObject { ["target"] = "x", ["value"] = 1.0 }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Delay, "延时0", new JObject { ["durationMs"] = 1 }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Matching, "节点B"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                var options = new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "session-1");
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, options, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                CollectionAssert.AreEqual(new[] { "A", "B" }, order);
                Assert.AreEqual("顺序流程", result.Value.FlowName);
                Assert.AreEqual("session-1", result.Value.SessionId);
                Assert.IsTrue(result.Value.OverallResult.IsSuccess);
                CollectionAssert.AreEqual(new[] { "节点A", "赋值0", "延时0", "节点B" },
                    result.Value.NodeReports.Select(report => report.NodeName).ToArray());
                foreach (NodeExecutionReport report in result.Value.NodeReports)
                {
                    Assert.IsTrue(report.WasExecuted);
                    Assert.IsTrue(report.IsEnabled);
                    Assert.IsTrue(report.Result.IsSuccess);
                    Assert.IsTrue(report.ElapsedMs >= 0.0);
                }

                Assert.IsTrue(result.Value.TotalElapsedMs >= 0.0);
            }
        }

        [TestMethod]
        public async Task ExecuteFlow_DisabledNodeIsSkippedAndReported()
        {
            var disabled = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request => OperationResult.Ok());
            var enabled = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(disabled, enabled);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "禁用节点", null, false));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Matching, "启用节点"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(0, disabled.Invocations);
                Assert.AreEqual(1, enabled.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("禁用节点", out NodeExecutionReport disabledReport));
                Assert.IsFalse(disabledReport.WasExecuted);
                Assert.IsFalse(disabledReport.IsEnabled);
                Assert.IsTrue(disabledReport.Result.IsSuccess);
                Assert.IsTrue(result.Value.TryGetNodeReport("启用节点", out NodeExecutionReport enabledReport));
                Assert.IsTrue(enabledReport.WasExecuted);
            }
        }

        [TestMethod]
        public async Task ExecuteFlow_StopOnFailureStopsAtFirstFailureAndPropagatesKind()
        {
            var failing = DelegateNodeHandler.Sync(ToolTypeIds.Camera,
                request => OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "A_FAIL", "节点A失败"));
            var tail = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(failing, tail);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "节点A"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Matching, "尾部"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
                Assert.AreEqual("A_FAIL", result.ErrorCode);
                Assert.AreEqual(0, tail.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("节点A", out NodeExecutionReport firstReport));
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, firstReport.Result.FailureKind);
                Assert.IsTrue(result.Value.TryGetNodeReport("尾部", out NodeExecutionReport tailReport));
                Assert.IsFalse(tailReport.WasExecuted);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.Value.OverallResult.FailureKind);
            }
        }

        [TestMethod]
        public async Task ExecuteFlow_ContinueAlgorithmFailureClearsPortsAndContinuesToJudge()
        {
            bool sawOldPort = true;
            var failingUpstream = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("上游", "Value", 123.0);
                return OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "UPSTREAM_FAIL", "上游算子失败");
            });
            var judge = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request =>
            {
                sawOldPort = request.DataBus.TryGet<double>("上游", "Value", out double _);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(failingUpstream, judge);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "上游"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Matching, "判定"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                var options = new FlowExecutionOptions(NodeFailurePolicy.ContinueAlgorithmFailureForJudge);
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, options, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(1, judge.Invocations);
                Assert.IsFalse(sawOldPort, "算法失败节点端口必须在继续前清空");
                Assert.IsFalse(executor.DataBus.TryGet<double>("上游", "Value", out double _));
                Assert.IsTrue(result.Value.TryGetNodeReport("上游", out NodeExecutionReport upstreamReport));
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, upstreamReport.Result.FailureKind);
                Assert.IsTrue(upstreamReport.WasExecuted);
                Assert.IsTrue(result.Value.TryGetNodeReport("判定", out NodeExecutionReport judgeReport));
                Assert.IsTrue(judgeReport.WasExecuted);
                Assert.IsTrue(judgeReport.Result.IsSuccess);
            }
        }

        [TestMethod]
        public async Task ExecuteFlow_ContinuePolicyStillStopsOnDeviceFaultUserCanceledAndBusinessNg()
        {
            OperationResult[] terminalFailures =
            {
                OperationResult.Fail(OperationFailureKind.DeviceFault, "DEV_FAIL", "设备故障"),
                OperationResult.Canceled("用户取消"),
                OperationResult.Fail(OperationFailureKind.BusinessNg, "BUSINESS_NG", "业务 NG")
            };

            foreach (OperationResult terminal in terminalFailures)
            {
                var failing = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request => terminal);
                var tail = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request => OperationResult.Ok());
                FlowNodeHandlerRegistry registry = CreateRegistry(failing, tail);

                ProjectFlow<object> flow = FlowTestKit.NewFlow();
                flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "上游"));
                flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Matching, "判定"));

                using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
                {
                    var options = new FlowExecutionOptions(NodeFailurePolicy.ContinueAlgorithmFailureForJudge);
                    OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, options, CancellationToken.None);
                    Assert.IsFalse(result.IsSuccess, terminal.FailureKind.ToString());
                    Assert.AreEqual(terminal.FailureKind, result.FailureKind, terminal.FailureKind.ToString());
                    Assert.AreEqual(terminal.ErrorCode, result.ErrorCode, terminal.FailureKind.ToString());
                    Assert.AreEqual(0, tail.Invocations, terminal.FailureKind.ToString());
                    Assert.IsTrue(result.Value.TryGetNodeReport("判定", out NodeExecutionReport tailReport));
                    Assert.IsFalse(tailReport.WasExecuted);
                }
            }
        }

        [TestMethod]
        public async Task ExecuteFlow_ClearNodeBeforeExecutionRemovesPreviousSameNameOutputs()
        {
            bool sawPreviousOutput = true;
            var first = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("重名节点", "Stale", 42.0);
                return OperationResult.Ok();
            });
            var second = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request =>
            {
                sawPreviousOutput = request.DataBus.TryGet<double>("重名节点", "Stale", out double _);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(first, second);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "重名节点"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Matching, "重名节点"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsFalse(sawPreviousOutput);
                Assert.IsFalse(executor.DataBus.TryGet<double>("重名节点", "Stale", out double _));
            }
        }

        [TestMethod]
        public async Task ExecuteFlow_HandlerExceptionIsCapturedAndRecoveryOnNextRun()
        {
            bool shouldThrow = true;
            var throwing = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                if (shouldThrow)
                {
                    throw new InvalidOperationException("boom");
                }

                return OperationResult.Ok();
            });
            var tail = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(throwing, tail);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "异常节点"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Matching, "尾部"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> firstRun = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(firstRun.IsSuccess);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, firstRun.FailureKind);
                Assert.AreEqual("EX_InvalidOperationException", firstRun.ErrorCode);
                StringAssert.Contains(firstRun.Message, "boom");
                Assert.AreEqual(0, tail.Invocations);
                Assert.IsTrue(firstRun.Value.TryGetNodeReport("异常节点", out NodeExecutionReport badReport));
                Assert.AreEqual("EX_InvalidOperationException", badReport.Result.ErrorCode);

                shouldThrow = false;
                OperationResult<FlowRunReport> secondRun = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(secondRun.IsSuccess, secondRun.Message);
                Assert.AreEqual(1, tail.Invocations);
                Assert.IsTrue(secondRun.Value.TryGetNodeReport("尾部", out NodeExecutionReport tailReport));
                Assert.IsTrue(tailReport.WasExecuted);
            }
        }

        [TestMethod]
        public async Task ExecuteFlow_UnsupportedNodeKindFailsExplicitly()
        {
            var registry = new FlowNodeHandlerRegistry();
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值0", new JObject { ["target"] = "x", ["value"] = 1.0 }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
                Assert.AreEqual("FLOW_HANDLER_MISSING", result.ErrorCode);
                Assert.IsTrue(result.Value.TryGetNodeReport("赋值0", out NodeExecutionReport report));
                Assert.AreEqual("FLOW_HANDLER_MISSING", report.Result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task MultipleExecutors_RunConcurrentlyWithIsolatedBusAndVariables()
        {
            var bothEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int arrived = 0;

            Func<FlowNodeExecutionRequest, CancellationToken, Task<OperationResult>> probe = async (request, ct) =>
            {
                if (Interlocked.Increment(ref arrived) == 2)
                {
                    bothEntered.TrySetResult(true);
                }

                request.Variables.TryGetNumber("value", out double value);
                request.DataBus.Set<double>("探针", "v", value);
                await release.Task.ConfigureAwait(false);
                return OperationResult.Ok();
            };

            FlowNodeHandlerRegistry registryA = FlowNodeHandlerRegistry.CreateBuiltIn();
            registryA.Register(new DelegateNodeHandler(ToolTypeIds.Camera, probe));
            FlowNodeHandlerRegistry registryB = FlowNodeHandlerRegistry.CreateBuiltIn();
            registryB.Register(new DelegateNodeHandler(ToolTypeIds.Camera, probe));

            ProjectFlow<object> flowA = FlowTestKit.NewFlow("流程A");
            flowA.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值", new JObject { ["target"] = "value", ["value"] = 1.0 }));
            flowA.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "探针"));
            ProjectFlow<object> flowB = FlowTestKit.NewFlow("流程B");
            flowB.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值", new JObject { ["target"] = "value", ["value"] = 2.0 }));
            flowB.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "探针"));

            using (var executorA = new FlowExecutor(registryA, NullVeyoraLogger.Instance))
            using (var executorB = new FlowExecutor(registryB, NullVeyoraLogger.Instance))
            {
                Task<OperationResult<FlowRunReport>> runA = executorA.ExecuteFlowAsync(flowA, FlowExecutionOptions.Default, CancellationToken.None);
                Task<OperationResult<FlowRunReport>> runB = executorB.ExecuteFlowAsync(flowB, FlowExecutionOptions.Default, CancellationToken.None);
                Task finished = await Task.WhenAny(bothEntered.Task, Task.Delay(2000));
                Assert.AreSame(bothEntered.Task, finished, "两个执行器未能并发到达屏障");
                release.SetResult(true);

                OperationResult<FlowRunReport> resultA = await runA;
                OperationResult<FlowRunReport> resultB = await runB;
                Assert.IsTrue(resultA.IsSuccess, resultA.Message);
                Assert.IsTrue(resultB.IsSuccess, resultB.Message);
                Assert.AreNotSame(executorA.DataBus, executorB.DataBus);
                Assert.IsTrue(executorA.DataBus.TryGet<double>("探针", "v", out double valueA));
                Assert.AreEqual(1.0, valueA);
                Assert.IsTrue(executorB.DataBus.TryGet<double>("探针", "v", out double valueB));
                Assert.AreEqual(2.0, valueB);
                Assert.IsTrue(executorA.Variables.TryGetNumber("value", out double variableA));
                Assert.AreEqual(1.0, variableA);
                Assert.IsTrue(executorB.Variables.TryGetNumber("value", out double variableB));
                Assert.AreEqual(2.0, variableB);
            }
        }

        [TestMethod]
        public async Task SameExecutor_SerializesConcurrentRunsToPreventReentry()
        {
            var firstEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            var handler = new DelegateNodeHandler(ToolTypeIds.Camera, async (request, ct) =>
            {
                int call = Interlocked.Increment(ref calls);
                if (call == 1)
                {
                    firstEntered.TrySetResult(true);
                    await release.Task.ConfigureAwait(false);
                }

                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(handler);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "探针"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                Task<OperationResult<FlowRunReport>> run1 = executor.ExecuteFlowAsync(
                    flow, new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "s1"), CancellationToken.None);
                Task entered = await Task.WhenAny(firstEntered.Task, Task.Delay(2000));
                Assert.AreSame(firstEntered.Task, entered);

                Task<OperationResult<FlowRunReport>> run2 = executor.ExecuteFlowAsync(
                    flow, new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "s2"), CancellationToken.None);
                await Task.Delay(50);
                Assert.AreEqual(1, Volatile.Read(ref calls), "第二次运行不应在前一轮结束前进入处理器");
                Assert.IsFalse(run2.IsCompleted);

                release.SetResult(true);
                OperationResult<FlowRunReport> result1 = await run1;
                OperationResult<FlowRunReport> result2 = await run2;
                Assert.IsTrue(result1.IsSuccess, result1.Message);
                Assert.IsTrue(result2.IsSuccess, result2.Message);
                Assert.AreEqual(2, Volatile.Read(ref calls));
                Assert.AreEqual("s1", result1.Value.SessionId);
                Assert.AreEqual("s2", result2.Value.SessionId);
            }
        }

        [TestMethod]
        public async Task TargetedCancellation_DoesNotAffectSiblingExecutor()
        {
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var blocking = new DelegateNodeHandler(ToolTypeIds.Camera, async (request, ct) =>
            {
                entered.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return OperationResult.Ok();
            });
            var sibling = new DelegateNodeHandler(ToolTypeIds.Matching, async (request, ct) =>
            {
                await Task.Delay(60, ct).ConfigureAwait(false);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registryA = CreateRegistry(blocking);
            FlowNodeHandlerRegistry registryB = CreateRegistry(sibling);

            ProjectFlow<object> flowA = FlowTestKit.NewFlow("A");
            flowA.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "阻塞"));
            ProjectFlow<object> flowB = FlowTestKit.NewFlow("B");
            flowB.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Matching, "兄弟"));

            using (var executorA = new FlowExecutor(registryA, NullVeyoraLogger.Instance))
            using (var executorB = new FlowExecutor(registryB, NullVeyoraLogger.Instance))
            using (var ctsA = new CancellationTokenSource())
            {
                Task<OperationResult<FlowRunReport>> runA = executorA.ExecuteFlowAsync(flowA, FlowExecutionOptions.Default, ctsA.Token);
                await Task.WhenAny(entered.Task, Task.Delay(2000));
                Task<OperationResult<FlowRunReport>> runB = executorB.ExecuteFlowAsync(flowB, FlowExecutionOptions.Default, CancellationToken.None);
                await Task.Delay(10);
                ctsA.Cancel();

                OperationResult<FlowRunReport> resultA = await runA;
                OperationResult<FlowRunReport> resultB = await runB;
                Assert.IsFalse(resultA.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, resultA.FailureKind);
                Assert.IsTrue(resultB.IsSuccess, resultB.Message);
                Assert.AreEqual(1, sibling.Invocations);
                Assert.IsTrue(resultB.Value.TryGetNodeReport("兄弟", out NodeExecutionReport report));
                Assert.IsTrue(report.Result.IsSuccess);
            }
        }

        [TestMethod]
        public async Task Cancellation_StopsFlowMarksRemainingNodesSkipped()
        {
            var tail = DelegateNodeHandler.Sync(ToolTypeIds.Matching, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(tail);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Delay, "延时0", new JObject { ["durationMs"] = 5000 }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Matching, "尾部"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            using (var cts = new CancellationTokenSource())
            {
                Task<OperationResult<FlowRunReport>> run = executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, cts.Token);
                await Task.Delay(40);
                cts.Cancel();
                OperationResult<FlowRunReport> result = await run;

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
                Assert.AreEqual(0, tail.Invocations);
                Assert.IsTrue(result.Value.TryGetNodeReport("延时0", out NodeExecutionReport delayReport));
                Assert.AreEqual(OperationFailureKind.UserCanceled, delayReport.Result.FailureKind);
                Assert.IsTrue(result.Value.TryGetNodeReport("尾部", out NodeExecutionReport tailReport));
                Assert.IsFalse(tailReport.WasExecuted);
            }
        }

        [TestMethod]
        public async Task ImmediateRestart_AfterCancellationRunsFreshWithoutLeakedToken()
        {
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            var handler = new DelegateNodeHandler(ToolTypeIds.Camera, async (request, ct) =>
            {
                int call = Interlocked.Increment(ref calls);
                if (call == 1)
                {
                    entered.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                }

                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(handler);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "探针"));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            using (var cts1 = new CancellationTokenSource())
            using (var cts2 = new CancellationTokenSource())
            {
                Task<OperationResult<FlowRunReport>> run1 = executor.ExecuteFlowAsync(
                    flow, new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "s1"), cts1.Token);
                await Task.WhenAny(entered.Task, Task.Delay(2000));
                cts1.Cancel();
                Task<OperationResult<FlowRunReport>> run2 = executor.ExecuteFlowAsync(
                    flow, new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "s2"), cts2.Token);

                OperationResult<FlowRunReport> result1 = await run1;
                OperationResult<FlowRunReport> result2 = await run2;
                Assert.IsFalse(result1.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, result1.FailureKind);
                Assert.IsTrue(result2.IsSuccess, result2.Message);
                Assert.AreEqual(2, Volatile.Read(ref calls));
                Assert.AreEqual("s1", result1.Value.SessionId);
                Assert.AreEqual("s2", result2.Value.SessionId);
                Assert.IsTrue(result2.Value.TryGetNodeReport("探针", out NodeExecutionReport report));
                Assert.IsTrue(report.Result.IsSuccess);
            }
        }

        [TestMethod]
        public async Task RepeatedDisposeAndRun_TwelveCyclesReleaseOwnedResources()
        {
            var resources = new List<TrackedDisposable>();
            for (int i = 0; i < 12; i++)
            {
                int cycle = i;
                TrackedDisposable current = null;
                var handler = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
                {
                    current = new TrackedDisposable("cycle-" + cycle);
                    request.DataBus.Set("探针", "Handle", current, true);
                    return OperationResult.Ok();
                });
                FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
                registry.Register(handler);
                ProjectFlow<object> flow = FlowTestKit.NewFlow();
                flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "探针"));

                var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance);
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                resources.Add(current);

                executor.Dispose();
                executor.Dispose();
                Assert.AreEqual(1, current.DisposeCount, "第 " + cycle + " 轮资源释放次数");
                Assert.ThrowsException<ObjectDisposedException>(() => executor.DataBus.Set<double>("N", "P", 1.0));
                await Assert.ThrowsExceptionAsync<ObjectDisposedException>(
                    () => executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None));
            }

            Assert.AreEqual(12, resources.Count);
            Assert.IsTrue(resources.All(resource => resource.DisposeCount == 1));
        }

        [TestMethod]
        public async Task StructuredLogger_BindsSessionAndNodeContextAndLogsFailures()
        {
            var sink = new CollectingLogSink();
            var logger = new StructuredVeyoraLogger(VeyoraLogLevel.Debug, new ILogSink[] { sink });
            var failing = DelegateNodeHandler.Sync(ToolTypeIds.Camera,
                request => OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "LOG_FAIL", "失败示例"));
            FlowNodeHandlerRegistry registry = CreateRegistry(failing);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "探针"));

            using (var executor = new FlowExecutor(registry, logger))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(
                    flow, new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "session-log"), CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);

                LogEntry[] entries = sink.Snapshot();
                Assert.IsTrue(entries.Any(entry => entry.SessionId == "session-log" && entry.NodeName == "探针"
                    && entry.Level == VeyoraLogLevel.Warn && entry.Message.Contains("探针")));
                Assert.IsTrue(entries.Any(entry => entry.SessionId == "session-log" && entry.NodeName == null
                    && entry.Category == "Flow" && entry.Level == VeyoraLogLevel.Warn));
            }
        }

        [TestMethod]
        public async Task OverridesAmbientStationAndContext_AreVisibleToHandlers()
        {
            double threshold = 0.0;
            string color = null;
            string station = null;
            string sessionId = null;
            string nodeName = null;
            bool contextAvailable = false;
            var probe = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.Overrides.TryGetNodeOverride<double>("探针", "threshold", out threshold);
                request.Overrides.TryGetAmbientValue<string>("color", out color);
                station = request.Station as string;
                sessionId = request.SessionId;
                nodeName = request.NodeName;
                contextAvailable = request.Logger != null && request.Clock != null && request.SequenceRunner != null;
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(probe);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Station = "工站A";
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "探针"));

            var overrides = new FlowRunOverrides(
                new Dictionary<string, IReadOnlyDictionary<string, object>>
                {
                    ["探针"] = new Dictionary<string, object> { ["threshold"] = 2.5 }
                },
                new Dictionary<string, object> { ["color"] = "Silver" });
            var options = new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, overrides, "s-override");

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, options, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(2.5, threshold);
                Assert.AreEqual("Silver", color);
                Assert.AreEqual("工站A", station);
                Assert.AreEqual("s-override", sessionId);
                Assert.AreEqual("探针", nodeName);
                Assert.IsTrue(contextAvailable);
            }
        }

        [TestMethod]
        public async Task FlowRunReport_TryGetNodeReportReturnsLatestExecution()
        {
            var body = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request => OperationResult.Ok());
            FlowNodeHandlerRegistry registry = CreateRegistry(body);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Loop("循环0", new JObject
            {
                ["mode"] = "increment",
                ["start"] = "1",
                ["end"] = "2"
            }, new List<ProjectNode> { FlowTestKit.Step(ToolTypeIds.Camera, "探针") }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                NodeExecutionReport[] probeReports = result.Value.NodeReports
                    .Where(report => report.NodeName == "探针").ToArray();
                Assert.AreEqual(2, probeReports.Length);

                Assert.IsTrue(result.Value.TryGetNodeReport("探针", out NodeExecutionReport latest));
                Assert.AreSame(probeReports[1], latest);
                Assert.IsFalse(result.Value.TryGetNodeReport("missing", out NodeExecutionReport _));
                Assert.IsFalse(result.Value.TryGetNodeReport(null, out NodeExecutionReport _));
                Assert.IsFalse(result.Value.TryGetNodeReport(string.Empty, out NodeExecutionReport _));
            }
        }

        [TestMethod]
        public async Task ExecuteFlow_NullOptionsAndEmptyFlowSucceedWithGeneratedSessionId()
        {
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            ProjectFlow<object> flow = FlowTestKit.NewFlow("空流程");

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, null, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(0, result.Value.NodeReports.Count);
                Assert.IsTrue(result.Value.OverallResult.IsSuccess);
                Assert.IsFalse(string.IsNullOrWhiteSpace(result.Value.SessionId));
                Assert.AreEqual("空流程", result.Value.FlowName);
            }
        }

        [TestMethod]
        public async Task FlowExecutor_ValidatesArgumentsAndDisposedState()
        {
            Assert.ThrowsException<ArgumentNullException>(() => new FlowExecutor(null, NullVeyoraLogger.Instance));
            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                await Assert.ThrowsExceptionAsync<ArgumentNullException>(
                    () => executor.ExecuteFlowAsync<object>(null, FlowExecutionOptions.Default, CancellationToken.None));
            }

            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            Assert.ThrowsException<ArgumentNullException>(() => registry.Register(null));

            var duplicate = new DelegateNodeHandler(ToolTypeIds.Assign, (request, ct) => Task.FromResult(OperationResult.Ok()));
            Assert.ThrowsException<InvalidOperationException>(() => registry.Register(duplicate));
        }

        [TestMethod]
        public void FlowNodeHandlerRegistry_ResolvesAllSixBuiltInHandlers()
        {
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            foreach (string kind in new[]
            {
                ToolTypeIds.Condition, ToolTypeIds.Loop, ToolTypeIds.Assign, ToolTypeIds.DataCompute, ToolTypeIds.Delay, ToolTypeIds.BuildPp
            })
            {
                IFlowNodeHandler handler;
                Assert.IsTrue(registry.TryGetHandler(kind, out handler), kind);
                Assert.AreEqual(kind, handler.ToolTypeId);
            }

            IFlowNodeHandler missing;
            Assert.IsFalse(registry.TryGetHandler(ToolTypeIds.Camera, out missing));
        }

        [TestMethod]
        public async Task ExecuteFlow_DisposeWhileQueuedWaitCleanlyThrowsObjectDisposed()
        {
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new DelegateNodeHandler(ToolTypeIds.Camera, async (request, ct) =>
            {
                entered.TrySetResult(true);
                await release.Task.ConfigureAwait(false);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = CreateRegistry(handler);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "探针"));

            var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance);
            try
            {
                Task<OperationResult<FlowRunReport>> run1 = executor.ExecuteFlowAsync(
                    flow, new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "s1"), CancellationToken.None);
                Task enteredTask = await Task.WhenAny(entered.Task, Task.Delay(2000));
                Assert.AreSame(entered.Task, enteredTask);

                Task<OperationResult<FlowRunReport>> run2 = executor.ExecuteFlowAsync(
                    flow, new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "s2"), CancellationToken.None);
                await Task.Delay(50);
                Assert.IsFalse(run2.IsCompleted, "第二次运行应在会话锁上排队");

                executor.Dispose();
                release.SetResult(true);

                OperationResult<FlowRunReport> result1 = await run1;
                Assert.IsTrue(result1.IsSuccess, result1.Message);
                await Assert.ThrowsExceptionAsync<ObjectDisposedException>(() => run2);
            }
            finally
            {
                executor.Dispose();
            }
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
    }
}
