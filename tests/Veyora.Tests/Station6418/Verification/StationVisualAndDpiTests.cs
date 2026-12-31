using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Domain.Statistics;
using Veyora.Station6418.Wpf;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.Services;
using Veyora.Station6418.Wpf.ViewModels;
using Veyora.Station6418.Wpf.ViewModels.LiveRun;
using Veyora.Station6418.Wpf.ViewModels.Dialogs;
using Veyora.Station6418.Wpf.Views.Dialogs;
using Veyora.Tests.Station6418.SubPages;
using Veyora.Tests.Wpf.CommonUi;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Station6418.Verification
{
    [TestClass, DoNotParallelize]
    public sealed class StationVisualAndDpiTests : StationFixture
    {
        private readonly List<string> _checks = new List<string>();

        [TestMethod]
        public void RenderWindowsAtSixDisplaySettings() => Run(async () =>
        {
            await PrepareAsync();
            await InspectAsync(true);
            await MatrixAsync("live-light");
            Theme.ToggleTheme();
            await MatrixAsync("live-dark");
            Theme.ToggleTheme();
            Live.SetManifest(Samples + "mixed.tsv");
            await InspectAsync(false);
            Live.Locate(Live.FailedHoleChips.First());
            await Live.ImagesReady;
            await MatrixAsync("ng");
            await PrepareAsync("carrier-54");
            await InspectAsync(false);
            Live.Locate(Live.FailedHoleChips.First());
            await Live.ImagesReady;
            await MatrixAsync("carrier54");
            Model.Page = 1;
            await Model.History.SearchAsync();
            Model.History.SelectedRun = Model.History.Runs.First();
            await UntilAsync(() => Model.History.HoleRows.Count > 0 && Model.History.PreSnapshot != null);
            await MatrixAsync("history");
            Model.Page = 2;
            await Model.Statistics.ComputeAsync();
            Assert.IsTrue(Model.Statistics.HasResult);
            await MatrixAsync("statistics");
            Model.Page = 0;
            await MatrixAsync("switch", true);
            File.WriteAllLines(Evidence + "visual-checks.txt", _checks);
            Assert.AreEqual(42, _checks.Count);
        });

        private async Task MatrixAsync(string state, bool dialog = false)
        {
            foreach (int width in new[] { 1280, 1920 })
            foreach (int percent in new[] { 100, 125, 150 })
            {
                int height = width == 1280 ? 800 : 1080;
                double scale = percent / 100d;
                Host.Width = width / scale;
                Host.Height = height / scale;
                Window popup = null;
                if (dialog)
                {
                    popup = new RecipeSwitchConfirmDialog(new RecipeSwitchConfirmViewModel("SIM-B · V2", "SIM-A · V1", 2, 6))
                    {
                        Owner = Host, ShowActivated = false, ShowInTaskbar = false
                    };
                    popup.Show();
                }
                try
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Host.UpdateLayout();
                    string name = $"{state}-{width}x{height}-{percent}";
                    var root = (FrameworkElement)Host.Content;
                    var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    // 按宿主实际非客户区扣减布局空间。位图仅模拟目标像素密度，不宣称切换过系统 DPI。
                    Assert.IsTrue(root.ActualHeight < Host.ActualHeight && root.ActualWidth < Host.ActualWidth);
                    double side = (Host.ActualWidth - root.ActualWidth) / 2;
                    var client = new DrawingVisual();
                    using (var dc = client.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.SlateGray, null, new Rect(0, 0, Host.ActualWidth, Host.ActualHeight));
                        dc.DrawRectangle(new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(root.RenderSize) }, null, new Rect(side, Host.ActualHeight - root.ActualHeight - side,
                            root.ActualWidth, root.ActualHeight));
                    }
                    bitmap.Render(client);
                    if (popup != null)
                    {
                        var overlay = new DrawingVisual();
                        using (var dc = overlay.RenderOpen())
                            dc.DrawRectangle(new VisualBrush(popup), null, new Rect((root.ActualWidth - popup.ActualWidth) / 2,
                                (root.ActualHeight - popup.ActualHeight) / 2, popup.ActualWidth, popup.ActualHeight));
                        bitmap.Render(overlay);
                    }
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using (var file = File.Create(Evidence + "simulated-" + name + ".png"))
                        encoder.Save(file);
                    if (Math.Abs(VisualTreeHelper.GetDpi(Host).DpiScaleX - scale) < 0.001 &&
                        SystemParameters.PrimaryScreenWidth >= Host.ActualWidth &&
                        SystemParameters.PrimaryScreenHeight >= Host.ActualHeight)
                    {
                        await Task.Delay(100);
                        CaptureNative(Host, name, width, height);
                        if (popup != null)
                            CaptureNative(popup, name + "-dialog", 0, 0);
                    }
                    int buttons = CheckLayout(root);
                    if (popup != null)
                    {
                        Assert.IsTrue(popup.ActualWidth <= root.ActualWidth && popup.ActualHeight <= root.ActualHeight);
                        buttons += CheckLayout(popup);
                    }
                    if (Model.Page == 0)
                    {
                        var scroll = (ScrollViewer)((FrameworkElement)Host.FindName("LiveView")).FindName("Region");
                        Assert.IsTrue(scroll.ScrollableWidth < 1, "主操作区存在横向裁切 " + scroll.ScrollableWidth);
                        scroll.ScrollToEnd();
                        Host.UpdateLayout();
                        CheckPinned(root);
                        scroll.ScrollToTop();
                        Host.UpdateLayout();
                        CheckPinned(root);
                    }
                    _checks.Add($"模拟 {name} 客户区 {root.ActualWidth:F0}×{root.ActualHeight:F0} DIP，检查控件 {buttons}");
                }
                finally
                {
                    popup?.Close();
                }
            }
        }

        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr bitmap);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        // 只抓当前测试窗口的 HWND，不读取用户桌面。弹窗保留独立原图。
        private static void CaptureNative(Window window, string name, int width, int height)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            Assert.IsTrue(GetWindowRect(handle, out var bounds));
            int w = bounds.Right - bounds.Left, h = bounds.Bottom - bounds.Top;
            if (width > 0)
            {
                Assert.AreEqual(width, w);
                Assert.AreEqual(height, h);
            }
            var screen = GetDC(handle);
            var dc = CreateCompatibleDC(screen);
            var bitmap = CreateCompatibleBitmap(screen, w, h);
            var old = SelectObject(dc, bitmap);
            try
            {
                Assert.IsTrue(PrintWindow(handle, dc, 2));
                var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero,
                    Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                var rgb = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
                var pixels = new byte[w * h * 3];
                rgb.CopyPixels(pixels, w * 3, 0);
                Assert.IsTrue(pixels.Distinct().Take(32).Count() == 32, "真窗抓图为空 " + name);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rgb));
                using (var file = File.Create(Evidence + "native-" + name + ".png"))
                    encoder.Save(file);
            }
            finally
            {
                SelectObject(dc, old);
                DeleteObject(bitmap);
                DeleteDC(dc);
                ReleaseDC(handle, screen);
            }
        }

        private static void CheckPinned(FrameworkElement root)
        {
            var actions = Descendants(root).OfType<Button>().Where(x => x.Name == "Start" || x.Name == "Stop").ToArray();
            Assert.AreEqual(2, actions.Length);
            var first = actions[0].TransformToAncestor(root).TransformBounds(new Rect(actions[0].RenderSize));
            var second = actions[1].TransformToAncestor(root).TransformBounds(new Rect(actions[1].RenderSize));
            Assert.IsTrue(second.Left - first.Right >= 8);
            foreach (var action in actions)
            {
                var rect = action.TransformToAncestor(root).TransformBounds(new Rect(action.RenderSize));
                Assert.IsTrue(action.IsVisible && rect.Height >= 38 && rect.Width >= 104 &&
                    new Rect(root.RenderSize).Contains(rect), action.Name + " " + rect);
            }
        }

        private static int CheckLayout(FrameworkElement root)
        {
            var seen = new Dictionary<Visual, List<Rect>>();
            int count = 0;
            foreach (var item in Descendants(root).OfType<FrameworkElement>().Where(x => x.IsVisible))
            {
                var text = item as TextBlock;
                bool action = item is Button || item is ComboBox || item is CheckBox || item is DatePicker;
                if (!action && text == null && !(item is TextBox) && !(item is PartHoleMapControl))
                    continue;
                if (text != null && string.IsNullOrWhiteSpace(text.Text))
                    continue;
                var region = root;
                for (var p = VisualTreeHelper.GetParent(item); p != root && p != null; p = VisualTreeHelper.GetParent(p))
                {
                    if (p is DatePicker picker)
                    {
                        region = picker;
                        break;
                    }
                    // 虚拟化会在视口两侧预生成整行，单元格内容以该行的边界为准。
                    if (p is DataGridRow row)
                    {
                        region = row;
                        break;
                    }
                    if (p is ScrollContentPresenter presenter && presenter.Content is FrameworkElement content && content != item)
                    {
                        region = content;
                        break;
                    }
                }
                var area = item.TransformToAncestor(region).TransformBounds(new Rect(item.RenderSize));
                string label = text?.Text ?? (item as ContentControl)?.Content?.ToString() ?? item.GetType().Name;
                var bounds = new Rect(region.RenderSize);
                bounds.Inflate(1, 1);
                Assert.IsTrue(bounds.Contains(area), label + " 越界 " + area + " / " + bounds);
                if (item is PartHoleMapControl map)
                {
                    var nodes = map.LastLayout.Nodes;
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        var node = nodes[i];
                        Assert.IsTrue(new Rect(map.RenderSize).Contains(node.Bounds));
                        Assert.IsFalse(nodes.Take(i).Any(n => Rect.Intersect(n.Bounds, node.Bounds).Width > 0 &&
                            Rect.Intersect(n.Bounds, node.Bounds).Height > 0), "孔位重叠 " + node.Item.HoleKey);
                    }
                }
                if (text != null)
                {
                    var formatted = new FormattedText(text.Text, text.Language.GetEquivalentCulture(), text.FlowDirection,
                        new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize,
                        Brushes.Black, VisualTreeHelper.GetDpi(text).PixelsPerDip);
                    if (text.TextWrapping != TextWrapping.NoWrap)
                        formatted.MaxTextWidth = Math.Max(1, text.ActualWidth);
                    Assert.IsTrue(text.ActualWidth + 1 >= formatted.Width && text.ActualHeight + 1 >= formatted.Height,
                        $"{label} 文本裁切 {text.ActualWidth}x{ text.ActualHeight} < {formatted.Width}x{formatted.Height}");
                }
                if (action)
                {
                    if (!seen.TryGetValue(region, out var rectangles))
                        seen.Add(region, rectangles = new List<Rect>());
                    Assert.IsFalse(rectangles.Any(r => Rect.Intersect(area, r).Width > 1 && Rect.Intersect(area, r).Height > 1),
                        label + " 操作区重叠");
                    rectangles.Add(area);
                }
                count++;
            }
            Assert.IsTrue(seen.Values.Sum(x => x.Count) >= 2);
            return count;
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (var element in Descendants(child))
                    yield return element;
            }
        }
    }
}
