using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Controls;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Editing.Links;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-1c 输入修复补充回归（离屏 STA 窗口，不注入系统鼠标、不模拟 WPF 路由事件、不操控用户鼠标）：
    /// 1) 鼠标捕获失败（CaptureMouse 返回 false）时不得进入普通拖动或 Shift 连线拖动状态；
    /// 2) 已进入拖动状态后丢失捕获：普通拖动回滚到按下前原点且脏状态不变，Shift 连线取消、清提示、不改顺序不标脏；
    /// 3) 中断后重新选中、重新拖动提交布局或再次连线确认可用。
    /// 覆盖边界：通过离屏真实 MainWindow/FlowCanvasControl 直接调用真实输入处理器与状态入口，
    /// 不验证真实 Win32 鼠标捕获获取/丢失、物理鼠标、系统前台焦点切换或隐藏桌面下的真实捕获链路。
    /// </summary>
    [TestClass]
    public sealed class StudioInputFixLostCaptureTests
    {
        private const double HostWidth = 800.0;
        private const double HostHeight = 600.0;

        private static IReadOnlyList<VisionToolDescriptor> CreateDescriptors()
        {
            return new[]
            {
                CreateDescriptor(ToolTypeIds.Camera, "图像采集"),
                CreateDescriptor(ToolTypeIds.Delay, "延时"),
                CreateDescriptor(ToolTypeIds.Matching, "模板匹配")
            };
        }

        private static VisionToolDescriptor CreateDescriptor(string toolTypeId, string displayName)
        {
            return new VisionToolDescriptor(toolTypeId, "测试分类", displayName, null, null, null, () => new JObject());
        }

        private sealed class OffscreenHarness : IDisposable
        {
            public OffscreenHarness(string prefix)
            {
                WorkDirectory = StudioTestEnv.CreateTempDirectory(prefix);
                Dialogs = new FakeDialogService();
                Descriptors = CreateDescriptors();
                Gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(WorkDirectory));
                Vm = new StudioWindowViewModel(Gateway, Dialogs, Descriptors);
                DropService = new ToolNodeCreationService(Descriptors);
            }

            public string WorkDirectory { get; }

            public FakeDialogService Dialogs { get; }

            public IReadOnlyList<VisionToolDescriptor> Descriptors { get; }

            public StudioProjectSessionGateway Gateway { get; }

            public StudioWindowViewModel Vm { get; }

            public ToolNodeCreationService DropService { get; }

            public MainWindow Window { get; private set; }

            public FlowCanvasControl Canvas
            {
                get { return FindDescendant<FlowCanvasControl>(Window); }
            }

            public FlowNodeViewModel Drop(string toolTypeId, double hostX, double hostY)
            {
                var surface = new DropSurface(hostX, hostY, HostWidth, HostHeight, 0.0, 0.0, 1.0);
                ToolDropResult result = DropService.CreateNode(Vm.Session, Vm.SelectedFlow.Flow, toolTypeId, surface);
                Assert.IsTrue(result.IsCreated, "拖入创建失败：" + result.ErrorCode + " " + result.ErrorMessage);
                Assert.IsTrue(Vm.ApplyDroppedNode(result));
                return Vm.SelectedNode;
            }

            public void SaveBaseline(string fileName)
            {
                Dialogs.SaveAsPaths.Enqueue(Path.Combine(WorkDirectory, fileName));
                Vm.Save();
                Assert.IsFalse(Vm.IsDirty, "前置：保存后基线应为干净状态");
            }

            public void ShowWindow()
            {
                Window = new MainWindow(Vm, DropService)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -4000,
                    Top = -3000,
                    Width = 1280,
                    Height = 800,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                Window.Show();
                StudioStaHelper.Pump(Window);
            }

            public void Dispose()
            {
                if (Window != null)
                {
                    Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                    Window.Close();
                    try
                    {
                        Window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Trace.TraceWarning("关闭离屏回归窗口刷新 Dispatcher 失败：{0}", ex.Message);
                    }

                    Window = null;
                }

                Gateway.Dispose();
                StudioTestEnv.DeleteDirectoryQuietly(WorkDirectory);
            }
        }

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null)
            {
                return null;
            }

            var self = root as T;
            if (self != null)
            {
                return self;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                T found = FindDescendant<T>(VisualTreeHelper.GetChild(root, i));
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static ItemsControl FindNodesControl(DependencyObject root, object nodesCollection)
        {
            if (root == null)
            {
                return null;
            }

            var itemsControl = root as ItemsControl;
            if (itemsControl != null && ReferenceEquals(itemsControl.ItemsSource, nodesCollection))
            {
                return itemsControl;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                ItemsControl found = FindNodesControl(VisualTreeHelper.GetChild(root, i), nodesCollection);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static FrameworkElement FindNodeElement(ItemsControl nodesControl, int index, FlowNodeViewModel expected)
        {
            Assert.IsNotNull(nodesControl, "未找到绑定当前节点集合的流程节点 ItemsControl");
            var container = nodesControl.ItemContainerGenerator.ContainerFromIndex(index) as DependencyObject;
            Assert.IsNotNull(container, "节点容器尚未生成：索引 " + index);
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(container);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                var grid = current as Grid;
                if (grid != null && ReferenceEquals(grid.DataContext, expected))
                {
                    return grid;
                }

                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                {
                    queue.Enqueue(VisualTreeHelper.GetChild(current, i));
                }
            }

            return null;
        }

        private static T GetField<T>(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, target.GetType().Name + " 缺少预期字段 " + fieldName);
            object value = field.GetValue(target);
            return value == null ? default(T) : (T)value;
        }

        private static T Invoke<T>(object target, string methodName, params object[] args)
        {
            MethodInfo method = target.GetType()
                .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic)
                .FirstOrDefault(item => item.Name == methodName
                    && !item.IsGenericMethod
                    && item.GetParameters().Length == args.Length);
            Assert.IsNotNull(method, target.GetType().Name + " 缺少预期方法 " + methodName + "（参数数 " + args.Length + "）");
            try
            {
                object result = method.Invoke(target, args);
                return result == null ? default(T) : (T)result;
            }
            catch (TargetInvocationException ex)
            {
                if (ex.InnerException != null)
                {
                    throw new InvalidOperationException("调用 " + methodName + " 异常：" + ex.InnerException.Message, ex.InnerException);
                }

                throw;
            }
        }

        [TestMethod, DoNotParallelize]
        public void CaptureFailure_WhenGestureStarts_DoesNotEnterDragOrLinkState_AndKeepsDocumentClean()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new OffscreenHarness("lostcap-fail"))
                {
                    h.Vm.NewProject();
                    FlowNodeViewModel camera = h.Drop(ToolTypeIds.Camera, 240.0, 160.0);
                    FlowNodeViewModel delay = h.Drop(ToolTypeIds.Delay, 240.0, 300.0);
                    h.SaveBaseline("capture-fail.VY");
                    h.ShowWindow();

                    FlowCanvasControl canvas = h.Canvas;
                    Assert.IsNotNull(canvas);
                    Assert.IsNotNull(GetField<object>(canvas, "_viewModel"), "前置：画布应已挂接视图模型");
                    ItemsControl nodesControl = FindNodesControl(canvas, h.Vm.Nodes);
                    FrameworkElement cameraElement = FindNodeElement(nodesControl, 0, camera);
                    Assert.IsNotNull(cameraElement);

                    // 未挂入视觉树的元素在 WPF 中不可命中，CaptureMouse 必然返回 false：用于确定性验证捕获失败分支。
                    var uncapturable = new Border { DataContext = camera };
                    Assert.IsFalse(uncapturable.CaptureMouse(), "前置：未挂入视觉树的元素不得获得鼠标捕获");

                    string before = ProjectJson.Write(h.Vm.Session.Document);
                    double originX = camera.X;
                    double originY = camera.Y;
                    h.Vm.SelectNode(delay);
                    Assert.AreSame(delay, h.Vm.SelectedNode);

                    // 普通拖动起手：捕获失败 → 只选中节点，不写入拖拽状态。
                    bool nodeDragStarted = Invoke<bool>(canvas, "TryBeginNodeDrag", camera, uncapturable, (Func<Point>)(() => new Point(100.0, 100.0)));
                    Assert.IsFalse(nodeDragStarted, "捕获失败时 TryBeginNodeDrag 必须返回 false");
                    Assert.AreSame(camera, h.Vm.SelectedNode, "捕获失败时仍应允许选中节点");
                    Assert.IsNull(GetField<object>(canvas, "_dragNode"));
                    Assert.IsNull(GetField<object>(canvas, "_nodeCapture"));
                    Assert.IsFalse(GetField<bool>(canvas, "_isDraggingNode"));
                    Assert.AreEqual(originX, camera.X, 1e-9);
                    Assert.AreEqual(originY, camera.Y, 1e-9);
                    Assert.AreEqual(before, ProjectJson.Write(h.Vm.Session.Document), "捕获失败不得修改文档");
                    Assert.IsFalse(h.Vm.IsDirty, "捕获失败不得标脏");

                    // Shift 连线起手：捕获失败 → 不进入连线状态、提示保持隐藏、不弹确认。
                    bool linkDragStarted = Invoke<bool>(canvas, "TryBeginLinkDrag", camera, uncapturable);
                    Assert.IsFalse(linkDragStarted, "捕获失败时 TryBeginLinkDrag 必须返回 false");
                    Assert.IsNull(GetField<object>(canvas, "_linkSourceNode"));
                    Assert.IsNull(GetField<object>(canvas, "_linkCapture"));
                    Assert.IsFalse(GetField<bool>(canvas, "_isLinkDragging"));
                    var cue = canvas.FindName("LinkCueBorder") as Border;
                    Assert.IsNotNull(cue);
                    Assert.AreEqual(Visibility.Collapsed, cue.Visibility, "捕获失败不得显示连线提示");
                    Assert.AreEqual(0, h.Dialogs.LinkOrderConfirmMessages.Count);
                    Assert.AreEqual(before, ProjectJson.Write(h.Vm.Session.Document));
                    Assert.IsFalse(h.Vm.IsDirty);

                    // 失败后不留残留：正常进入连线状态并 Esc 取消仍可工作。
                    Invoke<object>(canvas, "BeginLinkDragState", camera, cameraElement);
                    Assert.IsTrue(GetField<bool>(canvas, "_isLinkDragging"));
                    Assert.AreEqual(Visibility.Visible, cue.Visibility);
                    Assert.IsTrue(canvas.TryCancelActiveLinkDrag());
                    Assert.IsFalse(GetField<bool>(canvas, "_isLinkDragging"));
                    Assert.AreEqual(Visibility.Collapsed, cue.Visibility);
                }
            });
        }

        [TestMethod, DoNotParallelize]
        public void NodeDrag_LostMouseCapture_RestoresOriginAndKeepsClean_ThenReSelectAndReDragCommits()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new OffscreenHarness("lostcap-drag"))
                {
                    h.Vm.NewProject();
                    FlowNodeViewModel camera = h.Drop(ToolTypeIds.Camera, 240.0, 160.0);
                    FlowNodeViewModel delay = h.Drop(ToolTypeIds.Delay, 240.0, 300.0);
                    h.SaveBaseline("lostcap-drag.VY");
                    h.ShowWindow();

                    FlowCanvasControl canvas = h.Canvas;
                    ItemsControl nodesControl = FindNodesControl(canvas, h.Vm.Nodes);
                    FrameworkElement cameraElement = FindNodeElement(nodesControl, 0, camera);
                    Assert.IsNotNull(cameraElement);

                    string before = ProjectJson.Write(h.Vm.Session.Document);
                    double originX = camera.X;
                    double originY = camera.Y;

                    // 已进入拖动状态（等价于 CaptureMouse 成功后真实处理器调用 BeginNodeDragState）并移动超过阈值。
                    Invoke<object>(canvas, "BeginNodeDragState", camera, cameraElement, new Point(100.0, 100.0));
                    Invoke<object>(canvas, "UpdateNodeDrag", new Point(162.0, 144.0));
                    Assert.IsTrue(GetField<bool>(canvas, "_isDraggingNode"), "位移超过阈值后应进入拖动");
                    Assert.AreEqual(originX + 62.0, camera.X, 1e-6, "拖动中节点 X 应随指针移动");
                    Assert.AreEqual(originY + 44.0, camera.Y, 1e-6, "拖动中节点 Y 应随指针移动");
                    Assert.AreEqual(before, ProjectJson.Write(h.Vm.Session.Document), "拖动过程不得写文档");
                    Assert.IsFalse(h.Vm.IsDirty, "拖动过程不得标脏");

                    // 拖动中途丢失鼠标捕获（直接调用真实 OnNodeLostMouseCapture 处理器入口，非物理鼠标/非路由事件注入）。
                    Invoke<object>(canvas, "OnNodeLostMouseCapture", cameraElement, null);

                    Assert.AreEqual(originX, camera.X, 1e-9, "丢失捕获必须恢复拖动前 X");
                    Assert.AreEqual(originY, camera.Y, 1e-9, "丢失捕获必须恢复拖动前 Y");
                    Assert.IsNull(GetField<object>(canvas, "_dragNode"), "丢失捕获后必须清空拖拽节点");
                    Assert.IsNull(GetField<object>(canvas, "_nodeCapture"), "丢失捕获后必须清空捕获元素");
                    Assert.IsFalse(GetField<bool>(canvas, "_isDraggingNode"), "丢失捕获后必须退出拖动状态");
                    Assert.AreEqual(before, ProjectJson.Write(h.Vm.Session.Document), "丢失捕获回滚不得写文档");
                    NodeLayoutEntry layout;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(h.Vm.Session.Document, "流程1", camera.NodeId, out layout));
                    Assert.AreEqual(originX, layout.X, 1e-9, "丢失捕获不得把中途位移写入布局");
                    Assert.AreEqual(originY, layout.Y, 1e-9);
                    Assert.IsFalse(h.Vm.IsDirty, "丢失捕获回滚后脏状态必须保持干净");
                    Assert.AreEqual("Veyora Vision — lostcap-drag.VY", h.Window.Title);
                    Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count);

                    // 中断后重新选中另一节点再选回，选中状态正常且无残留拖拽。
                    h.Vm.SelectNode(delay);
                    Assert.AreSame(delay, h.Vm.SelectedNode);
                    Assert.IsFalse(camera.IsSelected);
                    h.Vm.SelectNode(camera);
                    Assert.AreSame(camera, h.Vm.SelectedNode);
                    Assert.IsTrue(camera.IsSelected);
                    Assert.IsNull(GetField<object>(canvas, "_dragNode"));

                    // 中断后重新拖动成功：移动并抬起提交布局与脏状态，随后保存清脏。
                    Invoke<object>(canvas, "BeginNodeDragState", camera, cameraElement, new Point(50.0, 50.0));
                    Invoke<object>(canvas, "UpdateNodeDrag", new Point(92.0, 78.0));
                    Assert.IsTrue(GetField<bool>(canvas, "_isDraggingNode"));
                    Invoke<object>(canvas, "CompleteNodeDragGesture", true);
                    Assert.IsNull(GetField<object>(canvas, "_dragNode"));
                    Assert.IsNull(GetField<object>(canvas, "_nodeCapture"));
                    Assert.IsFalse(GetField<bool>(canvas, "_isDraggingNode"));
                    Assert.AreEqual(originX + 42.0, camera.X, 1e-6, "重新拖动后节点 X 应提交新位置");
                    Assert.AreEqual(originY + 28.0, camera.Y, 1e-6, "重新拖动后节点 Y 应提交新位置");
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(h.Vm.Session.Document, "流程1", camera.NodeId, out layout));
                    Assert.AreEqual(originX + 42.0, layout.X, 1e-6);
                    Assert.AreEqual(originY + 28.0, layout.Y, 1e-6);
                    Assert.IsTrue(h.Vm.IsDirty, "重新拖动提交布局后应标脏");
                    Assert.IsTrue(h.Window.Title.EndsWith(" *", StringComparison.Ordinal));
                    h.Vm.Save();
                    Assert.IsFalse(h.Vm.IsDirty);
                }
            });
        }

        [TestMethod, DoNotParallelize]
        public void LinkDrag_LostMouseCapture_CancelsWithoutOrderChangeAndClearsCue_ThenReSelectAndRelinkWorks()
        {
            StudioStaHelper.Run(() =>
            {
                using (var h = new OffscreenHarness("lostcap-link"))
                {
                    h.Vm.NewProject();
                    FlowNodeViewModel camera = h.Drop(ToolTypeIds.Camera, 240.0, 120.0);
                    FlowNodeViewModel delay = h.Drop(ToolTypeIds.Delay, 240.0, 220.0);
                    FlowNodeViewModel matching = h.Drop(ToolTypeIds.Matching, 240.0, 320.0);
                    h.SaveBaseline("lostcap-link.VY");
                    h.ShowWindow();

                    FlowCanvasControl canvas = h.Canvas;
                    ItemsControl nodesControl = FindNodesControl(canvas, h.Vm.Nodes);
                    FrameworkElement cameraElement = FindNodeElement(nodesControl, 0, camera);
                    Assert.IsNotNull(cameraElement);
                    var cue = canvas.FindName("LinkCueBorder") as Border;
                    var cueText = canvas.FindName("LinkCueText") as TextBlock;
                    Assert.IsNotNull(cue);
                    Assert.IsNotNull(cueText);

                    string before = ProjectJson.Write(h.Vm.Session.Document);
                    List<string> orderBefore = h.Vm.Nodes.Select(node => node.NodeId).ToList();

                    // 进入 Shift 连线拖动并悬停到目标节点：提示层显示顺序变化预检。
                    Invoke<object>(canvas, "BeginLinkDragState", camera, cameraElement);
                    Invoke<object>(canvas, "UpdateLinkCue", matching);
                    Assert.IsTrue(GetField<bool>(canvas, "_isLinkDragging"));
                    Assert.AreEqual(Visibility.Visible, cue.Visibility);
                    StringAssert.Contains(cueText.Text, matching.Name);
                    StringAssert.Contains(cueText.Text, "改变执行顺序");

                    // 中途丢失捕获（直接调用真实 OnNodeLostMouseCapture 处理器入口）：取消连线、清提示、不改顺序、不标脏、不弹确认。
                    Invoke<object>(canvas, "OnNodeLostMouseCapture", cameraElement, null);

                    Assert.IsFalse(GetField<bool>(canvas, "_isLinkDragging"), "丢失捕获后必须退出连线状态");
                    Assert.IsNull(GetField<object>(canvas, "_linkSourceNode"));
                    Assert.IsNull(GetField<object>(canvas, "_linkCapture"));
                    Assert.AreEqual(Visibility.Collapsed, cue.Visibility, "丢失捕获后连线提示必须隐藏");
                    StringAssert.Contains(h.Vm.StatusMessage, "丢失鼠标捕获");
                    StringAssert.Contains(h.Vm.LogText, "丢失鼠标捕获");
                    CollectionAssert.AreEqual(orderBefore, h.Vm.Nodes.Select(node => node.NodeId).ToList(), "丢失捕获不得改变执行顺序");
                    CollectionAssert.AreEqual(
                        new[] { ToolTypeIds.Camera, ToolTypeIds.Delay, ToolTypeIds.Matching },
                        h.Vm.Nodes.Select(node => node.ToolTypeId).ToList());
                    Assert.AreEqual(before, ProjectJson.Write(h.Vm.Session.Document), "丢失捕获不得修改文档");
                    Assert.IsFalse(h.Vm.IsDirty, "丢失捕获不得标脏");
                    Assert.AreEqual(0, h.Dialogs.LinkOrderConfirmMessages.Count, "丢失捕获不得弹顺序确认");
                    Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count, "丢失捕获不得弹错误对话框");

                    // 中断后的左键抬起不得再触发连线确认或提交。
                    Invoke<object>(canvas, "OnNodePreviewMouseLeftButtonUp", cameraElement, null);
                    Assert.AreEqual(0, h.Dialogs.LinkOrderConfirmMessages.Count);
                    Assert.AreEqual(before, ProjectJson.Write(h.Vm.Session.Document));
                    Assert.IsFalse(h.Vm.IsDirty);
                    Assert.AreEqual(Visibility.Collapsed, cue.Visibility);

                    // 中断后重新选中，并再次起手连线 / Esc 取消均可用。
                    h.Vm.SelectNode(delay);
                    Assert.AreSame(delay, h.Vm.SelectedNode);
                    h.Vm.SelectNode(camera);
                    Assert.AreSame(camera, h.Vm.SelectedNode);
                    Assert.IsFalse(canvas.TryCancelActiveLinkDrag(), "中断后不应残留活动连线手势");
                    Invoke<object>(canvas, "BeginLinkDragState", camera, cameraElement);
                    Invoke<object>(canvas, "UpdateLinkCue", matching);
                    Assert.AreEqual(Visibility.Visible, cue.Visibility, "中断后再次起手连线应恢复提示");
                    Assert.IsTrue(canvas.TryCancelActiveLinkDrag());
                    Assert.AreEqual(Visibility.Collapsed, cue.Visibility);
                    Assert.AreEqual(before, ProjectJson.Write(h.Vm.Session.Document));
                    Assert.IsFalse(h.Vm.IsDirty);

                    // 中断后再次通过真实连线请求确认并应用顺序调整，证明连线能力可复用。
                    h.Dialogs.LinkOrderConfirmChoices.Enqueue(true);
                    StudioLinkRequestOutcome outcome = h.Vm.RequestLinkNodes(camera, matching);
                    Assert.AreEqual(StudioLinkRequestOutcome.Applied, outcome);
                    Assert.AreEqual(1, h.Dialogs.LinkOrderConfirmMessages.Count);
                    CollectionAssert.AreEqual(
                        new[] { ToolTypeIds.Camera, ToolTypeIds.Matching, ToolTypeIds.Delay },
                        h.Vm.Nodes.Select(node => node.ToolTypeId).ToList());
                    Assert.IsTrue(h.Vm.IsDirty);
                    Assert.AreNotEqual(before, ProjectJson.Write(h.Vm.Session.Document));
                }
            });
        }
    }
}
