using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Editing.Flows;
using Veyora.Studio.Wpf.Services;

namespace Veyora.StudioB1b.FlowIo
{
    /// <summary>
    /// 流程页签管理服务定向测试：重命名（布局键迁移、冲突 / 非法名 / 只读 / NoOp / 失败回滚）
    /// 与删除（唯一流程保护、布局键清理、索引回退、只读拦截、失败回滚），
    /// 所有拒绝场景均验证文档零修改。
    /// </summary>
    [TestClass]
    public sealed class StudioFlowManagementServiceTests
    {
        private const string LayoutKey = StudioLayoutService.ExtensionKey;

        [TestMethod]
        public void RenameFlow_MigratesLayoutKey_PreservesCoordinatesViewportAndUnknownFields()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1", "流程2");
            ProjectFlow<JObject> first = document.Flows[0];
            ProjectFlow<JObject> second = document.Flows[1];
            StudioLayoutService.SetNodeLayout(document, first, "n_0001", 123.5, 45.25, true);
            StudioLayoutService.SetViewport(document, first, 18.0, -6.5, 1.25);
            JObject layoutRoot = (JObject)document.Extensions[LayoutKey];
            layoutRoot["futureField"] = "preserve-root";
            layoutRoot["flows"]["流程1"]["customFlowFlag"] = 42;
            layoutRoot["flows"]["流程1"]["nodes"]["n_0001"]["pinned"] = true;
            layoutRoot["flows"]["流程1"]["nodes"]["n_0001"]["note"] = "未知节点字段";
            StudioLayoutService.SetNodeLayout(document, second, "n_0002", 9.0, 8.0, false);

            var service = new StudioFlowManagementService();
            StudioProjectSessionData session = CreateSession(document);

