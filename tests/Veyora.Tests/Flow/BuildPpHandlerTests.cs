using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Core.Geometry;
using Veyora.Flow;

namespace Veyora.Tests.Flow
{
    [TestClass]
    public sealed class BuildPpHandlerTests
    {
        [TestMethod]
        public async Task BuildPp_PublishesCanonicalPortsMatchingGeometryMath()
        {
            JObject parameters = new JObject
            {
                ["mPointX1"] = "10",
                ["mPointY1"] = "20",
                ["mPointX2"] = "40",
                ["mPointY2"] = "60"
            };
            PointToPointMeasurement expected = GeometryMath.MeasurePointToPoint(10, 20, 40, 60);

            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                ProjectFlow<object> flow = FlowTestKit.NewFlow();
                flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.BuildPp, "点点构建0", parameters));
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);

                Assert.AreEqual(25.0, Read(executor, "MidX"));
                Assert.AreEqual(40.0, Read(executor, "MidY"));
                Assert.AreEqual(30.0, Read(executor, "DeltaX"));
                Assert.AreEqual(40.0, Read(executor, "DeltaY"));
                Assert.AreEqual(50.0, Read(executor, "Distance"));
                Assert.AreEqual(expected.AngleRad, Read(executor, "AngleRad"));
                Assert.AreEqual(expected.AngleDeg, Read(executor, "AngleDeg"));
                Assert.AreEqual(expected.DistancePx, Read(executor, "Dis"));
            }
        }

        [TestMethod]
        public async Task BuildPp_HorizontalAndVerticalCasesRespectXyAxisOrder()
        {
            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                ProjectFlow<object> flow = FlowTestKit.NewFlow();
                flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.BuildPp, "水平", new JObject
                {
                    ["mPointX1"] = "1",
                    ["mPointY1"] = "2",
                    ["mPointX2"] = "5",
                    ["mPointY2"] = "2"
                }));
                flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.BuildPp, "垂直", new JObject
                {
                    ["pointX1"] = "10",
                    ["pointY1"] = "10",
                    ["pointX2"] = "10",
                    ["pointY2"] = "20"
                }));
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);

                Assert.IsTrue(executor.DataBus.TryGet<double>("水平", "MidX", out double midX));
                Assert.AreEqual(3.0, midX);
                Assert.IsTrue(executor.DataBus.TryGet<double>("水平", "MidY", out double midY));
                Assert.AreEqual(2.0, midY);
                Assert.IsTrue(executor.DataBus.TryGet<double>("水平", "DeltaX", out double deltaX));
                Assert.AreEqual(4.0, deltaX);
                Assert.IsTrue(executor.DataBus.TryGet<double>("水平", "DeltaY", out double deltaY));
                Assert.AreEqual(0.0, deltaY);
                Assert.IsTrue(executor.DataBus.TryGet<double>("水平", "AngleRad", out double horizontalAngle));
                Assert.AreEqual(0.0, horizontalAngle);

                Assert.IsTrue(executor.DataBus.TryGet<double>("垂直", "MidY", out double verticalMidY));
                Assert.AreEqual(15.0, verticalMidY);
                Assert.IsTrue(executor.DataBus.TryGet<double>("垂直", "AngleRad", out double verticalAngle));
                Assert.AreEqual(-Math.PI / 2.0, verticalAngle, 1e-12);
                Assert.IsTrue(executor.DataBus.TryGet<double>("垂直", "AngleDeg", out double verticalDeg));
                Assert.AreEqual(-90.0, verticalDeg, 1e-12);
            }
        }

        [TestMethod]
        public async Task BuildPp_ResolvesLinksAndVariables()
        {
            var source = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("源", "X1", 10.0);
                request.DataBus.Set<double>("源", "Y1", 20.0);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(source);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Variables.Numbers["x2"] = 40.0;
            flow.Variables.Numbers["y2"] = 60.0;
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.BuildPp, "点点构建0", new JObject
            {
                ["source"] = "位置修正0:Image",
                ["pointX1"] = "源:X1",
                ["pointY1"] = "源:Y1",
                ["pointX2"] = "$x2",
                ["pointY2"] = "y2"
            }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsTrue(executor.DataBus.TryGet<double>("点点构建0", "Distance", out double distance));
                Assert.AreEqual(50.0, distance);
                Assert.IsTrue(executor.DataBus.TryGet<double>("点点构建0", "MidX", out double midX));
                Assert.AreEqual(25.0, midX);
            }
        }

        [TestMethod]
        public async Task BuildPp_InvalidPointLinkReturnsAlgorithmFailed()
        {
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.BuildPp, "点点构建0", new JObject
            {
                ["mPointX1"] = "不存在:X",
                ["mPointY1"] = "1",
                ["mPointX2"] = "2",
                ["mPointY2"] = "3"
            }));

            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
                Assert.AreEqual("BUILDPP_INVALID_POINT", result.ErrorCode);
                Assert.IsTrue(result.Value.TryGetNodeReport("点点构建0", out NodeExecutionReport report));
                Assert.AreEqual("BUILDPP_INVALID_POINT", report.Result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task BuildPp_NonFinitePortValueReturnsAlgorithmFailed()
        {
            var source = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("源", "X1", double.NaN);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(source);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.BuildPp, "点点构建0", new JObject
            {
                ["mPointX1"] = "源:X1",
                ["mPointY1"] = "1",
                ["mPointX2"] = "2",
                ["mPointY2"] = "3"
            }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
                Assert.AreEqual("BUILDPP_INVALID_POINT", result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task BuildPp_EmptyPointParameterReturnsAlgorithmFailed()
        {
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.BuildPp, "点点构建0", new JObject
            {
                ["mPointX1"] = "1",
                ["mPointY1"] = "2",
                ["mPointX2"] = "3"
            }));

            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
                Assert.AreEqual("BUILDPP_INVALID_POINT", result.ErrorCode);
            }
        }

        private static double Read(FlowExecutor executor, string port)
        {
            Assert.IsTrue(executor.DataBus.TryGet<double>("点点构建0", port, out double value), "缺少端口 " + port);
            return value;
        }
    }
}
