using System;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Station6418.Domain;

namespace Veyora.Tests.Core
{
    /// <summary>
    /// 验证开放工具标识与 v1 工程文本 1:1 兼容边界：封闭 NodeType 枚举已移除，
    /// v1 仍严格只读迁移，v2 支持外部稳定工具标识与往返。
    /// </summary>
    [TestClass]
    public sealed class NodeTypeCompatibilityTests
    {
        private static readonly string[] LegacyV1Kinds =
        {
            "Camera", "Matching", "PositionCorrection", "MeasureCircle", "BuildPp", "CreateROI",
            "LumaCheck", "ScrewResult", "MeasureCalib", "CalibCoord", "Condition", "Loop", "Assign",
            "AffineTransform", "DataCompute", "Delay"
        };

        [TestMethod]
        public void ClosedNodeTypeEnum_IsRemoved_LegacyKindsMapOneToOneToToolTypeIds()
        {
            Assert.IsNull(typeof(ProjectNode).Assembly.GetType("Veyora.Flow.NodeType"),
                "内核不得再以封闭 NodeType 枚举限制工具类型。");

            foreach (string legacyKind in LegacyV1Kinds)
            {
                Assert.IsTrue(ToolTypeIds.IsLegacySchemaV1Kind(legacyKind), legacyKind);
            }

            Assert.AreEqual(15, ToolTypeIds.BuiltInToolIds.Count);
            Assert.IsFalse(ToolTypeIds.BuiltInToolIds.Contains("ScrewResult"), "ScrewResult 必须由 6418 扩展包注册，不得内建于通用平台。");
            Assert.AreEqual("Camera", ToolTypeIds.Camera);
            Assert.AreEqual("Matching", ToolTypeIds.Matching);
            Assert.AreEqual("PositionCorrection", ToolTypeIds.PositionCorrection);
            Assert.AreEqual("MeasureCircle", ToolTypeIds.MeasureCircle);
            Assert.AreEqual("BuildPp", ToolTypeIds.BuildPp);
            Assert.AreEqual("CreateROI", ToolTypeIds.CreateROI);
            Assert.AreEqual("LumaCheck", ToolTypeIds.LumaCheck);
            Assert.AreEqual("MeasureCalib", ToolTypeIds.MeasureCalib);
            Assert.AreEqual("CalibCoord", ToolTypeIds.CalibCoord);
            Assert.AreEqual("Condition", ToolTypeIds.Condition);
            Assert.AreEqual("Loop", ToolTypeIds.Loop);
            Assert.AreEqual("Assign", ToolTypeIds.Assign);
            Assert.AreEqual("AffineTransform", ToolTypeIds.AffineTransform);
            Assert.AreEqual("DataCompute", ToolTypeIds.DataCompute);
            Assert.AreEqual("Delay", ToolTypeIds.Delay);
        }

        [TestMethod]
        public void ProjectJson_RoundTripsNewNodeKindsPreservingParameters()
        {
            ProjectDocument<StationData> project = new ProjectDocument<StationData>();
            ProjectFlow<StationData> flow = new ProjectFlow<StationData> { Name = "档位1B类节点" };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.AffineTransform,
                Name = "仿射变换0",
                CalibrationRef = "九点标定A",
                Parameters = new JObject { ["source"] = "位置修正0:CorrectedImage", ["matrix"] = new JArray(1.0, 0.0, 0.0, 0.0, 1.0, 0.0) }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = "数据计算0",
                Parameters = new JObject { ["expression"] = "Abs(A) + Sqrt(B)", ["output"] = "结果" }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Delay,
                Name = "延时0",
                Parameters = new JObject { ["durationMs"] = 50 }
            });
            project.Flows.Add(flow);

            string json = ProjectJson.Write(project);

            StringAssert.Contains(json, "\"schemaVersion\": 2");
            StringAssert.Contains(json, "\"ToolTypeId\": \"AffineTransform\"");
            StringAssert.Contains(json, "\"ToolTypeId\": \"DataCompute\"");
            StringAssert.Contains(json, "\"ToolTypeId\": \"Delay\"");
            Assert.IsFalse(json.Contains("\"Kind\""));
            Assert.IsFalse(json.Contains("\"ToolTypeId\": 13"));
            Assert.IsFalse(json.Contains("\"ToolTypeId\": 14"));
            Assert.IsFalse(json.Contains("\"ToolTypeId\": 15"));

