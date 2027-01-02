using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2.0 通用测试夹具：空白通用 v3 流程构造与多页签宿主示例工厂，
    /// 供本支线视觉测试及总装步 B20EndToEndAcceptanceTests 直接复用（全部无 6418 工站数据）。
    /// </summary>
    internal static class B20TestFixtures
    {
        public const string DefaultProjectName = "B-2.0 通用测试工程";
        public const string DefaultFlowName = "通用流程";

        /// <summary>构造空白通用 v3 工程文档（schemaVersion 3、默认含一个空流程、无 6418 工站数据）。</summary>
        public static ProjectDocument<JObject> BuildBlankGenericV3Document(string flowName = DefaultFlowName, bool includeEmptyFlow = true)
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Metadata = new ProjectMetadata { Name = DefaultProjectName };
            if (includeEmptyFlow)
            {
                document.Flows.Add(BuildBlankGenericV3Flow(flowName));
            }

            return document;
        }

        /// <summary>构造空白通用 v3 流程（节点列表为空，仅含流程名与空变量表）。</summary>
        public static ProjectFlow<JObject> BuildBlankGenericV3Flow(string flowName = DefaultFlowName)
        {
            return new ProjectFlow<JObject>
            {
                Name = string.IsNullOrWhiteSpace(flowName) ? DefaultFlowName : flowName
            };
        }

        /// <summary>向通用 v3 工程流程追加一个使用平台内置工具类型的新节点，并自动分配确定性节点 ID。</summary>
        public static ProjectNode AppendGenericV3Node(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string toolTypeId,
            string name,
            JObject parameters = null)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            if (!ToolTypeIds.IsValid(toolTypeId))
            {
                throw new ArgumentException("工具类型标识无效：" + (toolTypeId ?? "(空)"), nameof(toolTypeId));
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("节点名称不能为空。", nameof(name));
            }

            var node = new ProjectNode
            {
                Id = NodeIds.AllocateNextId(document),
                ToolTypeId = toolTypeId,
                Name = name,
                Parameters = parameters ?? new JObject()
            };
            flow.Nodes.Add(node);
            return node;
        }

        /// <summary>构造带 Camera + Matching 两个通用 v3 节点的示例工程文档（不含任何 6418 领域数据）。</summary>
        public static ProjectDocument<JObject> BuildSampleGenericV3Document(string flowName = DefaultFlowName)
        {
            ProjectDocument<JObject> document = BuildBlankGenericV3Document(flowName);
            ProjectFlow<JObject> flow = document.Flows[0];
            AppendGenericV3Node(document, flow, ToolTypeIds.Camera, "图像采集0", new JObject
            {
                ["mImageSource"] = "指定图像"
            });
            AppendGenericV3Node(document, flow, ToolTypeIds.Matching, "模板匹配0", new JObject
            {
                ["mMinScore"] = 0.5,
                ["mNumMatch"] = 1
            });
            return document;
        }

        /// <summary>构造可控页签数量的宿主示例：1～4 个 Schema 页签，并可按需预置首条校验错误。</summary>
        public static FakeOperatorEditorHostViewModel CreateMultiTabHostSample(
            int tabCount = 3,
            bool withValidationErrors = false,
            string firstErrorSummary = null)
        {
            if (tabCount < 1 || tabCount > 4)
            {
                throw new ArgumentOutOfRangeException(nameof(tabCount), "示例页签数量必须在 1～4 之间。");
            }

            string[] titles = { "基本参数", "特征模板", "运行参数", "结果显示" };
            string[] keys = { "basic", "template", "run", "display" };
            var tabs = new List<OperatorEditorHostTabItem>(tabCount);
            for (int i = 0; i < tabCount; i++)
            {
                tabs.Add(new OperatorEditorHostTabItem(keys[i], titles[i], CreateSampleTabContent(titles[i])));
            }

            var viewModel = new FakeOperatorEditorHostViewModel("模板匹配0", "模板匹配", "n_0002", tabs);
            if (withValidationErrors)
            {
                viewModel.SetValidationErrors(firstErrorSummary ?? "最小匹配分数必须在 0～1 之间（当前值 1.50）");
            }

            return viewModel;
        }

        /// <summary>构造页签内容示例（纯 WPF 元素，标题文本为“{title} · 示例字段”供视觉树查找）。</summary>
        public static FrameworkElement CreateSampleTabContent(string title)
        {
            var panel = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };
            panel.Children.Add(new TextBlock
            {
                Text = title + " · 示例字段",
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = CreateFrozenBrush(0xE8, 0xED, 0xF2),
                Margin = new Thickness(0, 0, 0, 10)
            });

            for (int i = 1; i <= 2; i++)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var label = new TextBlock
                {
                    Text = "参数" + i + "（" + title + "）",
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    FontSize = 11.5,
                    Foreground = CreateFrozenBrush(0xB6, 0xC0, 0xCC),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var input = new Border
                {
                    Height = 26,
                    Background = CreateFrozenBrush(0x17, 0x1C, 0x22),
                    BorderBrush = CreateFrozenBrush(0x34, 0x3E, 0x49),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8, 0, 8, 0),
                    Child = new TextBlock
                    {
                        Text = "示例值 " + i,
                        FontFamily = new FontFamily("Consolas"),
                        FontSize = 11,
                        Foreground = CreateFrozenBrush(0xE8, 0xED, 0xF2),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                Grid.SetColumn(label, 0);
                Grid.SetColumn(input, 1);
                row.Children.Add(label);
                row.Children.Add(input);
                panel.Children.Add(row);
            }

            return panel;
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>
    /// 假二级编辑器宿主视图模型：不依赖 Studio.Wpf.Editors 与真实事务会话，
    /// 通过真实 ICommand 计数与可写属性模拟正常编辑、校验首错、只读保护、无工厂降级与试算忙碌态。
    /// </summary>
    internal sealed class FakeOperatorEditorHostViewModel : IOperatorEditorHostViewModel
    {
        private readonly B20ScriptedCommand _jumpToFirstErrorCommand;
        private readonly B20ScriptedCommand _trialRunCommand;
        private readonly B20ScriptedCommand _cancelTrialCommand;
        private readonly B20ScriptedCommand _confirmCommand;
        private readonly B20ScriptedCommand _cancelCommand;
        private readonly B20ScriptedCommand _resetDraftCommand;

        private string _nodeDisplayName;
        private string _toolDisplayName;
        private string _nodeId;
        private bool _isDirty;
        private bool _isReadOnly;
        private string _readOnlyReason;
        private bool _isReadOnlyFallback;
        private IReadOnlyList<OperatorEditorHostTabItem> _tabs;
        private OperatorEditorHostTabItem _selectedTab;
        private bool _hasValidationErrors;
        private string _firstValidationErrorSummary;
        private bool _isTrialRunning;
        private string _trialStatusText;
        private string _trialElapsedText;

        public FakeOperatorEditorHostViewModel(
            string nodeDisplayName = "模板匹配0",
            string toolDisplayName = "模板匹配",
            string nodeId = "n_0002",
            IReadOnlyList<OperatorEditorHostTabItem> tabs = null)
        {
            _nodeDisplayName = nodeDisplayName ?? string.Empty;
            _toolDisplayName = toolDisplayName ?? string.Empty;
            _nodeId = nodeId ?? string.Empty;
            _tabs = tabs ?? CreateDefaultTabs();
            _selectedTab = _tabs.Count > 0 ? _tabs[0] : null;
            _readOnlyReason = string.Empty;
            _firstValidationErrorSummary = string.Empty;
            _trialStatusText = "尚未试算";
            _trialElapsedText = string.Empty;

            _jumpToFirstErrorCommand = new B20ScriptedCommand(() => JumpToFirstErrorInvokeCount++);
            _trialRunCommand = new B20ScriptedCommand(() => TrialRunInvokeCount++);
            _cancelTrialCommand = new B20ScriptedCommand(() => CancelTrialInvokeCount++);
            _confirmCommand = new B20ScriptedCommand(() => ConfirmInvokeCount++);
            _cancelCommand = new B20ScriptedCommand(() => CancelInvokeCount++);
            _resetDraftCommand = new B20ScriptedCommand(() => ResetDraftInvokeCount++);
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public string NodeDisplayName
        {
            get => _nodeDisplayName;
            set => SetField(ref _nodeDisplayName, value ?? string.Empty);
        }

        public string ToolDisplayName
        {
            get => _toolDisplayName;
            set => SetField(ref _toolDisplayName, value ?? string.Empty);
        }

        public string NodeId
        {
            get => _nodeId;
            set => SetField(ref _nodeId, value ?? string.Empty);
        }

        public bool IsDirty
        {
            get => _isDirty;
            set => SetField(ref _isDirty, value);
        }

        public bool IsReadOnly
        {
            get => _isReadOnly;
            set => SetField(ref _isReadOnly, value);
        }

        public string ReadOnlyReason
        {
            get => _readOnlyReason;
            set => SetField(ref _readOnlyReason, value ?? string.Empty);
        }

        public bool IsReadOnlyFallback
        {
            get => _isReadOnlyFallback;
            set => SetField(ref _isReadOnlyFallback, value);
        }

        public IReadOnlyList<OperatorEditorHostTabItem> Tabs
        {
            get => _tabs;
            private set => SetField(ref _tabs, value);
        }

        public OperatorEditorHostTabItem SelectedTab
        {
            get => _selectedTab;
            set => SetField(ref _selectedTab, value);
        }

        public bool HasValidationErrors
        {
            get => _hasValidationErrors;
            set => SetField(ref _hasValidationErrors, value);
        }

        public string FirstValidationErrorSummary
        {
            get => _firstValidationErrorSummary;
            set => SetField(ref _firstValidationErrorSummary, value ?? string.Empty);
        }

        public ICommand JumpToFirstErrorCommand => _jumpToFirstErrorCommand;

        public bool IsTrialRunning
        {
            get => _isTrialRunning;
            set => SetField(ref _isTrialRunning, value);
        }

        public string TrialStatusText
        {
            get => _trialStatusText;
            set => SetField(ref _trialStatusText, value ?? string.Empty);
        }

        public string TrialElapsedText
        {
            get => _trialElapsedText;
            set => SetField(ref _trialElapsedText, value ?? string.Empty);
        }

        public ICommand TrialRunCommand => _trialRunCommand;

        public ICommand CancelTrialCommand => _cancelTrialCommand;

        public ICommand ConfirmCommand => _confirmCommand;

        public ICommand CancelCommand => _cancelCommand;

        public ICommand ResetDraftCommand => _resetDraftCommand;

        public int JumpToFirstErrorInvokeCount { get; private set; }

        public int TrialRunInvokeCount { get; private set; }

        public int CancelTrialInvokeCount { get; private set; }

        public int ConfirmInvokeCount { get; private set; }

        public int CancelInvokeCount { get; private set; }

        public int ResetDraftInvokeCount { get; private set; }

        /// <summary>设置首条校验错误并置为错误态。</summary>
        public void SetValidationErrors(string summary)
        {
            FirstValidationErrorSummary = summary ?? string.Empty;
            HasValidationErrors = true;
        }

        /// <summary>清除校验错误并隐藏错误条。</summary>
        public void ClearValidationErrors()
        {
            HasValidationErrors = false;
            FirstValidationErrorSummary = string.Empty;
        }

        /// <summary>切换只读保护与无工厂降级状态及原因文案。</summary>
        public void SetReadOnlyState(bool isReadOnly, bool isReadOnlyFallback, string readOnlyReason)
        {
            IsReadOnlyFallback = isReadOnlyFallback;
            IsReadOnly = isReadOnly;
            ReadOnlyReason = readOnlyReason ?? string.Empty;
        }

        /// <summary>模拟草稿试算开始：进入忙碌态并更新试算状态与耗时文案。</summary>
        public void SimulateTrialStarted(string statusText = "正在试算草稿…", string elapsedText = "0.42 s")
        {
            TrialStatusText = statusText ?? string.Empty;
            TrialElapsedText = elapsedText ?? string.Empty;
            IsTrialRunning = true;
        }

        /// <summary>模拟草稿试算结束：退出忙碌态并更新结果状态与耗时文案。</summary>
        public void SimulateTrialFinished(string statusText = "试算完成", string elapsedText = "128 ms")
        {
            IsTrialRunning = false;
            TrialStatusText = statusText ?? string.Empty;
            TrialElapsedText = elapsedText ?? string.Empty;
        }

        /// <summary>替换页签集合，并在需要时回落到首个页签。</summary>
        public void SetTabs(IReadOnlyList<OperatorEditorHostTabItem> tabs)
        {
            Tabs = tabs ?? new List<OperatorEditorHostTabItem>();
            SelectedTab = _tabs.Count > 0 ? _tabs[0] : null;
        }

        private static IReadOnlyList<OperatorEditorHostTabItem> CreateDefaultTabs()
        {
            return new List<OperatorEditorHostTabItem>
            {
                new OperatorEditorHostTabItem("basic", "基本参数", B20TestFixtures.CreateSampleTabContent("基本参数"))
            };
        }

        private void SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return;
            }

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    /// <summary>测试用可计数 ICommand：CanExecute 恒为真，由控件层负责只读/降级禁用逻辑。</summary>
    internal sealed class B20ScriptedCommand : ICommand
    {
        private readonly Action _execute;

        public B20ScriptedCommand(Action execute)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        }

        public event EventHandler CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object parameter)
        {
            return true;
        }

        public void Execute(object parameter)
        {
            _execute();
        }
    }

    /// <summary>
    /// 离屏视觉测试基座：统一在 E 盘 StudioTestEnv.ShotsDirectory 输出截图，
    /// 提供真实自动化点击、Esc 按键路由模拟与布局边界不裁切断言（零 C 盘路径）。
    /// </summary>
    internal static class B20VisualTestSurface
    {
        /// <summary>把真实控件放入离屏窗口（负坐标、不激活、无边框）并完成布局与渲染队列泵送。</summary>
        public static Window ShowOffscreen(FrameworkElement content, int width, int height)
        {
            if (content == null)
            {
                throw new ArgumentNullException(nameof(content));
            }

            var background = new SolidColorBrush(Color.FromRgb(0x10, 0x13, 0x17));
            background.Freeze();
            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4000,
                Top = -3000,
                Width = width,
                Height = height,
                Background = background,
                Content = content
            };
            window.Show();
            StudioStaHelper.Pump(window);
            return window;
        }

        /// <summary>把离屏窗口按指定像素尺寸渲染为 PNG 并落盘到本次运行的截图目录。</summary>
        public static string CaptureToPng(Window window, int width, int height, string fileName, long minBytes = 6000)
        {
            if (window == null)
            {
                throw new ArgumentNullException(nameof(window));
            }

            Directory.CreateDirectory(StudioTestEnv.ShotsDirectory);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string path = Path.Combine(StudioTestEnv.ShotsDirectory, fileName);
            using (FileStream stream = File.Create(path))
            {
                encoder.Save(stream);
            }

            var info = new FileInfo(path);
            Assert.IsTrue(info.Exists && info.Length > minBytes,
                "截图文件过小或未生成：" + path + " 字节数=" + (info.Exists ? info.Length : 0));
            return path;
        }

        /// <summary>计算元素相对容器祖先的布局边界。</summary>
        public static Rect BoundsRelativeTo(FrameworkElement element, FrameworkElement container)
        {
            Assert.IsNotNull(element, "待测量元素不能为空。");
            Assert.IsNotNull(container, "容器元素不能为空。");
            return element.TransformToAncestor(container).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }

        /// <summary>断言指定元素真实可见、已完成布局且完整落在容器边界内（容许 1 DIP 像素对齐误差）。</summary>
        public static void AssertWithinBounds(FrameworkElement element, FrameworkElement container, string label, double tolerance = 1.0)
        {
            Assert.IsNotNull(element, label + " 必须存在。");
            Assert.AreEqual(Visibility.Visible, element.Visibility, label + " 必须可见。");
            Assert.IsTrue(element.ActualWidth > 0 && element.ActualHeight > 0,
                label + " 必须完成布局且宽高大于 0，实际=" + element.ActualWidth + "x" + element.ActualHeight);
            Rect bounds = BoundsRelativeTo(element, container);
            Assert.IsTrue(
                bounds.Left >= -tolerance && bounds.Top >= -tolerance
                    && bounds.Right <= container.ActualWidth + tolerance
                    && bounds.Bottom <= container.ActualHeight + tolerance,
                label + " 越出容器或被裁切：bounds=" + bounds + "，容器=" + container.ActualWidth + "x" + container.ActualHeight);
        }

        /// <summary>逐个断言可见关键元素在容器内无裁切（Collapsed 元素按设计不占布局，自动跳过）。</summary>
        public static void AssertNoLayoutClipping(FrameworkElement container, IReadOnlyList<KeyValuePair<string, FrameworkElement>> keyElements)
        {
            Assert.IsNotNull(container, "容器元素不能为空。");
            Assert.IsNotNull(keyElements, "关键元素集合不能为空。");
            foreach (KeyValuePair<string, FrameworkElement> pair in keyElements)
            {
                if (pair.Value != null && pair.Value.Visibility == Visibility.Collapsed)
                {
                    continue;
                }

                AssertWithinBounds(pair.Value, container, pair.Key);
            }
        }

        /// <summary>在视觉树中递归查找首个指定类型后代元素。</summary>
        public static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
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

        /// <summary>在视觉树中递归查找首个文本精确匹配的 TextBlock。</summary>
        public static TextBlock FindDescendantByText(DependencyObject root, string text)
        {
            if (root == null)
            {
                return null;
            }

            var self = root as TextBlock;
            if (self != null && string.Equals(self.Text, text, StringComparison.Ordinal))
            {
                return self;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                TextBlock found = FindDescendantByText(VisualTreeHelper.GetChild(root, i), text);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        /// <summary>通过真实 WPF 自动化 Invoke 模式点击按钮（会走 Button.OnClick 的命令绑定链）。</summary>
        public static void InvokeButton(Button button)
        {
            Assert.IsNotNull(button, "待点击按钮必须存在。");
            Assert.IsTrue(button.IsEnabled, "按钮当前不可用，无法点击：" + button.Name);
            var peer = new ButtonAutomationPeer(button);
            var provider = peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Assert.IsNotNull(provider, "按钮必须提供 Invoke 自动化模式：" + button.Name);
            provider.Invoke();
            button.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
        }

        /// <summary>向已挂载到离屏窗口的元素派发 PreviewKeyDown 事件。</summary>
        public static void RaisePreviewKey(FrameworkElement target, Key key)
        {
            Assert.IsNotNull(target, "按键目标元素不能为空。");
            PresentationSource source = PresentationSource.FromVisual(target);
            Assert.IsNotNull(source, "目标元素尚未挂载到离屏窗口，无法派发键盘事件。");
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            target.RaiseEvent(args);
        }
    }
}
