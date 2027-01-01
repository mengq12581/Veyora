using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Tests.Platform;

namespace Veyora.Tests.PreB1
{
    /// <summary>
    /// Pre-B1：studio.layout 布局与视口数据边界按节点 ID 保留，未知扩展与未知字段不丢失，不实现 UI。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class StudioLayoutBoundaryTests
    {
        [TestMethod]
        public void LayoutAndViewport_PersistByNodeId_AcrossRenameMoveSaveReopen()
        {
            ProjectDocument<JObject> document = BuildUpgradedDocument();
            ProjectFlow<JObject> flow = document.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            ProjectNode source = byName["源"];
            ProjectNode compute = byName["计算"];

            StudioLayoutService.SetNodeLayout(document, flow, source.Id, 12.5, 34.25, false);
            StudioLayoutService.SetNodeLayout(document, flow, compute.Id, -40.0, 90.5, true);
            StudioLayoutService.SetViewport(document, flow, -15.5, 22.75, 0.8);

            JObject layoutRoot = (JObject)document.Extensions[StudioLayoutService.ExtensionKey];
            Assert.AreEqual(1, (int)layoutRoot["version"]);
            Assert.IsNotNull(layoutRoot["flows"][flow.Name]["nodes"][source.Id]);
            Assert.AreEqual(12.5, (double)layoutRoot["flows"][flow.Name]["nodes"][source.Id]["x"]);
            Assert.AreEqual(34.25, (double)layoutRoot["flows"][flow.Name]["nodes"][source.Id]["y"]);
            Assert.AreEqual(false, (bool)layoutRoot["flows"][flow.Name]["nodes"][source.Id]["collapsed"]);
            Assert.AreEqual(-15.5, (double)layoutRoot["flows"][flow.Name]["viewport"]["offsetX"]);
            Assert.AreEqual(22.75, (double)layoutRoot["flows"][flow.Name]["viewport"]["offsetY"]);
            Assert.AreEqual(0.8, (double)layoutRoot["flows"][flow.Name]["viewport"]["zoom"]);

            // 改名 + 移动（嵌套到循环体）不改变 ID，也不改变布局与视口。
            NodeReferenceService.RenameNode(flow, source.Id, "新源");
            flow.Nodes.Remove(source);
            var loop = new LoopBlockNode
            {
                Id = "n_0100",
                ToolTypeId = ToolTypeIds.Loop,
                Name = "移动容器",
                Parameters = new JObject { ["mForMode"] = 0, ["mStarStr"] = "1", ["mOverStr"] = "1" }
            };
            loop.Body.Add(source);
            flow.Nodes.Add(loop);
            FlowNodeIdentity.Attach(flow);

            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, flow.Name, source.Id, out NodeLayoutEntry moved));
            Assert.AreEqual(12.5, moved.X);
            Assert.AreEqual(34.25, moved.Y);

