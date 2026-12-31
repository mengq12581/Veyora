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
    public sealed class AssignDataComputeDelayTests
    {
        [TestMethod]
        public async Task Assign_NumberIntegerFlagTextTargets()
        {
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值数值", new JObject { ["target"] = "offset", ["value"] = 2.5 }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值整数", new JObject { ["target"] = "retry", ["value"] = 3 }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值布尔", new JObject { ["target"] = "enabled", ["value"] = true }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值文本", new JObject { ["target"] = "label", ["value"] = "hello" }));

            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsTrue(executor.Variables.TryGetNumber("offset", out double offset));
                Assert.AreEqual(2.5, offset);
                Assert.IsTrue(executor.Variables.TryGetInteger("retry", out long retry));
                Assert.AreEqual(3L, retry);
                Assert.IsTrue(executor.Variables.TryGetFlag("enabled", out bool enabled));
                Assert.IsTrue(enabled);
                Assert.IsTrue(executor.Variables.TryGetText("label", out string label));
                Assert.AreEqual("hello", label);
                Assert.IsTrue(executor.DataBus.TryGet<double>("赋值数值", "Result", out double numericResult));
                Assert.AreEqual(2.5, numericResult);
                Assert.IsTrue(executor.DataBus.TryGet<string>("赋值文本", "Result", out string textResult));
                Assert.AreEqual("hello", textResult);
            }
        }

        [TestMethod]
        public async Task Assign_LinkAndVariableReferenceValues()
        {
            var source = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("源", "Measured", 7.25);
                request.DataBus.Set<string>("源", "Label", "SILVER");
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(source);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Variables.Numbers["base"] = 3.5;
            flow.Variables.Text["kind"] = "Silver";
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "链接数值", new JObject { ["target"] = "fromLink", ["value"] = "源:Measured" }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "变量数值", new JObject { ["target"] = "fromVariable", ["value"] = "$base" }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "链接文本", new JObject { ["target"] = "textLink", ["value"] = "源:Label", ["valueType"] = "text" }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "布尔字面量", new JObject { ["target"] = "flag", ["value"] = "true" }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsTrue(executor.Variables.TryGetNumber("fromLink", out double fromLink));
                Assert.AreEqual(7.25, fromLink);
                Assert.IsTrue(executor.Variables.TryGetNumber("fromVariable", out double fromVariable));
                Assert.AreEqual(3.5, fromVariable);
                Assert.IsTrue(executor.Variables.TryGetText("textLink", out string textLink));
                Assert.AreEqual("SILVER", textLink);
                Assert.IsTrue(executor.Variables.TryGetFlag("flag", out bool flag));
                Assert.IsTrue(flag);
            }
        }

        [TestMethod]
        public async Task Assign_LegacyCharInfoOperations()
        {
            var source = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("源", "A", 6.0);
                request.DataBus.Set<double>("源", "B", 4.0);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(source);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "变量运算0", new JObject
            {
                ["target"] = "product",
                ["mChar_Info"] = new JArray
                {
                    new JObject { ["Link1"] = "源:A", ["Link2"] = "源:B", ["CharType"] = "乘" }
                }
            }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsTrue(executor.Variables.TryGetNumber("product", out double product));
                Assert.AreEqual(24.0, product);
                Assert.IsTrue(executor.DataBus.TryGet<double>("变量运算0", "Result", out double busResult));
                Assert.AreEqual(24.0, busResult);
            }
        }

        [TestMethod]
        public async Task DataCompute_ArithmeticPrecedenceParenthesesAndExactDouble()
        {
            double result = await RunComputeAsync("2 + 3 * (4 - 1)");
            Assert.AreEqual(11.0, result);

            double negated = await RunComputeAsync("-(2 + 3) * -4");
            Assert.AreEqual(20.0, negated);

            double third = await RunComputeAsync("1 / 3");
            Assert.AreEqual(1.0 / 3.0, third);

            double scientific = await RunComputeAsync("1.5e2 + 2.5E-1");
            Assert.AreEqual(150.25, scientific, 0.0);
        }

        [TestMethod]
        public async Task DataCompute_FunctionsAbsSqrtMinMaxRound()
        {
            double result = await RunComputeAsync("Abs(-3) + Sqrt(16) + Min(5, 2) + Max(1, 7) + Round(2.6)");
            Assert.AreEqual(19.0, result);

            double digits = await RunComputeAsync("Round(3.14159, 2)");
            Assert.AreEqual(3.14, digits);

            double nested = await RunComputeAsync("Min(10, Max(2, Abs(-5))) + Sqrt(9)");
            Assert.AreEqual(8.0, nested);
        }

        [TestMethod]
        public async Task DataCompute_ReadsIdentifiersFromBusAndVariablesAndWritesOutputVariable()
        {
            var source = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("源", "Amp", 12.5);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(source);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Variables.Numbers["base"] = 2.5;
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.DataCompute, "计算0", new JObject
            {
                ["expression"] = "源:Amp * base",
                ["output"] = "finalValue"
            }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsTrue(executor.DataBus.TryGet<double>("计算0", "Result", out double busValue));
                Assert.AreEqual(31.25, busValue);
                Assert.IsTrue(executor.Variables.TryGetNumber("finalValue", out double variableValue));
                Assert.AreEqual(31.25, variableValue);
            }
        }

        [TestMethod]
        public async Task DataCompute_DivisionByZeroReturnsAlgorithmFailed()
        {
            OperationResult<FlowRunReport> result = await RunComputeFlowAsync("1 / (2 - 2)");
            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
            Assert.AreEqual("COMPUTE_DIVIDE_BY_ZERO", result.ErrorCode);
            Assert.IsTrue(result.Value.TryGetNodeReport("计算0", out NodeExecutionReport report));
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, report.Result.FailureKind);
        }

        [TestMethod]
        public async Task DataCompute_NonFiniteAndInvalidExpressionsReturnAlgorithmFailed()
        {
            OperationResult<FlowRunReport> sqrt = await RunComputeFlowAsync("Sqrt(-1)");
            Assert.AreEqual("COMPUTE_NON_FINITE", sqrt.ErrorCode);

            OperationResult<FlowRunReport> overflow = await RunComputeFlowAsync("1e308 * 10");
            Assert.AreEqual("COMPUTE_NON_FINITE", overflow.ErrorCode);

            OperationResult<FlowRunReport> invalid = await RunComputeFlowAsync("1 +");
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, invalid.FailureKind);
            Assert.AreEqual("COMPUTE_UNEXPECTED_END", invalid.ErrorCode);

            OperationResult<FlowRunReport> unknownFunction = await RunComputeFlowAsync("Foo(1)");
            Assert.AreEqual("COMPUTE_UNKNOWN_FUNCTION", unknownFunction.ErrorCode);

            OperationResult<FlowRunReport> unknownIdentifier = await RunComputeFlowAsync("missing + 1");
            Assert.AreEqual("COMPUTE_UNKNOWN_IDENTIFIER", unknownIdentifier.ErrorCode);

            OperationResult<FlowRunReport> missing = await RunComputeFlowAsync(null);
            Assert.IsFalse(missing.IsSuccess);
            Assert.AreEqual(OperationFailureKind.ValidationError, missing.FailureKind);
            Assert.AreEqual("COMPUTE_EXPRESSION_MISSING", missing.ErrorCode);
        }

        [TestMethod]
        public async Task DataCompute_LegacyCharInfoOperations()
        {
            var source = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("源", "A", 10.0);
                request.DataBus.Set<double>("源", "B", 5.0);
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(source);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.DataCompute, "计算0", new JObject
            {
                ["output"] = "legacyResult",
                ["mChar_Info"] = new JArray
                {
                    new JObject { ["Link1"] = "源:A", ["Link2"] = "源:B", ["CharType"] = "减" },
                    new JObject { ["Link1"] = "源:A", ["Link2"] = "源:B", ["CharType"] = "加" }
                }
            }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsTrue(executor.DataBus.TryGet<double>("计算0", "Result", out double value));
                Assert.AreEqual(15.0, value);
                Assert.IsTrue(executor.Variables.TryGetNumber("legacyResult", out double variable));
                Assert.AreEqual(15.0, variable);
            }
        }

        [TestMethod]
        public async Task Delay_WaitsRequestedDurationAndClampsNegativeToZero()
        {
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Delay, "延时0", new JObject { ["durationMs"] = 60 }));

            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                Stopwatch watch = Stopwatch.StartNew();
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                watch.Stop();
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsTrue(watch.ElapsedMilliseconds >= 40, "延时过短: " + watch.ElapsedMilliseconds + " ms");
                Assert.IsTrue(result.Value.TryGetNodeReport("延时0", out NodeExecutionReport report));
                Assert.IsTrue(report.ElapsedMs >= 40.0);
            }

            ProjectFlow<object> negativeFlow = FlowTestKit.NewFlow();
            negativeFlow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Delay, "延时0", new JObject { ["mDelayTime"] = -500 }));
            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                Stopwatch watch = Stopwatch.StartNew();
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(negativeFlow, FlowExecutionOptions.Default, CancellationToken.None);
                watch.Stop();
                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.IsTrue(watch.ElapsedMilliseconds < 1000);
            }
        }

        [TestMethod]
        public async Task Delay_CancellationReturnsCanceledWithin100Ms()
        {
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Delay, "延时0", new JObject { ["durationMs"] = 5000 }));

            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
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
                Assert.IsTrue(result.Value.TryGetNodeReport("延时0", out NodeExecutionReport report));
                Assert.AreEqual(OperationFailureKind.UserCanceled, report.Result.FailureKind);
                Assert.AreEqual("USER_CANCELED", report.Result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task Assign_NumericLinksStayNumbersAndDoNotBecomeFlags()
        {
            var source = DelegateNodeHandler.Sync(ToolTypeIds.Camera, request =>
            {
                request.DataBus.Set<double>("源", "One", 1.0);
                request.DataBus.Set<double>("源", "Flag", 1.0);
                request.DataBus.Set<bool>("源", "BoolTrue", true);
                request.DataBus.Set<string>("源", "Text", "hello");
                return OperationResult.Ok();
            });
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(source);

            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Variables.Numbers["existing"] = 0.0;
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Camera, "源"));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "写回已有数值", new JObject { ["target"] = "existing", ["value"] = "源:One" }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "新建数值", new JObject { ["target"] = "freshNumber", ["value"] = "源:Flag" }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "新建布尔", new JObject { ["target"] = "freshFlag", ["value"] = "源:BoolTrue" }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "新建文本", new JObject { ["target"] = "freshText", ["value"] = "源:Text" }));

            using (var executor = new FlowExecutor(registry, NullVeyoraLogger.Instance))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);

                Assert.IsTrue(executor.Variables.TryGetNumber("existing", out double existing), "已有数值变量不应被改写成布尔");
                Assert.AreEqual(1.0, existing);
                Assert.IsFalse(executor.Variables.TryGetFlag("existing", out bool _));

                Assert.IsTrue(executor.Variables.TryGetNumber("freshNumber", out double freshNumber), "数值链接不应被强转成布尔");
                Assert.AreEqual(1.0, freshNumber);
                Assert.IsFalse(executor.Variables.TryGetFlag("freshNumber", out bool _));

                Assert.IsTrue(executor.Variables.TryGetFlag("freshFlag", out bool freshFlag));
                Assert.IsTrue(freshFlag);
                Assert.IsFalse(executor.Variables.TryGetNumber("freshFlag", out double _));

                Assert.IsTrue(executor.Variables.TryGetText("freshText", out string freshText));
                Assert.AreEqual("hello", freshText);
            }
        }

        [TestMethod]
        public async Task Assign_NumberLiteralPreservesOneUlpForDeclaredNumberAndOverride()
        {
            double three = 3.0;
            double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(three) + 1);
            Assert.AreNotEqual(three, next);

            var overrides = new FlowRunOverrides(new Dictionary<string, IReadOnlyDictionary<string, object>>
            {
                ["赋值0"] = new Dictionary<string, object> { ["value"] = next }
            }, null);
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值0", new JObject
            {
                ["target"] = "fromOverride",
                ["value"] = "3",
                ["valueType"] = "number"
            }));
            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.Assign, "赋值1", new JObject
            {
                ["target"] = "directLiteral",
                ["value"] = next,
                ["valueType"] = "number"
            }));

            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                var options = new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, overrides);
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(flow, options, CancellationToken.None);
                Assert.IsTrue(result.IsSuccess, result.Message);

                Assert.IsTrue(executor.Variables.TryGetNumber("fromOverride", out double fromOverride));
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(next), BitConverter.DoubleToInt64Bits(fromOverride));
                Assert.IsTrue(executor.Variables.TryGetNumber("directLiteral", out double directLiteral));
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(next), BitConverter.DoubleToInt64Bits(directLiteral));
            }
        }

        [TestMethod]
        public async Task DataCompute_UnaryPlusIsGuardedAgainstDeepNesting()
        {
            string deep = new string('+', 130) + "1";
            OperationResult<FlowRunReport> result = await RunComputeFlowAsync(deep);
            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
            Assert.AreEqual("COMPUTE_NESTING_TOO_DEEP", result.ErrorCode);

            double singleUnaryPlus = await RunComputeAsync("+5");
            Assert.AreEqual(5.0, singleUnaryPlus);
        }

        private static async Task<double> RunComputeAsync(string expression)
        {
            OperationResult<FlowRunReport> result = await RunComputeFlowAsync(expression);
            Assert.IsTrue(result.IsSuccess, "公式失败: " + result.ErrorCode + " " + result.Message);
            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                ProjectFlow<object> flow = FlowTestKit.NewFlow();
                flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.DataCompute, "计算0", new JObject { ["expression"] = expression }));
                OperationResult<FlowRunReport> run = await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
                Assert.IsTrue(run.IsSuccess, run.Message);
                Assert.IsTrue(executor.DataBus.TryGet<double>("计算0", "Result", out double value));
                return value;
            }
        }

        private static async Task<OperationResult<FlowRunReport>> RunComputeFlowAsync(string expression)
        {
            ProjectFlow<object> flow = FlowTestKit.NewFlow();
            var parameters = new JObject();
            if (expression != null)
            {
                parameters["expression"] = expression;
            }

            flow.Nodes.Add(FlowTestKit.Step(ToolTypeIds.DataCompute, "计算0", parameters));
            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), NullVeyoraLogger.Instance))
            {
                return await executor.ExecuteFlowAsync(flow, FlowExecutionOptions.Default, CancellationToken.None);
            }
        }
    }
}
