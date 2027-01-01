using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Controls;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>STA 线程运行辅助：无窗口残留、异常原样抛回 MSTest 线程。</summary>
    internal static class StudioStaHelper
    {
        public static void Run(Action action, int timeoutMs = 120000)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            Exception captured = null;
            using (var done = new ManualResetEventSlim(false))
            {
                var thread = new Thread(() =>
                {
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                    try
                    {
                        action();
                    }
                    catch (Exception ex)
                    {
                        captured = ex;
                    }
                    finally
                    {
                        try
                        {
                            dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                            dispatcher.InvokeShutdown();
                        }
                        catch (Exception ex)
                        {
                            Trace.TraceWarning("关闭 Studio STA Dispatcher 失败：{0}", ex.Message);
                        }

                        done.Set();
                    }
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.IsBackground = true;
                thread.Start();
                if (!done.Wait(timeoutMs))
                {
                    throw new TimeoutException("Studio STA 测试超时（" + timeoutMs + " ms）");
                }

                thread.Join(2000);
            }

            if (captured != null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }

        public static void Pump(Window window)
        {
            window.UpdateLayout();
            Dispatcher dispatcher = window.Dispatcher;
            dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
            dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
            window.UpdateLayout();
        }
    }

    /// <summary>
    /// Studio 工作台 STA 视觉与布局测试：真实实例化 MainWindow（含合并主题、公共 VisionCanvasControl 与自定义窗框），
    /// 验证双区布局、分隔比例切换、参数浮窗限制、工具浮层与空态，并输出 1920×1080 与 1280×800 两种分辨率截图。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class StudioWorkbenchVisualTests
    {
        private static StudioWindowViewModel CreateViewModel(string workDirectory, FakeDialogService dialogs, out StudioProjectSessionGateway gateway)
        {
            gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory));
            return new StudioWindowViewModel(gateway, dialogs, StudioAppComposition.LoadPlatformToolDescriptors());
        }

        private static MainWindow ShowOffscreenWindow(StudioWindowViewModel vm, int width, int height)
        {
            var window = new MainWindow(vm)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4000,
                Top = -3000,
                Width = width,
                Height = height,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            window.Show();
            StudioStaHelper.Pump(window);
            return window;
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

        private static void CloseWindowWithoutPrompt(MainWindow window, FakeDialogService dialogs)
        {
            dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
            window.Close();
        }

        private static System.Windows.Controls.Button FindButtonByText(DependencyObject root, string text)
        {
            if (root == null)
            {
                return null;
            }

            var button = root as System.Windows.Controls.Button;
            if (button != null)
            {
                var label = button.Content as System.Windows.Controls.TextBlock;
                if (label != null && label.Text == text)
                {
                    return button;
                }

                var panel = button.Content as System.Windows.Controls.Panel;
                if (panel != null)
                {
                    foreach (object child in panel.Children)
                    {
                        var childLabel = child as System.Windows.Controls.TextBlock;
                        if (childLabel != null && childLabel.Text == text)
                        {
                            return button;
                        }
                    }
                }
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                System.Windows.Controls.Button found = FindButtonByText(VisualTreeHelper.GetChild(root, i), text);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        [TestMethod]
        public void MainWindow_EmptyState_RendersAtTwoResolutions_AndShowsEmptyHints()
        {
            foreach (int[] size in new[] { new[] { 1920, 1080 }, new[] { 1280, 800 } })
            {
                int width = size[0];
                int height = size[1];
                StudioStaHelper.Run(() =>
                {
                    string workDirectory = StudioTestEnv.CreateTempDirectory("vis-empty-" + width);
                    var dialogs = new FakeDialogService();
                    StudioProjectSessionGateway gateway;
                    StudioWindowViewModel vm = CreateViewModel(workDirectory, dialogs, out gateway);
                    MainWindow window = null;
                    try
                    {
                        window = ShowOffscreenWindow(vm, width, height);

                        Assert.AreEqual("Veyora Vision — 视觉工作台", window.Title);
                        Assert.AreEqual(width, (int)Math.Round(window.ActualWidth));
                        Assert.AreEqual(height, (int)Math.Round(window.ActualHeight));

                        var flowCanvas = FindDescendant<FlowCanvasControl>(window);
                        var rightZone = FindDescendant<RightZoneControl>(window);
                        var imageViewer = FindDescendant<VisionCanvasControl>(window);
                        Assert.IsNotNull(flowCanvas, "必须挂载流程画布");
                        Assert.IsNotNull(rightZone, "必须挂载右侧图像与结果区");
                        Assert.IsNotNull(imageViewer, "必须沿用公共 VisionCanvasControl 作为图像画布");
                        Assert.IsFalse(imageViewer.HasFrame, "无真实图像时公共画布必须保持无帧空态");

                        Capture(window, "studio-empty-" + width + "x" + height + ".png");
                    }
                    finally
                    {
                        if (window != null)
                        {
                            CloseWindowWithoutPrompt(window, dialogs);
                        }

                        gateway.Dispose();
                        StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
                    }
                });
            }
        }

        [TestMethod]
        public void MainWindow_ImportedProject_BalancedDebugLayoutsAndPopupConstraints_AtTwoResolutions()
        {
            foreach (int[] size in new[] { new[] { 1920, 1080 }, new[] { 1280, 800 } })
            {
                int width = size[0];
                int height = size[1];
                StudioStaHelper.Run(() =>
                {
                    string workDirectory = StudioTestEnv.CreateTempDirectory("vis-project-" + width);
                    var dialogs = new FakeDialogService();
                    StudioProjectSessionGateway gateway;
                    StudioWindowViewModel vm = CreateViewModel(workDirectory, dialogs, out gateway);
                    MainWindow window = null;
                    try
                    {
                        string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "布局验证.rvproj.json", FixtureDocuments.BuildGenericV2());
                        dialogs.ImportPaths.Enqueue(legacyPath);
                        vm.ImportLegacyProjectCommand.Execute(null);
                        Assert.IsTrue(vm.HasProject);
                        Assert.AreEqual(4, vm.Nodes.Count);

                        vm.SelectNodeCommand.Execute(vm.Nodes[3]);
                        vm.CommitViewport(0.0, 0.0, 1.0);
                        window = ShowOffscreenWindow(vm, width, height);
                        StudioStaHelper.Pump(window);

                        var flowCanvas = FindDescendant<FlowCanvasControl>(window);
                        var rightZone = FindDescendant<RightZoneControl>(window);
                        var imageViewer = FindDescendant<VisionCanvasControl>(window);
                        Assert.IsNotNull(flowCanvas);
                        Assert.IsNotNull(rightZone);
                        Assert.IsNotNull(imageViewer);
                        Assert.IsFalse(imageViewer.HasFrame);

                        // 世界层变换绑定必须生效（视口属性 → RenderTransform）。
                        var worldCanvas = flowCanvas.FindName("WorldCanvas") as System.Windows.Controls.Canvas;
                        Assert.IsNotNull(worldCanvas, "流程画布必须存在 WorldCanvas");
                        var transformGroup = worldCanvas.RenderTransform as TransformGroup;
                        Assert.IsNotNull(transformGroup, "WorldCanvas 必须由 Scale + Translate 变换组驱动");
                        var scale = transformGroup.Children[0] as ScaleTransform;
                        var translate = transformGroup.Children[1] as TranslateTransform;
                        Assert.IsNotNull(scale);
                        Assert.IsNotNull(translate);
                        Assert.AreEqual(1.0, scale.ScaleX, 1e-6);

                        // 均衡编辑：左右双区近似 50/50。
                        var workspace = window.FindName("WorkspaceGrid") as System.Windows.Controls.Grid;
                        var flowColumn = window.FindName("FlowColumn") as System.Windows.Controls.ColumnDefinition;
                        var rightColumn = window.FindName("RightColumn") as System.Windows.Controls.ColumnDefinition;
                        Assert.IsNotNull(workspace);
                        Assert.IsNotNull(flowColumn);
                        Assert.IsNotNull(rightColumn);
                        double expectedEach = (width - 48.0 - 6.0) / 2.0;
                        Assert.AreEqual(expectedEach, flowColumn.ActualWidth, 4.0, "均衡编辑左侧流程区应约占一半");
                        Assert.AreEqual(expectedEach, rightColumn.ActualWidth, 4.0, "均衡编辑右侧图像区应约占一半");

                        var resultsPane = rightZone.FindName("ResultsPane") as System.Windows.Controls.Border;
                        Assert.IsNotNull(resultsPane);
                        Assert.AreEqual(1, System.Windows.Controls.Grid.GetRow(resultsPane), "均衡编辑下结果区位于图像下方");
                        Assert.AreEqual(0, System.Windows.Controls.Grid.GetColumn(resultsPane));
                        Assert.AreEqual(2, System.Windows.Controls.Grid.GetColumnSpan(resultsPane));

                        Capture(window, "studio-balanced-" + width + "x" + height + ".png");

                        // 切大图调试：左 36% / 右 64%，结果区改为右侧调试侧栏。
                        vm.SetDebugLayoutCommand.Execute(null);
                        StudioStaHelper.Pump(window);
                        Assert.IsTrue(vm.IsDebugMode);
                        double totalWidth = width - 48.0 - 6.0;
                        Assert.AreEqual(totalWidth * 0.36, flowColumn.ActualWidth, 4.0, "大图调试左侧流程区应为 36%");
                        Assert.AreEqual(totalWidth * 0.64, rightColumn.ActualWidth, 4.0, "大图调试右侧图像区应为 64%");
                        Assert.AreEqual(0, System.Windows.Controls.Grid.GetRow(resultsPane), "大图调试下结果区与图像并排");
                        Assert.AreEqual(1, System.Windows.Controls.Grid.GetColumn(resultsPane));
                        Assert.AreEqual(1, System.Windows.Controls.Grid.GetColumnSpan(resultsPane));
                        Assert.IsTrue(resultsPane.ActualWidth >= 290.0 && resultsPane.ActualWidth <= 310.0, "调试侧栏约 300px");

                        // 双击节点打开只读参数浮窗：必须限制在左侧流程画布可见区内，不遮挡右侧图像区。
                        vm.OpenNodeParametersCommand.Execute(vm.Nodes[0]);
                        StudioStaHelper.Pump(window);
                        Assert.IsTrue(vm.IsParameterPopupVisible);
                        var popupBorder = flowCanvas.FindName("PopupBorder") as System.Windows.Controls.Border;
                        Assert.IsNotNull(popupBorder);
                        Assert.AreEqual(Visibility.Visible, popupBorder.Visibility);
                        Rect popupBounds = popupBorder.TransformToAncestor(flowCanvas).TransformBounds(new Rect(0, 0, popupBorder.ActualWidth, popupBorder.ActualHeight));
                        Assert.IsTrue(popupBounds.Left >= -1.0, "浮窗不得越出画布左侧：" + popupBounds);
                        Assert.IsTrue(popupBounds.Top >= -1.0, "浮窗不得越出画布顶部：" + popupBounds);
                        Assert.IsTrue(popupBounds.Right <= flowCanvas.ActualWidth + 1.0, "浮窗不得压到右侧图像区：" + popupBounds + " 画布宽=" + flowCanvas.ActualWidth);
                        Assert.IsTrue(popupBounds.Bottom <= flowCanvas.ActualHeight + 1.0, "浮窗不得越出画布底部：" + popupBounds + " 画布高=" + flowCanvas.ActualHeight);

                        Capture(window, "studio-debug-popup-" + width + "x" + height + ".png");

                        // 分类悬停三列工具卡浮层：展开后位于窗口内。
                        ToolCategoryViewModel locate = vm.ToolCategories.Single(category => category.Name == "定位");
                        vm.OpenToolFlyoutCommand.Execute(locate);
                        StudioStaHelper.Pump(window);
                        var flyout = window.FindName("ToolFlyout") as System.Windows.Controls.Border;
                        Assert.IsNotNull(flyout);
                        Assert.AreEqual(Visibility.Visible, flyout.Visibility);
                        Rect flyoutBounds = flyout.TransformToAncestor(window).TransformBounds(new Rect(0, 0, flyout.ActualWidth, flyout.ActualHeight));
                        Assert.IsTrue(flyoutBounds.Left >= 0 && flyoutBounds.Top >= 0 && flyoutBounds.Right <= width + 1.0 && flyoutBounds.Bottom <= height + 1.0,
                            "工具卡浮层必须位于窗口可见范围内：" + flyoutBounds);
                        if (width == 1920)
                        {
                            Capture(window, "studio-tool-flyout-1920x1080.png");
                        }

                        vm.CloseToolFlyoutCommand.Execute(null);

                        // 视口缩放/平移绑定生效：更新后 WorldCanvas 变换与状态栏缩放跟随。
                        vm.SetViewportLive(12.0, -8.0, 1.25);
                        StudioStaHelper.Pump(window);
                        Assert.AreEqual(1.25, scale.ScaleX, 1e-6);
                        Assert.AreEqual(1.25, scale.ScaleY, 1e-6);
                        Assert.AreEqual(12.0, translate.X, 1e-6);
                        Assert.AreEqual(-8.0, translate.Y, 1e-6);
                        Assert.AreEqual("125%", vm.ZoomText);
                    }
                    finally
                    {
                        if (window != null)
                        {
                            CloseWindowWithoutPrompt(window, dialogs);
                        }

                        gateway.Dispose();
                        StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
                    }
                });
            }
        }

        [TestMethod]
        public void MainWindow_ProtectedLegacyProject_ShowsReadOnlyBanner_DisablesSave_CapturesScreenshot()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("vis-protected");
                var dialogs = new FakeDialogService();
                StudioProjectSessionGateway gateway;
                StudioWindowViewModel vm = CreateViewModel(workDirectory, dialogs, out gateway);
                MainWindow window = null;
                try
                {
                    string legacyPath = FixtureDocuments.WriteDomainLegacyV2File(workDirectory, "含6418数据.rvproj.json");
                    dialogs.ImportPaths.Enqueue(legacyPath);
                    vm.ImportLegacyProjectCommand.Execute(null);
                    Assert.IsTrue(vm.IsReadOnlyProtected);

                    window = ShowOffscreenWindow(vm, 1920, 1080);
                    StudioStaHelper.Pump(window);

                    var flowCanvas = FindDescendant<FlowCanvasControl>(window);
                    Assert.IsNotNull(flowCanvas);
                    var banner = flowCanvas.FindName("ReadOnlyBanner") as System.Windows.Controls.Border;
                    Assert.IsNotNull(banner);
                    Assert.AreEqual(Visibility.Visible, banner.Visibility, "只读保护提示条必须可见");
                    Rect bannerBounds = banner.TransformToAncestor(flowCanvas).TransformBounds(new Rect(0, 0, banner.ActualWidth, banner.ActualHeight));
                    Assert.IsTrue(bannerBounds.Left >= -1.0 && bannerBounds.Right <= flowCanvas.ActualWidth + 1.0, "保护提示条不能越出左侧画布：" + bannerBounds);

                    var saveButton = FindButtonByText(window, "保存");
                    var saveAsButton = FindButtonByText(window, "另存为");
                    var importButton = FindButtonByText(window, "导入旧工程");
                    Assert.IsNotNull(saveButton);
                    Assert.IsNotNull(saveAsButton);
                    Assert.IsNotNull(importButton);
                    Assert.IsFalse(saveButton.IsEnabled, "只读保护下保存按钮必须禁用");
                    Assert.IsFalse(saveAsButton.IsEnabled, "只读保护下另存为按钮必须禁用");
                    Assert.IsTrue(importButton.IsEnabled, "只读保护不影响继续导入/查看其他工程");

                    Capture(window, "studio-protected-1920x1080.png");
                }
                finally
                {
                    if (window != null)
                    {
                        CloseWindowWithoutPrompt(window, dialogs);
                    }

                    gateway.Dispose();
                    StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
                }
            });
        }

        [TestMethod]
        public void MainWindow_CloseWithDirtyProject_PromptsAndHonorsCancel()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("vis-close");
                var dialogs = new FakeDialogService();
                StudioProjectSessionGateway gateway;
                StudioWindowViewModel vm = CreateViewModel(workDirectory, dialogs, out gateway);
                MainWindow window = null;
                try
                {
                    string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "关闭提示.rvproj.json", FixtureDocuments.BuildGenericV2());
                    dialogs.ImportPaths.Enqueue(legacyPath);
                    vm.ImportLegacyProjectCommand.Execute(null);
                    Assert.IsTrue(vm.IsDirty);

                    window = ShowOffscreenWindow(vm, 1280, 800);
                    dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Cancel);
                    window.Close();
                    StudioStaHelper.Pump(window);
                    Assert.IsTrue(window.IsVisible, "关闭时选择取消必须保持窗口打开");
                    Assert.AreEqual(1, dialogs.SaveChangesRequests.Count);
                    Assert.IsTrue(vm.IsDirty);

                    dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                    window.Close();
                    StudioStaHelper.Pump(window);
                    Assert.IsFalse(window.IsVisible, "选择不保存后窗口应关闭");
                    window = null;
                }
                finally
                {
                    if (window != null && window.IsVisible)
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
