using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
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
        public void RejectsInvalidToolTypeIdsAndExternalModelPaths()
        {
            var flow = new ProjectFlow<StationData> { Name = "invalid" };
            var project = new ProjectDocument<StationData>();
            project.Flows.Add(flow);
            var node = new ProjectNode { Name = "test", ToolTypeId = ToolTypeIds.Matching };
            flow.Nodes.Add(node);
            string json = ProjectJson.Write(project);
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<StationData>(json.Replace("Matching", "13")));
            Assert.ThrowsException<InvalidDataException>(() => ProjectJson.Read<StationData>(json.Replace("Matching", "bad tool")));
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
            string[] projects = Directory.GetFiles(src, "*.csproj", SearchOption.AllDirectories);

            // 有效依赖边界：逐工程核对引用白名单，禁止未授权工程、反向依赖与 6418 域外泄。
            var allowedReferences = new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["Veyora.Core"] = new string[0],
                ["Veyora.Halcon"] = new[] { "Veyora.Core" },
                ["Veyora.Flow"] = new[] { "Veyora.Core" },
                ["Veyora.Devices"] = new[] { "Veyora.Core" },
                ["Veyora.Platform"] = new[] { "Veyora.Core", "Veyora.Halcon", "Veyora.Flow", "Veyora.Devices" },
                ["Veyora.Station6418.Domain"] = new[] { "Veyora.Core", "Veyora.Halcon", "Veyora.Flow", "Veyora.Devices", "Veyora.Platform" },
                ["Veyora.Wpf.Common"] = new[] { "Veyora.Core", "Veyora.Halcon" },
                ["Veyora.Station6418.Wpf"] = new[] { "Veyora.Wpf.Common", "Veyora.Station6418.Domain" },
                ["Veyora.Studio.Wpf"] = new[] { "Veyora.Wpf.Common", "Veyora.Platform" },
                ["Veyora.Mcp"] = new[] { "Veyora.Platform" }
            };

            var referencesByProject = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string projectFile in projects)
            {
                string projectName = Path.GetFileNameWithoutExtension(projectFile);
                Assert.IsTrue(allowedReferences.ContainsKey(projectName), "未登记依赖边界的生产工程：" + projectName);
                XDocument csproj = XDocument.Load(projectFile);
                List<string> references = csproj.Descendants()
                    .Where(element => element.Name.LocalName == "ProjectReference")
                    .Select(element => Path.GetFileNameWithoutExtension((string)element.Attribute("Include")))
                    .ToList();
                referencesByProject[projectName] = references;

                foreach (string reference in references)
                {
                    CollectionAssert.Contains(allowedReferences[projectName].ToList(), reference,
                        projectName + " 不得引用未授权工程 " + reference);
                }
            }

            CollectionAssert.AreEquivalent(allowedReferences.Keys.ToList(), referencesByProject.Keys.ToList(),
                "生产工程集合与已登记架构边界不一致。");
            CollectionAssert.DoesNotContain(referencesByProject["Veyora.Studio.Wpf"], "Veyora.Station6418.Domain");
            CollectionAssert.DoesNotContain(referencesByProject["Veyora.Mcp"], "Veyora.Station6418.Domain");
            CollectionAssert.Contains(referencesByProject["Veyora.Studio.Wpf"], "Veyora.Platform");
            CollectionAssert.Contains(referencesByProject["Veyora.Mcp"], "Veyora.Platform");
            CollectionAssert.AreEquivalent(new[] { "Veyora.Core", "Veyora.Halcon", "Veyora.Flow", "Veyora.Devices" },
                referencesByProject["Veyora.Platform"], "Platform 只允许依赖纯 C# 引擎与设备层。");

            string platformProject = File.ReadAllText(Path.Combine(src, "Veyora.Platform", "Veyora.Platform.csproj"));
            Assert.IsFalse(platformProject.Contains("UseWPF"), "Platform 不得启用 WPF。");
            Assert.IsFalse(platformProject.Contains("PackageReference"), "Platform 不得引入第三方包。");
            Assert.IsFalse(platformProject.Contains("Station6418"), "Platform 不得引用 6418 领域。");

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

                bool inPlatform = file.IndexOf(@"\Veyora.Platform\", StringComparison.OrdinalIgnoreCase) >= 0;
                if (inPlatform)
                {
                    foreach (string forbidden in new[] { "6418", "ScrewResult", "System.Windows", "PresentationFramework", "WindowsBase", "UseWPF" })
                    {
                        Assert.IsFalse(source.Contains(forbidden), "Platform 不得出现工站/界面耦合：" + file + " " + forbidden);
                    }
                }

                bool inStudioOrMcp = file.IndexOf(@"\Veyora.Studio.Wpf\", StringComparison.OrdinalIgnoreCase) >= 0
                    || file.IndexOf(@"\Veyora.Mcp\", StringComparison.OrdinalIgnoreCase) >= 0;
                if (inStudioOrMcp)
                {
                    Assert.IsFalse(source.Contains("Veyora.Station6418"), "Studio/Mcp 不得强依赖 6418 领域：" + file);
                }
            }
        }

        [TestMethod]
        public void AllOperatorKindsPreserveParametersAndCalibrationReferences()
        {
            var flow = new ProjectFlow<StationData> { Name = "十算子" };
            var project = new ProjectDocument<StationData>();
            project.Flows.Add(flow);
            foreach (string toolTypeId in new[]
            {
                ToolTypeIds.Camera, ToolTypeIds.Matching, ToolTypeIds.PositionCorrection, ToolTypeIds.MeasureCircle,
                ToolTypeIds.BuildPp, ToolTypeIds.CreateROI, ToolTypeIds.LumaCheck, "ScrewResult", ToolTypeIds.MeasureCalib, ToolTypeIds.CalibCoord
            })
            {
                flow.Nodes.Add(new ProjectNode
                {
                    Name = toolTypeId,
                    ToolTypeId = toolTypeId,
                    CalibrationRef = "A面",
                    Parameters = new JObject { ["source"] = "图像采集0:Image", ["matrix"] = new JArray(1.25, 0, -3.5) }
                });
            }
            var copy = ProjectJson.Read<StationData>(ProjectJson.Write(project)).Flows.Single();
            Assert.AreEqual(10, copy.Nodes.Count);
            for (int i = 0; i < 10; i++)
            {
                Assert.AreEqual(flow.Nodes[i].ToolTypeId, copy.Nodes[i].ToolTypeId);
                Assert.AreEqual("A面", copy.Nodes[i].CalibrationRef);
                Assert.IsTrue(JToken.DeepEquals(flow.Nodes[i].Parameters, copy.Nodes[i].Parameters));
            }
        }

        [TestMethod]
        public void VersionsAreStrict()
        {
            foreach (string value in new[] { "{}", "{\"schemaVersion\":3}", "{\"schemaVersion\":\"1\"}", "{\"schemaVersion\":1.0}", "{\"schemaVersion\":2}" })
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
