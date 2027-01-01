using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Tests.Flow;
using Veyora.Tests.Platform;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// Pre-B1 2B：ID 与显示名分离贯穿改名、保存、复开与实际执行；嵌套条件/循环数据清理隔离；
    /// 非法身份/悬空引用显式失败；旧 v1/v2 流程继续可运行。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class FlowRuntimeIdentityTests
    {
        [TestMethod]
        public async Task LegacyFlow_RunsUnchanged_ThenUpgradeRenameSaveReopen_RunsByStableIdsWithDisplayNamesSeparated()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("preb1-runtime");
            try
            {
                ProjectDocument<JObject> legacy = ProjectJson.Read<JObject>(BuildLegacyJson());
                Assert.IsNull(FlowNodeIdentity.WalkNodes(legacy.Flows.Single().Nodes).First().Id);

                // 旧 v2 无 ID 流程按名称引用继续可执行。
                var seenRuntimeKeys = new List<string>();
                using (FlowRunOutcome legacyOutcome = await RunAsync(legacy, seenRuntimeKeys, false))
                {
                    Assert.IsTrue(legacyOutcome.Result.IsSuccess, legacyOutcome.Result.Message);
                    CollectionAssert.Contains(seenRuntimeKeys, "采集0");
                    Assert.AreEqual(23.0, legacyOutcome.BusValue(executor => GetDouble(executor, "最终计算0", "Result")));
                    Assert.AreEqual(23.0, legacyOutcome.VariablesNumber("final"));
                    foreach (NodeExecutionReport report in legacyOutcome.Result.Value.NodeReports)
                    {
                        Assert.AreEqual(string.Empty, report.NodeId, "legacy 报告没有持久节点 ID");
                    }
                }

                // 升级 → 改名 → 保存另存 → 复开 → 执行。
                ProjectDocument<JObject> upgraded = ProjectJson.Read<JObject>(BuildLegacyJson());
                ProjectIdentityMigration.Upgrade(upgraded);
                ProjectFlow<JObject> flow = upgraded.Flows.Single();
                Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
                string sourceId = byName["采集0"].Id;
                string computeId = byName["计算0"].Id;
                string loopId = byName["循环0"].Id;
                string loopComputeId = byName["循环计算0"].Id;
                string innerConditionId = byName["内层条件0"].Id;
                string finalId = byName["最终计算0"].Id;
                string outerElseId = byName["外层否则0"].Id;

                NodeReferenceService.RenameNode(flow, sourceId, "相机新名");
                NodeReferenceService.RenameNode(flow, computeId, "计算新名");
                NodeReferenceService.RenameNode(flow, loopId, "循环新名");
                NodeReferenceService.RenameNode(flow, loopComputeId, "循环计算新名");
                NodeReferenceService.RenameNode(flow, innerConditionId, "内层条件新名");
                NodeReferenceService.RenameNode(flow, finalId, "最终计算新名");

                string path = Path.Combine(workDirectory, "identity-runtime.rvproj.json");
                ProjectJson.WriteFile(path, upgraded);
                ProjectDocument<JObject> reopened = ProjectJson.ReadFile<JObject>(path);
                Assert.AreEqual(3, reopened.SchemaVersion);
                Assert.AreEqual(3, reopened.SourceSchemaVersion);

                var runtimeKeys = new List<string>();
                using (FlowRunOutcome outcome = await RunAsync(reopened, runtimeKeys, true))
                {
                Assert.IsTrue(outcome.Result.IsSuccess, outcome.Result.Message);
                FlowRunReport report = outcome.Result.Value;

                // 采集节点使用运行时键设置总线，运行时键为稳定 ID，而显示名可独立修改。
                CollectionAssert.Contains(runtimeKeys, sourceId);
                Assert.IsFalse(runtimeKeys.Contains("相机新名"));

                // 报告同时携带 ID 与显示名，且支持 ID/引用形式查询。
                NodeExecutionReport reports;
                Assert.IsTrue(report.TryGetNodeReport("最终计算新名", out reports));
                Assert.AreEqual(finalId, reports.NodeId);
                Assert.AreEqual("最终计算新名", reports.NodeName);
                Assert.IsTrue(report.TryGetNodeReportById(finalId, out NodeExecutionReport byId));
                Assert.AreEqual("最终计算新名", byId.NodeName);
                Assert.IsTrue(report.TryGetNodeReportById("@" + finalId, out NodeExecutionReport byAtForm));
                Assert.AreEqual(finalId, byAtForm.NodeId);
                Assert.IsTrue(report.TryGetNodeReport("@" + sourceId, out NodeExecutionReport sourceReport));
                Assert.AreEqual("相机新名", sourceReport.NodeName);

                // 计算链：采集0:Width=10 → 计算0=20 → 循环计算0=20+Index(末轮 2)=22 → 内层条件/外层条件成立 → 最终计算=23。
                Assert.AreEqual(23.0, GetDouble(outcome, finalId, "Result"), 1e-12);
                Assert.AreEqual(23.0, outcome.VariablesNumber("final"), 1e-12);
                Assert.AreEqual(22.0, outcome.VariablesNumber("lastSum"), 1e-12);
                Assert.AreEqual(2.0, outcome.VariablesNumber("lastIndex"), 1e-12);
                Assert.IsTrue(outcome.VariablesFlag("condFlag"));
                Assert.IsFalse(outcome.VariablesContains("outerElse"));
                Assert.IsFalse(outcome.VariablesContains("innerElse"));

                // 条件结果按运行时键读取正确：外层 true、内层 true；跳过分支报告含 ID 且 WasExecuted=false。
                NodeExecutionReport outerCondition = report.NodeReports.Last(r => r.NodeName == "外层条件0");
                Assert.AreEqual(true, outerCondition.ConditionOutcome);
                Assert.AreEqual(byName["外层条件0"].Id, outerCondition.NodeId);
                Assert.IsTrue(report.NodeReports.Where(r => r.NodeName == "内层条件新名").All(r => r.ConditionOutcome == true));
                Assert.IsTrue(report.NodeReports.Any(r => r.NodeId == innerConditionId && r.ConditionOutcome == true));
                NodeExecutionReport skippedOuterElse = report.NodeReports.Single(r => r.NodeName == "外层否则0");
                Assert.AreEqual(outerElseId, skippedOuterElse.NodeId);
                Assert.IsFalse(skippedOuterElse.WasExecuted);
                Assert.IsTrue(report.NodeReports.Where(r => r.NodeName == "内层否则0").All(r => !r.WasExecuted && !string.IsNullOrEmpty(r.NodeId)));

                // 嵌套循环两轮各产出一份报告，节点 ID 不丢失、不串到其他节点。
                Assert.AreEqual(2, report.NodeReports.Count(r => r.NodeName == "循环赋值0"));
                Assert.AreEqual(2, report.NodeReports.Count(r => r.NodeName == "循环计算新名"));
                Assert.IsTrue(report.NodeReports.Where(r => r.NodeName == "循环计算新名").All(r => r.NodeId == loopComputeId));

                // 总线按规范 ID 键存储，同时兼容显示名/ID 读取；端口枚举不串节点。
                Assert.AreEqual(23.0, GetDouble(outcome, finalId, "Result"));
                Assert.AreEqual(23.0, GetDouble(outcome, "最终计算新名", "Result"));
                Assert.IsTrue(outcome.Executor.DataBus.TryGet<double>(finalId, "Result", out double finalByRawId));
                Assert.AreEqual(23.0, finalByRawId);
                Assert.IsTrue(outcome.Executor.DataBus.TryGet<double>("@" + computeId, "Result", out double computeByReference));
                Assert.AreEqual(20.0, computeByReference);
                CollectionAssert.Contains(outcome.Executor.DataBus.GetPortNames(loopComputeId).ToList(), "Result");
                CollectionAssert.Contains(outcome.Executor.DataBus.GetPortNames("循环计算新名").ToList(), "Result");
                CollectionAssert.DoesNotContain(outcome.Executor.DataBus.GetPortNames(sourceId).ToList(), "Result");
                }
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public async Task FlowExecutor_InvalidIdentityOrUnresolvedIdReference_FailsExplicitlyInsteadOfMisbinding()
        {
            // v3 节点 ID 模式下同流程重名：运行时显式拒绝，不允许身份歧义。
            var duplicateFlow = new ProjectFlow<object> { Name = "重名" };
            duplicateFlow.Nodes.Add(new ProjectNode { Id = "n_0001", ToolTypeId = ToolTypeIds.Delay, Name = "同名", Parameters = new JObject { ["durationMs"] = 1 } });
            duplicateFlow.Nodes.Add(new ProjectNode { Id = "n_0002", ToolTypeId = ToolTypeIds.Delay, Name = "同名", Parameters = new JObject { ["durationMs"] = 1 } });
            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), null))
            {
                OperationResult<FlowRunReport> duplicate = await executor.ExecuteFlowAsync(duplicateFlow, null, CancellationToken.None);
                Assert.IsFalse(duplicate.IsSuccess);
                Assert.AreEqual(OperationFailureKind.ValidationError, duplicate.FailureKind);
                Assert.AreEqual("FLOW_NODE_IDENTITY_INVALID", duplicate.ErrorCode);
            }

            // v3 内存流程重复 ID：运行时显式拒绝。
            var duplicateIds = new ProjectFlow<object> { Name = "重复ID" };
            duplicateIds.Nodes.Add(new ProjectNode { Id = "n_0001", ToolTypeId = ToolTypeIds.Delay, Name = "a", Parameters = new JObject { ["durationMs"] = 1 } });
            duplicateIds.Nodes.Add(new ProjectNode { Id = "n_0001", ToolTypeId = ToolTypeIds.Delay, Name = "b", Parameters = new JObject { ["durationMs"] = 1 } });
            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), null))
            {
                OperationResult<FlowRunReport> duplicate = await executor.ExecuteFlowAsync(duplicateIds, null, CancellationToken.None);
                Assert.IsFalse(duplicate.IsSuccess);
                Assert.AreEqual("FLOW_NODE_IDENTITY_INVALID", duplicate.ErrorCode);
            }

            // 悬空 ID 引用：即使存在显示名相同的另一节点也不得静默错绑。
            const string dangling = @"{
  ""schemaVersion"": 3,
  ""Flows"": [
    {
      ""Name"": ""悬空引用"",
      ""Nodes"": [
        { ""id"": ""n_0002"", ""ToolTypeId"": ""DataCompute"", ""Name"": ""计算"", ""IsEnabled"": true, ""Parameters"": { ""expression"": ""@n_9999:Width + 1"" } }
      ]
    }
  ]
}";
            ProjectDocument<JObject> document = ProjectJson.Read<JObject>(dangling);
            using (var executor = new FlowExecutor(FlowNodeHandlerRegistry.CreateBuiltIn(), null))
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(document.Flows.Single(), null, CancellationToken.None);
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", result.ErrorCode);
                Assert.IsNotNull(result.Value);
                Assert.IsTrue(result.Value.TryGetNodeReport("计算", out NodeExecutionReport report));
                Assert.AreEqual("n_0002", report.NodeId);
                Assert.AreEqual("PARAM_NODE_REF_UNRESOLVED", report.Result.ErrorCode);
                StringAssert.Contains(report.Result.Message, "n_9999");
            }
        }

        private static async Task<FlowRunOutcome> RunAsync(ProjectDocument<JObject> document, List<string> runtimeKeys, bool expectNodeIds)
        {
            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(new DelegateNodeHandler(ToolTypeIds.Camera, (request, ct) =>
            {
                runtimeKeys.Add(request.RuntimeNodeKey);
                if (expectNodeIds)
                {
                    Assert.AreEqual(request.NodeId, request.RuntimeNodeKey);
                    Assert.AreNotEqual(string.Empty, request.NodeId);
                }
                else
                {
                    Assert.AreEqual(string.Empty, request.NodeId);
                    Assert.AreEqual(request.NodeName, request.RuntimeNodeKey);
                }

                request.DataBus.Set<double>(request.RuntimeNodeKey, "Width", 10.0);
                request.DataBus.Set<double>(request.RuntimeNodeKey, "Height", 4.0);
                return Task.FromResult(OperationResult.Ok());
            }));
            var executor = new FlowExecutor(registry, null);
            try
            {
                OperationResult<FlowRunReport> result = await executor.ExecuteFlowAsync(
                    document.Flows.Single(),
                    new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, null, "identity-session"),
                    CancellationToken.None);
                return new FlowRunOutcome(result, executor);
            }
            catch
            {
                executor.Dispose();
                throw;
            }
        }

        private static double GetDouble(FlowRunOutcome outcome, string nodeKey, string port)
        {
            Assert.IsTrue(outcome.Executor.DataBus.TryGet<double>(nodeKey, port, out double value), nodeKey + ":" + port);
            return value;
        }

        private static double GetDouble(FlowExecutor executor, string nodeKey, string port)
        {
            Assert.IsTrue(executor.DataBus.TryGet<double>(nodeKey, port, out double value), nodeKey + ":" + port);
            return value;
        }

        private static string BuildLegacyJson()
        {
            const string json = @"{
  ""schemaVersion"": 2,
  ""Flows"": [
    {
      ""Name"": ""嵌套流程"",
      ""Variables"": { ""Numbers"": {}, ""Integers"": {}, ""Flags"": {}, ""Text"": {} },
      ""Nodes"": [
        { ""ToolTypeId"": ""Camera"", ""Name"": ""采集0"", ""IsEnabled"": true, ""Parameters"": { ""mImageSource"": ""指定图像"" } },
        { ""ToolTypeId"": ""DataCompute"", ""Name"": ""计算0"", ""IsEnabled"": true, ""Parameters"": { ""expression"": ""采集0:Width * 2"", ""output"": ""computed"" } },
        {
          ""ToolTypeId"": ""Loop"",
          ""Name"": ""循环0"",
          ""IsEnabled"": true,
          ""Parameters"": { ""mForMode"": 0, ""mStarStr"": ""1"", ""mOverStr"": ""2"", ""maxIterations"": 5 },
          ""Body"": [
            { ""ToolTypeId"": ""Assign"", ""Name"": ""循环赋值0"", ""IsEnabled"": true, ""Parameters"": { ""target"": ""lastIndex"", ""value"": ""循环0:Index"" } },
            { ""ToolTypeId"": ""DataCompute"", ""Name"": ""循环计算0"", ""IsEnabled"": true, ""Parameters"": { ""expression"": ""计算0:Result + 循环0:Index"", ""output"": ""lastSum"" } },
            {
              ""ToolTypeId"": ""Condition"",
              ""Name"": ""内层条件0"",
              ""IsEnabled"": true,
              ""Parameters"": { ""mFuncStr1"": ""循环计算0:Result"", ""mFuncType1"": ""大于"", ""mFuncData1"": ""0"" },
              ""Then"": [
                { ""ToolTypeId"": ""Assign"", ""Name"": ""内层赋值0"", ""IsEnabled"": true, ""Parameters"": { ""target"": ""condFlag"", ""value"": ""内层条件0:Result"", ""valueType"": ""flag"" } }
              ],
              ""Else"": [
                { ""ToolTypeId"": ""Assign"", ""Name"": ""内层否则0"", ""IsEnabled"": true, ""Parameters"": { ""target"": ""innerElse"", ""value"": ""1"" } }
              ]
            }
          ]
        },
        {
          ""ToolTypeId"": ""Condition"",
          ""Name"": ""外层条件0"",
          ""IsEnabled"": true,
          ""Parameters"": { ""mFuncStr1"": ""循环计算0:Result"", ""mFuncType1"": ""大于"", ""mFuncData1"": ""10"" },
          ""Then"": [
            { ""ToolTypeId"": ""DataCompute"", ""Name"": ""最终计算0"", ""IsEnabled"": true, ""Parameters"": { ""expression"": ""循环计算0:Result + 1"", ""output"": ""final"" } }
          ],
          ""Else"": [
            { ""ToolTypeId"": ""Assign"", ""Name"": ""外层否则0"", ""IsEnabled"": true, ""Parameters"": { ""target"": ""outerElse"", ""value"": ""1"" } }
          ]
        }
      ]
    }
  ]
}";
            return json;
        }

        private sealed class FlowRunOutcome : IDisposable
        {
            public FlowRunOutcome(OperationResult<FlowRunReport> result, FlowExecutor executor)
            {
                Result = result;
                Executor = executor;
            }

            public OperationResult<FlowRunReport> Result { get; }

            public FlowExecutor Executor { get; }

            public void Dispose()
            {
                Executor.Dispose();
            }

            public double BusValue(Func<FlowExecutor, double> read)
            {
                return read(Executor);
            }

            public double VariablesNumber(string key)
            {
                Assert.IsTrue(Executor.Variables.TryGetNumber(key, out double value), key);
                return value;
            }

            public bool VariablesFlag(string key)
            {
                Assert.IsTrue(Executor.Variables.TryGetFlag(key, out bool value), key);
                return value;
            }

            public bool VariablesContains(string key)
            {
                return Executor.Variables.TryGetNumber(key, out _)
                    || Executor.Variables.TryGetInteger(key, out _)
                    || Executor.Variables.TryGetFlag(key, out _)
                    || Executor.Variables.TryGetText(key, out _);
            }
        }
    }
}
