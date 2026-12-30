using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using Veyora.Flow;
using Veyora.LegacyRvMigrator;
using Veyora.Station6418.Domain;

namespace Veyora.Tests
{
    [TestClass]
    public class ProjectTests
    {
        [TestMethod]
        public void RejectsInvalidNodeKindsAndExternalModelPaths()
        {
            var flow = new ProjectFlow<StationData> { Name = "invalid" };
            var project = new ProjectDocument<StationData>();
            project.Flows.Add(flow);
            var node = new ProjectNode { Name = "test", Kind = NodeType.Matching };
            flow.Nodes.Add(node);
            string json = ProjectJson.Write(project);
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<StationData>(json.Replace("Matching", "condition")));
            foreach (string path in new[] { "models/../test.shm", "C:/test.shm", "//host/model" })
            {
                node.ModelPath = path;
                Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Write(project));
            }
        }

        [TestMethod]
        public void ProductionSourcesStayIsolated()
        {
            var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Veyora.sln")))
            {
                root = root.Parent;
            }
            Assert.IsNotNull(root);
            var src = Path.Combine(root.FullName, "src");
            var projects = Directory.GetFiles(src, "*.csproj", SearchOption.AllDirectories);
            Assert.AreEqual(9, projects.Length);
            foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                if (file.Contains(@"\bin\") || file.Contains(@"\obj\") || !(file.EndsWith(".cs") || file.EndsWith(".csproj")))
                {
                    continue;
                }
                string source = string.Join(Environment.NewLine, File.ReadLines(file).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
                foreach (string forbidden in new[] { "BinaryFormatter", "System.Windows.Forms", "VisionCore", "RexVision", "LegacyRvMigrator" })
                {
                    Assert.IsFalse(source.Contains(forbidden), file + " " + forbidden);
                }
            }
        }

        [TestMethod]
        public void AllOperatorKindsPreserveParametersAndCalibrationReferences()
        {
            var flow = new ProjectFlow<StationData> { Name = "十算子" };
            var project = new ProjectDocument<StationData>();
            project.Flows.Add(flow);
            foreach (var kind in new[] { NodeType.Camera, NodeType.Matching, NodeType.PositionCorrection, NodeType.MeasureCircle,
                NodeType.BuildPp, NodeType.CreateROI, NodeType.LumaCheck, NodeType.ScrewResult, NodeType.MeasureCalib, NodeType.CalibCoord })
            {
                flow.Nodes.Add(new ProjectNode
                {
                    Name = kind.ToString(),
                    Kind = kind,
                    CalibrationRef = "A面",
                    Parameters = new JObject { ["source"] = "图像采集0:Image", ["matrix"] = new JArray(1.25, 0, -3.5) }
                });
            }
            var copy = ProjectJson.Read<StationData>(ProjectJson.Write(project)).Flows.Single();
            Assert.AreEqual(10, copy.Nodes.Count);
            for (int i = 0; i < 10; i++)
            {
                Assert.AreEqual(flow.Nodes[i].Kind, copy.Nodes[i].Kind);
                Assert.AreEqual("A面", copy.Nodes[i].CalibrationRef);
                Assert.IsTrue(JToken.DeepEquals(flow.Nodes[i].Parameters, copy.Nodes[i].Parameters));
            }
        }

        [TestMethod]
        public void VersionsAreStrict()
        {
            foreach (string value in new[] { "{}", "{\"schemaVersion\":2}", "{\"schemaVersion\":\"1\"}", "{\"schemaVersion\":1.0}" })
            {
                Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<StationData>(value));
            }
        }

        [TestMethod]
        public void NestedElseAndLoopRoundTrip()
        {
            var flow = new ProjectFlow<StationData> { Name = "test" };
            var tree = new TreeBuilder(flow);
            foreach (var kind in new[] { "For", "IF", "Camera", "IFElse", "Matching", "IFEnd", "ForEnd" })
            {
                tree.Add(kind, kind, true, new JObject());
            }
            tree.Finish();
            flow.Variables.Numbers.Add("offset", 1.25);
            var project = new ProjectDocument<StationData>();
            project.Flows.Add(flow);
            string json = ProjectJson.Write(project);
            var copy = ProjectJson.Read<StationData>(json);
            Assert.AreEqual(json, ProjectJson.Write(copy));
            Assert.AreEqual(1.25, copy.Flows.Single().Variables.Numbers["offset"]);
            var loop = (LoopBlockNode)copy.Flows.Single().Nodes.Single();
            var branch = (ConditionBlockNode)loop.Body.Single();
            Assert.AreEqual("Camera", branch.Then.Single().Name);
            Assert.AreEqual("Matching", branch.Else.Single().Name);
            Assert.ThrowsException<InvalidDataException>(() => tree.Add("IFEnd", "orphan", true, new JObject()));
            Assert.ThrowsException<InvalidDataException>(() => tree.Add("Unknown", "bad", true, new JObject()));
        }
    }
}
