using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Flow;

namespace Veyora.Tests.Flow
{
    [TestClass]
    public sealed class ExecutorLifetimeTests
    {
        [TestMethod, Timeout(10000)]
        public async Task DisposeInsideHandler_CancellationStillReleasesOwnedFrameOnce()
        {
            var registry = new FlowNodeHandlerRegistry();
            var resource = new TrackedDisposable("帧");
            using (var cancellation = new CancellationTokenSource())
            using (var executor = new FlowExecutor(registry, null))
            {
                registry.Register(new DelegateNodeHandler(ToolTypeIds.Camera, (request, token) =>
                {
                    request.DataBus.Set(request.NodeName, "Image", resource, true);
                    executor.Dispose();
                    Assert.AreEqual(0, resource.DisposeCount);
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(OperationResult.Ok());
                }));
                var flow = FlowTestKit.NewFlow();
                flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "采集"));
                var result = await executor.ExecuteFlowAsync(flow, null, cancellation.Token);
                Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
                Assert.AreEqual(1, resource.DisposeCount);
            }
        }

        [TestMethod, Timeout(10000)]
        public async Task DisposeRacingCompletion_AlwaysReleasesExactlyOnce()
        {
            var flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "采集"));
            for (int i = 0; i < 100; i++)
            {
                var resource = new TrackedDisposable("帧");
                var resume = new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                var handler = new DelegateNodeHandler(ToolTypeIds.Camera, (request, token) =>
                {
                    request.DataBus.Set(request.NodeName, "Image", resource, true);
                    return resume.Task;
                });
                using (var executor = new FlowExecutor(new FlowNodeHandlerRegistry(new[] { handler }), null))
                {
                    var run = executor.ExecuteFlowAsync(flow, null, CancellationToken.None);
                    await Task.WhenAll(run, Task.Run(executor.Dispose), Task.Run(executor.Dispose),
                        Task.Run(() => resume.SetResult(OperationResult.Ok())));
                    Assert.IsTrue((await run).IsSuccess);
                    Assert.AreEqual(1, resource.DisposeCount);
                }
            }
        }

        [TestMethod, Timeout(10000)]
        public async Task DisposeDuringRun_DefersCleanupAndRejectsQueuedWork()
        {
            var resource = new TrackedDisposable("帧");
            var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new DelegateNodeHandler(ToolTypeIds.Camera, async (request, ct) =>
            {
                request.DataBus.Set(request.NodeName, "Image", resource, true);
                await resume.Task.ConfigureAwait(false);
                request.DataBus.Set(request.NodeName, "Done", true);
                return OperationResult.Ok();
            });
            var flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(handler.ToolTypeId, "采集"));
            using (var executor = new FlowExecutor(new FlowNodeHandlerRegistry(new[] { handler }), null))
            {
                var running = executor.ExecuteFlowAsync(flow, null, CancellationToken.None);
                var queued = executor.ExecuteFlowAsync(flow, null, CancellationToken.None);
                Assert.AreEqual(1, handler.Invocations);
                executor.Dispose();
                executor.Dispose();
                int early = resource.DisposeCount;
                resume.SetResult(true);
                var result = await running;
                await Assert.ThrowsExceptionAsync<ObjectDisposedException>(() => queued);
                Assert.AreEqual(0, early);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual(1, resource.DisposeCount);
                Assert.AreEqual(1, handler.Invocations);
                await Assert.ThrowsExceptionAsync<ObjectDisposedException>(
                    () => executor.ExecuteFlowAsync(flow, null, CancellationToken.None));
            }
        }
    }
}
