using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using Veyora.Flow;
using Veyora.Station6418.Domain;

namespace Veyora.Tests
{
    /// <summary>从可信 RV 重新转换，独立清单只作为断言依据。</summary>
    [TestClass]
    public class Golden
    {
        private static string Baseline => Environment.GetEnvironmentVariable("VEYORA_BASELINE") ??
            Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\..\..\..\..\6418-bot-work\golden-baseline"));

        private static string Output => Path.Combine(Baseline, "..", "tmp", "migration-" + Process.GetCurrentProcess().Id);

        [ClassInitialize]
        public static void ConvertInputs(TestContext context)
        {
            var start = new ProcessStartInfo(typeof(LegacyRvMigrator.TreeBuilder).Assembly.Location,
                $"--input \"{Baseline}\\sandbox\" --output \"{Output}\" --baseline \"{Baseline}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            using (var child = Process.Start(start))
            {
                var error = child.StandardError.ReadToEndAsync();
                if (!child.WaitForExit(60000))
                {
                    child.Kill();
                    Assert.Fail("转换超时");
                }
                Assert.AreEqual(0, child.ExitCode, error.GetAwaiter().GetResult());
            }
        }

        internal static ProjectFlow<StationData> Read(string name)
        {
            string json = File.ReadAllText(Path.Combine(Output, name + ".rvproj.json"));
            var project = ProjectJson.Read<StationData>(json);
            Assert.AreEqual(json, ProjectJson.Write(project), name);
            return project.Flows.Single();
        }

        [DataTestMethod]
        [DataRow("6418-demo", 0)]
        [DataRow("6418-multi", 6)]
        [DataRow("6418-products", 8)]
        [DataRow("6418-双件模拟验收", 54)]
        [DataRow("carrier-54", 27)]
        public void MatchesInventory(string name, int holes)
        {
            var flow = Read(name);
            var inventory = JArray.Parse(File.ReadAllText(Path.Combine(Baseline, "rv-inventory.json")));
            var expected = inventory.Single(item => Path.GetFileNameWithoutExtension((string)item["file"]["path"]) == name)["flows"].Single();
            Assert.AreEqual((string)expected["info"]["Name"], flow.Name);
            var outer = (ConditionBlockNode)flow.Nodes[16];
            var inner = (ConditionBlockNode)outer.Then.Single();
            Assert.AreEqual(0, outer.Else.Count + inner.Then.Count + inner.Else.Count);
            var nodes = flow.Nodes.Take(17).Concat(new ProjectNode[] { inner, null, null }).Concat(flow.Nodes.Skip(17)).ToArray();
            Assert.AreEqual(expected["modules"].Count(), nodes.Length);
            for (int i = 0; i < nodes.Length; i++)
            {
                var module = expected["modules"][i];
                var node = nodes[i];
                if (node == null)
                {
                    Assert.AreEqual("Plugin.IFEnd.IFEndObj", (string)module["type"]);
                    continue;
                }
                Assert.AreEqual((string)module["name"], node.Name);
                Assert.AreEqual((bool)module["Enable"], node.IsEnabled);
                string kind = ((string)module["type"]).Split('.')[1];
                Assert.AreEqual(kind == "MeasCircle" ? "MeasureCircle" : kind == "IF" ? "Condition" : kind, node.ToolTypeId);
                foreach (var field in ((JObject)module["parameters"]).Properties())
                {
                    if (new[] { "Before", "After", "Detail", "mError", "NoFit", "mOffsetX", "mOffsetY", "mOffsetPhi", "ExpectedWidth", "ExpectedHeight" }.Contains(field.Name))
                    {
                        continue;
                    }
                    if (field.Name == "mFilePath" || field.Name == "mImagePath")
                    {
                        CheckPath(field.Value, node.Parameters[field.Name]);
                        continue;
                    }
                    Assert.IsTrue(JToken.DeepEquals(field.Value, node.Parameters[field.Name]), node.Name + "." + field.Name);
                }
                if (node.ToolTypeId == ToolTypeIds.Matching)
                {
                    StringAssert.StartsWith(node.ModelPath, "models/");
                    using (var model = new HShapeModel())
                    {
                        model.ReadShapeModel(Path.Combine(Output, node.ModelPath));
                        Assert.IsTrue(model.IsInitialized());
                    }
                }
            }
            var actual = JObject.Parse(File.ReadAllText(Path.Combine(Output, name + ".rvproj.json")))["Flows"][0]["Station"];
            Assert.IsTrue(JToken.DeepEquals(expected["Settings"], actual["Settings"]));
            CheckRecipe(expected["Recipe"], actual["Recipe"], flow.Station.Recipe);
            Assert.AreEqual(expected["OtherRecipes"].Type, actual["OtherRecipes"].Type);
            Assert.AreEqual(expected["OtherRecipes"].Count(), actual["OtherRecipes"].Count());
            for (int i = 0; i < expected["OtherRecipes"].Count(); i++)
            {
                CheckRecipe(expected["OtherRecipes"][i], actual["OtherRecipes"][i], flow.Station.OtherRecipes[i]);
            }
            Assert.AreEqual(holes, (flow.Station.Recipe?.Points.Count ?? 0) + (flow.Station.OtherRecipes?.Sum(r => r.Points.Count) ?? 0));
        }

        private static void CheckPath(JToken expected, JToken actual)
        {
            Assert.IsFalse(Path.IsPathRooted((string)actual));
            StringAssert.EndsWith(((string)expected).Replace('\\', '/'), "/" + (string)actual);
        }

        private static void CheckRecipe(JToken expected, JToken actual, PartRecipe recipe)
        {
            Assert.AreEqual(expected.Type, actual.Type);
            if (expected.Type == JTokenType.Null)
            {
                return;
            }
            Assert.IsNull(actual["ProductName"]);
            Assert.IsNull(actual["Version"]);
            Assert.AreEqual((string)expected["ProductName"], recipe.ProductName);
            Assert.AreEqual((string)expected["Version"], recipe.Version);
            CheckPath(expected["Manifest"], actual["Manifest"]);
            foreach (string field in new[] { "Product", "Revision", "Enabled", "Limits" })
            {
                Assert.IsTrue(JToken.DeepEquals(expected[field], actual[field]), field);
            }
            Assert.AreEqual(expected["Points"].Count(), actual["Points"].Count());
            for (int i = 0; i < expected["Points"].Count(); i++)
            {
                foreach (string field in new[] { "Face", "Hole", "Color", "PreLimit", "PostLimit", "Rim" })
                {
                    Assert.IsTrue(JToken.DeepEquals(expected["Points"][i][field], actual["Points"][i][field]), $"{i}.{field}");
                }
            }
        }

        [TestMethod]
        public void ProductsPreserveOverridesAndLinks()
        {
            var flow = Golden.Read("6418-products");
            Assert.AreEqual(ScrewColor.Silver, default(ScrewColor));
            Assert.AreEqual(1, (int)ScrewColor.Black);
            Assert.IsTrue(flow.Station.Recipe.IsEnabled);
            Assert.AreEqual(ScrewColor.Silver, flow.Station.Recipe.Points[0].Color);
            Assert.AreEqual(ScrewColor.Black, flow.Station.Recipe.Points[1].Color);
            Assert.AreEqual("SIM-B", flow.Station.Recipe.Product);
            Assert.AreEqual("SIM-A", flow.Station.OtherRecipes.Single().Product);
            Assert.AreEqual(1.5, flow.Station.Recipe.Limits.Pre);
            Assert.IsNull(flow.Station.Recipe.Points[0].PreLimit);
            Assert.AreEqual(3.0, flow.Station.Recipe.Points[1].PreLimit);
            Assert.AreEqual(391.8489, flow.Station.Recipe.Points[0].Rim.CenterColumnPx);
            Assert.AreEqual("点点构建0:Dis", (string)flow.Nodes[16].Parameters["mFuncStr1"]);
        }
    }
}