            string json = ProjectJson.Write(document);
            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(json);
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, flow.Name, source.Id, out NodeLayoutEntry reopenedSource));
            Assert.AreEqual(12.5, reopenedSource.X);
            Assert.AreEqual(34.25, reopenedSource.Y);
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened, flow.Name, compute.Id, out NodeLayoutEntry reopenedCompute));
            Assert.AreEqual(90.5, reopenedCompute.Y);
            Assert.IsTrue(reopenedCompute.Collapsed);
            Assert.IsTrue(StudioLayoutService.TryGetViewport(reopened, flow.Name, out ViewportLayoutEntry reopenedViewport));
            Assert.AreEqual(-15.5, reopenedViewport.OffsetX);
            Assert.AreEqual(22.75, reopenedViewport.OffsetY);
            Assert.AreEqual(0.8, reopenedViewport.Zoom);
            Assert.AreEqual(json, ProjectJson.Write(reopened));

            // 复制生成的新节点没有布局条目。
            NodeCopyResult copied = NodeReferenceService.CopyNode(flow, compute.Id);
            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(document, flow.Name, copied.Node.Id, out _));
        }

        [TestMethod]
        public void LayoutOperations_PreserveUnknownExtensionsAndUnknownFields()
        {
            ProjectDocument<JObject> document = BuildUpgradedDocument();
            ProjectFlow<JObject> flow = document.Flows.Single();
            Dictionary<string, ProjectNode> byName = FlowNodeIdentity.WalkNodes(flow.Nodes).ToDictionary(node => node.Name);
            ProjectNode source = byName["源"];
            ProjectNode compute = byName["计算"];

            document.Extensions["future.plugin"] = new JObject
            {
                ["enabled"] = true,
                ["payload"] = new JArray(1, 2, 3)
            };
            var layout = new JObject
            {
                ["version"] = 1,
                ["customRootField"] = "保留根字段",
                ["flows"] = new JObject
                {
                    [flow.Name] = new JObject
                    {
                        ["customFlowField"] = new JObject { ["a"] = 1 },
                        ["viewport"] = new JObject
                        {
                            ["offsetX"] = 1.0,
                            ["offsetY"] = 2.0,
                            ["zoom"] = 1.0,
                            ["customViewportField"] = "保留视口字段"
                        },
                        ["nodes"] = new JObject
                        {
                            [source.Id] = new JObject
                            {
                                ["x"] = 10.0,
                                ["y"] = 20.0,
                                ["collapsed"] = false,
                                ["customNodeField"] = "保留节点字段"
                            }
                        }
                    }
                }
            };
            document.Extensions[StudioLayoutService.ExtensionKey] = layout;

            StudioLayoutService.SetNodeLayout(document, flow, source.Id, 11.0, 21.0, true);
            StudioLayoutService.SetNodeLayout(document, flow, compute.Id, 30.0, 40.0);
            StudioLayoutService.SetViewport(document, flow, 3.0, 4.0, 2.0);

            JToken storedLayout = document.Extensions[StudioLayoutService.ExtensionKey];
            Assert.AreEqual("保留根字段", (string)storedLayout["customRootField"]);
            Assert.IsNotNull(storedLayout["flows"][flow.Name]["customFlowField"]);
            Assert.AreEqual("保留视口字段", (string)storedLayout["flows"][flow.Name]["viewport"]["customViewportField"]);
            Assert.AreEqual("保留节点字段", (string)storedLayout["flows"][flow.Name]["nodes"][source.Id]["customNodeField"]);
            Assert.AreEqual(11.0, (double)storedLayout["flows"][flow.Name]["nodes"][source.Id]["x"]);
            Assert.AreEqual(true, (bool)storedLayout["flows"][flow.Name]["nodes"][source.Id]["collapsed"]);
            Assert.IsTrue(JToken.DeepEquals(document.Extensions["future.plugin"], new JObject
            {
                ["enabled"] = true,
                ["payload"] = new JArray(1, 2, 3)
            }));

            ProjectDocument<JObject> reopened = ProjectJson.Read<JObject>(ProjectJson.Write(document));
            Assert.IsTrue(JToken.DeepEquals(document.Extensions["future.plugin"], reopened.Extensions["future.plugin"]));
            Assert.AreEqual("保留根字段", (string)reopened.Extensions[StudioLayoutService.ExtensionKey]["customRootField"]);
            Assert.AreEqual("保留节点字段",
                (string)reopened.Extensions[StudioLayoutService.ExtensionKey]["flows"][flow.Name]["nodes"][source.Id]["customNodeField"]);

            // 删除节点只移除目标布局，保留其他节点/视口/未知字段。
            NodeDeleteResult delete = NodeReferenceService.DeleteNode(reopened, reopened.Flows.Single(), source.Id);
            CollectionAssert.Contains(delete.RemovedLayoutNodes.ToList(), source.Id);
            JToken afterDelete = reopened.Extensions[StudioLayoutService.ExtensionKey];
            Assert.IsNull(afterDelete["flows"][flow.Name]["nodes"][source.Id]);
            Assert.IsNotNull(afterDelete["flows"][flow.Name]["nodes"][compute.Id]);
            Assert.AreEqual(2.0, (double)afterDelete["flows"][flow.Name]["viewport"]["zoom"]);
            Assert.AreEqual("保留根字段", (string)afterDelete["customRootField"]);
            Assert.IsTrue(JToken.DeepEquals(reopened.Extensions["future.plugin"], new JObject
            {
                ["enabled"] = true,
                ["payload"] = new JArray(1, 2, 3)
            }));
        }

        [TestMethod]
        public void LayoutAndViewport_ValidateNumericBoundaries_andLegacyNameKeysMigrateOnUpgrade()
        {
            ProjectDocument<JObject> document = BuildUpgradedDocument();
            ProjectFlow<JObject> flow = document.Flows.Single();
            ProjectNode source = flow.Nodes[0];
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => StudioLayoutService.SetNodeLayout(document, flow, source.Id, double.NaN, 0.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => StudioLayoutService.SetNodeLayout(document, flow, source.Id, 0.0, double.PositiveInfinity));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => StudioLayoutService.SetViewport(document, flow, 0.0, 0.0, 0.0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => StudioLayoutService.SetViewport(document, flow, 0.0, 0.0, -1.0));
            Assert.ThrowsException<ArgumentException>(
                () => StudioLayoutService.SetNodeLayout(document, flow, "n_9999", 0.0, 0.0));
            Assert.IsFalse(document.Extensions.ContainsKey(StudioLayoutService.ExtensionKey));

            // 旧工程布局若按名称建键，升级时转为 ID；未匹配键保留不静默丢弃。
            var legacyFlow = new ProjectFlow<JObject> { Name = "旧布局流程" };
            legacyFlow.Nodes.Add(new ProjectNode { ToolTypeId = ToolTypeIds.Camera, Name = "采集0", Parameters = new JObject() });
            legacyFlow.Nodes.Add(new ProjectNode { ToolTypeId = ToolTypeIds.Delay, Name = "延时0", Parameters = new JObject() });
            var legacyDoc = new ProjectDocument<JObject>
            {
                Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    [StudioLayoutService.ExtensionKey] = new JObject
                    {
                        ["version"] = 1,
                        ["flows"] = new JObject
                        {
                            ["旧布局流程"] = new JObject
                            {
                                ["viewport"] = new JObject { ["offsetX"] = 7.0, ["offsetY"] = 8.0, ["zoom"] = 1.25 },
                                ["nodes"] = new JObject
                                {
                                    ["采集0"] = new JObject { ["x"] = 50.0, ["y"] = 60.0, ["collapsed"] = true },
                                    ["已删除节点"] = new JObject { ["x"] = 1.0, ["y"] = 2.0 }
                                }
                            }
                        }
                    }
                }
            };
            legacyDoc.Flows.Add(legacyFlow);
            ProjectDocument<JObject> parsed = ProjectJson.Read<JObject>(ProjectJson.Write(legacyDoc));
            ProjectIdentityMigration.Upgrade(parsed);
            ProjectFlow<JObject> upgradedFlow = parsed.Flows.Single();
            ProjectNode camera = upgradedFlow.Nodes[0];
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(parsed, upgradedFlow.Name, camera.Id, out NodeLayoutEntry migrated));
            Assert.AreEqual(50.0, migrated.X);
            Assert.AreEqual(60.0, migrated.Y);
            Assert.IsTrue(migrated.Collapsed);
            JObject nodes = (JObject)parsed.Extensions[StudioLayoutService.ExtensionKey]["flows"][upgradedFlow.Name]["nodes"];
            Assert.IsNotNull(nodes["已删除节点"], "未匹配布局键保留，不静默丢弃或错绑");
            Assert.IsTrue(StudioLayoutService.TryGetViewport(parsed, upgradedFlow.Name, out ViewportLayoutEntry viewport));
            Assert.AreEqual(1.25, viewport.Zoom);
        }

        private static ProjectDocument<JObject> BuildUpgradedDocument()
        {
            var flow = new ProjectFlow<JObject> { Name = "布局流程" };
            flow.Nodes.Add(new ProjectNode { ToolTypeId = ToolTypeIds.Camera, Name = "源", Parameters = new JObject { ["mImageSource"] = "指定图像" } });
            flow.Nodes.Add(new ProjectNode { ToolTypeId = ToolTypeIds.DataCompute, Name = "计算", Parameters = new JObject { ["expression"] = "源:Width + 1" } });
            var document = new ProjectDocument<JObject>
            {
                Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
                {
                    ["existing.extension"] = new JObject { ["keep"] = true }
                }
            };
            document.Flows.Add(flow);
            ProjectDocument<JObject> parsed = ProjectJson.Read<JObject>(ProjectJson.Write(document));
            ProjectIdentityMigration.Upgrade(parsed);
            return parsed;
        }
    }
}
