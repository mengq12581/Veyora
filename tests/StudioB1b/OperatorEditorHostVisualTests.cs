using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Controls;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2.0 二级编辑器宿主容器 STA 离屏真实控件视觉与交互测试：
    /// 覆盖普通编辑态（脏标/多页签切换）、校验首错条与定位首错命令、只读保护与无工厂降级禁用控制、
    /// 试算忙碌态与停止试算切换、取消/Esc 协同钩子，以及 1280×800 与 1920×1080 浮窗内无裁切渲染。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class OperatorEditorHostVisualTests
    {
        private static T Named<T>(FrameworkElement host, string name) where T : class
        {
            var found = host.FindName(name) as T;
            Assert.IsNotNull(found, "未找到宿主控件命名元素：" + name);
            return found;
        }

        private static List<KeyValuePair<string, FrameworkElement>> CreateKeyElementList(
            FrameworkElement header,
            FrameworkElement validationBar,
            FrameworkElement tabControl,
            FrameworkElement statusBar,
            params KeyValuePair<string, FrameworkElement>[] buttons)
        {
            var list = new List<KeyValuePair<string, FrameworkElement>>
            {
                new KeyValuePair<string, FrameworkElement>("顶部信息条", header),
                new KeyValuePair<string, FrameworkElement>("校验首错条", validationBar),
                new KeyValuePair<string, FrameworkElement>("动态页签区", tabControl),
                new KeyValuePair<string, FrameworkElement>("底部状态栏", statusBar)
            };
            if (buttons != null)
            {
                list.AddRange(buttons);
            }

            return list;
        }

        private static void AssertVerticalOrder(FrameworkElement host, FrameworkElement header, FrameworkElement validationBar, FrameworkElement tabControl, FrameworkElement statusBar)
        {
            Rect headerBounds = B20VisualTestSurface.BoundsRelativeTo(header, host);
            Rect validationBounds = B20VisualTestSurface.BoundsRelativeTo(validationBar, host);
            Rect tabsBounds = B20VisualTestSurface.BoundsRelativeTo(tabControl, host);
            Rect statusBounds = B20VisualTestSurface.BoundsRelativeTo(statusBar, host);
            if (validationBar.Visibility == Visibility.Visible)
            {
                Assert.IsTrue(headerBounds.Bottom <= validationBounds.Top + 1.0,
                    "顶部信息条与校验条不得重叠：header=" + headerBounds + " validation=" + validationBounds);
                Assert.IsTrue(validationBounds.Bottom <= tabsBounds.Top + 1.0,
                    "校验条与页签区不得重叠：validation=" + validationBounds + " tabs=" + tabsBounds);
            }
            else
            {
                Assert.IsTrue(headerBounds.Bottom <= tabsBounds.Top + 1.0,
                    "顶部信息条与页签区不得重叠：header=" + headerBounds + " tabs=" + tabsBounds);
            }

            Assert.IsTrue(tabsBounds.Bottom <= statusBounds.Top + 1.0,
                "页签区与底部状态栏不得重叠：tabs=" + tabsBounds + " status=" + statusBounds);
        }

        [TestMethod]
        public void HostControl_NormalEditState_RendersHeaderDirtyBadge_AndSwitchesMultipleTabs()
        {
            StudioStaHelper.Run(() =>
            {
                FakeOperatorEditorHostViewModel viewModel = B20TestFixtures.CreateMultiTabHostSample(3, false);
                viewModel.IsDirty = true;
                var host = new OperatorEditorHostControl { DataContext = viewModel };
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(host, 820, 600);
                    Assert.AreEqual(820.0, host.ActualWidth, 1.0);
                    Assert.AreEqual(600.0, host.ActualHeight, 1.0);

                    var nodeName = Named<TextBlock>(host, "NodeNameText");
                    var toolName = Named<TextBlock>(host, "ToolNameText");
                    var nodeId = Named<TextBlock>(host, "NodeIdText");
                    Assert.AreEqual("模板匹配0", nodeName.Text);
                    Assert.AreEqual("模板匹配", toolName.Text);
                    Assert.AreEqual("n_0002", nodeId.Text);

                    var dirtyBadge = Named<Border>(host, "DirtyBadge");
                    var dirtyBadgeText = Named<TextBlock>(host, "DirtyBadgeText");
                    var readOnlyBadge = Named<Border>(host, "ReadOnlyBadge");
                    var validationBar = Named<Border>(host, "ValidationBar");
                    Assert.AreEqual(Visibility.Visible, dirtyBadge.Visibility, "脏草稿必须显示已修改徽章");
                    Assert.AreEqual("已修改", dirtyBadgeText.Text);
                    Assert.AreEqual(Visibility.Collapsed, readOnlyBadge.Visibility, "普通编辑态不得显示只读徽章");
                    Assert.AreEqual(Visibility.Collapsed, validationBar.Visibility, "无校验错误时不显示首错条");

                    var tabControl = Named<TabControl>(host, "EditorTabControl");
                    Assert.AreEqual(3, tabControl.Items.Count);
                    Assert.AreSame(viewModel.Tabs[0], tabControl.SelectedItem);
                    Assert.IsNotNull(B20VisualTestSurface.FindDescendantByText(host, "基本参数 · 示例字段"), "初始页签内容必须真实渲染");

                    // 用户点击页签：TabControl 选择变化回写视图模型 SelectedTab，内容模板真实切换。
                    tabControl.SelectedIndex = 1;
                    StudioStaHelper.Pump(window);
                    Assert.AreSame(viewModel.Tabs[1], viewModel.SelectedTab, "TabControl 切换页签必须双向回写 SelectedTab");
                    Assert.IsNotNull(B20VisualTestSurface.FindDescendantByText(host, "特征模板 · 示例字段"));
                    Assert.IsNull(B20VisualTestSurface.FindDescendantByText(host, "基本参数 · 示例字段"), "未选中页签内容不得残留显示");

                    // 视图模型切换页签：反向驱动 TabControl 选中项与内容区。
                    viewModel.SelectedTab = viewModel.Tabs[2];
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual(2, tabControl.SelectedIndex);
                    Assert.IsNotNull(B20VisualTestSurface.FindDescendantByText(host, "运行参数 · 示例字段"));

                    viewModel.IsDirty = false;
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual(Visibility.Collapsed, dirtyBadge.Visibility, "草稿无改动时隐藏已修改徽章");
                    viewModel.IsDirty = true;
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual(Visibility.Visible, dirtyBadge.Visibility);

                    var header = Named<Border>(host, "HeaderBar");
                    var statusBar = Named<Border>(host, "StatusBar");
                    var confirm = Named<Button>(host, "ConfirmButton");
                    var cancel = Named<Button>(host, "CancelButton");
                    var reset = Named<Button>(host, "ResetDraftButton");
                    var trialToggle = Named<Button>(host, "TrialToggleButton");
                    Assert.AreEqual("确定", confirm.Content);
                    Assert.AreEqual("取消", cancel.Content);
                    Assert.AreEqual("重置", reset.Content);
                    Assert.AreEqual("执行试算", trialToggle.Content);
                    Assert.IsTrue(confirm.IsEnabled, "普通编辑态确定按钮必须可用");
                    Assert.IsTrue(reset.IsEnabled, "普通编辑态重置按钮必须可用");
                    Assert.IsTrue(cancel.IsEnabled, "取消按钮必须始终可用");
                    Assert.IsTrue(trialToggle.IsEnabled, "普通编辑态执行试算按钮必须可用");
                    AssertVerticalOrder(host, header, validationBar, tabControl, statusBar);
                    B20VisualTestSurface.AssertNoLayoutClipping(host, CreateKeyElementList(header, validationBar, tabControl, statusBar,
                        new KeyValuePair<string, FrameworkElement>("确定按钮", confirm),
                        new KeyValuePair<string, FrameworkElement>("取消按钮", cancel),
                        new KeyValuePair<string, FrameworkElement>("重置按钮", reset),
                        new KeyValuePair<string, FrameworkElement>("试算按钮", trialToggle)));

                    B20VisualTestSurface.CaptureToPng(window, 820, 600, "b20-host-normal-3tabs.png");
                }
                finally
                {
                    window?.Close();
                }
            });
        }

        [TestMethod]
        public void HostControl_ValidationErrorBar_ShowsFirstError_AndJumpCommandExecutes()
        {
            StudioStaHelper.Run(() =>
            {
                const string summary = "最小匹配分数必须在 0～1 之间（当前值 1.50）";
                FakeOperatorEditorHostViewModel viewModel = B20TestFixtures.CreateMultiTabHostSample(2, true, summary);
                var host = new OperatorEditorHostControl { DataContext = viewModel };
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(host, 820, 600);
                    var validationBar = Named<Border>(host, "ValidationBar");
                    var summaryText = Named<TextBlock>(host, "ValidationSummaryText");
                    var jumpButton = Named<Button>(host, "JumpToFirstErrorButton");
                    Assert.AreEqual(Visibility.Visible, validationBar.Visibility, "存在校验错误时首错提示条必须可见");
                    Assert.AreEqual(summary, summaryText.Text, "首错提示条必须展示首条错误汇总");
                    Assert.AreEqual("定位首错", jumpButton.Content);
                    Assert.IsTrue(jumpButton.IsEnabled, "存在校验错误时定位首错按钮必须可用");
                    Assert.AreSame(viewModel.JumpToFirstErrorCommand, jumpButton.Command);
                    B20VisualTestSurface.AssertWithinBounds(validationBar, host, "校验首错提示条");
                    B20VisualTestSurface.AssertWithinBounds(summaryText, validationBar, "首错汇总文本");
                    B20VisualTestSurface.AssertWithinBounds(jumpButton, validationBar, "定位首错按钮");
                    B20VisualTestSurface.CaptureToPng(window, 820, 600, "b20-host-validation-error.png");

                    B20VisualTestSurface.InvokeButton(jumpButton);
                    Assert.AreEqual(1, viewModel.JumpToFirstErrorInvokeCount, "点击定位首错必须执行 JumpToFirstErrorCommand");

                    viewModel.ClearValidationErrors();
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual(Visibility.Collapsed, validationBar.Visibility, "校验通过后首错提示条必须收起");

                    viewModel.SetValidationErrors("端口“图像”尚未连接有效上游输出");
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual(Visibility.Visible, validationBar.Visibility);
                    Assert.AreEqual("端口“图像”尚未连接有效上游输出", summaryText.Text);
                }
                finally
                {
                    window?.Close();
                }
            });
        }

        [TestMethod]
        public void HostControl_ReadOnlyProtection_AndFallbackDegrade_DisableConfirmAndReset_ShowReason()
        {
            StudioStaHelper.Run(() =>
            {
                // 情形 A：只读保护工程（单页签，同时验证单页签渲染）。
                FakeOperatorEditorHostViewModel protectedViewModel = B20TestFixtures.CreateMultiTabHostSample(1, false);
                protectedViewModel.SetReadOnlyState(true, false, "工程只读保护：包含未安装扩展数据，禁止修改节点参数。");
                var host = new OperatorEditorHostControl { DataContext = protectedViewModel };
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(host, 820, 600);
                    var readOnlyBadge = Named<Border>(host, "ReadOnlyBadge");
                    var readOnlyBadgeText = Named<TextBlock>(host, "ReadOnlyBadgeText");
                    var reasonText = Named<TextBlock>(host, "ReadOnlyReasonText");
                    var confirm = Named<Button>(host, "ConfirmButton");
                    var reset = Named<Button>(host, "ResetDraftButton");
                    var cancel = Named<Button>(host, "CancelButton");
                    var trialToggle = Named<Button>(host, "TrialToggleButton");
                    Assert.AreEqual(Visibility.Visible, readOnlyBadge.Visibility, "只读保护必须显示只读徽章");
                    Assert.AreEqual("只读保护", readOnlyBadgeText.Text);
                    Assert.AreEqual(Visibility.Visible, reasonText.Visibility, "只读原因必须可见");
                    Assert.AreEqual("工程只读保护：包含未安装扩展数据，禁止修改节点参数。", reasonText.Text);
                    Assert.IsFalse(confirm.IsEnabled, "只读保护下确定按钮必须禁用");
                    Assert.IsFalse(reset.IsEnabled, "只读保护下重置按钮必须禁用");
                    Assert.IsFalse(trialToggle.IsEnabled, "只读保护下执行试算必须禁用");
                    Assert.IsTrue(cancel.IsEnabled, "只读保护下仍允许取消/关闭");
                    Assert.IsTrue(protectedViewModel.ConfirmCommand.CanExecute(null), "假命令本身可执行，证明禁用来自控件层保护");
                    B20VisualTestSurface.AssertWithinBounds(readOnlyBadge, host, "只读徽章");
                    B20VisualTestSurface.AssertWithinBounds(reasonText, host, "只读原因提示");
                    B20VisualTestSurface.CaptureToPng(window, 820, 600, "b20-host-readonly-protected.png");
                }
                finally
                {
                    window?.Close();
                }

                // 情形 B：无工厂降级（多页签，仅 IsReadOnlyFallback 置位也必须禁用写入类按钮）。
                FakeOperatorEditorHostViewModel fallbackViewModel = B20TestFixtures.CreateMultiTabHostSample(2, false);
                fallbackViewModel.SetReadOnlyState(false, true, "未找到该工具类型的参数编辑器工厂，已切换只读降级视图。");
                host = new OperatorEditorHostControl { DataContext = fallbackViewModel };
                window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(host, 820, 600);
                    var readOnlyBadge = Named<Border>(host, "ReadOnlyBadge");
                    var readOnlyBadgeText = Named<TextBlock>(host, "ReadOnlyBadgeText");
                    var reasonText = Named<TextBlock>(host, "ReadOnlyReasonText");
                    var confirm = Named<Button>(host, "ConfirmButton");
                    var reset = Named<Button>(host, "ResetDraftButton");
                    var cancel = Named<Button>(host, "CancelButton");
                    var trialToggle = Named<Button>(host, "TrialToggleButton");
                    Assert.AreEqual(Visibility.Visible, readOnlyBadge.Visibility, "无工厂降级必须显示只读降级徽章");
                    Assert.AreEqual("只读降级", readOnlyBadgeText.Text);
                    Assert.AreEqual(Visibility.Visible, reasonText.Visibility, "无工厂降级原因必须可见");
                    Assert.AreEqual("未找到该工具类型的参数编辑器工厂，已切换只读降级视图。", reasonText.Text);
                    Assert.IsFalse(confirm.IsEnabled, "无工厂降级下确定按钮必须禁用");
                    Assert.IsFalse(reset.IsEnabled, "无工厂降级下重置按钮必须禁用");
                    Assert.IsFalse(trialToggle.IsEnabled, "无工厂降级下执行试算必须禁用");
                    Assert.IsTrue(cancel.IsEnabled, "无工厂降级下仍允许取消/关闭");
                    B20VisualTestSurface.AssertWithinBounds(reasonText, host, "只读降级原因提示");
                    B20VisualTestSurface.CaptureToPng(window, 820, 600, "b20-host-readonly-fallback.png");
                }
                finally
                {
                    window?.Close();
                }
            });
        }

        [TestMethod]
        public void HostControl_TrialRunning_SwitchesButtonToStop_MarksElapsed_AndCancelTrialStaysAvailable()
        {
            StudioStaHelper.Run(() =>
            {
                FakeOperatorEditorHostViewModel viewModel = B20TestFixtures.CreateMultiTabHostSample(2, false);
                var host = new OperatorEditorHostControl { DataContext = viewModel };
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(host, 820, 600);
                    var toggle = Named<Button>(host, "TrialToggleButton");
                    var status = Named<TextBlock>(host, "TrialStatusText");
                    var elapsed = Named<TextBlock>(host, "TrialElapsedText");
                    var confirm = Named<Button>(host, "ConfirmButton");
                    var reset = Named<Button>(host, "ResetDraftButton");
                    Assert.AreEqual("执行试算", toggle.Content);
                    Assert.AreSame(viewModel.TrialRunCommand, toggle.Command);
                    Assert.IsTrue(toggle.IsEnabled);
                    Assert.AreEqual("尚未试算", status.Text);
                    Assert.AreEqual(Visibility.Collapsed, elapsed.Visibility, "无耗时文本时不占用状态栏");

                    B20VisualTestSurface.InvokeButton(toggle);
                    Assert.AreEqual(1, viewModel.TrialRunInvokeCount, "未试算时点击应执行 TrialRunCommand");

                    viewModel.SimulateTrialStarted("正在试算草稿…", "0.42 s");
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual("停止试算", toggle.Content, "试算忙碌态按钮文案必须切换为停止试算");
                    Assert.AreSame(viewModel.CancelTrialCommand, toggle.Command, "试算忙碌态按钮必须绑定 CancelTrialCommand");
                    Assert.IsTrue(toggle.IsEnabled, "试算忙碌态下停止试算按钮必须可用");
                    Assert.AreEqual("正在试算草稿…", status.Text);
                    Assert.AreEqual("0.42 s", elapsed.Text);
                    Assert.AreEqual(Visibility.Visible, elapsed.Visibility);
                    B20VisualTestSurface.AssertWithinBounds(toggle, host, "停止试算按钮");
                    B20VisualTestSurface.AssertWithinBounds(elapsed, host, "试算耗时文案");
                    B20VisualTestSurface.CaptureToPng(window, 820, 600, "b20-host-trial-running.png");

                    B20VisualTestSurface.InvokeButton(toggle);
                    Assert.AreEqual(1, viewModel.CancelTrialInvokeCount, "试算忙碌时点击应执行 CancelTrialCommand");
                    Assert.AreEqual(1, viewModel.TrialRunInvokeCount, "停止试算不得误触发重新试算");

                    viewModel.SimulateTrialFinished("试算完成", "128 ms");
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual("执行试算", toggle.Content);
                    Assert.AreSame(viewModel.TrialRunCommand, toggle.Command);
                    Assert.AreEqual("试算完成", status.Text);
                    Assert.AreEqual("128 ms", elapsed.Text);

                    // 试算在途时即使进入只读态也允许停止试算，但确定与重置保持禁用。
                    viewModel.SetReadOnlyState(true, false, "工程只读保护：仅允许查看与关闭。");
                    viewModel.SimulateTrialStarted("正在试算草稿…", "0.10 s");
                    StudioStaHelper.Pump(window);
                    Assert.AreEqual("停止试算", toggle.Content);
                    Assert.IsTrue(toggle.IsEnabled, "试算中必须允许取消试算");
                    Assert.IsFalse(confirm.IsEnabled);
                    Assert.IsFalse(reset.IsEnabled);
                }
                finally
                {
                    window?.Close();
                }
            });
        }

        [TestMethod]
        public void HostControl_CancelButton_InvokesCancelCommand_AndCloseRequestedHookCoordinatesEsc()
        {
            StudioStaHelper.Run(() =>
            {
                FakeOperatorEditorHostViewModel viewModel = B20TestFixtures.CreateMultiTabHostSample(2, false);
                var host = new OperatorEditorHostControl { DataContext = viewModel };
                Window window = null;
                try
                {
                    window = B20VisualTestSurface.ShowOffscreen(host, 820, 600);
                    var cancel = Named<Button>(host, "CancelButton");
                    Assert.AreSame(viewModel.CancelCommand, cancel.Command);
                    Assert.IsTrue(cancel.IsEnabled);
                    B20VisualTestSurface.InvokeButton(cancel);
                    Assert.AreEqual(1, viewModel.CancelInvokeCount, "取消按钮必须执行 CancelCommand");

                    // 外层未订阅 CloseRequested 时，Esc 由控件直接转发 CancelCommand。
                    B20VisualTestSurface.RaisePreviewKey(host, Key.Escape);
                    Assert.AreEqual(2, viewModel.CancelInvokeCount, "无外层订阅时 Esc 应执行 CancelCommand");

                    // 外层 PopupBorder 订阅 CloseRequested 后，Esc 交由外层统一协调（避免重复询问/重复取消）。
                    int closeRequests = 0;
                    host.CloseRequested += (sender, args) => closeRequests++;
                    B20VisualTestSurface.RaisePreviewKey(host, Key.Escape);
                    Assert.AreEqual(1, closeRequests, "订阅 CloseRequested 后 Esc 必须触发外层关闭协调事件");
                    Assert.AreEqual(2, viewModel.CancelInvokeCount, "外层接管后控件不得重复执行 CancelCommand");
                }
                finally
                {
                    window?.Close();
                }
            });
        }

        [TestMethod]
        public void HostControl_InPopupFrame_At1280x800_And1920x1080_RendersWithoutClipping()
        {
            int[][] cases =
            {
                new[] { 1280, 800, 600, 560 },
                new[] { 1920, 1080, 760, 640 }
            };
            foreach (int[] item in cases)
            {
                int screenWidth = item[0];
                int screenHeight = item[1];
                double popupWidth = item[2];
                double popupHeight = item[3];
                StudioStaHelper.Run(() =>
                {
                    FakeOperatorEditorHostViewModel viewModel = B20TestFixtures.CreateMultiTabHostSample(
                        4,
                        true,
                        "最小匹配分数必须在 0～1 之间（当前值 1.50）");
                    viewModel.IsDirty = true;
                    var host = new OperatorEditorHostControl { DataContext = viewModel };

                    Border popupFrame;
                    Grid screen = BuildPopupFrame(host, popupWidth, popupHeight, "参数编辑 · 模板匹配0", out popupFrame);
                    Window window = null;
                    try
                    {
                        window = B20VisualTestSurface.ShowOffscreen(screen, screenWidth, screenHeight);
                        Assert.AreEqual(screenWidth, (int)Math.Round(window.ActualWidth));
                        Assert.AreEqual(screenHeight, (int)Math.Round(window.ActualHeight));
                        Assert.IsTrue(popupWidth < screenWidth && popupHeight < screenHeight, "浮窗尺寸必须小于屏幕尺寸");
                        B20VisualTestSurface.AssertWithinBounds(popupFrame, screen, "浮窗外框");
                        B20VisualTestSurface.AssertWithinBounds(host, popupFrame, "编辑器宿主控件");

                        var header = Named<Border>(host, "HeaderBar");
                        var validationBar = Named<Border>(host, "ValidationBar");
                        var tabControl = Named<TabControl>(host, "EditorTabControl");
                        var statusBar = Named<Border>(host, "StatusBar");
                        var confirm = Named<Button>(host, "ConfirmButton");
                        var cancel = Named<Button>(host, "CancelButton");
                        var reset = Named<Button>(host, "ResetDraftButton");
                        var trialToggle = Named<Button>(host, "TrialToggleButton");
                        Assert.AreEqual(Visibility.Visible, validationBar.Visibility);
                        Assert.AreEqual(4, tabControl.Items.Count);
                        Assert.IsTrue(tabControl.ActualHeight >= 180.0, "浮窗内容区不得被压缩到不可用高度，实际高=" + tabControl.ActualHeight);

                        AssertVerticalOrder(host, header, validationBar, tabControl, statusBar);
                        B20VisualTestSurface.AssertNoLayoutClipping(host, CreateKeyElementList(header, validationBar, tabControl, statusBar,
                            new KeyValuePair<string, FrameworkElement>("确定按钮", confirm),
                            new KeyValuePair<string, FrameworkElement>("取消按钮", cancel),
                            new KeyValuePair<string, FrameworkElement>("重置按钮", reset),
                            new KeyValuePair<string, FrameworkElement>("试算按钮", trialToggle),
                            new KeyValuePair<string, FrameworkElement>("试算状态文案", Named<TextBlock>(host, "TrialStatusText"))));

                        for (int i = 0; i < tabControl.Items.Count; i++)
                        {
                            var tabItem = tabControl.ItemContainerGenerator.ContainerFromIndex(i) as TabItem;
                            Assert.IsNotNull(tabItem, "第 " + (i + 1) + " 个页签必须生成容器");
                            B20VisualTestSurface.AssertWithinBounds(tabItem, host, "页签 " + (i + 1));
                        }

                        string fileName = "b20-host-popup-" + screenWidth + "x" + screenHeight + ".png";
                        B20VisualTestSurface.CaptureToPng(window, screenWidth, screenHeight, fileName, 10000);
                    }
                    finally
                    {
                        window?.Close();
                    }
                });
            }
        }

        [TestMethod]
        public void B20TestFixtures_GenericV3Document_RoundTripsWithout6418Domain()
        {
            ProjectDocument<JObject> document = B20TestFixtures.BuildSampleGenericV3Document();
            string json = ProjectJson.Write(document);
            ProjectDocument<JObject> roundTripped = ProjectJson.Read<JObject>(json);
            Assert.AreEqual(ProjectJson.NodeIdentitySchemaVersion, roundTripped.SchemaVersion);
            Assert.AreEqual(1, roundTripped.Flows.Count);
            Assert.AreEqual(B20TestFixtures.DefaultFlowName, roundTripped.Flows[0].Name);
            Assert.AreEqual(2, roundTripped.Flows[0].Nodes.Count);
            Assert.AreEqual("n_0001", roundTripped.Flows[0].Nodes[0].Id);
            Assert.AreEqual(ToolTypeIds.Camera, roundTripped.Flows[0].Nodes[0].ToolTypeId);
            Assert.AreEqual("n_0002", roundTripped.Flows[0].Nodes[1].Id);
            Assert.AreEqual(ToolTypeIds.Matching, roundTripped.Flows[0].Nodes[1].ToolTypeId);
            Assert.IsNull(roundTripped.Flows[0].Station, "通用 v3 夹具不得携带 6418 工站数据");
            Assert.IsFalse(json.Contains("6418"), "通用 v3 夹具不得出现 6418 字样");
            Assert.IsFalse(json.Contains("ScrewResult"), "通用 v3 夹具不得包含 6418 专有工具");
        }

        private static Grid BuildPopupFrame(
            OperatorEditorHostControl host,
            double popupWidth,
            double popupHeight,
            string title,
            out Border popupFrame)
        {
            var popupGrid = new Grid();
            popupGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(35) });
            popupGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titleText = new TextBlock
            {
                Text = title,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = CreateFrozenBrush(0xFF, 0xFF, 0xFF),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var closeGlyph = new TextBlock
            {
                Text = "✕",
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 11,
                Foreground = CreateFrozenBrush(0x82, 0x8E, 0x9D),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 2, 0)
            };
            Grid.SetColumn(closeGlyph, 1);
            headerGrid.Children.Add(titleText);
            headerGrid.Children.Add(closeGlyph);

            var headerBorder = new Border
            {
                Background = CreateFrozenBrush(0x1C, 0x22, 0x2A),
                BorderBrush = CreateFrozenBrush(0x35, 0x3F, 0x4B),
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(8, 8, 0, 0),
                Padding = new Thickness(10, 0, 8, 0),
                Child = headerGrid
            };
            Grid.SetRow(headerBorder, 0);
            Grid.SetRow(host, 1);
            popupGrid.Children.Add(headerBorder);
            popupGrid.Children.Add(host);

            popupFrame = new Border
            {
                Width = popupWidth,
                Height = popupHeight,
                Background = CreateFrozenBrush(0x22, 0x29, 0x32),
                BorderBrush = CreateFrozenBrush(0x46, 0x52, 0x60),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = popupGrid
            };

            var screen = new Grid
            {
                Background = CreateFrozenBrush(0x1C, 0x21, 0x28)
            };
            screen.Children.Add(popupFrame);
            return screen;
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