            ProjectDocument<StationData> copy = ProjectJson.Read<StationData>(json);
            ProjectFlow<StationData> copiedFlow = copy.Flows.Single();
            Assert.AreEqual("档位1B类节点", copiedFlow.Name);
            Assert.AreEqual(3, copiedFlow.Nodes.Count);
            for (int index = 0; index < flow.Nodes.Count; index++)
            {
                Assert.AreEqual(flow.Nodes[index].ToolTypeId, copiedFlow.Nodes[index].ToolTypeId);
                Assert.AreEqual(flow.Nodes[index].Name, copiedFlow.Nodes[index].Name);
                Assert.AreEqual(flow.Nodes[index].CalibrationRef, copiedFlow.Nodes[index].CalibrationRef);
                Assert.IsTrue(JToken.DeepEquals(flow.Nodes[index].Parameters, copiedFlow.Nodes[index].Parameters));
            }
        }

        [TestMethod]
        public void ProjectJson_ReadsLegacySchemaV1DocumentWithoutNewKinds()
        {
            const string legacyJson = @"{
  ""schemaVersion"": 1,
  ""Flows"": [
    {
      ""Name"": ""旧工程"",
      ""Variables"": {
        ""Numbers"": { ""offset"": 1.25 },
        ""Integers"": { ""retry"": 3 },
        ""Flags"": { ""enabled"": true },
        ""Text"": { ""label"": ""旧标签"" }
      },
      ""Nodes"": [
        {
          ""Kind"": ""Camera"",
          ""Name"": ""图像采集0"",
          ""IsEnabled"": true,
          ""Parameters"": { ""source"": ""文件回放"" }
        },
        {
          ""Kind"": ""Matching"",
          ""Name"": ""模板匹配0"",
          ""IsEnabled"": true,
          ""Parameters"": { ""modelPath"": ""models/demo.shm"" }
        },
        {
          ""Kind"": ""Assign"",
          ""Name"": ""变量赋值0"",
          ""IsEnabled"": false,
          ""Parameters"": { ""target"": ""offset"", ""value"": 2.5 }
        }
      ]
    }
  ]
}";

            ProjectDocument<StationData> project = ProjectJson.Read<StationData>(legacyJson);
            ProjectFlow<StationData> flow = project.Flows.Single();

            Assert.AreEqual(ProjectJson.CurrentSchemaVersion, project.SchemaVersion);
            Assert.AreEqual(2, project.SchemaVersion);
            Assert.AreEqual("旧工程", flow.Name);
            Assert.AreEqual(3, flow.Nodes.Count);
            Assert.AreEqual(ToolTypeIds.Camera, flow.Nodes[0].ToolTypeId);
            Assert.AreEqual(ToolTypeIds.Matching, flow.Nodes[1].ToolTypeId);
            Assert.AreEqual(ToolTypeIds.Assign, flow.Nodes[2].ToolTypeId);
            Assert.IsFalse(flow.Nodes[2].IsEnabled);
            Assert.AreEqual(1.25, flow.Variables.Numbers["offset"], 1e-12);
            Assert.AreEqual(3L, flow.Variables.Integers["retry"]);
            Assert.IsTrue(flow.Variables.Flags["enabled"]);
            Assert.AreEqual("旧标签", flow.Variables.Text["label"]);

            string migrated = ProjectJson.Write(project);
            StringAssert.Contains(migrated, "\"schemaVersion\": 2");
            StringAssert.Contains(migrated, "\"ToolTypeId\": \"Camera\"");
            Assert.IsFalse(migrated.Contains("\"Kind\""));
            Assert.AreEqual(migrated, ProjectJson.Write(ProjectJson.Read<StationData>(migrated)));
        }

        [TestMethod]
        public void ProjectJson_RejectsUnknownOrNumericNodeKinds()
        {
            ProjectDocument<StationData> project = new ProjectDocument<StationData>();
            ProjectFlow<StationData> flow = new ProjectFlow<StationData> { Name = "未知类型" };
            flow.Nodes.Add(new ProjectNode { ToolTypeId = ToolTypeIds.AffineTransform, Name = "节点0" });
            project.Flows.Add(flow);
            string json = ProjectJson.Write(project);

            Assert.ThrowsException<InvalidDataException>(
                () => ProjectJson.Read<StationData>(json.Replace("\"AffineTransform\"", "\"13\"")));
            Assert.ThrowsException<InvalidDataException>(
                () => ProjectJson.Read<StationData>(json.Replace("\"AffineTransform\"", "\"bad tool\"")));
            Assert.ThrowsException<InvalidDataException>(
                () => ProjectJson.Read<StationData>(json.Replace("\"AffineTransform\"", "\"Not A Tool\"")));

            const string v1Numeric = "{\"schemaVersion\":1,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Kind\":13,\"Name\":\"n\",\"Parameters\":{}}]}]}";
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<StationData>(v1Numeric));
            const string v1Unknown = "{\"schemaVersion\":1,\"Flows\":[{\"Name\":\"f\",\"Nodes\":[{\"Kind\":\"NotAKind\",\"Name\":\"n\",\"Parameters\":{}}]}]}";
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<StationData>(v1Unknown));

            string externalToolJson = json.Replace("\"AffineTransform\"", "\"Acme.ExternalTool\"");
            ProjectDocument<StationData> external = ProjectJson.Read<StationData>(externalToolJson);
            Assert.AreEqual("Acme.ExternalTool", external.Flows.Single().Nodes.Single().ToolTypeId,
                "v2 必须无损承载尚未注册的外部工具标识，供运行时给出明确诊断。");
            Assert.AreEqual(externalToolJson, ProjectJson.Write(external));
        }

        [TestMethod]
        public void DomainProject_PresetsSystemIoCompressionReferenceWithoutPackages()
        {
            DirectoryInfo root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Veyora.sln")))
            {
                root = root.Parent;
            }
            Assert.IsNotNull(root);

            string projectPath = Path.Combine(root.FullName, "src", "Veyora.Station6418.Domain", "Veyora.Station6418.Domain.csproj");
            string[] lines = File.ReadAllLines(projectPath).Select(line => line.Trim()).ToArray();

            CollectionAssert.Contains(lines, "<Reference Include=\"System.IO.Compression\" />");
            Assert.IsFalse(lines.Any(line => line.Contains("PackageReference")), "Domain 工程不得引入第三方包。");
        }
    }
}
