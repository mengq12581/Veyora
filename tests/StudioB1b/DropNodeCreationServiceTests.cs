using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Platform.Projects;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.B1c.DropTests
{
    /// <summary>
    /// 工具卡拖入节点创建服务纯逻辑测试：真实平台目录默认参数、永久 ID、studio.layout 按 ID 布局、
    /// 只读保护 / 非 v3 / 当前流程归属 / 未知工具 / 画布外与无效几何校验，以及失败零污染回滚与 .VY 持久化。
    /// </summary>
    [TestClass]
    public sealed class DropNodeCreationServiceTests
    {
        private static readonly Lazy<IReadOnlyList<VisionToolDescriptor>> RealCatalog =
            new Lazy<IReadOnlyList<VisionToolDescriptor>>(DropTestEnv.LoadRealCatalog);

        [TestMethod]
        public void RealCatalog_Contains15BuiltInTools_AndNo6418ScrewResult()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);

            Assert.AreEqual(15, service.ToolCount);
            CollectionAssert.AreEquivalent(
                ToolTypeIds.BuiltInToolIds.ToList(),
                RealCatalog.Value.Select(descriptor => descriptor.ToolTypeId).ToList());
            Assert.IsFalse(RealCatalog.Value.Any(descriptor => descriptor.ToolTypeId == "ScrewResult"), "Studio 不装配 6418 专用工具");
            VisionToolDescriptor ignored;
            Assert.IsFalse(service.TryGetDescriptor("ScrewResult", out ignored));
        }

        [TestMethod]
        public void CreateNode_AllRealCatalogTools_UsesDefaultsPermanentIdLayoutAndRoundTripsJson()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            foreach (VisionToolDescriptor descriptor in RealCatalog.Value)
            {
                ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
                ProjectFlow<JObject> flow = document.Flows[0];

                ToolDropResult result = service.CreateNode(
                    DropTestEnv.WrapEditable(document),
                    flow,
                    descriptor.ToolTypeId,
                    DropTestEnv.SurfaceAt(400.0, 300.0));

                Assert.IsTrue(result.IsCreated, descriptor.ToolTypeId + " 应创建成功：" + result.ErrorCode + " " + result.ErrorMessage);
                Assert.AreEqual(ToolDropStatus.Created, result.Status);

                ProjectNode node = result.Node;
                Assert.IsNotNull(node);
                Assert.AreEqual(1, flow.Nodes.Count);
                Assert.AreSame(node, flow.Nodes[0]);
                Assert.AreSame(node, document.Flows[0].Nodes[0]);
                Assert.AreEqual("n_0001", node.Id);
                Assert.IsTrue(NodeIds.IsValid(node.Id));
                Assert.AreEqual(descriptor.ToolTypeId, node.ToolTypeId);
                Assert.AreEqual(descriptor.DisplayName + "1", node.Name);
                Assert.IsTrue(node.IsEnabled);
                Assert.IsNull(node.ModelPath);
                Assert.IsNull(node.CalibrationRef);
                Assert.IsTrue(JToken.DeepEquals(descriptor.CreateDefaultParameters(), node.Parameters),
                    descriptor.ToolTypeId + " 节点参数必须等于真实目录默认模板");

                if (descriptor.ToolTypeId == ToolTypeIds.Condition)
                {
                    Assert.IsInstanceOfType(node, typeof(ConditionBlockNode));
                    Assert.AreEqual(0, ((ConditionBlockNode)node).Then.Count);
                    Assert.AreEqual(0, ((ConditionBlockNode)node).Else.Count);
                }
                else if (descriptor.ToolTypeId == ToolTypeIds.Loop)
                {
                    Assert.IsInstanceOfType(node, typeof(LoopBlockNode));
                    Assert.AreEqual(0, ((LoopBlockNode)node).Body.Count);
                }
                else
                {
                    Assert.AreEqual(typeof(ProjectNode), node.GetType(), "普通工具节点必须是 ProjectNode，不得误建为控制流专用类型");
                }

                Assert.AreEqual("n_0001", result.NodeId);
                Assert.AreEqual(node.Name, result.NodeName);
                Assert.AreEqual(descriptor.ToolTypeId, result.ToolTypeId);
                Assert.AreSame(descriptor, result.Descriptor);
                Assert.AreSame(flow, result.Flow);
                Assert.AreEqual("流程1", result.FlowName);
                Assert.AreEqual(400.0, result.WorldX, 1e-9);
                Assert.AreEqual(300.0, result.WorldY, 1e-9);
                Assert.AreEqual(303.0, result.NodeX, 1e-9, "节点左上角 = 指针世界坐标 - (97,23)");
                Assert.AreEqual(277.0, result.NodeY, 1e-9);

                NodeLayoutEntry layout;
                Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "流程1", node.Id, out layout));
                Assert.AreEqual(303.0, layout.X, 1e-9);
                Assert.AreEqual(277.0, layout.Y, 1e-9);
                Assert.IsFalse(layout.Collapsed);
                Assert.AreEqual(1, document.Extensions.Count, "仅写入 studio.layout，不新增其他扩展键");

                string json = ProjectJson.Write(document);
                Assert.IsFalse(string.IsNullOrWhiteSpace(json));
                StringAssert.Contains(json, "\"id\": \"n_0001\"");
                StringAssert.Contains(json, "\"schemaVersion\": 3");
                StringAssert.Contains(json, "\"studio.layout\"");

                ProjectDocument<JObject> reread = ProjectJson.Read<JObject>(json);
                Assert.AreEqual(1, reread.Flows[0].Nodes.Count);
                ProjectNode rereadNode = reread.Flows[0].Nodes[0];
                Assert.AreEqual("n_0001", rereadNode.Id);
                Assert.AreEqual(descriptor.DisplayName + "1", rereadNode.Name);
                Assert.IsTrue(JToken.DeepEquals(descriptor.CreateDefaultParameters(), rereadNode.Parameters));
                if (descriptor.ToolTypeId == ToolTypeIds.Condition)
                {
                    Assert.IsInstanceOfType(rereadNode, typeof(ConditionBlockNode));
                }
                else if (descriptor.ToolTypeId == ToolTypeIds.Loop)
                {
                    Assert.IsInstanceOfType(rereadNode, typeof(LoopBlockNode));
                }
            }
        }

        [TestMethod]
        public void CreateNode_RepeatedDrops_AllocateSequentialIdsAndNames_WithIndependentLayouts()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            ToolDropResult first = service.CreateNode(session, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(200.0, 150.0));
            ToolDropResult second = service.CreateNode(session, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(600.0, 450.0));

            Assert.IsTrue(first.IsCreated && second.IsCreated);
            Assert.AreEqual("n_0001", first.NodeId);
            Assert.AreEqual("n_0002", second.NodeId);
            Assert.AreEqual("模板匹配1", first.NodeName);
            Assert.AreEqual("模板匹配2", second.NodeName);
            Assert.AreEqual(2, flow.Nodes.Count);
            Assert.AreSame(first.Node, flow.Nodes[0]);
            Assert.AreSame(second.Node, flow.Nodes[1]);

            NodeLayoutEntry firstLayout;
            NodeLayoutEntry secondLayout;
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "流程1", "n_0001", out firstLayout));
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "流程1", "n_0002", out secondLayout));
            Assert.AreEqual(103.0, firstLayout.X, 1e-9);
            Assert.AreEqual(127.0, firstLayout.Y, 1e-9);
            Assert.AreEqual(503.0, secondLayout.X, 1e-9);
            Assert.AreEqual(427.0, secondLayout.Y, 1e-9);
            ProjectJson.Write(document);
        }

        [TestMethod]
        public void CreateNode_AvoidsReservedIdsAcrossDocument_AndExistingNamesInFlowIncludingNested()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document("流程1");
            ProjectFlow<JObject> flow1 = document.Flows[0];
            flow1.Nodes.Add(new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Matching,
                Name = "模板匹配1",
                Parameters = new JObject()
            });
            var condition = new ConditionBlockNode
            {
                Id = "n_0009",
                Name = "条件1",
                Parameters = new JObject()
            };
            condition.Then.Add(new ProjectNode
            {
                Id = "n_0010",
                ToolTypeId = ToolTypeIds.Delay,
                Name = "模板匹配2",
                Parameters = new JObject()
            });
            flow1.Nodes.Add(condition);

            var flow2 = new ProjectFlow<JObject> { Name = "流程2" };
            flow2.Nodes.Add(new ProjectNode
            {
                Id = "n_0002",
                ToolTypeId = ToolTypeIds.Delay,
                Name = "模板匹配3",
                Parameters = new JObject()
            });
            document.Flows.Add(flow2);

            ToolDropResult result = service.CreateNode(
                DropTestEnv.WrapEditable(document),
                flow1,
                ToolTypeIds.Matching,
                DropTestEnv.SurfaceAt(400.0, 300.0));

            Assert.IsTrue(result.IsCreated, result.ErrorCode + " " + result.ErrorMessage);
            Assert.AreEqual("n_0003", result.NodeId, "全工程已占 ID n_0001/n_0002 必须跳过（含其他流程）");
            Assert.AreEqual("模板匹配3", result.NodeName, "显示名只在流程内唯一：顶层 模板匹配1 与嵌套 模板匹配2 已占用，跨流程同名不参与本流程避让");
            ProjectJson.Write(document);
        }

        [TestMethod]
        public void CreateNode_AvoidsDisplayNameCollidingWithNodeIdInFlow()
        {
            var custom = DropTestEnv.CustomDescriptor("Camera", "Camera", null);
            var service = new ToolNodeCreationService(new[] { custom });
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            flow.Nodes.Add(new ProjectNode
            {
                Id = "Camera1",
                ToolTypeId = ToolTypeIds.Delay,
                Name = "占位节点",
                Parameters = new JObject()
            });

            ToolDropResult result = service.CreateNode(
                DropTestEnv.WrapEditable(document),
                flow,
                "Camera",
                DropTestEnv.SurfaceAt(400.0, 300.0));

            Assert.IsTrue(result.IsCreated, result.ErrorCode + " " + result.ErrorMessage);
            Assert.AreEqual("n_0001", result.NodeId);
            Assert.AreEqual("Camera2", result.NodeName, "候选显示名 Camera1 与流程内节点 ID 冲突，必须递增避让");
            ProjectJson.Write(document);
        }

        [TestMethod]
        public void CreateNode_DoesNotCreateAutoLinks_OrModifyExistingNodes()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            var camera = new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集1",
                Parameters = new JObject { ["mImageSource"] = "指定图像", ["mImagePath"] = "images/01.png" }
            };
            var matching = new ProjectNode
            {
                Id = "n_0002",
                ToolTypeId = ToolTypeIds.Matching,
                Name = "模板匹配1",
                Parameters = new JObject { ["mImages"] = "@n_0001:Image", ["mMinScore"] = 0.75 }
            };
            flow.Nodes.Add(camera);
            flow.Nodes.Add(matching);
            JToken cameraBefore = camera.Parameters.DeepClone();
            JToken matchingBefore = matching.Parameters.DeepClone();

            ToolDropResult result = service.CreateNode(
                DropTestEnv.WrapEditable(document),
                flow,
                ToolTypeIds.MeasureCircle,
                DropTestEnv.SurfaceAt(350.0, 260.0));

            Assert.IsTrue(result.IsCreated, result.ErrorCode + " " + result.ErrorMessage);
            Assert.AreEqual(3, flow.Nodes.Count);
            Assert.AreSame(result.Node, flow.Nodes[2], "新节点追加到当前流程末尾，保持既有节点顺序");
            Assert.IsTrue(JToken.DeepEquals(cameraBefore, camera.Parameters), "既有节点参数与引用必须原样保留");
            Assert.IsTrue(JToken.DeepEquals(matchingBefore, matching.Parameters), "不得自动写入上游链接/自动连线");
            Assert.IsFalse(result.Node.Parameters.ToString().Contains("@n_0001"), "新节点默认参数不得被自动填入链接");
            Assert.IsFalse(result.Node.Parameters.ToString().Contains("@n_0002"));
            Assert.AreEqual("图像采集1", camera.Name);
            Assert.AreEqual("模板匹配1", matching.Name);
            ProjectJson.Write(document);
        }

        [TestMethod]
        public void CreateNode_DefaultParametersAreIsolatedPerNode_AndFromCatalogTemplate()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);
            VisionToolDescriptor matchingDescriptor = RealCatalog.Value.Single(descriptor => descriptor.ToolTypeId == ToolTypeIds.Matching);

            ToolDropResult first = service.CreateNode(session, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(200.0, 150.0));
            ToolDropResult second = service.CreateNode(session, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(300.0, 250.0));
            Assert.IsTrue(first.IsCreated && second.IsCreated);

            first.Node.Parameters["mMinScore"] = 0.99;
            Assert.AreEqual(0.6, second.Node.Parameters.Value<double>("mMinScore"), 1e-12, "修改一个节点参数不得污染另一个节点");
            Assert.AreEqual(0.6, matchingDescriptor.CreateDefaultParameters().Value<double>("mMinScore"), 1e-12, "修改节点参数不得污染目录模板");
        }

        [TestMethod]
        public void CreateNode_RejectsReadOnlyProtected_WithCodeAndReason_WithoutMutation()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            flow.Nodes.Add(new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集1",
                Parameters = new JObject()
            });
            string before = ProjectJson.Write(document);
            StudioProjectSessionData protectedSession = DropTestEnv.WrapProtected(document, "含未安装 6418 扩展数据");

            ToolDropResult result = service.CreateNode(protectedSession, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(400.0, 300.0));

            Assert.IsTrue(result.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.ReadOnlyProtected, result.ErrorCode);
            StringAssert.Contains(result.ErrorMessage, "只读保护");
            StringAssert.Contains(result.ErrorMessage, "含未安装 6418 扩展数据");
            Assert.IsNull(result.Node);
            Assert.AreEqual(1, flow.Nodes.Count);
            Assert.AreEqual(before, ProjectJson.Write(document), "只读保护拒绝后文档必须逐字节不变");
        }

        [TestMethod]
        public void CreateNode_RejectsLegacyProtectedProject_WithReadOnlyCodeFirst()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            var legacy = new ProjectDocument<JObject> { SchemaVersion = ProjectJson.CurrentSchemaVersion };
            var flow = new ProjectFlow<JObject> { Name = "旧流程" };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = "ScrewResult",
                Name = "锁付判定0",
                Parameters = new JObject()
            });
            legacy.Flows.Add(flow);
            StudioProjectSessionData protectedLegacy = DropTestEnv.WrapProtected(legacy, "含未识别工具 ScrewResult", 2);

            ToolDropResult result = service.CreateNode(protectedLegacy, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(400.0, 300.0));

            Assert.IsTrue(result.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.ReadOnlyProtected, result.ErrorCode, "只读保护优先于 schema 校验并禁止升级/编辑");
            Assert.AreEqual(1, flow.Nodes.Count);
            Assert.IsNull(legacy.Extensions);
        }

        [TestMethod]
        public void CreateNode_RejectsLegacyV2Unprotected_WithSchemaUnsupported_WithoutMutation()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            var legacy = new ProjectDocument<JObject> { SchemaVersion = ProjectJson.CurrentSchemaVersion };
            var flow = new ProjectFlow<JObject> { Name = "旧流程" };
            legacy.Flows.Add(flow);
            StudioProjectSessionData session = new StudioProjectSessionData(legacy, StudioProjectOrigin.New, null, null, 2);

            ToolDropResult result = service.CreateNode(session, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(400.0, 300.0));

            Assert.IsTrue(result.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.SchemaUnsupported, result.ErrorCode);
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.IsNull(legacy.Extensions);
        }

        [TestMethod]
        public void CreateNode_RejectsNoProject_NoCurrentFlow_AndForeignFlow()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            ToolDropResult noProject = service.CreateNode(null, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(400.0, 300.0));
            Assert.IsTrue(noProject.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.NoProject, noProject.ErrorCode);
            Assert.AreEqual(0, flow.Nodes.Count);

            ToolDropResult noFlow = service.CreateNode(session, null, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(400.0, 300.0));
            Assert.IsTrue(noFlow.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.NoCurrentFlow, noFlow.ErrorCode);
            Assert.AreEqual(0, flow.Nodes.Count);

            // 用加法显式构造外部文档流程对象，确保不可能与 session.Document 同引用。
            ProjectDocument<JObject> foreignDocument = DropTestEnv.CreateV3Document("外部流程");
            ProjectFlow<JObject> foreignFlow = foreignDocument.Flows[0];
            ToolDropResult foreign = service.CreateNode(session, foreignFlow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(400.0, 300.0));
            Assert.IsTrue(foreign.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.FlowNotCurrent, foreign.ErrorCode);
            Assert.AreEqual(0, foreignFlow.Nodes.Count, "拒绝时绝不能写入非当前流程");
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.IsNull(document.Extensions);
        }

        [TestMethod]
        public void CreateNode_RejectsUnknownTool_AndInvalidToolName()
        {
            var service = new ToolNodeCreationService(
                RealCatalog.Value.Concat(new[] { DropTestEnv.CustomDescriptor("BadNameTool", "@非法名称", null) }));
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            foreach (string badTool in new[] { "ScrewResult", "NotARealTool", "matching", string.Empty, null })
            {
                ToolDropResult unknown = service.CreateNode(session, flow, badTool, DropTestEnv.SurfaceAt(400.0, 300.0));
                Assert.IsTrue(unknown.IsRejected, "未知工具应被拒绝：" + (badTool ?? "(null)"));
                Assert.AreEqual(ToolDropErrorCodes.UnknownTool, unknown.ErrorCode);
            }

            ToolDropResult invalidName = service.CreateNode(session, flow, "BadNameTool", DropTestEnv.SurfaceAt(400.0, 300.0));
            Assert.IsTrue(invalidName.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.ToolNameInvalid, invalidName.ErrorCode);
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.IsNull(document.Extensions);
        }

        [TestMethod]
        public void CreateNode_OutsideCanvas_ReturnsCancelled_WithoutTouchingDocumentOrRequiringProject()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            ToolDropResult leftOutside = service.CreateNode(session, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(-5.0, 300.0));
            ToolDropResult bottomOutside = service.CreateNode(session, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(400.0, 600.5));
            ToolDropResult outsideWithoutProject = service.CreateNode(null, null, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(900.0, 300.0));

            Assert.IsTrue(leftOutside.IsCancelled);
            Assert.AreEqual(ToolDragCancelReason.OutsideCanvas, leftOutside.CancelReason);
            Assert.AreEqual(string.Empty, leftOutside.ErrorCode);
            Assert.IsTrue(bottomOutside.IsCancelled);
            Assert.AreEqual(ToolDragCancelReason.OutsideCanvas, bottomOutside.CancelReason);
            Assert.IsTrue(outsideWithoutProject.IsCancelled, "画布外释放优先按取消处理，不要求已打开工程");
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.IsNull(document.Extensions);
        }

        [TestMethod]
        public void CreateNode_InvalidSurface_ReturnsRejectedInvalidPosition_WithoutMutation()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            DropSurface[] invalidSurfaces =
            {
                new DropSurface(double.NaN, 100.0, 800.0, 600.0, 0.0, 0.0, 1.0),
                new DropSurface(100.0, 100.0, 0.0, 600.0, 0.0, 0.0, 1.0),
                new DropSurface(100.0, 100.0, 800.0, 600.0, 0.0, 0.0, 0.0)
            };
            foreach (DropSurface surface in invalidSurfaces)
            {
                ToolDropResult result = service.CreateNode(session, flow, ToolTypeIds.Matching, surface);
                Assert.IsTrue(result.IsRejected);
                Assert.AreEqual(ToolDropErrorCodes.InvalidPosition, result.ErrorCode);
            }

            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.IsNull(document.Extensions);
        }

        [TestMethod]
        public void CreateNode_LayoutFailure_RollsBackNodeAndRestoresExtensionsExactly()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            flow.Nodes.Add(new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集1",
                Parameters = new JObject { ["mImageSource"] = "指定图像" }
            });
            var malformedLayout = new JObject
            {
                ["version"] = 2,
                ["flows"] = new JObject()
            };
            var otherExtension = new JObject { ["keep"] = "原样保留" };
            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [StudioLayoutService.ExtensionKey] = malformedLayout,
                ["custom.other"] = otherExtension
            };
            JToken layoutBefore = malformedLayout.DeepClone();
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            ToolDropResult result = service.CreateNode(session, flow, ToolTypeIds.Matching, DropTestEnv.SurfaceAt(400.0, 300.0));

            Assert.IsTrue(result.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.LayoutInvalid, result.ErrorCode);
            StringAssert.Contains(result.ErrorMessage, "回滚");
            Assert.AreEqual(1, flow.Nodes.Count, "布局写入失败必须撤销本次追加的节点");
            Assert.AreEqual("n_0001", flow.Nodes[0].Id);
            Assert.IsTrue(JToken.DeepEquals(layoutBefore, document.Extensions[StudioLayoutService.ExtensionKey]),
                "失败后 studio.layout 必须恢复为创建前快照");
            Assert.AreSame(otherExtension, document.Extensions["custom.other"], "其他扩展键不得被改动");
        }

        [TestMethod]
        public void CreateNode_LayoutTokenNotObject_RollsBackNodeAndKeepsOriginalToken()
        {
            var service = new ToolNodeCreationService(RealCatalog.Value);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [StudioLayoutService.ExtensionKey] = new JValue("非对象布局")
            };
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            ToolDropResult result = service.CreateNode(session, flow, ToolTypeIds.Delay, DropTestEnv.SurfaceAt(120.0, 90.0));

            Assert.IsTrue(result.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.LayoutInvalid, result.ErrorCode);
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.AreEqual(JTokenType.String, document.Extensions[StudioLayoutService.ExtensionKey].Type);
            Assert.AreEqual("非对象布局", document.Extensions[StudioLayoutService.ExtensionKey].Value<string>());
        }

        [TestMethod]
        public void CreateNode_DefaultParametersFactoryThrows_ReturnsRejected_WithoutMutation()
        {
            VisionToolDescriptor throwing = DropTestEnv.CustomDescriptor(
                "ThrowTool",
                "抛错工具",
                delegate { throw new InvalidOperationException("默认参数工厂故障"); });
            var service = new ToolNodeCreationService(new[] { throwing });
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];

            ToolDropResult result = service.CreateNode(
                DropTestEnv.WrapEditable(document),
                flow,
                "ThrowTool",
                DropTestEnv.SurfaceAt(400.0, 300.0));

            Assert.IsTrue(result.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.DefaultParametersFailed, result.ErrorCode);
            StringAssert.Contains(result.ErrorMessage, "默认参数工厂故障");
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.IsNull(document.Extensions);
        }

        [TestMethod]
        public void CreateNode_WithGatewayNewProject_MarksDirty_AndPersistsThroughVySaveAndReopen()
        {
            string workDirectory = DropTestEnv.CreateTempDirectory("drop-vy");
            string vyPath = Path.Combine(workDirectory, "拖入创建.vy");
            string nodeId;
            ProjectNode createdNode;
            try
            {
                var service = new ToolNodeCreationService(RealCatalog.Value);
                using (var gateway = new StudioProjectSessionGateway(new VyPackageOptions { WorkRootDirectory = Path.Combine(workDirectory, "vy-work-a") }))
                {
                    StudioProjectSessionData session = gateway.CreateNew();
                    Assert.IsFalse(gateway.HasUnsavedChanges(session));
                    ProjectFlow<JObject> flow = session.Document.Flows[0];

                    ToolDropResult result = service.CreateNode(
                        session,
                        flow,
                        ToolTypeIds.DataCompute,
                        DropTestEnv.SurfaceWithViewport(330.0, 210.0, 50.0, -20.0, 1.5));

                    Assert.IsTrue(result.IsCreated, result.ErrorCode + " " + result.ErrorMessage);
                    nodeId = result.NodeId;
                    createdNode = result.Node;
                    Assert.AreEqual(186.66666666666666, result.WorldX, 1e-9);
                    Assert.AreEqual(153.33333333333334, result.WorldY, 1e-9);
                    Assert.AreEqual(186.66666666666666 - 97.0, result.NodeX, 1e-9);
                    Assert.AreEqual(153.33333333333334 - 23.0, result.NodeY, 1e-9);
                    Assert.IsTrue(gateway.HasUnsavedChanges(session), "创建节点后网关必须能识别未保存改动");
                    StudioProjectSessionData saved = gateway.Save(session, vyPath);
                    Assert.IsFalse(gateway.HasUnsavedChanges(saved), "保存成功后脏状态复位");
                }

                using (var reopenedGateway = new StudioProjectSessionGateway(new VyPackageOptions { WorkRootDirectory = Path.Combine(workDirectory, "vy-work-b") }))
                {
                    StudioProjectSessionData reopened = reopenedGateway.Open(vyPath);
                    Assert.AreEqual(StudioProjectOrigin.NativePackage, reopened.Origin);
                    Assert.IsFalse(reopened.IsReadOnlyProtected);
                    Assert.AreEqual(1, reopened.Document.Flows.Count);
                    Assert.AreEqual(1, reopened.Document.Flows[0].Nodes.Count);
                    ProjectNode reopenedNode = reopened.Document.Flows[0].Nodes[0];
                    Assert.AreEqual(nodeId, reopenedNode.Id);
                    Assert.AreEqual("数据计算1", reopenedNode.Name);
                    Assert.AreEqual(ToolTypeIds.DataCompute, reopenedNode.ToolTypeId);
                    Assert.IsTrue(JToken.DeepEquals(createdNode.Parameters, reopenedNode.Parameters));

                    NodeLayoutEntry layout;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(reopened.Document, reopened.Document.Flows[0].Name, nodeId, out layout));
                    Assert.AreEqual(186.66666666666666 - 97.0, layout.X, 1e-9);
                    Assert.AreEqual(153.33333333333334 - 23.0, layout.Y, 1e-9);
                    Assert.IsFalse(layout.Collapsed);
                }
            }
            finally
            {
                DropTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }
    }
}
