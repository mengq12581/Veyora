using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Controls;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-1c 真实工作台视觉冒烟（STA，无人工输入）：使用真实平台工具目录经工具卡拖入创建服务与视图模型同步后，
    /// 在离屏 MainWindow 中验证新节点真实渲染到画布世界层（ItemsControl 容器与 Canvas 绑定一致）、
    /// 参数浮窗可显示真实默认参数，并保留截图供收口核对。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class WorkbenchEditingVisualTests
    {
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

        private static void Capture(MainWindow window, string fileName)
        {
            Directory.CreateDirectory(StudioTestEnv.ShotsDirectory);
            int width = (int)Math.Round(window.ActualWidth);
            int height = (int)Math.Round(window.ActualHeight);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string path = Path.Combine(StudioTestEnv.ShotsDirectory, fileName);
            using (FileStream stream = File.Create(path))
            {
                encoder.Save(stream);
            }

            Assert.IsTrue(new FileInfo(path).Length > 20000, "截图文件过小，可能未真实渲染：" + path);
        }

        private static ItemsControl FindNodesItemsControl(DependencyObject flowCanvas, object expectedCollection)
        {
            if (flowCanvas == null)
            {
                return null;
            }

            var itemsControl = flowCanvas as ItemsControl;
            if (itemsControl != null && ReferenceEquals(itemsControl.ItemsSource, expectedCollection))
            {
                return itemsControl;
            }

            int count = VisualTreeHelper.GetChildrenCount(flowCanvas);
            for (int i = 0; i < count; i++)
            {
                ItemsControl found = FindNodesItemsControl(VisualTreeHelper.GetChild(flowCanvas, i), expectedCollection);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        [TestMethod]
        public void MainWindow_DroppedNodes_RenderRealBinding_AndShowParameterPopup_CapturesScreenshot()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("vis-drop-nodes");
                var dialogs = new FakeDialogService();
                var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
                StudioWindowViewModel vm = null;
                MainWindow window = null;
                try
                {
                    var descriptors = StudioAppComposition.LoadPlatformToolDescriptors();
                    vm = new StudioWindowViewModel(gateway, dialogs, descriptors);
                    var dropService = new ToolNodeCreationService(descriptors);
                    vm.NewProject();
                    var surfaceA = new DropSurface(260.0, 180.0, 800.0, 600.0, 0.0, 0.0, 1.0);
                    var surfaceB = new DropSurface(260.0, 320.0, 800.0, 600.0, 0.0, 0.0, 1.0);
                    ToolDropResult first = dropService.CreateNode(vm.Session, vm.SelectedFlow.Flow, "Camera", surfaceA);
                    ToolDropResult second = dropService.CreateNode(vm.Session, vm.SelectedFlow.Flow, "Matching", surfaceB);
                    Assert.IsTrue(first.IsCreated, first.ErrorMessage);
                    Assert.IsTrue(second.IsCreated, second.ErrorMessage);
                    Assert.IsTrue(vm.ApplyDroppedNode(first));
                    Assert.IsTrue(vm.ApplyDroppedNode(second));
                    Assert.AreEqual(2, vm.Nodes.Count);
                    Assert.AreSame(vm.Nodes[1], vm.SelectedNode);

                    window = new MainWindow(vm, dropService)
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -4000,
                        Top = -3000,
                        Width = 1920,
                        Height = 1080,
                        ShowInTaskbar = false,
                        ShowActivated = false
                    };
                    window.Show();
                    StudioStaHelper.Pump(window);

                    Assert.AreEqual("Veyora Vision — 未命名工程 *", window.Title);
                    var flowCanvas = FindDescendant<FlowCanvasControl>(window);
                    Assert.IsNotNull(flowCanvas);
                    var linkCue = flowCanvas.FindName("LinkCueBorder") as Border;
                    Assert.IsNotNull(linkCue, "流程画布必须提供手动连线预检提示层");
                    Assert.AreEqual(Visibility.Collapsed, linkCue.Visibility);
                    Assert.IsFalse(flowCanvas.TryCancelActiveLinkDrag(), "无手动连线拖拽时取消失败");

                    ItemsControl nodesControl = FindNodesItemsControl(flowCanvas, vm.Nodes);
                    Assert.IsNotNull(nodesControl, "流程画布必须直接绑定当前流程节点集合实例");
                    ContentPresenter firstContainer = nodesControl.ItemContainerGenerator.ContainerFromIndex(0) as ContentPresenter;
                    ContentPresenter secondContainer = nodesControl.ItemContainerGenerator.ContainerFromIndex(1) as ContentPresenter;
                    Assert.IsNotNull(firstContainer, "首个节点必须生成画布容器");
                    Assert.IsNotNull(secondContainer, "第二个节点必须生成画布容器");
                    Assert.AreSame(vm.Nodes[0], firstContainer.DataContext);
                    Assert.AreSame(vm.Nodes[1], secondContainer.DataContext);
                    Assert.AreEqual(vm.Nodes[0].X, Canvas.GetLeft(firstContainer), 1e-6, "节点容器 Canvas.Left 必须绑定节点视图模型坐标");
                    Assert.AreEqual(vm.Nodes[1].Y, Canvas.GetTop(secondContainer), 1e-6, "节点容器 Canvas.Top 必须绑定节点视图模型坐标");

                    Capture(window, "studio-drop-nodes-1920x1080.png");

                    vm.OpenNodeParametersCommand.Execute(vm.Nodes[0]);
                    StudioStaHelper.Pump(window);
                    Assert.IsTrue(vm.IsParameterPopupVisible);
                    var popupBorder = flowCanvas.FindName("PopupBorder") as Border;
                    Assert.IsNotNull(popupBorder);
                    Assert.AreEqual(Visibility.Visible, popupBorder.Visibility);
                    Assert.IsTrue(vm.ParameterPopupRows.Count > 0, "真实平台默认参数必须显示在只读浮窗");
                    Capture(window, "studio-drop-nodes-popup-1920x1080.png");
                }
                finally
                {
                    if (window != null)
                    {
                        dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                        window.Close();
                    }

                    gateway.Dispose();
                    StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
                }
            });
        }
    }
}