            StudioFlowEditResult result = service.RenameFlow(session, first, "定位流程");

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.IsFalse(result.IsNoOp);
            Assert.AreEqual(string.Empty, result.ErrorCode);
            Assert.AreEqual("流程1", result.OldFlowName);
            Assert.AreEqual("定位流程", result.NewFlowName);
            Assert.AreEqual(0, result.SuggestedSelectedIndex);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Message));

            Assert.AreEqual("定位流程", first.Name);
            Assert.AreEqual(2, document.Flows.Count);
            Assert.AreSame(first, document.Flows[0], "重命名不得改变流程顺序与实例");
            Assert.AreSame(second, document.Flows[1]);

            NodeLayoutEntry oldLayout;
            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(document, "流程1", "n_0001", out oldLayout));
            NodeLayoutEntry newLayout;
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "定位流程", "n_0001", out newLayout));
            Assert.AreEqual(123.5, newLayout.X, 1e-9);
            Assert.AreEqual(45.25, newLayout.Y, 1e-9);
            Assert.IsTrue(newLayout.Collapsed);

            ViewportLayoutEntry viewport;
            Assert.IsTrue(StudioLayoutService.TryGetViewport(document, "定位流程", out viewport));
            Assert.AreEqual(18.0, viewport.OffsetX, 1e-9);
            Assert.AreEqual(-6.5, viewport.OffsetY, 1e-9);
            Assert.AreEqual(1.25, viewport.Zoom, 1e-9);

            JObject flowsObject = (JObject)layoutRoot["flows"];
            Assert.IsNull(flowsObject["流程1"], "旧流程布局键必须移除");
            JObject movedFlow = (JObject)flowsObject["定位流程"];
            Assert.IsNotNull(movedFlow);
            Assert.AreEqual(42, (int)movedFlow["customFlowFlag"]);
            Assert.AreEqual(true, (bool)movedFlow["nodes"]["n_0001"]["pinned"]);
            Assert.AreEqual("未知节点字段", (string)movedFlow["nodes"]["n_0001"]["note"]);
            Assert.AreEqual("preserve-root", (string)layoutRoot["futureField"]);

            NodeLayoutEntry secondLayout;
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "流程2", "n_0002", out secondLayout), "其他流程布局不得受影响");
            Assert.AreEqual(9.0, secondLayout.X, 1e-9);
        }

        [TestMethod]
        public void RenameFlow_TrimsNewName_AndAcceptsMaxLength64()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1");
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioLayoutService.SetNodeLayout(document, flow, "n_0001", 1.0, 2.0, false);
            var service = new StudioFlowManagementService();
            StudioProjectSessionData session = CreateSession(document);

            StudioFlowEditResult trimmed = service.RenameFlow(session, flow, "  定位流程  ");
            Assert.IsTrue(trimmed.IsSuccess, trimmed.Message);
            Assert.AreEqual("定位流程", trimmed.NewFlowName);
            Assert.AreEqual("定位流程", flow.Name);
            NodeLayoutEntry moved;
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "定位流程", "n_0001", out moved), "Trim 后名称应作为新布局键");

            string maxName = new string('流', 64);
            StudioFlowEditResult maxResult = service.RenameFlow(session, flow, maxName);
            Assert.IsTrue(maxResult.IsSuccess, "64 字符边界应允许：" + maxResult.Message);
            Assert.AreEqual(maxName, flow.Name);
            Assert.IsFalse(StudioLayoutService.TryGetViewport(document, "定位流程", out _));
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, maxName, "n_0001", out moved));
            Assert.AreEqual(1.0, moved.X, 1e-9);
        }

        [TestMethod]
        public void RenameFlow_SameName_IsNoOp_WithoutDocumentChange()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1", "流程2");
            ProjectFlow<JObject> first = document.Flows[0];
            StudioLayoutService.SetNodeLayout(document, first, "n_0001", 5.0, 6.0, true);
            string before = ProjectJson.Write(document);
            var service = new StudioFlowManagementService();
            StudioProjectSessionData session = CreateSession(document);

            StudioFlowEditResult exact = service.RenameFlow(session, first, "流程1");
            Assert.IsTrue(exact.IsSuccess);
            Assert.IsTrue(exact.IsNoOp, "原名与新名相同必须返回 NoOp");
            Assert.AreEqual(string.Empty, exact.ErrorCode);
            Assert.AreEqual("流程1", exact.OldFlowName);
            Assert.AreEqual("流程1", exact.NewFlowName);
            Assert.AreEqual(0, exact.SuggestedSelectedIndex);
            Assert.AreEqual(before, ProjectJson.Write(document));

            StudioFlowEditResult padded = service.RenameFlow(session, first, "  流程1  ");
            Assert.IsTrue(padded.IsSuccess);
            Assert.IsTrue(padded.IsNoOp, "Trim 后与原名相同也必须返回 NoOp");
            Assert.AreEqual("流程1", first.Name);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void RenameFlow_InvalidNames_AreRejected_WithZeroModification()
        {
            var invalidNames = new List<string>
            {
                null,
                string.Empty,
                "   ",
                new string('x', 65),
                "含控制\t字符",
                "含换行\n字符",
                "含控制\u0001字符",
                "斜杠/非法",
                "反斜杠\\非法",
                "冒号:非法",
                "星号*非法",
                "问号?非法",
                "引号\"非法",
                "小于<非法",
                "大于>非法",
                "竖线|非法"
            };

            var service = new StudioFlowManagementService();
            foreach (string candidate in invalidNames)
            {
                ProjectDocument<JObject> document = BuildDocument("流程1", "流程2");
                ProjectFlow<JObject> flow = document.Flows[0];
                StudioLayoutService.SetNodeLayout(document, flow, "n_0001", 10.0, 20.0, false);
                string before = ProjectJson.Write(document);
                StudioProjectSessionData session = CreateSession(document);

                StudioFlowEditResult result = service.RenameFlow(session, flow, candidate);

                Assert.IsFalse(result.IsSuccess, "非法名称应被拒绝：" + (candidate ?? "(null)"));
                Assert.IsFalse(result.IsNoOp);
                Assert.AreEqual(StudioFlowEditErrorCodes.InvalidName, result.ErrorCode, "非法名称错误码不符：" + (candidate ?? "(null)"));
                Assert.IsFalse(string.IsNullOrWhiteSpace(result.Message));
                Assert.AreEqual("流程1", flow.Name);
                Assert.AreEqual(before, ProjectJson.Write(document), "非法名称拒绝必须保证文档零修改：" + (candidate ?? "(null)"));
            }
        }

        [TestMethod]
        public void RenameFlow_DuplicateName_ExactAndCaseInsensitive_AreRejected_WithZeroModification()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1", "定位流程");
            ProjectFlow<JObject> first = document.Flows[0];
            StudioLayoutService.SetNodeLayout(document, first, "n_0001", 3.0, 4.0, false);
            string before = ProjectJson.Write(document);
            var service = new StudioFlowManagementService();
            StudioProjectSessionData session = CreateSession(document);

            StudioFlowEditResult exact = service.RenameFlow(session, first, "定位流程");
            Assert.IsFalse(exact.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.DuplicateName, exact.ErrorCode);
            Assert.AreEqual("流程1", exact.OldFlowName);
            Assert.AreEqual("定位流程", exact.NewFlowName);
            Assert.AreEqual("流程1", first.Name);
            Assert.AreEqual(before, ProjectJson.Write(document));

            ProjectDocument<JObject> caseDocument = BuildDocument("Flow1", "flow2");
            ProjectFlow<JObject> caseFirst = caseDocument.Flows[0];
            StudioLayoutService.SetNodeLayout(caseDocument, caseFirst, "n_0001", 7.0, 8.0, false);
            string caseBefore = ProjectJson.Write(caseDocument);
            StudioProjectSessionData caseSession = CreateSession(caseDocument);

            StudioFlowEditResult caseConflict = service.RenameFlow(caseSession, caseFirst, "FLOW2");
            Assert.IsFalse(caseConflict.IsSuccess, "仅大小写不同的同名冲突也必须拒绝");
            Assert.AreEqual(StudioFlowEditErrorCodes.DuplicateName, caseConflict.ErrorCode);
            Assert.AreEqual("Flow1", caseFirst.Name);
            Assert.AreEqual(caseBefore, ProjectJson.Write(caseDocument));

            // 改名仅改变自身大小写，且不存在其他同名流程时应允许。
            StudioFlowEditResult caseOnly = service.RenameFlow(caseSession, caseFirst, "flow1");
            Assert.IsTrue(caseOnly.IsSuccess, caseOnly.Message);
            Assert.IsFalse(caseOnly.IsNoOp);
            Assert.AreEqual("flow1", caseFirst.Name);
            Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(caseDocument, "Flow1", "n_0001", out _));
            NodeLayoutEntry moved;
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(caseDocument, "flow1", "n_0001", out moved));
            Assert.AreEqual(7.0, moved.X, 1e-9);
        }

        [TestMethod]
        public void RenameFlow_ForeignOrNullFlow_ReturnsNotFound_WithZeroModification()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1");
            ProjectDocument<JObject> otherDocument = BuildDocument("其他流程");
            ProjectFlow<JObject> foreign = otherDocument.Flows[0];
            string before = ProjectJson.Write(document);
            var service = new StudioFlowManagementService();
            StudioProjectSessionData session = CreateSession(document);

            StudioFlowEditResult foreignResult = service.RenameFlow(session, foreign, "新名字");
            Assert.IsFalse(foreignResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.FlowNotFound, foreignResult.ErrorCode);
            Assert.AreEqual(before, ProjectJson.Write(document));

            StudioFlowEditResult nullResult = service.RenameFlow(session, null, "新名字");
            Assert.IsFalse(nullResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.FlowNotFound, nullResult.ErrorCode);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void RenameFlow_SessionLevelReadOnly_IsRejected_WithZeroModification()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1");
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioLayoutService.SetNodeLayout(document, flow, "n_0001", 1.0, 1.0, false);
            string before = ProjectJson.Write(document);
            var service = new StudioFlowManagementService();
            StudioProjectSessionData session = CreateSession(document, true, "检测到未安装扩展的数据（含工站数据）。");

            StudioFlowEditResult result = service.RenameFlow(session, flow, "新名字");

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, result.ErrorCode);
            StringAssert.Contains(result.Message, "只读保护", "只读拒绝文案应携带保护原因");
            Assert.AreEqual("流程1", flow.Name);
            Assert.AreEqual(before, ProjectJson.Write(document));

            StudioFlowEditResult nullSession = service.RenameFlow(null, flow, "新名字");
            Assert.IsFalse(nullSession.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, nullSession.ErrorCode);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void RenameFlow_ContentProtection_UnknownToolStationUnknownExtension_Rejected_WithZeroModification()
        {
            var service = new StudioFlowManagementService();

            // 1) 未知工具
            ProjectDocument<JObject> unknownToolDoc = BuildDocument("流程1");
            unknownToolDoc.Flows[0].Nodes.Add(new ProjectNode
            {
                Id = "n_0099",
                ToolTypeId = "ScrewResult",
                Name = "锁付判定0",
                Parameters = new JObject()
            });
            StudioLayoutService.SetNodeLayout(unknownToolDoc, unknownToolDoc.Flows[0], "n_0001", 1.0, 2.0, false);
            string unknownToolBefore = ProjectJson.Write(unknownToolDoc);
            StudioFlowEditResult unknownToolResult = service.RenameFlow(CreateSession(unknownToolDoc), unknownToolDoc.Flows[0], "新名字");
            Assert.IsFalse(unknownToolResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, unknownToolResult.ErrorCode);
            StringAssert.Contains(unknownToolResult.Message, "ScrewResult");
            Assert.AreEqual("流程1", unknownToolDoc.Flows[0].Name);
            Assert.AreEqual(unknownToolBefore, ProjectJson.Write(unknownToolDoc));

            // 2) 非空工站数据
            ProjectDocument<JObject> stationDoc = BuildDocument("流程1");
            stationDoc.Flows[0].Station = new JObject { ["head"] = "图像采集0" };
            string stationBefore = ProjectJson.Write(stationDoc);
            StudioFlowEditResult stationResult = service.RenameFlow(CreateSession(stationDoc), stationDoc.Flows[0], "新名字");
            Assert.IsFalse(stationResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, stationResult.ErrorCode);
            StringAssert.Contains(stationResult.Message, "工站数据");
            Assert.AreEqual("流程1", stationDoc.Flows[0].Name);
            Assert.AreEqual(stationBefore, ProjectJson.Write(stationDoc));

            // 3) studio.layout 之外未知顶层扩展键
            ProjectDocument<JObject> extDoc = BuildDocument("流程1");
            extDoc.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject
                {
                    ["version"] = 1,
                    ["flows"] = new JObject
                    {
                        ["流程1"] = new JObject { ["custom"] = "keep" }
                    }
                },
                ["vendor.extension"] = new JObject { ["note"] = "保留" }
            };
            string extBefore = ProjectJson.Write(extDoc);
            StudioFlowEditResult extResult = service.RenameFlow(CreateSession(extDoc), extDoc.Flows[0], "新名字");
            Assert.IsFalse(extResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, extResult.ErrorCode);
            StringAssert.Contains(extResult.Message, "vendor.extension");
            Assert.AreEqual("流程1", extDoc.Flows[0].Name);
            Assert.AreEqual(extBefore, ProjectJson.Write(extDoc));
        }

        [TestMethod]
        public void RenameFlow_LayoutConflictOrInvalidLayout_FailsWithFullRollback()
        {
            var service = new StudioFlowManagementService();

            // 1) studio.layout 中已存在孤儿目标键（无对应流程）→ 布局键冲突，必须回滚流程名与布局引用。
            ProjectDocument<JObject> conflictDoc = BuildDocument("流程1", "流程2");
            ProjectFlow<JObject> conflictFlow = conflictDoc.Flows[0];
            StudioLayoutService.SetNodeLayout(conflictDoc, conflictFlow, "n_0001", 11.0, 22.0, false);
            JObject layoutRoot = (JObject)conflictDoc.Extensions[LayoutKey];
            layoutRoot["flows"]["目标流程"] = new JObject { ["orphan"] = "保留" };
            string conflictBefore = ProjectJson.Write(conflictDoc);

            StudioFlowEditResult conflict = service.RenameFlow(CreateSession(conflictDoc), conflictFlow, "目标流程");

            Assert.IsFalse(conflict.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.LayoutSyncFailed, conflict.ErrorCode);
            Assert.AreEqual("流程1", conflict.OldFlowName);
            Assert.AreEqual("目标流程", conflict.NewFlowName);
            Assert.AreEqual("流程1", conflictFlow.Name, "布局同步失败必须回滚流程名");
            Assert.AreEqual(conflictBefore, ProjectJson.Write(conflictDoc), "布局同步失败必须完整回滚布局与文档");

            // 2) studio.layout 扩展类型非法（字符串）→ 同步失败并回滚。
            ProjectDocument<JObject> brokenDoc = BuildDocument("流程1", "流程2");
            ProjectFlow<JObject> brokenFlow = brokenDoc.Flows[0];
            brokenDoc.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = JValue.CreateString("broken-layout")
            };
            StudioFlowEditResult broken = service.RenameFlow(CreateSession(brokenDoc), brokenFlow, "新名字");
            Assert.IsFalse(broken.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.LayoutSyncFailed, broken.ErrorCode);
            Assert.AreEqual("流程1", brokenFlow.Name);
            Assert.AreEqual("broken-layout", (string)brokenDoc.Extensions[LayoutKey], "回滚后扩展内容必须与调用前一致");

            // 3) studio.layout.flows 非对象（数组）→ 同步失败并回滚。
            ProjectDocument<JObject> arrayDoc = BuildDocument("流程1");
            ProjectFlow<JObject> arrayFlow = arrayDoc.Flows[0];
            arrayDoc.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject
                {
                    ["version"] = 1,
                    ["flows"] = new JArray()
                }
            };
            StudioFlowEditResult arrayResult = service.RenameFlow(CreateSession(arrayDoc), arrayFlow, "新名字");
            Assert.IsFalse(arrayResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.LayoutSyncFailed, arrayResult.ErrorCode);
            Assert.AreEqual("流程1", arrayFlow.Name);
            Assert.IsInstanceOfType(arrayDoc.Extensions[LayoutKey]["flows"], typeof(JArray));
        }

        [TestMethod]
        public void RenameFlow_WithoutAnyLayout_SucceedsWithoutCreatingLayout()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1", "流程2");
            ProjectFlow<JObject> flow = document.Flows[0];
            var service = new StudioFlowManagementService();

            StudioFlowEditResult result = service.RenameFlow(CreateSession(document), flow, "新流程");

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual("新流程", flow.Name);
            Assert.IsTrue(document.Extensions == null || !document.Extensions.ContainsKey(LayoutKey), "无布局时不得凭空创建 studio.layout 扩展");
        }

        [TestMethod]
        public void DeleteFlow_RemovesFlowAndLayoutKey_ReturnsSuggestedIndex_PreservesOthers()
        {
            var service = new StudioFlowManagementService();

            // 删除中间流程（index 1）→ 推荐回退到 0。
            ProjectDocument<JObject> document = BuildDocument("流程1", "流程2", "流程3");
            ProjectFlow<JObject> first = document.Flows[0];
            ProjectFlow<JObject> middle = document.Flows[1];
            ProjectFlow<JObject> last = document.Flows[2];
            StudioLayoutService.SetNodeLayout(document, first, "n_0001", 1.0, 1.0, false);
            StudioLayoutService.SetNodeLayout(document, middle, "n_0002", 2.0, 2.0, true);
            StudioLayoutService.SetViewport(document, middle, 3.0, 4.0, 1.5);
            StudioLayoutService.SetNodeLayout(document, last, "n_0003", 3.0, 3.0, false);
            JObject layoutRoot = (JObject)document.Extensions[LayoutKey];
            layoutRoot["futureField"] = "keep";
            layoutRoot["flows"]["流程2"]["customFlowFlag"] = "keep-me";
            StudioProjectSessionData session = CreateSession(document);

            StudioFlowEditResult removedMiddle = service.DeleteFlow(session, middle);

            Assert.IsTrue(removedMiddle.IsSuccess, removedMiddle.Message);
            Assert.IsFalse(removedMiddle.IsNoOp);
            Assert.AreEqual(string.Empty, removedMiddle.ErrorCode);
            Assert.AreEqual("流程2", removedMiddle.OldFlowName);
            Assert.AreEqual(string.Empty, removedMiddle.NewFlowName);
            Assert.AreEqual(0, removedMiddle.SuggestedSelectedIndex, "删除 index=1 的流程后应推荐选中 0");

            Assert.AreEqual(2, document.Flows.Count);
            Assert.AreSame(first, document.Flows[0]);
            Assert.AreSame(last, document.Flows[1]);
            Assert.IsFalse(document.Flows.Contains(middle));
            JObject flowsObject = (JObject)layoutRoot["flows"];
            Assert.IsNull(flowsObject["流程2"], "被删流程的布局键必须清理");
            Assert.AreEqual("keep", (string)layoutRoot["futureField"]);
            NodeLayoutEntry firstLayout;
            NodeLayoutEntry lastLayout;
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "流程1", "n_0001", out firstLayout));
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "流程3", "n_0003", out lastLayout));
            Assert.IsFalse(StudioLayoutService.TryGetViewport(document, "流程2", out _));

            // 删除末尾流程（index 1）→ 推荐回退到 0。
            StudioFlowEditResult removedLast = service.DeleteFlow(session, last);
            Assert.IsTrue(removedLast.IsSuccess, removedLast.Message);
            Assert.AreEqual("流程3", removedLast.OldFlowName);
            Assert.AreEqual(0, removedLast.SuggestedSelectedIndex, "删除 index=1 的流程后应推荐选中 0");
            Assert.AreEqual(1, document.Flows.Count);
            Assert.AreSame(first, document.Flows[0]);
            Assert.IsNull(flowsObject["流程3"]);
            Assert.IsNotNull(flowsObject["流程1"]);

            // 只剩最后一个流程时再删除必须被拒绝。
            StudioFlowEditResult removeOnly = service.DeleteFlow(session, first);
            Assert.IsFalse(removeOnly.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.CannotDeleteLastFlow, removeOnly.ErrorCode);
            Assert.AreEqual(1, document.Flows.Count);
            Assert.AreSame(first, document.Flows[0]);

            // 删除首流程（index 0，非唯一流程）→ 推荐 0。
            ProjectDocument<JObject> firstDoc = BuildDocument("甲", "乙", "丙");
            ProjectFlow<JObject> head = firstDoc.Flows[0];
            StudioLayoutService.SetNodeLayout(firstDoc, head, "n_0001", 1.0, 1.0, false);
            StudioFlowEditResult removedFirst = service.DeleteFlow(CreateSession(firstDoc), head);
            Assert.IsTrue(removedFirst.IsSuccess, removedFirst.Message);
            Assert.AreEqual("甲", removedFirst.OldFlowName);
            Assert.AreEqual(0, removedFirst.SuggestedSelectedIndex);
            Assert.AreEqual(2, firstDoc.Flows.Count);
            Assert.AreEqual("乙", firstDoc.Flows[0].Name);
            Assert.AreEqual("丙", firstDoc.Flows[1].Name);
            Assert.IsNull(((JObject)firstDoc.Extensions[LayoutKey])["flows"]["甲"]);
        }

        [TestMethod]
        public void DeleteFlow_RemovesLastIndexFlow_SuggestsPreviousIndex()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1", "流程2", "流程3");
            ProjectFlow<JObject> last = document.Flows[2];
            StudioLayoutService.SetNodeLayout(document, last, "n_0003", 9.0, 9.0, false);
            var service = new StudioFlowManagementService();

            StudioFlowEditResult result = service.DeleteFlow(CreateSession(document), last);

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual(1, result.SuggestedSelectedIndex, "删除 index=2 的流程后应推荐选中 1");
            Assert.AreEqual(2, document.Flows.Count);
            Assert.AreEqual("流程1", document.Flows[0].Name);
            Assert.AreEqual("流程2", document.Flows[1].Name);
            Assert.IsNull(((JObject)document.Extensions[LayoutKey])["flows"]["流程3"]);
        }

        [TestMethod]
        public void DeleteFlow_LastRemaining_IsRejected_WithExactMessage_AndZeroModification()
        {
            ProjectDocument<JObject> document = BuildDocument("唯一流程");
            ProjectFlow<JObject> only = document.Flows[0];
            StudioLayoutService.SetNodeLayout(document, only, "n_0001", 5.0, 5.0, false);
            string before = ProjectJson.Write(document);
            var service = new StudioFlowManagementService();

            StudioFlowEditResult result = service.DeleteFlow(CreateSession(document), only);

            Assert.IsFalse(result.IsSuccess);
            Assert.IsFalse(result.IsNoOp);
            Assert.AreEqual(StudioFlowEditErrorCodes.CannotDeleteLastFlow, result.ErrorCode);
            Assert.AreEqual("工程至少保留一个流程，不能删除最后一个流程", result.Message);
            Assert.AreEqual("唯一流程", result.OldFlowName);
            Assert.AreEqual(1, document.Flows.Count);
            Assert.AreSame(only, document.Flows[0]);
            Assert.AreEqual(before, ProjectJson.Write(document), "唯一流程保护拒绝后文档必须零修改");
        }

        [TestMethod]
        public void DeleteFlow_ReadOnlyOrContentProtected_IsRejected_WithZeroModification()
        {
            var service = new StudioFlowManagementService();

            // 会话级只读保护
            ProjectDocument<JObject> readOnlyDoc = BuildDocument("流程1", "流程2");
            StudioLayoutService.SetNodeLayout(readOnlyDoc, readOnlyDoc.Flows[1], "n_0002", 2.0, 2.0, false);
            string readOnlyBefore = ProjectJson.Write(readOnlyDoc);
            StudioFlowEditResult readOnlyResult = service.DeleteFlow(
                CreateSession(readOnlyDoc, true, "含 Studio 无法重新收集的随包资源。"),
                readOnlyDoc.Flows[1]);
            Assert.IsFalse(readOnlyResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, readOnlyResult.ErrorCode);
            Assert.AreEqual(2, readOnlyDoc.Flows.Count);
            Assert.AreEqual(readOnlyBefore, ProjectJson.Write(readOnlyDoc));

            // 内容级只读保护：未知工具
            ProjectDocument<JObject> unknownToolDoc = BuildDocument("流程1", "流程2");
            unknownToolDoc.Flows[1].Nodes.Add(new ProjectNode
            {
                Id = "n_0098",
                ToolTypeId = "ScrewResult",
                Name = "锁付判定0",
                Parameters = new JObject()
            });
            string unknownToolBefore = ProjectJson.Write(unknownToolDoc);
            StudioFlowEditResult unknownToolResult = service.DeleteFlow(CreateSession(unknownToolDoc), unknownToolDoc.Flows[0]);
            Assert.IsFalse(unknownToolResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, unknownToolResult.ErrorCode);
            StringAssert.Contains(unknownToolResult.Message, "ScrewResult");
            Assert.AreEqual(2, unknownToolDoc.Flows.Count);
            Assert.AreEqual(unknownToolBefore, ProjectJson.Write(unknownToolDoc));

            // 内容级只读保护：非空工站数据
            ProjectDocument<JObject> stationDoc = BuildDocument("流程1", "流程2");
            stationDoc.Flows[0].Station = new JObject { ["product"] = "测试产品" };
            string stationBefore = ProjectJson.Write(stationDoc);
            StudioFlowEditResult stationResult = service.DeleteFlow(CreateSession(stationDoc), stationDoc.Flows[1]);
            Assert.IsFalse(stationResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, stationResult.ErrorCode);
            StringAssert.Contains(stationResult.Message, "工站数据");
            Assert.AreEqual(2, stationDoc.Flows.Count);
            Assert.AreEqual(stationBefore, ProjectJson.Write(stationDoc));

            // 内容级只读保护：未知顶层扩展键
            ProjectDocument<JObject> extDoc = BuildDocument("流程1", "流程2");
            extDoc.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                ["vendor.extension"] = new JObject { ["note"] = "保留" }
            };
            string extBefore = ProjectJson.Write(extDoc);
            StudioFlowEditResult extResult = service.DeleteFlow(CreateSession(extDoc), extDoc.Flows[1]);
            Assert.IsFalse(extResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, extResult.ErrorCode);
            StringAssert.Contains(extResult.Message, "vendor.extension");
            Assert.AreEqual(2, extDoc.Flows.Count);
            Assert.AreEqual(extBefore, ProjectJson.Write(extDoc));

            // null 会话
            StudioFlowEditResult nullSession = service.DeleteFlow(null, stationDoc.Flows[0]);
            Assert.IsFalse(nullSession.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.ReadOnlyProtected, nullSession.ErrorCode);
            Assert.AreEqual(stationBefore, ProjectJson.Write(stationDoc));
        }

        [TestMethod]
        public void DeleteFlow_ForeignOrNullFlow_ReturnsNotFound_WithZeroModification()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1", "流程2");
            ProjectDocument<JObject> otherDocument = BuildDocument("其他流程");
            ProjectFlow<JObject> foreign = otherDocument.Flows[0];
            string before = ProjectJson.Write(document);
            var service = new StudioFlowManagementService();
            StudioProjectSessionData session = CreateSession(document);

            StudioFlowEditResult foreignResult = service.DeleteFlow(session, foreign);
            Assert.IsFalse(foreignResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.FlowNotFound, foreignResult.ErrorCode);
            Assert.AreEqual(before, ProjectJson.Write(document));

            StudioFlowEditResult nullResult = service.DeleteFlow(session, null);
            Assert.IsFalse(nullResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.FlowNotFound, nullResult.ErrorCode);
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void DeleteFlow_LayoutCleanupFailure_RollsBackFlowListAndExtensions()
        {
            var service = new StudioFlowManagementService();

            // studio.layout 扩展类型非法 → 清理布局键失败，必须回滚已移除的流程。
            ProjectDocument<JObject> brokenDoc = BuildDocument("流程1", "流程2");
            ProjectFlow<JObject> first = brokenDoc.Flows[0];
            ProjectFlow<JObject> second = brokenDoc.Flows[1];
            brokenDoc.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = JValue.CreateString("broken-layout")
            };
            StudioFlowEditResult broken = service.DeleteFlow(CreateSession(brokenDoc), second);
            Assert.IsFalse(broken.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.LayoutSyncFailed, broken.ErrorCode);
            Assert.AreEqual("流程2", broken.OldFlowName);
            Assert.AreEqual(2, brokenDoc.Flows.Count, "布局清理失败必须回滚流程列表");
            Assert.AreSame(first, brokenDoc.Flows[0]);
            Assert.AreSame(second, brokenDoc.Flows[1]);
            Assert.AreEqual("broken-layout", (string)brokenDoc.Extensions[LayoutKey]);

            // studio.layout.flows 非对象 → 同样回滚。
            ProjectDocument<JObject> arrayDoc = BuildDocument("流程1", "流程2");
            ProjectFlow<JObject> arraySecond = arrayDoc.Flows[1];
            arrayDoc.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject
                {
                    ["version"] = 1,
                    ["flows"] = new JArray()
                }
            };
            StudioFlowEditResult arrayResult = service.DeleteFlow(CreateSession(arrayDoc), arraySecond);
            Assert.IsFalse(arrayResult.IsSuccess);
            Assert.AreEqual(StudioFlowEditErrorCodes.LayoutSyncFailed, arrayResult.ErrorCode);
            Assert.AreEqual(2, arrayDoc.Flows.Count);
            Assert.AreSame(arraySecond, arrayDoc.Flows[1]);
            Assert.IsInstanceOfType(arrayDoc.Extensions[LayoutKey]["flows"], typeof(JArray));
        }

        [TestMethod]
        public void DeleteFlow_WithoutLayout_Succeeds()
        {
            ProjectDocument<JObject> document = BuildDocument("流程1", "流程2");
            ProjectFlow<JObject> second = document.Flows[1];
            var service = new StudioFlowManagementService();

            StudioFlowEditResult result = service.DeleteFlow(CreateSession(document), second);

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.AreEqual(1, document.Flows.Count);
            Assert.AreEqual("流程1", document.Flows[0].Name);
        }

        private static StudioProjectSessionData CreateSession(
            ProjectDocument<JObject> document,
            bool isReadOnlyProtected = false,
            string protectionReason = null)
        {
            return new StudioProjectSessionData(
                document,
                StudioProjectOrigin.New,
                nativePath: null,
                sourcePath: null,
                sourceSchemaVersion: 0,
                isReadOnlyProtected: isReadOnlyProtected,
                protectionReason: protectionReason);
        }

        private static ProjectDocument<JObject> BuildDocument(params string[] flowNames)
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            for (int i = 0; i < flowNames.Length; i++)
            {
                var flow = new ProjectFlow<JObject> { Name = flowNames[i] };
                flow.Nodes.Add(new ProjectNode
                {
                    Id = "n_" + (i + 1).ToString("D4"),
                    ToolTypeId = ToolTypeIds.Camera,
                    Name = "图像采集" + i,
                    Parameters = new JObject { ["mImageSource"] = "指定图像" }
                });
                document.Flows.Add(flow);
            }

            return document;
        }
    }

    /// <summary>Veyora.Flow 布局服务流程级键迁移 / 清理 API 的直接边界测试。</summary>
    [TestClass]
    public sealed class StudioLayoutFlowKeyServiceTests
    {
        private const string LayoutKey = StudioLayoutService.ExtensionKey;

        [TestMethod]
        public void RenameFlowLayout_MovesKeyInPlace_PreservingOrderAndAllFields()
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject
                {
                    ["version"] = 1,
                    ["futureRoot"] = "keep",
                    ["flows"] = new JObject
                    {
                        ["甲"] = new JObject
                        {
                            ["nodes"] = new JObject
                            {
                                ["n_0001"] = new JObject { ["x"] = 10.5, ["y"] = 20.25, ["collapsed"] = true, ["pinned"] = "yes" }
                            },
                            ["viewport"] = new JObject { ["offsetX"] = 1.0, ["offsetY"] = 2.0, ["zoom"] = 1.5 },
                            ["customFlow"] = 7
                        },
                        ["乙"] = new JObject { ["nodes"] = new JObject() },
                        ["丙"] = new JObject { ["nodes"] = new JObject() }
                    }
                }
            };

            bool moved = StudioLayoutService.RenameFlowLayout(document, "甲", "甲-新");

            Assert.IsTrue(moved);
            JObject root = (JObject)document.Extensions[LayoutKey];
            JObject flows = (JObject)root["flows"];
            Assert.IsNull(flows.Property("甲"));
            Assert.IsNotNull(flows.Property("甲-新"));
            CollectionAssert.AreEqual(new[] { "甲-新", "乙", "丙" }, flows.Properties().Select(p => p.Name).ToArray(), "重命名应保持流程键顺序");
            JObject renamed = (JObject)flows["甲-新"];
            Assert.AreEqual(10.5, (double)renamed["nodes"]["n_0001"]["x"], 1e-9);
            Assert.AreEqual(20.25, (double)renamed["nodes"]["n_0001"]["y"], 1e-9);
            Assert.AreEqual(true, (bool)renamed["nodes"]["n_0001"]["collapsed"]);
            Assert.AreEqual("yes", (string)renamed["nodes"]["n_0001"]["pinned"]);
            Assert.AreEqual(1.5, (double)renamed["viewport"]["zoom"], 1e-9);
            Assert.AreEqual(7, (int)renamed["customFlow"]);
            Assert.AreEqual("keep", (string)root["futureRoot"]);
        }

        [TestMethod]
        public void RenameFlowLayout_MissingOldOrSameName_ReturnsFalse_WithNoSideEffects()
        {
            ProjectDocument<JObject> document = BuildLayoutDocument();
            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject
                {
                    ["version"] = 1,
                    ["flows"] = new JObject
                    {
                        ["甲"] = new JObject { ["nodes"] = new JObject() }
                    }
                }
            };
            string before = ProjectJson.Write(document);

            Assert.IsFalse(StudioLayoutService.RenameFlowLayout(document, "不存在", "新名"));
            Assert.AreEqual(before, ProjectJson.Write(document));
            Assert.IsFalse(StudioLayoutService.RenameFlowLayout(document, "甲", "甲"));
            Assert.AreEqual(before, ProjectJson.Write(document));
            Assert.IsFalse(StudioLayoutService.RenameFlowLayout(document, "   ", "新名"));
            Assert.AreEqual(before, ProjectJson.Write(document));

            ProjectDocument<JObject> noLayout = ProjectJson.CreateNodeIdentityDocument<JObject>();
            Assert.IsFalse(StudioLayoutService.RenameFlowLayout(noLayout, "甲", "乙"));
            Assert.IsTrue(noLayout.Extensions == null);

            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject { ["version"] = 1 }
            };
            Assert.IsFalse(StudioLayoutService.RenameFlowLayout(document, "甲", "乙"));
        }

        [TestMethod]
        public void RenameFlowLayout_TargetKeyExists_ThrowsConflict()
        {
            ProjectDocument<JObject> document = BuildLayoutDocument();
            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject
                {
                    ["version"] = 1,
                    ["flows"] = new JObject
                    {
                        ["甲"] = new JObject { ["nodes"] = new JObject() },
                        ["乙"] = new JObject { ["nodes"] = new JObject() }
                    }
                }
            };
            string before = ProjectJson.Write(document);

            InvalidOperationException conflict = Assert.ThrowsException<InvalidOperationException>(
                () => StudioLayoutService.RenameFlowLayout(document, "甲", "乙"));
            Assert.AreEqual("STUDIO_LAYOUT_FLOW_KEY_CONFLICT", conflict.Message);
            Assert.AreEqual(before, ProjectJson.Write(document), "冲突拒绝不得改动布局");
        }

        [TestMethod]
        public void RenameFlowLayout_InvalidArgumentsOrLayout_ThrowsExplicitErrors()
        {
            Assert.ThrowsException<ArgumentNullException>(() => StudioLayoutService.RenameFlowLayout<JObject>(null, "甲", "乙"));

            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject
                {
                    ["version"] = 1,
                    ["flows"] = new JObject { ["甲"] = new JObject() }
                }
            };
            Assert.ThrowsException<ArgumentException>(() => StudioLayoutService.RenameFlowLayout(document, "甲", "   "));

            document.Extensions[LayoutKey] = JValue.CreateString("broken");
            Assert.ThrowsException<System.IO.InvalidDataException>(() => StudioLayoutService.RenameFlowLayout(document, "甲", "乙"));

            document.Extensions[LayoutKey] = new JObject
            {
                ["version"] = 1,
                ["flows"] = new JArray()
            };
            Assert.ThrowsException<System.IO.InvalidDataException>(() => StudioLayoutService.RenameFlowLayout(document, "甲", "乙"));
        }

        [TestMethod]
        public void RemoveFlowLayout_RemovesOnlyTargetFlowKey_PreservesOtherFlowsAndTopExtensions()
        {
            ProjectDocument<JObject> document = BuildLayoutDocument();
            document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject
                {
                    ["version"] = 1,
                    ["futureRoot"] = "keep",
                    ["flows"] = new JObject
                    {
                        ["流程1"] = new JObject { ["nodes"] = new JObject { ["n_0001"] = new JObject { ["x"] = 1.0, ["y"] = 2.0 } } },
                        ["流程2"] = new JObject { ["nodes"] = new JObject(), ["viewport"] = new JObject { ["zoom"] = 2.0 } }
                    }
                },
                ["vendor.extension"] = new JObject { ["untouched"] = true }
            };

            bool removed = StudioLayoutService.RemoveFlowLayout(document, "流程1");

            Assert.IsTrue(removed);
            JObject root = (JObject)document.Extensions[LayoutKey];
            JObject flows = (JObject)root["flows"];
            Assert.IsNull(flows.Property("流程1"));
            Assert.IsNotNull(flows.Property("流程2"), "其他流程布局必须保留");
            Assert.AreEqual("keep", (string)root["futureRoot"]);
            Assert.AreEqual(true, (bool)document.Extensions["vendor.extension"]["untouched"], "顶层未知扩展必须保留");

            Assert.IsFalse(StudioLayoutService.RemoveFlowLayout(document, "流程图不存在"));
            Assert.IsFalse(StudioLayoutService.RemoveFlowLayout(document, "   "));
            string before = ProjectJson.Write(document);
            Assert.IsFalse(StudioLayoutService.RemoveFlowLayout(document, "流程图不存在"));
            Assert.AreEqual(before, ProjectJson.Write(document));
        }

        [TestMethod]
        public void RemoveFlowLayout_NoLayoutOrNullDocument_HandledExplicitly()
        {
            Assert.ThrowsException<ArgumentNullException>(() => StudioLayoutService.RemoveFlowLayout<JObject>(null, "流程1"));

            ProjectDocument<JObject> noLayout = ProjectJson.CreateNodeIdentityDocument<JObject>();
            Assert.IsFalse(StudioLayoutService.RemoveFlowLayout(noLayout, "流程1"));
            Assert.IsTrue(noLayout.Extensions == null);

            noLayout.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal)
            {
                [LayoutKey] = new JObject { ["version"] = 1 }
            };
            Assert.IsFalse(StudioLayoutService.RemoveFlowLayout(noLayout, "流程1"));
        }

        private static ProjectDocument<JObject> BuildLayoutDocument()
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Flows.Add(new ProjectFlow<JObject> { Name = "占位流程" });
            return document;
        }
    }
}
