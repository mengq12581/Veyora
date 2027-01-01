using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.B1c.DropTests
{
    /// <summary>
    /// 工具卡拖拽状态机与强类型事件交接测试（纯逻辑、无窗口）：
    /// 拖动阈值、Esc/画布外/丢失捕获取消不生成节点、画布内释放生成节点并触发 DropCompleted、
    /// 只读保护/无工程/非当前流程/未知工具触发 DropRejected，以及控制器完成/取消后可复用。
    /// </summary>
    [TestClass]
    public sealed class DropControllerTests
    {
        private static readonly Lazy<IReadOnlyList<VisionToolDescriptor>> RealCatalog =
            new Lazy<IReadOnlyList<VisionToolDescriptor>>(DropTestEnv.LoadRealCatalog);

        private sealed class Recording
        {
            public List<ToolDragEventArgs> Started { get; } = new List<ToolDragEventArgs>();

            public List<ToolDragEventArgs> Moved { get; } = new List<ToolDragEventArgs>();

            public List<ToolNodeDropEventArgs> Completed { get; } = new List<ToolNodeDropEventArgs>();

            public List<ToolNodeDropEventArgs> Rejected { get; } = new List<ToolNodeDropEventArgs>();

            public List<ToolDragCanceledEventArgs> Canceled { get; } = new List<ToolDragCanceledEventArgs>();
        }

        private static ToolDropController CreateController(out Recording recording)
        {
            var controller = new ToolDropController(new ToolNodeCreationService(RealCatalog.Value));
            var captured = new Recording();
            controller.DragStarted += (sender, e) => captured.Started.Add(e);
            controller.DragMoved += (sender, e) => captured.Moved.Add(e);
            controller.DropCompleted += (sender, e) => captured.Completed.Add(e);
            controller.DropRejected += (sender, e) => captured.Rejected.Add(e);
            controller.DragCanceled += (sender, e) => captured.Canceled.Add(e);
            recording = captured;
            return controller;
        }

        [TestMethod]
        public void Drag_BelowThreshold_DoesNotStart_AndCompleteCancelsAsBelowThreshold()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            Assert.IsTrue(controller.IsActive);
            Assert.IsFalse(controller.IsDragging);
            Assert.AreEqual(ToolTypeIds.Matching, controller.ActiveToolTypeId);

            // 位移 (3,3) 未超过阈值（与画布节点拖动一致：严格大于 3 才进入拖拽）。
            controller.Move(DropTestEnv.SurfaceAt(103.0, 103.0));
            Assert.IsFalse(controller.IsDragging);
            Assert.AreEqual(0, record.Started.Count);
            Assert.AreEqual(0, record.Moved.Count);

            ToolDropResult result = controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), DropTestEnv.WrapEditable(document), flow);

            Assert.IsNotNull(result);
            Assert.IsTrue(result.IsCancelled);
            Assert.AreEqual(ToolDragCancelReason.BelowThreshold, result.CancelReason);
            Assert.AreEqual(1, record.Canceled.Count);
            Assert.AreEqual(ToolDragCancelReason.BelowThreshold, record.Canceled[0].Reason);
            Assert.AreEqual(ToolTypeIds.Matching, record.Canceled[0].ToolTypeId);
            Assert.AreEqual(0, record.Completed.Count);
            Assert.AreEqual(0, record.Rejected.Count);
            Assert.IsFalse(controller.IsActive);
            Assert.AreEqual(0, flow.Nodes.Count, "未进入拖拽态的点击不得创建节点");
            Assert.IsNull(document.Extensions);
        }

        [TestMethod]
        public void Drag_ThresholdBoundary_StartsOnlyWhenMovementExceedsThreeDip()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Camera, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(103.0, 100.0));
            Assert.IsFalse(controller.IsDragging, "水平位移恰好 3 DIP 不进入拖拽");
            controller.Move(DropTestEnv.SurfaceAt(103.01, 100.0));
            Assert.IsTrue(controller.IsDragging, "超过 3 DIP 才进入拖拽");
            Assert.AreEqual(1, record.Started.Count);
            Assert.AreEqual(1, record.Moved.Count);
            controller.Cancel(ToolDragCancelReason.Escape);
        }

        [TestMethod]
        public void Drag_ExceedsThreshold_RaisesStartedThenMoved_WithWorldCoordinatesAndInsideFlag()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            const double offsetX = 10.0;
            const double offsetY = 20.0;
            const double zoom = 2.0;

            // 起点在画布外（负坐标），先在浮层卡片上按下；超过阈值后进入拖拽。
            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceWithViewport(-30.0, 10.0, offsetX, offsetY, zoom)));
            controller.Move(DropTestEnv.SurfaceWithViewport(56.0, 40.0, offsetX, offsetY, zoom));

            Assert.AreEqual(1, record.Started.Count);
            Assert.AreEqual(1, record.Moved.Count);
            ToolDragEventArgs started = record.Started[0];
            Assert.AreEqual(ToolTypeIds.Matching, started.ToolTypeId);
            Assert.IsTrue(started.IsInsideCanvas);
            Assert.IsTrue(started.HasValidWorldPosition);
            Assert.AreEqual(23.0, started.WorldX, 1e-9, "worldX = (56 - 10) / 2");
            Assert.AreEqual(10.0, started.WorldY, 1e-9, "worldY = (40 - 20) / 2");
            Assert.AreEqual(56.0, started.HostX, 1e-9);
            Assert.AreEqual(40.0, started.HostY, 1e-9);

            controller.Move(DropTestEnv.SurfaceWithViewport(100.0, 80.0, offsetX, offsetY, zoom));
            Assert.AreEqual(1, record.Started.Count, "DragStarted 只在首次进入拖拽时触发一次");
            Assert.AreEqual(2, record.Moved.Count);
            ToolDragEventArgs moved = record.Moved[1];
            Assert.IsTrue(moved.IsInsideCanvas);
            Assert.AreEqual(45.0, moved.WorldX, 1e-9);
            Assert.AreEqual(30.0, moved.WorldY, 1e-9);

            controller.Move(DropTestEnv.SurfaceWithViewport(-20.0, 80.0, offsetX, offsetY, zoom));
            Assert.AreEqual(3, record.Moved.Count);
            Assert.IsFalse(record.Moved[2].IsInsideCanvas, "指针移出画布后提示层必须得知当前位置在画布外");

            controller.Cancel(ToolDragCancelReason.Escape);
            Assert.AreEqual(0, record.Completed.Count);
            Assert.AreEqual(0, record.Rejected.Count);
        }

        [TestMethod]
        public void CompleteInsideCanvas_CreatesNode_RaisesDropCompleted_WithTypedResultAndLayout()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            Assert.IsTrue(controller.IsDragging);

            ToolDropResult result = controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), DropTestEnv.WrapEditable(document), flow);

            Assert.IsNotNull(result);
            Assert.IsTrue(result.IsCreated);
            Assert.AreEqual(1, record.Completed.Count, "必须且仅触发一次 DropCompleted");
            Assert.AreSame(result, record.Completed[0].Result, "事件参数必须携带同一强类型结果对象");
            Assert.AreEqual(0, record.Rejected.Count);
            Assert.AreEqual(0, record.Canceled.Count);
            Assert.IsFalse(controller.IsActive);
            Assert.IsFalse(controller.IsDragging);

            Assert.AreEqual(1, flow.Nodes.Count);
            ProjectNode node = flow.Nodes[0];
            Assert.AreSame(node, result.Node);
            Assert.AreEqual("n_0001", result.NodeId);
            Assert.AreEqual("模板匹配1", result.NodeName);
            Assert.AreEqual(ToolTypeIds.Matching, result.ToolTypeId);
            Assert.AreEqual("流程1", result.FlowName);
            Assert.AreSame(flow, result.Flow);
            Assert.AreEqual("模板匹配", result.Descriptor.DisplayName);
            Assert.AreEqual(303.0, result.NodeX, 1e-9);
            Assert.AreEqual(277.0, result.NodeY, 1e-9);

            NodeLayoutEntry layout;
            Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(document, "流程1", "n_0001", out layout));
            Assert.AreEqual(303.0, layout.X, 1e-9);
            Assert.AreEqual(277.0, layout.Y, 1e-9);
            ProjectJson.Write(document);
        }

        [TestMethod]
        public void CompleteOutsideCanvas_CancelsAsOutsideCanvas_WithoutMutation()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            ToolDropResult result = controller.Complete(DropTestEnv.SurfaceAt(-20.0, 300.0), session, flow);

            Assert.IsNotNull(result);
            Assert.IsTrue(result.IsCancelled);
            Assert.AreEqual(ToolDragCancelReason.OutsideCanvas, result.CancelReason);
            Assert.AreEqual(1, record.Canceled.Count);
            Assert.AreEqual(ToolDragCancelReason.OutsideCanvas, record.Canceled[0].Reason);
            Assert.AreEqual(ToolTypeIds.Matching, record.Canceled[0].ToolTypeId);
            Assert.AreEqual(0, record.Completed.Count);
            Assert.AreEqual(0, record.Rejected.Count);
            Assert.IsFalse(controller.IsActive);
            Assert.AreEqual(0, flow.Nodes.Count, "画布外释放不得创建节点");
            Assert.IsNull(document.Extensions);

            // 右/下边界外同样取消。
            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            ToolDropResult rightOutside = controller.Complete(DropTestEnv.SurfaceAt(800.5, 300.0), session, flow);
            Assert.IsTrue(rightOutside.IsCancelled);
            Assert.AreEqual(ToolDragCancelReason.OutsideCanvas, rightOutside.CancelReason);
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.AreEqual(0, record.Completed.Count);
        }

        [TestMethod]
        public void CancelEscape_WhileDraggingOrArmed_RaisesDragCanceled_AndBlocksLaterComplete()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            // 已进入拖拽后按 Esc。
            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            Assert.IsTrue(controller.IsDragging);
            controller.Cancel(ToolDragCancelReason.Escape);

            Assert.IsFalse(controller.IsActive);
            Assert.IsFalse(controller.IsDragging);
            Assert.AreEqual(1, record.Canceled.Count);
            Assert.AreEqual(ToolDragCancelReason.Escape, record.Canceled[0].Reason);
            Assert.AreEqual(ToolTypeIds.Matching, record.Canceled[0].ToolTypeId);
            Assert.AreEqual(0, record.Completed.Count);
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.IsNull(document.Extensions);

            // 取消后再次 Complete 不得创建节点且不重复触发事件。
            Assert.IsNull(controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), session, flow));
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.AreEqual(1, record.Canceled.Count);
            Assert.AreEqual(0, record.Completed.Count);

            // 仅按下（未超过阈值）即按 Esc 也必须退出按下态。
            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            Assert.IsFalse(controller.IsDragging);
            controller.Cancel(ToolDragCancelReason.Escape);
            Assert.IsFalse(controller.IsActive);
            Assert.AreEqual(2, record.Canceled.Count);
            Assert.AreEqual(ToolDragCancelReason.Escape, record.Canceled[1].Reason);
            Assert.AreEqual(0, flow.Nodes.Count);
        }

        [TestMethod]
        public void Complete_ReadOnlyProtected_RaisesDropRejected_WithTypedResult_NoMutation()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData protectedSession = DropTestEnv.WrapProtected(document, "含未安装扩展的工站数据");

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            ToolDropResult result = controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), protectedSession, flow);

            Assert.IsNotNull(result);
            Assert.IsTrue(result.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.ReadOnlyProtected, result.ErrorCode);
            Assert.AreEqual(1, record.Rejected.Count);
            Assert.AreSame(result, record.Rejected[0].Result);
            Assert.AreEqual(0, record.Completed.Count);
            Assert.AreEqual(0, record.Canceled.Count);
            Assert.IsFalse(controller.IsActive);
            Assert.AreEqual(0, flow.Nodes.Count, "只读保护工程中释放必须拒绝且不写文档");
            Assert.IsNull(document.Extensions);
        }

        [TestMethod]
        public void Complete_NoProject_ForeignFlow_UnknownTool_RaiseDropRejected()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            ToolDropResult noProject = controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), null, null);
            Assert.IsTrue(noProject.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.NoProject, noProject.ErrorCode);

            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> currentFlow = document.Flows[0];
            ProjectFlow<JObject> foreignFlow = DropTestEnv.CreateV3Document("外部流程").Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);
            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            ToolDropResult foreign = controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), session, foreignFlow);
            Assert.IsTrue(foreign.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.FlowNotCurrent, foreign.ErrorCode);
            Assert.AreEqual(0, foreignFlow.Nodes.Count);
            Assert.AreEqual(0, currentFlow.Nodes.Count);

            Assert.IsTrue(controller.BeginDrag("ScrewResult", DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            ToolDropResult unknownTool = controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), session, currentFlow);
            Assert.IsTrue(unknownTool.IsRejected);
            Assert.AreEqual(ToolDropErrorCodes.UnknownTool, unknownTool.ErrorCode);

            Assert.AreEqual(3, record.Rejected.Count, "三次拒绝都必须发出 DropRejected");
            Assert.AreSame(noProject, record.Rejected[0].Result);
            Assert.AreSame(foreign, record.Rejected[1].Result);
            Assert.AreSame(unknownTool, record.Rejected[2].Result);
            Assert.AreEqual(0, record.Completed.Count);
            Assert.AreEqual(0, record.Canceled.Count);
            Assert.IsFalse(controller.IsActive);
            Assert.AreEqual(0, currentFlow.Nodes.Count);
        }

        [TestMethod]
        public void MoveAndCompleteWithoutBegin_AreIgnored_AndInvalidBeginReturnsFalse()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];

            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            Assert.IsNull(controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), DropTestEnv.WrapEditable(document), flow));
            controller.Cancel(ToolDragCancelReason.Escape);
            Assert.AreEqual(0, record.Started.Count);
            Assert.AreEqual(0, record.Moved.Count);
            Assert.AreEqual(0, record.Completed.Count);
            Assert.AreEqual(0, record.Rejected.Count);
            Assert.AreEqual(0, record.Canceled.Count);

            Assert.IsFalse(controller.BeginDrag(string.Empty, DropTestEnv.SurfaceAt(100.0, 100.0)));
            Assert.IsFalse(controller.BeginDrag("   ", DropTestEnv.SurfaceAt(100.0, 100.0)));
            Assert.IsFalse(controller.BeginDrag(ToolTypeIds.Matching, new DropSurface(double.NaN, 100.0, 800.0, 600.0, 0.0, 0.0, 1.0)));
            Assert.IsFalse(controller.IsActive);
            Assert.AreEqual(0, flow.Nodes.Count);
        }

        [TestMethod]
        public void BeginDrag_WhileActive_ReturnsFalse_AndKeepsFirstTool()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            Assert.IsFalse(controller.BeginDrag(ToolTypeIds.Camera, DropTestEnv.SurfaceAt(120.0, 120.0)));
            Assert.AreEqual(ToolTypeIds.Matching, controller.ActiveToolTypeId);

            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            ToolDropResult result = controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), DropTestEnv.WrapEditable(document), flow);

            Assert.IsTrue(result.IsCreated);
            Assert.AreEqual(ToolTypeIds.Matching, flow.Nodes[0].ToolTypeId);
            Assert.AreEqual(1, flow.Nodes.Count);
        }

        [TestMethod]
        public void Cancel_LostMouseCaptureAndAborted_RaiseTypedReasons_AndNeverMutate()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Camera, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            controller.Cancel(ToolDragCancelReason.LostMouseCapture);
            Assert.IsFalse(controller.IsActive);
            Assert.AreEqual(ToolDragCancelReason.LostMouseCapture, record.Canceled[0].Reason);
            Assert.AreEqual(ToolTypeIds.Camera, record.Canceled[0].ToolTypeId);

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Camera, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            controller.Cancel(ToolDragCancelReason.Aborted);
            Assert.IsFalse(controller.IsActive);
            Assert.AreEqual(ToolDragCancelReason.Aborted, record.Canceled[1].Reason);

            // 已空闲时再次 Cancel 不重复触发事件。
            controller.Cancel(ToolDragCancelReason.Escape);
            Assert.AreEqual(2, record.Canceled.Count);
            Assert.AreEqual(0, record.Completed.Count);
            Assert.AreEqual(0, flow.Nodes.Count);
            Assert.IsNull(document.Extensions);
        }

        [TestMethod]
        public void Controller_IsReusableAfterComplete_AndAllocatesNextIdentity()
        {
            ToolDropController controller;
            Recording record;
            controller = CreateController(out record);
            ProjectDocument<JObject> document = DropTestEnv.CreateV3Document();
            ProjectFlow<JObject> flow = document.Flows[0];
            StudioProjectSessionData session = DropTestEnv.WrapEditable(document);

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(100.0, 100.0)));
            controller.Move(DropTestEnv.SurfaceAt(400.0, 300.0));
            ToolDropResult first = controller.Complete(DropTestEnv.SurfaceAt(400.0, 300.0), session, flow);

            Assert.IsTrue(controller.BeginDrag(ToolTypeIds.Matching, DropTestEnv.SurfaceAt(150.0, 150.0)));
            controller.Move(DropTestEnv.SurfaceAt(500.0, 350.0));
            ToolDropResult second = controller.Complete(DropTestEnv.SurfaceAt(500.0, 350.0), session, flow);

            Assert.IsTrue(first.IsCreated && second.IsCreated);
            Assert.AreEqual("n_0001", first.NodeId);
            Assert.AreEqual("n_0002", second.NodeId);
            Assert.AreEqual("模板匹配1", first.NodeName);
            Assert.AreEqual("模板匹配2", second.NodeName);
            Assert.AreEqual(2, record.Completed.Count);
            Assert.AreEqual(2, flow.Nodes.Count);
            Assert.IsFalse(controller.IsActive);
            ProjectJson.Write(document);
        }
    }
}
