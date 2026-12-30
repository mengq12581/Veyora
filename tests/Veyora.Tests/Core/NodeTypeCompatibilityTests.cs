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
    /// 验证 NodeType 增量枚举与 Phase 0 v1 工程格式之间的双向兼容边界。
    /// </summary>
    [TestClass]
    public sealed class NodeTypeCompatibilityTests
    {
        [TestMethod]
        public void NodeType_AppendsNewKindsWithoutChangingExistingValues()
        {
            Assert.AreEqual(0, (int)NodeType.Camera);
            Assert.AreEqual(1, (int)NodeType.Matching);
            Assert.AreEqual(2, (int)NodeType.PositionCorrection);
            Assert.AreEqual(3, (int)NodeType.MeasureCircle);
            Assert.AreEqual(4, (int)NodeType.BuildPp);
            Assert.AreEqual(5, (int)NodeType.CreateROI);
            Assert.AreEqual(6, (int)NodeType.LumaCheck);
            Assert.AreEqual(7, (int)NodeType.ScrewResult);
            Assert.AreEqual(8, (int)NodeType.MeasureCalib);
            Assert.AreEqual(9, (int)NodeType.CalibCoord);
            Assert.AreEqual(10, (int)NodeType.Condition);
            Assert.AreEqual(11, (int)NodeType.Loop);
            Assert.AreEqual(12, (int)NodeType.Assign);
            Assert.AreEqual(13, (int)NodeType.AffineTransform);
            Assert.AreEqual(14, (int)NodeType.DataCompute);
            Assert.AreEqual(15, (int)NodeType.Delay);
            Assert.AreEqual(16, Enum.GetValues(typeof(NodeType)).Length);
        }

        [TestMethod]
        public void ProjectJson_RoundTripsNewNodeKindsPreservingParameters()
        {
            ProjectDocument<StationData> project = new ProjectDocument<StationData>();
            ProjectFlow<StationData> flow = new ProjectFlow<StationData> { Name = "档位1B类节点" };
            flow.Nodes.Add(new ProjectNode
            {
                Kind = NodeType.AffineTransform,
                Name = "仿射变换0",
                CalibrationRef = "九点标定A",
                Parameters = new JObject { ["source"] = "位置修正0:CorrectedImage", ["matrix"] = new JArray(1.0, 0.0, 0.0, 0.0, 1.0, 0.0) }
            });
            flow.Nodes.Add(new ProjectNode
            {
                Kind = NodeType.DataCompute,
                Name = "数据计算0",
                Parameters = new JObject { ["expression"] = "Abs(A) + Sqrt(B)", ["output"] = "结果" }
            });
            flow.Nodes.Add(new ProjectNode
            {
                Kind = NodeType.Delay,
                Name = "延时0",
                Parameters = new JObject { ["durationMs"] = 50 }
            });
            project.Flows.Add(flow);

            string json = ProjectJson.Write(project);

            StringAssert.Contains(json, "\"Kind\": \"AffineTransform\"");
            StringAssert.Contains(json, "\"Kind\": \"DataCompute\"");
            StringAssert.Contains(json, "\"Kind\": \"Delay\"");
            Assert.IsFalse(json.Contains("\"Kind\": 13"));
            Assert.IsFalse(json.Contains("\"Kind\": 14"));
            Assert.IsFalse(json.Contains("\"Kind\": 15"));

            ProjectDocument<StationData> copy = ProjectJson.Read<StationData>(json);
            ProjectFlow<StationData> copiedFlow = copy.Flows.Single();
            Assert.AreEqual("档位1B类节点", copiedFlow.Name);
            Assert.AreEqual(3, copiedFlow.Nodes.Count);
            for (int index = 0; index < flow.Nodes.Count; index++)
            {
                Assert.AreEqual(flow.Nodes[index].Kind, copiedFlow.Nodes[index].Kind);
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

            Assert.AreEqual(1, project.SchemaVersion);
            Assert.AreEqual("旧工程", flow.Name);
            Assert.AreEqual(3, flow.Nodes.Count);
            Assert.AreEqual(NodeType.Camera, flow.Nodes[0].Kind);
            Assert.AreEqual(NodeType.Matching, flow.Nodes[1].Kind);
            Assert.AreEqual(NodeType.Assign, flow.Nodes[2].Kind);
            Assert.IsFalse(flow.Nodes[2].IsEnabled);
            Assert.AreEqual(1.25, flow.Variables.Numbers["offset"], 1e-12);
            Assert.AreEqual(3L, flow.Variables.Integers["retry"]);
            Assert.IsTrue(flow.Variables.Flags["enabled"]);
            Assert.AreEqual("旧标签", flow.Variables.Text["label"]);
        }

        [TestMethod]
        public void ProjectJson_RejectsUnknownOrNumericNodeKinds()
        {
            ProjectDocument<StationData> project = new ProjectDocument<StationData>();
            ProjectFlow<StationData> flow = new ProjectFlow<StationData> { Name = "未知类型" };
            flow.Nodes.Add(new ProjectNode { Kind = NodeType.AffineTransform, Name = "节点0" });
            project.Flows.Add(flow);
            string json = ProjectJson.Write(project);

            Assert.ThrowsException<InvalidDataException>(
                () => ProjectJson.Read<StationData>(json.Replace("AffineTransform", "NotAKind")));
            Assert.ThrowsException<InvalidDataException>(
                () => ProjectJson.Read<StationData>(json.Replace("\"AffineTransform\"", "13")));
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
