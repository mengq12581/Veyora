using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Flow;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Controls;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// 回归测试（初审 ctx_3e70098d3e80 整改）：真实窗口下控件卸载/重载的事件退订与重新挂接，
    /// 以及干净状态切换/新建工程时窗口标题与参数浮窗的同步刷新。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class StudioLifecycleTests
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

        private static T GetPrivateField<T>(object target, string fieldName)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, target.GetType().Name + " 缺少预期字段 " + fieldName);
            return (T)field.GetValue(target);
        }

        private static FlowNodeViewModel CreateNode(string id, string name, double x, double y)
        {
            return new FlowNodeViewModel(
                new ProjectNode
                {
                    Id = id,
                    ToolTypeId = ToolTypes.Camera,
                    Name = name,
                    Parameters = new Newtonsoft.Json.Linq.JObject()
                },
                null,
                0)
            {
                X = x,
                Y = y
            };
        }

        private static void AssertLayerHookState(FrameworkElement layer, int expectedNodeCount, object expectedCollection)
        {
            var subscribed = GetPrivateField<List<FlowNodeViewModel>>(layer, "_subscribed");
            var observed = GetPrivateField<object>(layer, "_observedCollection");
            Assert.AreEqual(expectedNodeCount, subscribed.Count, layer.GetType().Name + " 节点事件订阅数量不符");
            if (expectedCollection == null)
            {
                Assert.IsNull(observed, layer.GetType().Name + " 必须已退订集合变更事件");
            }
            else
            {
                Assert.AreSame(expectedCollection, observed, layer.GetType().Name + " 必须订阅当前节点集合");
            }
        }

        [TestMethod]
        public void FlowEdgeLayerAndFlowMinimap_UnsubscribeOnUnload_ResubscribeOnReload_AndTrackReplacedCollections()
        {
            StudioStaHelper.Run(() =>
            {
                ObservableCollection<FlowNodeViewModel> nodes = new ObservableCollection<FlowNodeViewModel>
                {
                    CreateNode("n_0001", "节点甲", 10.0, 20.0),
                    CreateNode("n_0002", "节点乙", 10.0, 120.0)
                };
                var edgeLayer = new FlowEdgeLayer { Nodes = nodes, Width = 400.0, Height = 400.0 };
                var minimap = new FlowMinimap { Nodes = nodes, SelectedNode = nodes[0], Width = 150.0, Height = 78.0 };
                var host = new Grid();
                host.Children.Add(edgeLayer);
                host.Children.Add(minimap);
                var window = new Window
                {
                    Content = host,
                    Width = 320.0,
                    Height = 320.0,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -4000,
                    Top = -3000,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                try
                {
                    window.Show();
                    StudioStaHelper.Pump(window);
                    AssertLayerHookState(edgeLayer, 2, nodes);
                    AssertLayerHookState(minimap, 2, nodes);

                    // 卸载：必须退订节点与集合事件，避免旧工程对象继续驱动已卸载控件。
                    host.Children.Remove(edgeLayer);
                    host.Children.Remove(minimap);
                    StudioStaHelper.Pump(window);
                    AssertLayerHookState(edgeLayer, 0, null);
                    AssertLayerHookState(minimap, 0, null);

                    // 卸载期间修改集合与节点不得抛异常，也不应恢复订阅。
                    nodes.Add(CreateNode("n_0003", "节点丙", 10.0, 220.0));
                    nodes[0].X = 99.0;
                    AssertLayerHookState(edgeLayer, 0, null);
                    AssertLayerHookState(minimap, 0, null);

                    // 重新挂载：按当前集合内容重新订阅（包含卸载期间新增的节点）。
                    host.Children.Add(edgeLayer);
                    host.Children.Add(minimap);
                    StudioStaHelper.Pump(window);
                    AssertLayerHookState(edgeLayer, 3, nodes);
                    AssertLayerHookState(minimap, 3, nodes);

                    // 运行期替换节点集合：必须切换到新集合，旧节点不得残留订阅。
                    ObservableCollection<FlowNodeViewModel> replacement = new ObservableCollection<FlowNodeViewModel>
                    {
                        CreateNode("n_0010", "替换节点", 30.0, 40.0)
                    };
                    edgeLayer.Nodes = replacement;
                    minimap.Nodes = replacement;
                    StudioStaHelper.Pump(window);
                    AssertLayerHookState(edgeLayer, 1, replacement);
                    AssertLayerHookState(minimap, 1, replacement);
                    var subscribed = GetPrivateField<List<FlowNodeViewModel>>(edgeLayer, "_subscribed");
                    Assert.AreSame(replacement[0], subscribed[0], "必须订阅替换后的节点实例");
                    var minimapSubscribed = GetPrivateField<List<FlowNodeViewModel>>(minimap, "_subscribed");
                    Assert.AreSame(replacement[0], minimapSubscribed[0], "必须订阅替换后的节点实例");

                    // 再次卸载并关闭窗口：保持退订状态。
                    host.Children.Remove(edgeLayer);
                    host.Children.Remove(minimap);
                    StudioStaHelper.Pump(window);
                    AssertLayerHookState(edgeLayer, 0, null);
                    AssertLayerHookState(minimap, 0, null);
                }
                finally
                {
                    if (window.IsVisible)
                    {
                        window.Close();
                    }

                    try
                    {
                        window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("刷新测试窗口 Dispatcher 失败：{0}", ex.Message);
                    }
                }
            });
        }

        [TestMethod]
        public void MainWindow_UnloadReloadCanvas_RewiresViewModelAndLayers_AndClosesDetachesEverything()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("lifecycle-reload");
                var dialogs = new FakeDialogService();
                StudioProjectSessionGateway gateway;
                StudioWindowViewModel vm = CreateViewModel(workDirectory, dialogs, out gateway);
                MainWindow window = null;
                try
                {
                    string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "生命周期.rvproj.json", FixtureDocuments.BuildGenericV2());
                    dialogs.ImportPaths.Enqueue(legacyPath);
                    vm.ImportLegacyProjectCommand.Execute(null);
                    Assert.IsTrue(vm.HasProject);
                    Assert.AreEqual(4, vm.Nodes.Count);

                    window = ShowOffscreenWindow(vm, 1280, 800);
                    var flowCanvas = FindDescendant<FlowCanvasControl>(window);
                    var edgeLayer = FindDescendant<FlowEdgeLayer>(flowCanvas);
                    var minimap = FindDescendant<FlowMinimap>(flowCanvas);
                    var rightZone = FindDescendant<RightZoneControl>(window);
                    Assert.IsNotNull(flowCanvas);
                    Assert.IsNotNull(edgeLayer);
                    Assert.IsNotNull(minimap);
                    Assert.IsNotNull(rightZone);
                    Assert.AreSame(vm, GetPrivateField<StudioWindowViewModel>(flowCanvas, "_viewModel"));
                    Assert.AreSame(vm, GetPrivateField<StudioWindowViewModel>(rightZone, "_viewModel"));
                    AssertLayerHookState(edgeLayer, 4, vm.Nodes);
                    AssertLayerHookState(minimap, 4, vm.Nodes);

                    var hostPanel = VisualTreeHelper.GetParent(flowCanvas) as Panel;
                    var rightHostPanel = VisualTreeHelper.GetParent(rightZone) as Panel;
                    Assert.IsNotNull(hostPanel, "流程画布必须位于可卸载/重载的面板内");
                    Assert.IsNotNull(rightHostPanel, "右侧区域必须位于可卸载/重载的面板内");

                    // 卸载画布与右侧区域：ViewModel 事件与两个图层订阅必须全部退订。
                    hostPanel.Children.Remove(flowCanvas);
                    rightHostPanel.Children.Remove(rightZone);
                    StudioStaHelper.Pump(window);
                    Assert.IsNull(GetPrivateField<object>(flowCanvas, "_viewModel"), "卸载后必须退订 ViewModel 事件");
                    Assert.IsNull(GetPrivateField<object>(rightZone, "_viewModel"), "右侧区域卸载后必须退订 ViewModel 事件");
                    AssertLayerHookState(edgeLayer, 0, null);
                    AssertLayerHookState(minimap, 0, null);

                    // 卸载期间切换流程/新增流程/切布局模式：不得抛出异常或留下旧集合订阅。
                    vm.AddFlowCommand.Execute(null);
                    vm.SelectFlowCommand.Execute(vm.Flows[0]);
                    vm.SetDebugLayoutCommand.Execute(null);
                    StudioStaHelper.Pump(window);
                    AssertLayerHookState(edgeLayer, 0, null);
                    AssertLayerHookState(minimap, 0, null);

                    // 重新挂载：必须重新绑定 ViewModel 与当前流程节点集合，并同步卸载期间切换的布局模式。
                    hostPanel.Children.Add(flowCanvas);
                    rightHostPanel.Children.Add(rightZone);
                    StudioStaHelper.Pump(window);
                    Assert.AreSame(vm, GetPrivateField<StudioWindowViewModel>(flowCanvas, "_viewModel"), "重载后必须重新挂接 ViewModel 事件");
                    Assert.AreSame(vm, GetPrivateField<StudioWindowViewModel>(rightZone, "_viewModel"), "右侧区域重载后必须重新挂接 ViewModel 事件");
                    AssertLayerHookState(edgeLayer, 4, vm.Nodes);
                    AssertLayerHookState(minimap, 4, vm.Nodes);
                    var resultsPane = rightZone.FindName("ResultsPane") as Border;
                    Assert.IsNotNull(resultsPane);
                    Assert.AreEqual(1, Grid.GetColumn(resultsPane), "重载后右侧区域必须同步卸载期间切到的大图调试布局");
                    Assert.AreEqual(0, Grid.GetRow(resultsPane));

                    // 重载后 ViewModel 通知链必须生效：打开参数浮窗后仍被夹取在画布内。
                    vm.OpenNodeParametersCommand.Execute(vm.Nodes[0]);
                    StudioStaHelper.Pump(window);
                    var popupBorder = flowCanvas.FindName("PopupBorder") as Border;
                    Assert.IsNotNull(popupBorder);
                    Assert.AreEqual(Visibility.Visible, popupBorder.Visibility);
                    Rect popupBounds = popupBorder.TransformToAncestor(flowCanvas).TransformBounds(new Rect(0, 0, popupBorder.ActualWidth, popupBorder.ActualHeight));
                    Assert.IsTrue(popupBounds.Left >= -1.0 && popupBounds.Top >= -1.0
                        && popupBounds.Right <= flowCanvas.ActualWidth + 1.0 && popupBounds.Bottom <= flowCanvas.ActualHeight + 1.0,
                        "重载后参数浮窗仍应被夹取在画布内：" + popupBounds);

                    // 关闭窗口：卸载路径必须退订 ViewModel 与图层事件，避免已关闭窗口被旧工程对象持有。
                    dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                    window.Close();
                    try
                    {
                        window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("关闭后刷新 Dispatcher 失败：{0}", ex.Message);
                    }

                    Assert.IsNull(GetPrivateField<object>(flowCanvas, "_viewModel"), "关闭窗口后必须退订 ViewModel 事件");
                    Assert.IsNull(GetPrivateField<object>(rightZone, "_viewModel"), "关闭窗口后右侧区域必须退订 ViewModel 事件");
                    AssertLayerHookState(edgeLayer, 0, null);
                    AssertLayerHookState(minimap, 0, null);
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

        [TestMethod]
        public void MainWindow_CleanProjectSwitchAndNewProject_RefreshWindowTitle_AndHideStaleParameterPopup()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("lifecycle-title-popup");
                var dialogs = new FakeDialogService();
                StudioProjectSessionGateway gateway;
                StudioWindowViewModel vm = CreateViewModel(workDirectory, dialogs, out gateway);
                MainWindow window = null;
                try
                {
                    string vyA = FixtureDocuments.CreateCleanVyFile(workDirectory, "工程甲.VY", "定位流程");
                    string vyB = FixtureDocuments.CreateCleanVyFile(workDirectory, "工程乙.VY", "乙流程");
                    window = ShowOffscreenWindow(vm, 1280, 800);
                    Assert.AreEqual("Veyora Vision — 视觉工作台", window.Title, "空态窗口标题");
                    dialogs.OpenPaths.Enqueue(vyA);
                    vm.OpenProjectCommand.Execute(null);
                    StudioStaHelper.Pump(window);
                    Assert.IsFalse(vm.IsDirty);
                    Assert.AreEqual("Veyora Vision — 工程甲.VY", window.Title, "首次打开工程后窗口标题必须刷新");

                    var flowCanvas = FindDescendant<FlowCanvasControl>(window);
                    Assert.IsNotNull(flowCanvas);
                    var popupBorder = flowCanvas.FindName("PopupBorder") as Border;
                    var popupTitle = flowCanvas.FindName("PopupTitleText") as TextBlock;
                    Assert.IsNotNull(popupBorder);
                    Assert.IsNotNull(popupTitle);

                    vm.OpenNodeParametersCommand.Execute(vm.Nodes[0]);
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual(Visibility.Visible, popupBorder.Visibility);
                    Assert.AreEqual("图像采集0", popupTitle.Text);
                    Assert.AreEqual("图像采集0", vm.ParameterPopupTitle);

                    // 干净状态直接切换到另一工程：不弹未保存提示，窗口标题与参数浮窗必须同步刷新。
                    dialogs.OpenPaths.Enqueue(vyB);
                    vm.OpenProjectCommand.Execute(null);
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual(0, dialogs.SaveChangesRequests.Count, "干净状态切换不应弹出未保存提示");
                    Assert.IsFalse(vm.IsDirty);
                    Assert.AreEqual("Veyora Vision — 工程乙.VY", window.Title, "窗口标题必须显示新工程");
                    Assert.AreEqual(Visibility.Collapsed, popupBorder.Visibility, "切换工程后旧参数浮窗必须关闭");
                    Assert.AreEqual(string.Empty, popupTitle.Text, "旧节点参数浮窗内容必须清空");
                    Assert.AreEqual(string.Empty, vm.ParameterPopupTitle);
                    Assert.IsNull(vm.ParameterPopupNode);

                    // 在乙工程打开浮窗后直接新建（同样干净状态）：标题与浮窗也必须刷新。
                    vm.OpenNodeParametersCommand.Execute(vm.Nodes[1]);
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual(Visibility.Visible, popupBorder.Visibility);
                    Assert.AreEqual("模板匹配0", popupTitle.Text);

                    vm.NewProjectCommand.Execute(null);
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual(0, dialogs.SaveChangesRequests.Count, "干净状态新建不应弹出未保存提示");
                    Assert.AreEqual("Veyora Vision — 未命名工程", window.Title, "新建后窗口标题必须显示未命名工程");
                    Assert.AreEqual(Visibility.Collapsed, popupBorder.Visibility, "新建工程后旧参数浮窗必须关闭");
                    Assert.AreEqual(string.Empty, popupTitle.Text, "新建工程后旧节点参数内容必须清空");
                    Assert.AreEqual(0, dialogs.ErrorTitles.Count);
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
