using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Platform.Projects;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Editing.Links;
using Veyora.Studio.Wpf.Editing.Nodes;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-1c 工作台编辑集成回归（纯逻辑、不创建窗口）：真实 <see cref="StudioProjectSessionGateway"/> +
    /// 真实平台工具目录 + <see cref="StudioWindowViewModel"/>，覆盖工具卡拖入创建与取消、节点右键菜单操作、
    /// 手动连线预检与顺序调整确认、只读保护、关闭确认与 .VY 保存复开；同时固定“画布节点集合实例不被替换”
    /// 以保持既有数据绑定与 FlowEdgeLayer 订阅不变。
    /// </summary>
    [TestClass]
    public sealed class WorkbenchEditingIntegrationTests
    {
        private static readonly Lazy<IReadOnlyList<VisionToolDescriptor>> Catalog =
            new Lazy<IReadOnlyList<VisionToolDescriptor>>(StudioAppComposition.LoadPlatformToolDescriptors);

        private sealed class Harness : IDisposable
        {
            private readonly bool _ownsDirectory;

            public Harness(string workDirectory = null)
            {
                _ownsDirectory = workDirectory == null;
                WorkDirectory = workDirectory ?? StudioTestEnv.CreateTempDirectory("integ");
                Dialogs = new FakeDialogService();
                Gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(WorkDirectory));
                Vm = new StudioWindowViewModel(Gateway, Dialogs, Catalog.Value);
                DropService = new ToolNodeCreationService(Catalog.Value);
            }

            public string WorkDirectory { get; }

            public FakeDialogService Dialogs { get; }

            public StudioProjectSessionGateway Gateway { get; }

            public StudioWindowViewModel Vm { get; }

            public ToolNodeCreationService DropService { get; }

            public DropSurface SurfaceAt(double hostX, double hostY)
            {
                return new DropSurface(hostX, hostY, 800.0, 600.0, 0.0, 0.0, 1.0);
            }

            public ToolDropResult TryDrop(string toolTypeId, double hostX, double hostY)
            {
                return DropService.CreateNode(Vm.Session, Vm.SelectedFlow != null ? Vm.SelectedFlow.Flow : null, toolTypeId, SurfaceAt(hostX, hostY));
            }

            public FlowNodeViewModel DropAndApply(string toolTypeId, double hostX, double hostY)
            {
                ToolDropResult result = TryDrop(toolTypeId, hostX, hostY);
                Assert.IsTrue(result.IsCreated, "拖入创建失败：" + result.ErrorCode + " " + result.ErrorMessage);
                Assert.IsTrue(Vm.ApplyDroppedNode(result), "视图模型未接受已创建节点");
                return Vm.SelectedNode;
            }

            public NodeEditMenuItem MenuItem(FlowNodeViewModel node, NodeEditAction action)
            {
                NodeEditMenu menu = Vm.BuildNodeContextMenu(node);
                Assert.IsNotNull(menu, "右键菜单未构建");
                NodeEditMenuItem item = menu.Find(action);
                Assert.IsNotNull(item, "右键菜单缺少动作：" + action);
                return item;
            }

            public void Dispose()
            {
                Gateway.Dispose();
                if (_ownsDirectory)
                {
                    StudioTestEnv.DeleteDirectoryQuietly(WorkDirectory);
                }
            }
        }

        private static string DescribeDocument(StudioProjectSessionData session)
        {
            return ProjectJson.Write(session.Document);
        }

        private static VisionToolDescriptor Descriptor(string toolTypeId)
        {
            return Catalog.Value.First(item => string.Equals(item.ToolTypeId, toolTypeId, StringComparison.Ordinal));
        }

        [TestMethod]
        public void DropCreate_RefreshesCanvasSelectionPopupDirty_ThenSaveReopenRestoresNodeAndLayout()
        {
            using (var h = new Harness())
            {
                h.Vm.NewProject();
                Assert.IsTrue(h.Vm.HasProject);
                Assert.IsTrue(h.Vm.ShowEmptyFlowHint);
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.AreEqual("Veyora Vision — 未命名工程", h.Vm.WindowTitle);
                var nodesCollection = h.Vm.Nodes;

                FlowNodeViewModel camera = h.DropAndApply("Camera", 300.0, 250.0);

                Assert.AreEqual(1, h.Vm.Nodes.Count);
                Assert.AreSame(nodesCollection, h.Vm.Nodes, "拖入创建不得替换画布节点集合实例（保持既有绑定与 FlowEdgeLayer 订阅）");
                Assert.AreSame(camera, h.Vm.SelectedNode, "拖入创建后应选中新节点");
                Assert.AreEqual("图像采集1", camera.Name);
                Assert.IsTrue(NodeIds.IsValid(camera.NodeId), "新节点必须带永久 ID：" + camera.NodeId);
                Assert.AreEqual(300.0 - StudioCanvasMetrics.NodeWidth / 2.0, camera.X, 1e-6);
                Assert.AreEqual(250.0 - StudioCanvasMetrics.NodeHeight / 2.0, camera.Y, 1e-6);
                NodeLayoutEntry layout;
                Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(h.Vm.Session.Document, "流程1", camera.NodeId, out layout));
                Assert.AreEqual(camera.X, layout.X, 1e-6);
                Assert.AreEqual(camera.Y, layout.Y, 1e-6);
                Assert.AreEqual("共 1 个节点", h.Vm.FlowMetaText);
                Assert.AreEqual("1 节点", h.Vm.SelectedFlow.NodeCountText);
                Assert.IsFalse(h.Vm.ShowEmptyFlowHint);
                Assert.IsTrue(h.Vm.HasSelectedNode);
                Assert.AreEqual("图像采集1", h.Vm.BreadcrumbNodeName);
                Assert.AreEqual(camera.NodeId, h.Vm.BreadcrumbNodeId);
                Assert.IsTrue(h.Vm.IsDirty, "创建节点后必须标脏");
                Assert.AreEqual("Veyora Vision — 未命名工程 *", h.Vm.WindowTitle);
                Assert.AreEqual(Descriptor("Camera").Outputs.Count, h.Vm.SelectedNodeOutputRows.Count);
                StringAssert.Contains(h.Vm.StatusMessage, "图像采集1");
                Assert.IsTrue(h.Vm.CanEdit);

                h.Vm.OpenNodeParametersCommand.Execute(camera);
                Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                Assert.AreEqual("图像采集1", h.Vm.ParameterPopupTitle);
                Assert.AreEqual(camera.NodeId, h.Vm.ParameterPopupIdText);
                Assert.IsTrue(h.Vm.ParameterPopupRows.Count > 0, "真实平台默认参数模板应出现在只读参数浮窗");
                string parameterSnapshotBefore = string.Join("\n", h.Vm.ParameterPopupRows.Select(row => row.Key + "=" + row.ValueText));

                string vyPath = Path.Combine(h.WorkDirectory, "拖入保存复开.VY");
                h.Dialogs.SaveAsPaths.Enqueue(vyPath);
                h.Vm.Save();
                Assert.IsTrue(File.Exists(vyPath), "保存应生成 .VY 单文件");
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.AreEqual("Veyora Vision — 拖入保存复开.VY", h.Vm.WindowTitle);
                Assert.IsTrue(h.Vm.TryClose(), "保存后关闭不应再弹未保存确认");
                Assert.AreEqual(0, h.Dialogs.SaveChangesRequests.Count);

                string reopenedDir = h.WorkDirectory;
                var reopenDialogs = new FakeDialogService();
                using (var reopenGateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(reopenedDir)))
                {
                    var reopenedVm = new StudioWindowViewModel(reopenGateway, reopenDialogs, Catalog.Value);
                    reopenDialogs.OpenPaths.Enqueue(vyPath);
                    reopenedVm.OpenProjectCommand.Execute(null);

                    Assert.IsFalse(reopenedVm.IsReadOnlyProtected);
                    Assert.IsFalse(reopenedVm.IsDirty);
                    Assert.AreEqual(1, reopenedVm.Nodes.Count);
                    FlowNodeViewModel reopened = reopenedVm.Nodes[0];
                    Assert.AreEqual(camera.NodeId, reopened.NodeId);
                    Assert.AreEqual("图像采集1", reopened.Name);
                    Assert.AreEqual(camera.X, reopened.X, 1e-6, "复开必须还原节点布局 X");
                    Assert.AreEqual(camera.Y, reopened.Y, 1e-6, "复开必须还原节点布局 Y");

                    reopenedVm.SelectNode(reopened);
                    Assert.AreEqual(Descriptor("Camera").Outputs.Count, reopenedVm.SelectedNodeOutputRows.Count, "复开后节点输出端口订阅应保持一致");
                    reopenedVm.OpenNodeParametersCommand.Execute(reopened);
                    string parameterSnapshotAfter = string.Join("\n", reopenedVm.ParameterPopupRows.Select(row => row.Key + "=" + row.ValueText));
                    Assert.AreEqual(parameterSnapshotBefore, parameterSnapshotAfter, "复开后真实默认参数应逐项还原");
                }
            }
        }

        [TestMethod]
        public void DropCancelAndReject_AndReportCalls_LeaveDocumentAndDirtyUntouched()
        {
            using (var h = new Harness())
            {
                h.Vm.NewProject();
                var nodesCollection = h.Vm.Nodes;
                string before = DescribeDocument(h.Vm.Session);

                // 真实拖拽状态机：超过阈值后按 Esc 取消。
                var controller = new ToolDropController(h.DropService);
                int canceledCount = 0;
                controller.DragCanceled += (sender, args) =>
                {
                    canceledCount++;
                    h.Vm.ReportDropCancelled(args.Reason, args.ToolTypeId);
                };
                Assert.IsTrue(controller.BeginDrag("Camera", h.SurfaceAt(200.0, 200.0)));
                controller.Move(h.SurfaceAt(240.0, 230.0));
                Assert.IsTrue(controller.IsDragging);
                controller.Cancel(ToolDragCancelReason.Escape);
                Assert.AreEqual(1, canceledCount);
                Assert.IsFalse(controller.IsActive);
                Assert.AreEqual(before, DescribeDocument(h.Vm.Session), "Esc 取消不得修改文档");
                Assert.AreEqual(0, h.Vm.Nodes.Count);
                Assert.AreSame(nodesCollection, h.Vm.Nodes);
                Assert.IsFalse(h.Vm.IsDirty);
                StringAssert.Contains(h.Vm.StatusMessage, "Esc");

                // 画布外释放：直接按 Cancelled 返回，不触碰文档。
                ToolDropResult outside = h.TryDrop("Camera", 900.0, 300.0);
                Assert.IsTrue(outside.IsCancelled);
                Assert.AreEqual(ToolDragCancelReason.OutsideCanvas, outside.CancelReason);
                h.Vm.ReportDropCancelled(ToolDragCancelReason.OutsideCanvas, outside.ToolTypeId);
                Assert.AreEqual(before, DescribeDocument(h.Vm.Session));
                Assert.IsFalse(h.Vm.IsDirty);

                // 未超过阈值点击：取消且不记录日志副作用。
                string statusBeforeClick = h.Vm.StatusMessage;
                controller.BeginDrag("Camera", h.SurfaceAt(200.0, 200.0));
                controller.Move(h.SurfaceAt(201.0, 201.0));
                ToolDropResult below = controller.Complete(h.SurfaceAt(201.0, 201.0), h.Vm.Session, h.Vm.SelectedFlow.Flow);
                Assert.IsTrue(below.IsCancelled);
                Assert.AreEqual(ToolDragCancelReason.BelowThreshold, below.CancelReason);
                h.Vm.ReportDropCancelled(ToolDragCancelReason.BelowThreshold, "Camera");
                Assert.AreEqual(statusBeforeClick, h.Vm.StatusMessage);
                Assert.AreEqual(before, DescribeDocument(h.Vm.Session));

                // 被拒绝结果（如未知工具）只写日志，不创建视图模型。
                ToolDropResult rejected = h.TryDrop("NotARealTool", 200.0, 200.0);
                Assert.IsTrue(rejected.IsRejected);
                Assert.AreEqual(ToolDropErrorCodes.UnknownTool, rejected.ErrorCode);
                Assert.IsFalse(h.Vm.ApplyDroppedNode(rejected));
                h.Vm.ReportDropRejected(rejected);
                Assert.AreEqual(before, DescribeDocument(h.Vm.Session));
                Assert.AreEqual(0, h.Vm.Nodes.Count);
                Assert.IsFalse(h.Vm.IsDirty);
                StringAssert.Contains(h.Vm.StatusMessage, "未能创建节点");

                // 无工程时拖入拒绝且界面不变。
                var emptyDialogs = new FakeDialogService();
                using (var otherDir = new DisposableDirectory(StudioTestEnv.CreateTempDirectory("integ-empty")))
                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(otherDir.Path)))
                {
                    var vm = new StudioWindowViewModel(gateway, emptyDialogs, Catalog.Value);
                    var service = new ToolNodeCreationService(Catalog.Value);
                    ToolDropResult noProject = service.CreateNode(null, null, "Camera", h.SurfaceAt(200.0, 200.0));
                    Assert.IsTrue(noProject.IsRejected);
                    Assert.AreEqual(ToolDropErrorCodes.NoProject, noProject.ErrorCode);
                    Assert.IsFalse(vm.ApplyDroppedNode(noProject));
                    vm.ReportDropRejected(noProject);
                    Assert.IsFalse(vm.HasProject);
                    Assert.IsFalse(vm.IsDirty);
                }
            }
        }

        [TestMethod]
        public void ContextMenu_NodeOperations_RefreshCanvasSelectionPopupAndDirty_WithCancelAndFailureNoSideEffects()
        {
            using (var h = new Harness())
            {
                h.Vm.NewProject();
                FlowNodeViewModel camera = h.DropAndApply("Camera", 200.0, 200.0);
                FlowNodeViewModel matchingA = h.DropAndApply("Matching", 300.0, 300.0);
                FlowNodeViewModel matchingB = h.DropAndApply("Matching", 400.0, 400.0);
                Assert.AreEqual(3, h.Vm.Nodes.Count);
                var nodesCollection = h.Vm.Nodes;

                // 初始右键菜单：粘贴参数不可用、断开连接始终为能力占位不可用（不模拟断线）。
                NodeEditMenu initialMenu = h.Vm.BuildNodeContextMenu(matchingB);
                Assert.IsNotNull(initialMenu);
                Assert.IsTrue(initialMenu.Find(NodeEditAction.Disconnect).IsAvailable == false);
                Assert.AreEqual(NodeEditErrorCodes.CapabilityDisconnectNotInstalled, initialMenu.Find(NodeEditAction.Disconnect).UnavailableCode);
                Assert.IsFalse(initialMenu.Find(NodeEditAction.PasteParameters).IsAvailable);

                // 复制参数（剪贴板进入视图模型）→ 同类型节点粘贴参数可用、异类型节点仍不可用。
                NodeEditResult copyParamsResult = h.Vm.RequestNodeEdit(matchingA, h.MenuItem(matchingA, NodeEditAction.CopyParameters));
                Assert.IsInstanceOfType(copyParamsResult, typeof(NodeCopyParametersEditResult));
                Assert.IsTrue(h.Vm.ParameterClipboard.HasValue);
                Assert.AreEqual(matchingA.NodeId, h.Vm.ParameterClipboard.SourceNodeId);
                Assert.IsTrue(h.MenuItem(matchingB, NodeEditAction.PasteParameters).IsAvailable);
                Assert.IsFalse(h.MenuItem(camera, NodeEditAction.PasteParameters).IsAvailable);

                // 修改来源参数后再粘贴到 matchingB：参数深拷贝隔离并真实写入，浮窗内容同步刷新。
                var sourceParams = (JObject)matchingA.Node.Parameters;
                sourceParams["mMinScore"] = 0.77;
                h.Vm.RequestNodeEdit(matchingA, h.MenuItem(matchingA, NodeEditAction.CopyParameters));
                h.Vm.SelectNode(matchingB);
                h.Vm.OpenNodeParametersCommand.Execute(matchingB);
                Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                Assert.AreEqual("模板匹配2", h.Vm.ParameterPopupTitle);

                NodeEditResult pasteResult = h.Vm.RequestNodeEdit(matchingB, h.MenuItem(matchingB, NodeEditAction.PasteParameters));
                Assert.IsInstanceOfType(pasteResult, typeof(NodePasteParametersEditResult));
                Assert.IsTrue(((NodePasteParametersEditResult)pasteResult).Changed);
                Assert.AreEqual(0.77, (double)((JObject)matchingB.Node.Parameters)["mMinScore"], 1e-9);
                Assert.IsTrue(h.Vm.ParameterPopupRows.Any(row => row.Key == "mMinScore" && row.ValueText == "0.77"), "粘贴参数后参数浮窗内容必须刷新");
                Assert.IsTrue(h.Vm.IsDirty);

                // 重命名：用户取消 → 不变；用户输入 → 节点 ID 不变、名称与浮窗标题、面包屑与画布视图模型刷新。
                h.Dialogs.RenameAnswers.Enqueue(null);
                string beforeRenameCancel = DescribeDocument(h.Vm.Session);
                NodeEditResult renameCanceled = h.Vm.RequestNodeEdit(matchingB, h.MenuItem(matchingB, NodeEditAction.Rename));
                Assert.IsNull(renameCanceled);
                Assert.AreEqual(1, h.Dialogs.RenameRequests.Count);
                Assert.AreEqual(beforeRenameCancel, DescribeDocument(h.Vm.Session));
                Assert.AreEqual("模板匹配2", matchingB.Name);

                string matchingBIdBeforeRename = matchingB.NodeId;
                h.Dialogs.RenameAnswers.Enqueue("定位节点乙");
                NodeEditResult renameResult = h.Vm.RequestNodeEdit(matchingB, h.MenuItem(matchingB, NodeEditAction.Rename));
                Assert.IsInstanceOfType(renameResult, typeof(NodeRenameEditResult));
                Assert.AreEqual(matchingBIdBeforeRename, matchingB.NodeId, "重命名不得改变永久 ID");
                Assert.AreEqual("定位节点乙", matchingB.Name);
                Assert.AreEqual("定位节点乙", h.Vm.ParameterPopupTitle, "参数浮窗标题必须随重命名刷新");
                Assert.AreEqual("定位节点乙", h.Vm.BreadcrumbNodeName);
                Assert.AreEqual("定位节点乙", h.Vm.SelectedNodeName);

                // 重命名冲突：显式失败并弹错误，不修改文档。
                string beforeConflict = DescribeDocument(h.Vm.Session);
                h.Dialogs.RenameAnswers.Enqueue(camera.Name);
                int errorsBefore = h.Dialogs.ErrorTitles.Count;
                Assert.IsNull(h.Vm.RequestNodeEdit(matchingB, h.MenuItem(matchingB, NodeEditAction.Rename)));
                Assert.AreEqual(errorsBefore + 1, h.Dialogs.ErrorTitles.Count);
                StringAssert.Contains(h.Dialogs.ErrorMessages[h.Dialogs.ErrorMessages.Count - 1], NodeEditErrorCodes.RenameNameConflict);
                Assert.AreEqual(beforeConflict, DescribeDocument(h.Vm.Session));
                Assert.AreEqual("定位节点乙", matchingB.Name);

                // 禁用/启用：状态文案、浮窗状态、面包屑同步刷新；再次启用。
                NodeEditResult disableResult = h.Vm.RequestNodeEdit(matchingB, h.MenuItem(matchingB, NodeEditAction.SetEnabled));
                Assert.IsInstanceOfType(disableResult, typeof(NodeEnabledEditResult));
                Assert.IsFalse(matchingB.IsEnabled);
                Assert.AreEqual("已禁用", matchingB.StatusText);
                Assert.AreEqual("已禁用", h.Vm.ParameterPopupStatusText);
                Assert.AreEqual("已禁用", h.Vm.BreadcrumbNodeStatus);
                Assert.AreEqual("启用", h.MenuItem(matchingB, NodeEditAction.SetEnabled).Label, "禁用后菜单项应切换为“启用”");
                NodeEditResult enableResult = h.Vm.RequestNodeEdit(matchingB, h.MenuItem(matchingB, NodeEditAction.SetEnabled));
                Assert.IsInstanceOfType(enableResult, typeof(NodeEnabledEditResult));
                Assert.IsTrue(matchingB.IsEnabled);
                Assert.AreEqual("启用", matchingB.StatusText);
                Assert.AreEqual("启用", h.Vm.ParameterPopupStatusText);

                // 复制节点：新永久 ID、追加到流程末尾、画布节点集合原位追加并选中副本，集合实例不变。
                NodeEditResult copyResult = h.Vm.RequestNodeEdit(matchingB, h.MenuItem(matchingB, NodeEditAction.Copy));
                Assert.IsInstanceOfType(copyResult, typeof(NodeCopyEditResult));
                var copy = (NodeCopyEditResult)copyResult;
                Assert.AreNotEqual(matchingB.NodeId, copy.NewNodeId);
                Assert.AreEqual(4, h.Vm.Nodes.Count);
                Assert.AreSame(nodesCollection, h.Vm.Nodes, "复制节点不得替换画布节点集合实例");
                Assert.AreSame(h.Vm.Nodes[3], h.Vm.SelectedNode, "复制后应选中新副本");
                Assert.AreEqual(copy.NewNodeName, h.Vm.Nodes[3].Name);
                Assert.AreEqual(copy.NewNodeId, h.Vm.Nodes[3].NodeId);
                Assert.AreEqual("4 节点", h.Vm.SelectedFlow.NodeCountText);
                Assert.AreEqual("共 4 个节点", h.Vm.FlowMetaText);

                // 直接修改参数制造引用影响，删除 camera 需要确认：取消 → 零修改；确认 → 删除但保留悬空引用原文。
                var matchingParams = ((JObject)matchingA.Node.Parameters);
                matchingParams["mImages"] = "@" + camera.NodeId + ":Image";
                h.Vm.SelectNode(camera);
                string beforeDelete = DescribeDocument(h.Vm.Session);
                h.Dialogs.DeleteImpactConfirmChoices.Enqueue(false);
                Assert.IsNull(h.Vm.RequestNodeEdit(camera, h.MenuItem(camera, NodeEditAction.Delete)));
                Assert.AreEqual(1, h.Dialogs.DeleteImpactConfirmMessages.Count);
                StringAssert.Contains(h.Dialogs.DeleteImpactConfirmMessages[0], "引用");
                StringAssert.Contains(h.Dialogs.DeleteImpactConfirmMessages[0], camera.Name);
                StringAssert.Contains(h.Dialogs.DeleteImpactConfirmMessages[0], "模板匹配1");
                Assert.AreEqual(beforeDelete, DescribeDocument(h.Vm.Session), "取消删除必须零修改");
                Assert.AreEqual(4, h.Vm.Nodes.Count);
                Assert.AreSame(camera, h.Vm.SelectedNode);

                h.Dialogs.DeleteImpactConfirmChoices.Enqueue(true);
                NodeEditResult deleteResult = h.Vm.RequestNodeEdit(camera, h.MenuItem(camera, NodeEditAction.Delete));
                Assert.IsInstanceOfType(deleteResult, typeof(NodeDeleteEditResult));
                Assert.AreEqual(3, h.Vm.Nodes.Count);
                Assert.IsFalse(h.Vm.Nodes.Contains(camera));
                Assert.IsNull(h.Vm.SelectedNode, "删除选中节点后必须清空选择");
                Assert.IsFalse(h.Vm.IsParameterPopupVisible, "删除浮窗所属节点后必须关闭参数浮窗");
                Assert.IsTrue(h.Vm.IsDirty);
                Assert.AreEqual("@" + camera.NodeId + ":Image", (string)((JObject)matchingA.Node.Parameters)["mImages"], "删除节点不得静默改写剩余引用");
                NodeLayoutEntry removedLayout;
                Assert.IsFalse(StudioLayoutService.TryGetNodeLayout(h.Vm.Session.Document, "流程1", camera.NodeId, out removedLayout), "删除节点必须清理其布局条目");

                // 无引用影响的删除（新复制副本）直接执行，不弹确认；画布节点保持同一集合实例。
                FlowNodeViewModel copied = h.Vm.Nodes.Single(item => item.NodeId == copy.NewNodeId);
                h.Vm.SelectNode(copied);
                int confirmCountBefore = h.Dialogs.DeleteImpactConfirmMessages.Count;
                NodeEditResult deleteCopy = h.Vm.ExecuteNodeEdit(copied, new DeleteNodeEditRequest(copied.NodeId));
                Assert.IsInstanceOfType(deleteCopy, typeof(NodeDeleteEditResult));
                Assert.AreEqual(confirmCountBefore, h.Dialogs.DeleteImpactConfirmMessages.Count);
                Assert.AreEqual(2, h.Vm.Nodes.Count);
                Assert.AreSame(nodesCollection, h.Vm.Nodes);
                Assert.AreEqual("2 节点", h.Vm.SelectedFlow.NodeCountText);
            }
        }

        [TestMethod]
        public void ManualLink_PrecheckAndOrderChangePrompt_AllowsCancel_AppliesOnlyOnConfirm_AndRoundTripsThroughVy()
        {
            using (var h = new Harness())
            {
                h.Vm.NewProject();
                FlowNodeViewModel a = h.DropAndApply("Camera", 200.0, 100.0);
                FlowNodeViewModel b = h.DropAndApply("Delay", 200.0, 200.0);
                FlowNodeViewModel c = h.DropAndApply("Matching", 200.0, 300.0);
                var nodesCollection = h.Vm.Nodes;
                h.Vm.SelectNode(b);

                // 先保存到基线（干净态），确保后续断言“取消不标脏 / 确认才标脏”有效。
                string vyPath = Path.Combine(h.WorkDirectory, "连线顺序.VY");
                h.Dialogs.SaveAsPaths.Enqueue(vyPath);
                h.Vm.Save();
                Assert.IsFalse(h.Vm.IsDirty);

                // 预检只读：A → C 允许，计划将 C 移到 A 正后方，文档与界面顺序不变。
                string before = DescribeDocument(h.Vm.Session);
                StudioLinkPrecheckResult precheck = h.Vm.PreviewLinkNodes(a, c);
                Assert.IsNotNull(precheck);
                Assert.IsTrue(precheck.CanApply, precheck.ErrorMessage);
                CollectionAssert.AreEqual(new[] { "Camera", "Delay", "Matching" }, h.Vm.Nodes.Select(node => node.ToolTypeId).ToList());
                Assert.AreEqual(before, DescribeDocument(h.Vm.Session), "预览预检不得修改文档");
                Assert.AreEqual(0, h.Dialogs.LinkOrderConfirmMessages.Count);

                // 用户取消顺序调整：明确提示变化内容，文档/顺序/脏状态保持不变。
                h.Dialogs.LinkOrderConfirmChoices.Enqueue(false);
                StudioLinkRequestOutcome canceled = h.Vm.RequestLinkNodes(a, c);
                Assert.AreEqual(StudioLinkRequestOutcome.Cancelled, canceled);
                Assert.AreEqual(1, h.Dialogs.LinkOrderConfirmMessages.Count);
                string prompt = h.Dialogs.LinkOrderConfirmMessages[0];
                StringAssert.Contains(prompt, "图像采集1 → 模板匹配1");
                StringAssert.Contains(prompt, "会改变流程的执行顺序");
                StringAssert.Contains(prompt, "当前顺序：图像采集1 → 延时1 → 模板匹配1");
                StringAssert.Contains(prompt, "调整后顺序：图像采集1 → 模板匹配1 → 延时1");
                StringAssert.Contains(prompt, "不会自动绑定数据链接");
                Assert.AreEqual(before, DescribeDocument(h.Vm.Session), "取消顺序调整不得修改文档");
                Assert.AreEqual(3, h.Vm.Nodes.Count);
                Assert.AreEqual("Camera", h.Vm.Nodes[0].ToolTypeId);
                Assert.AreEqual("Matching", h.Vm.Nodes[2].ToolTypeId);
                Assert.IsFalse(h.Vm.IsDirty, "取消顺序调整不得标脏");
                Assert.AreSame(b, h.Vm.SelectedNode, "取消后选中节点保持不变");

                // 用户确认：原子重排文档与画布视图模型顺序，不替换集合实例，不改参数/布局，选中节点保持。
                string paramsBefore = a.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None)
                    + "|" + b.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None)
                    + "|" + c.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None);
                string layoutBefore = h.Vm.Session.Document.Extensions[StudioLayoutService.ExtensionKey].ToString(Newtonsoft.Json.Formatting.None);
                h.Dialogs.LinkOrderConfirmChoices.Enqueue(true);
                StudioLinkRequestOutcome applied = h.Vm.RequestLinkNodes(a, c);
                Assert.AreEqual(StudioLinkRequestOutcome.Applied, applied);
                Assert.AreEqual(2, h.Dialogs.LinkOrderConfirmMessages.Count);
                Assert.AreSame(nodesCollection, h.Vm.Nodes, "顺序调整必须原位移动既有节点视图模型，不替换集合实例");
                CollectionAssert.AreEqual(new[] { "Camera", "Matching", "Delay" }, h.Vm.Nodes.Select(node => node.ToolTypeId).ToList());
                CollectionAssert.AreEqual(new[] { "Camera", "Matching", "Delay" }, h.Vm.SelectedFlow.Flow.Nodes.Select(node => node.ToolTypeId).ToList());
                Assert.AreSame(b, h.Vm.SelectedNode, "顺序调整后选中节点保持不变");
                Assert.AreEqual(0, h.Vm.Nodes[0].Ordinal, "重排后节点序号视图模型需同步");
                Assert.AreEqual(1, h.Vm.Nodes[1].Ordinal, "重排后节点序号视图模型需同步");
                Assert.AreEqual(2, h.Vm.Nodes[2].Ordinal, "重排后节点序号视图模型需同步");
                Assert.AreEqual(paramsBefore, a.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None)
                    + "|" + b.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None)
                    + "|" + c.Node.Parameters.ToString(Newtonsoft.Json.Formatting.None), "手动连线不得自动绑定或改写任何节点参数");
                Assert.AreEqual(layoutBefore, h.Vm.Session.Document.Extensions[StudioLayoutService.ExtensionKey].ToString(Newtonsoft.Json.Formatting.None), "手动连线不得改写布局扩展");
                Assert.IsTrue(h.Vm.IsDirty, "确认应用顺序调整后必须标脏");
                StringAssert.Contains(h.Vm.StatusMessage, "已调整执行顺序");

                // 已相邻：无操作、不弹确认、不改文档。
                string afterApplied = DescribeDocument(h.Vm.Session);
                int confirmCount = h.Dialogs.LinkOrderConfirmMessages.Count;
                StudioLinkRequestOutcome noop = h.Vm.RequestLinkNodes(a, c);
                Assert.AreEqual(StudioLinkRequestOutcome.NoOp, noop);
                Assert.AreEqual(confirmCount, h.Dialogs.LinkOrderConfirmMessages.Count, "已相邻时不应弹出顺序变化确认");
                Assert.AreEqual(afterApplied, DescribeDocument(h.Vm.Session));

                // 保存并复开：新的执行顺序必须持久化还原。
                h.Vm.Save();
                Assert.IsFalse(h.Vm.IsDirty);

                var reopenDialogs = new FakeDialogService();
                using (var reopenGateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(h.WorkDirectory)))
                {
                    var reopenedVm = new StudioWindowViewModel(reopenGateway, reopenDialogs, Catalog.Value);
                    reopenDialogs.OpenPaths.Enqueue(vyPath);
                    reopenedVm.OpenProjectCommand.Execute(null);
                    CollectionAssert.AreEqual(new[] { "Camera", "Matching", "Delay" }, reopenedVm.Nodes.Select(node => node.ToolTypeId).ToList(), "复开后必须保持调整后的执行顺序");
                    Assert.AreEqual(a.NodeId, reopenedVm.Nodes[0].NodeId);
                    Assert.AreEqual(c.NodeId, reopenedVm.Nodes[1].NodeId);
                    Assert.AreEqual(b.NodeId, reopenedVm.Nodes[2].NodeId);
                }
            }
        }

        [TestMethod]
        public void ManualLink_RejectsSelfAndDependencyBreak_WithoutMutation_AndProtectedProjectBlocksAllEditing()
        {
            using (var h = new Harness())
            {
                h.Vm.NewProject();
                FlowNodeViewModel camera = h.DropAndApply("Camera", 200.0, 100.0);
                FlowNodeViewModel matching = h.DropAndApply("Matching", 200.0, 200.0);
                FlowNodeViewModel delay = h.DropAndApply("Delay", 200.0, 300.0);
                ((JObject)matching.Node.Parameters)["mImages"] = "@" + camera.NodeId + ":Image";

                string before = DescribeDocument(h.Vm.Session);

                // 自环拒绝。
                StudioLinkPrecheckResult self = h.Vm.PreviewLinkNodes(camera, camera);
                Assert.IsNotNull(self);
                Assert.IsFalse(self.CanApply);
                Assert.AreEqual(StudioLinkErrorCodes.SelfLoop, self.ErrorCode);
                int errorsBefore = h.Dialogs.ErrorTitles.Count;
                Assert.AreEqual(StudioLinkRequestOutcome.Rejected, h.Vm.RequestLinkNodes(camera, camera));
                Assert.AreEqual(errorsBefore + 1, h.Dialogs.ErrorTitles.Count);
                Assert.AreEqual("无法建立连线", h.Dialogs.ErrorTitles[h.Dialogs.ErrorTitles.Count - 1]);
                Assert.AreEqual(before, DescribeDocument(h.Vm.Session));

                // 破坏数据依赖：Matching 引用 Camera 输出，把 Camera 移到 Matching 之后会先执行消费节点 → 拒绝。
                StudioLinkPrecheckResult dependency = h.Vm.PreviewLinkNodes(matching, camera);
                Assert.IsNotNull(dependency);
                Assert.IsFalse(dependency.CanApply);
                Assert.AreEqual(StudioLinkErrorCodes.BreaksDataDependency, dependency.ErrorCode);
                Assert.AreEqual(1, dependency.Conflicts.Count);
                Assert.AreEqual(matching.NodeId, dependency.Conflicts[0].ConsumerNodeId);
                Assert.AreEqual(camera.NodeId, dependency.Conflicts[0].ProducerNodeId);
                Assert.AreEqual(StudioLinkRequestOutcome.Rejected, h.Vm.RequestLinkNodes(matching, camera));
                StringAssert.Contains(h.Dialogs.ErrorMessages[h.Dialogs.ErrorMessages.Count - 1], "消费节点");
                StringAssert.Contains(h.Dialogs.ErrorMessages[h.Dialogs.ErrorMessages.Count - 1], "生产者");
                Assert.AreEqual(0, h.Dialogs.LinkOrderConfirmMessages.Count, "预检拒绝不得进入顺序确认");
                Assert.AreEqual(before, DescribeDocument(h.Vm.Session), "拒绝连线必须零修改");
                CollectionAssert.AreEqual(new[] { "Camera", "Matching", "Delay" }, h.Vm.Nodes.Select(node => node.ToolTypeId).ToList());

                // 有效连线：Delay → Camera? Delay 位于 Camera 之后、Camera 被移到 Delay 之后会破坏依赖 → 用 Delay 作为源把 camera 移后仍破坏；
                // 改用 Camera → Delay（把 Delay 移到 Camera 之后，Matching 引用 Camera 仍成立）应允许。
                StudioLinkPrecheckResult allowed = h.Vm.PreviewLinkNodes(camera, delay);
                Assert.IsNotNull(allowed);
                Assert.IsTrue(allowed.CanApply, allowed.ErrorMessage);
            }

            // 只读保护（v3 .VY 含未识别工具）：拖入、右键菜单、节点编辑、手动连线、保存全部被阻断且零副作用。
            using (var h = new Harness())
            {
                ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
                document.Metadata = new ProjectMetadata { Name = "受保护工程" };
                var flow = new ProjectFlow<JObject> { Name = "定位流程" };
                flow.Nodes.Add(new ProjectNode
                {
                    Id = "n_0001",
                    ToolTypeId = "Camera",
                    Name = "图像采集0",
                    Parameters = new JObject { ["mImageSource"] = "指定图像" }
                });
                flow.Nodes.Add(new ProjectNode
                {
                    Id = "n_0002",
                    ToolTypeId = "ScrewResult",
                    Name = "锁付判定0",
                    Parameters = new JObject { ["datum"] = "@n_0001:Image" }
                });
                document.Flows.Add(flow);
                string packagePath = Path.Combine(h.WorkDirectory, "受保护.VY");
                VyPackageWriter.WriteFile(packagePath, document, h.WorkDirectory, StudioTestEnv.NewOptions(h.WorkDirectory));
                byte[] bytesBefore = File.ReadAllBytes(packagePath);

                h.Dialogs.OpenPaths.Enqueue(packagePath);
                h.Vm.OpenProject();
                Assert.IsTrue(h.Vm.IsReadOnlyProtected);
                Assert.IsFalse(h.Vm.CanEdit);
                Assert.IsFalse(h.Vm.CanSave);
                Assert.AreEqual(2, h.Vm.Nodes.Count);
                FlowNodeViewModel cameraNode = h.Vm.Nodes[0];
                FlowNodeViewModel screwNode = h.Vm.Nodes[1];
                string protectedBefore = DescribeDocument(h.Vm.Session);

                // 拖入：服务拒绝只读保护，视图模型不追加节点，不标脏。
                ToolDropResult dropResult = h.TryDrop("Camera", 200.0, 200.0);
                Assert.IsTrue(dropResult.IsRejected);
                Assert.AreEqual(ToolDropErrorCodes.ReadOnlyProtected, dropResult.ErrorCode);
                Assert.IsFalse(h.Vm.ApplyDroppedNode(dropResult));
                h.Vm.ReportDropRejected(dropResult);
                Assert.AreEqual(2, h.Vm.Nodes.Count);
                Assert.IsFalse(h.Vm.IsDirty);
                StringAssert.Contains(h.Vm.StatusMessage, "只读保护");

                // 右键菜单：全部节点动作不可用（含断开连接占位）；即使直接调用执行入口也被阻断。
                NodeEditMenu menu = h.Vm.BuildNodeContextMenu(cameraNode);
                Assert.IsNotNull(menu);
                Assert.IsTrue(menu.IsBlocked);
                foreach (NodeEditMenuItem item in menu.Items)
                {
                    Assert.IsFalse(item.IsAvailable, "只读保护下菜单项必须不可用：" + item.Action);
                }

                Assert.IsNull(h.Vm.RequestNodeEdit(cameraNode, menu.Find(NodeEditAction.Delete)));
                Assert.IsNull(h.Vm.ExecuteNodeEdit(cameraNode, new DeleteNodeEditRequest(cameraNode.NodeId, true)));
                Assert.IsNull(h.Vm.ExecuteNodeEdit(cameraNode, new RenameNodeEditRequest(cameraNode.NodeId, "新名")));
                Assert.IsNull(h.Vm.ExecuteNodeEdit(cameraNode, new SetNodeEnabledEditRequest(cameraNode.NodeId, false)));
                Assert.IsNull(h.Vm.ExecuteNodeEdit(screwNode, new CopyNodeEditRequest(screwNode.NodeId)));

                // 手动连线：预检为 null（不可编辑），请求被阻断且不弹确认、不改顺序。
                Assert.IsNull(h.Vm.PreviewLinkNodes(cameraNode, screwNode));
                Assert.AreEqual(StudioLinkRequestOutcome.Blocked, h.Vm.RequestLinkNodes(cameraNode, screwNode));
                Assert.AreEqual(0, h.Dialogs.LinkOrderConfirmMessages.Count);

                // 保存被阻断：视图模型不写文件，原件字节与文档均不变；尝试关闭无需提示。
                Assert.IsTrue(h.Vm.TryClose());
                Assert.AreEqual(0, h.Dialogs.SaveChangesRequests.Count, "只读保护工程关闭不应弹保存确认");
                Assert.AreEqual(protectedBefore, DescribeDocument(h.Vm.Session), "只读保护下所有入口不得修改文档");
                CollectionAssert.AreEqual(bytesBefore, File.ReadAllBytes(packagePath), "只读保护下不得改写 .VY 原件");
                Assert.IsFalse(h.Vm.IsDirty);
            }

            // 旧版受保护工程（无节点 ID）：右键菜单返回 null，拖入与连线同样被阻断且原件不变。
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteDomainLegacyV2File(h.WorkDirectory, "旧版受保护.rvproj.json");
                byte[] bytesBefore = File.ReadAllBytes(legacyPath);
                h.Dialogs.ImportPaths.Enqueue(legacyPath);
                h.Vm.ImportLegacyProject();
                Assert.IsTrue(h.Vm.IsReadOnlyProtected);
                string before = DescribeDocument(h.Vm.Session);
                Assert.IsNull(h.Vm.BuildNodeContextMenu(h.Vm.Nodes[0]));
                ToolDropResult drop = h.TryDrop("Camera", 200.0, 200.0);
                Assert.AreEqual(ToolDropErrorCodes.ReadOnlyProtected, drop.ErrorCode);
                Assert.IsFalse(h.Vm.ApplyDroppedNode(drop));
                Assert.AreEqual(StudioLinkRequestOutcome.Blocked, h.Vm.RequestLinkNodes(h.Vm.Nodes[0], h.Vm.Nodes[1]));
                Assert.AreEqual(before, DescribeDocument(h.Vm.Session));
                CollectionAssert.AreEqual(bytesBefore, File.ReadAllBytes(legacyPath));
                Assert.IsFalse(h.Vm.IsDirty);
            }
        }

        [TestMethod]
        public void CloseConfirmation_AfterRealEdits_HonorsCancelDontSaveAndSave_AndKeepsSceneOnCancel()
        {
            using (var h = new Harness())
            {
                h.Vm.NewProject();
                FlowNodeViewModel node = h.DropAndApply("Camera", 250.0, 220.0);
                Assert.IsTrue(h.Vm.IsDirty);

                // 取消关闭：保持未关闭、保留现场与脏状态。
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Cancel);
                Assert.IsFalse(h.Vm.TryClose());
                Assert.AreEqual(1, h.Dialogs.SaveChangesRequests.Count);
                Assert.IsTrue(h.Vm.IsDirty);
                Assert.AreEqual(1, h.Vm.Nodes.Count);
                StringAssert.Contains(h.Vm.StatusMessage, "已取消关闭");

                // 选择保存但另存为取消：仍中止关闭并保持现场。
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Save);
                h.Dialogs.SaveAsPaths.Enqueue(null);
                Assert.IsFalse(h.Vm.TryClose());
                Assert.AreEqual(2, h.Dialogs.SaveChangesRequests.Count);
                Assert.AreEqual(1, h.Dialogs.SaveAsRequests.Count);
                Assert.IsTrue(h.Vm.IsDirty);
                Assert.AreEqual(1, h.Vm.Nodes.Count);

                // 选择保存并给出路径：写入 .VY 后允许关闭且脏状态清除。
                string vyPath = Path.Combine(h.WorkDirectory, "关闭前保存.VY");
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Save);
                h.Dialogs.SaveAsPaths.Enqueue(vyPath);
                Assert.IsTrue(h.Vm.TryClose());
                Assert.IsTrue(File.Exists(vyPath));
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.AreEqual("Veyora Vision — 关闭前保存.VY", h.Vm.WindowTitle);

                // 再次编辑标脏后选择“不保存”：允许关闭且不再弹提示写盘。
                node = h.Vm.Nodes[0];
                Assert.IsTrue(h.Vm.MoveNodeTo(node, node.X + 30.0, node.Y + 10.0));
                Assert.IsTrue(h.Vm.IsDirty);
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                Assert.IsTrue(h.Vm.TryClose());
                Assert.AreEqual(4, h.Dialogs.SaveChangesRequests.Count);
                Assert.IsTrue(h.Vm.IsDirty, "选择不保存只影响关闭决策，不伪造成已保存");
            }
        }

        private sealed class DisposableDirectory : IDisposable
        {
            public DisposableDirectory(string path)
            {
                Path = path;
            }

            public string Path { get; }

            public void Dispose()
            {
                StudioTestEnv.DeleteDirectoryQuietly(Path);
            }
        }
    }
}
