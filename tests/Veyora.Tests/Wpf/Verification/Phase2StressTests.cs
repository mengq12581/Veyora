using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;
using Veyora.Halcon;
using Veyora.Tests.Wpf.Canvas;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Tests.Wpf.Verification
{
    public partial class Phase2VerificationTests
    {
        [DllImport("user32.dll")]
        private static extern int GetGuiResources(IntPtr process, int flags);

        private sealed class Handles
        {
            internal readonly int Total;
            internal readonly int Gdi;
            internal readonly int User;

            internal Handles(int step, int guards, int resources, StringBuilder log)
            {
                using (var process = Process.GetCurrentProcess())
                {
                    IntPtr handle = process.Handle;
                    process.Refresh();
                    Total = process.HandleCount;
                    Gdi = GetGuiResources(handle, 0);
                    User = GetGuiResources(handle, 1);
                    Assert.IsTrue(Gdi > 0 && User > 0);
                    log.AppendLine($"{step},{Total},{Gdi},{User},{guards},{resources}");
                }
            }
        }

        private static int CountResources(ResourceDictionary resources)
        {
            return 1 + resources.MergedDictionaries.Sum(CountResources);
        }

        private static void Stress(Phase2ShowcaseWindow window, string probe, int rounds, Action<int> cycle,
            Func<int> activeGuards = null)
        {
            var log = new StringBuilder("step,HandleCount,GdiObjects,UserObjects,ActiveGuards,dictionaries\n");
            // 首次渲染会延迟初始化 WPF 字体、计时器和测试宿主工作线程。
            int warmup = probe == "frames" ? 32 : 6;
            for (int i = -warmup; i < 0; i++) cycle(i);
            int count = CountResources(window.Resources);
            Handles start = null;
            Handles end = null;
            for (int i = 0; i <= rounds; i++)
            {
                if (i > 0) cycle(i);
                Assert.AreEqual(count, CountResources(window.Resources));
                if (i % 10 != 0) continue;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Pump(window);
                int active = activeGuards?.Invoke() ?? 0;
                end = new Handles(i, active, count, log);
                if (i == 0) start = end;
                Assert.AreEqual(0, active);
            }
            File.WriteAllText(Path.Combine(Evidence, probe + ".csv"), log.ToString());
            if (probe == "themes")
            {
                Assert.AreEqual(start.Gdi, end.Gdi);
                Assert.AreEqual(start.User, end.User);
            }
            else
            {
                Assert.IsTrue(end.Total - start.Total <= 5, log.ToString());
                Assert.IsTrue(end.Gdi - start.Gdi <= 5 && end.User - start.User <= 5, log.ToString());
            }
        }

        [TestMethod]
        public void Switch100Themes()
        {
            RunWindow(window =>
            {
                window.LoadSample();
                Stress(window, "themes", 100, i =>
                {
                    var old = ((SolidColorBrush)window.Scene.Background).Color;
                    window.Themes.ToggleTheme();
                    Pump(window);
                    Assert.AreNotEqual(old, ((SolidColorBrush)window.Scene.Background).Color);
                });
            });
        }

        [TestMethod]
        public void Replace100FramesWithOverlays()
        {
            RunWindow(window =>
            {
                var viewer = window.Viewer;
                var guards = new List<HalconObjectGuard<HImage>>();
                VisionFrameSnapshot previous = null;
                Stress(window, "frames", 100, i =>
                {
                    var overlay = new OverlayShapeDescriptor(OverlayLayer.SearchRoi, "#FF38BDF8", 2,
                        new CircleRoiShape("roi" + i, 120, 100 + i, 30));
                    using (var image = WpfStaTestHelper.CreateConstantByteImage(320, 240, (byte)(90 + i)))
                    {
                        guards.Add(image);
                        var copy = VisionFrameSnapshot.CreateOwnedCopy(image.Value, "camera" + i, new[] { overlay });
                        Assert.IsTrue(copy.IsSuccess, copy.Message);
                        viewer.SetFrame(copy.Value);
                        Assert.IsTrue(WpfStaTestHelper.WaitUntil(window.Dispatcher, () => viewer.FrameSnapshot == copy.Value));
                        if (previous != null) Assert.ThrowsException<ObjectDisposedException>(() => { var released = previous.Image; });
                        previous = copy.Value;
                    }
                    Pump(window);
                    if (i == 100)
                    {
                        viewer.SetFrame(null);
                        Assert.ThrowsException<ObjectDisposedException>(() => { var released = previous.Image; });
                        Assert.IsFalse(viewer.HasFrame);
                    }
                }, () => guards.Count(g => g.HasValue));
            });
        }

        [TestMethod]
        public void FiftyRoiLifecycles()
        {
            RunWindow(window =>
            {
                window.LoadSample();
                var viewer = window.Viewer;
                viewer.ClearRois();
                int callbacks = 0;
                viewer.RoiChanged += (s, e) =>
                {
                    if (e.ChangeReason == "drag" || e.ChangeReason == "resize") callbacks++;
                };
                Stress(window, "roi", 50, i =>
                {
                    if (!viewer.IsLoaded) window.Host.Children.Add(viewer);
                    Pump(window);
                    Assert.IsTrue(viewer.IsLoaded);
                    var shapes = Phase2ShowcaseWindow.CreateShapes();
                    Assert.IsTrue(viewer.SetRois(shapes).IsSuccess);
                    int before = callbacks;
                    foreach (var shape in shapes)
                    {
                        var handle = RoiOverlayController.GetHandles(shape)[0];
                        Assert.IsTrue(viewer.RoiController.TryApplyInteractiveEdit(shape.Id, handle.Role,
                            handle.RowPx, handle.ColumnPx, handle.RowPx + 3, handle.ColumnPx + 5, out var updated));
                        Assert.AreNotSame(shape, updated);
                    }
                    Assert.AreEqual(6, callbacks - before);
                    var pressure = new byte[1024 * 1024];
                    GC.Collect();
                    GC.KeepAlive(pressure);
                    foreach (var shape in shapes) Assert.IsTrue(viewer.RemoveRoi(shape.Id));
                    Assert.AreEqual(0, viewer.GetRois().Count);
                    window.Host.Children.Remove(viewer);
                    Pump(window);
                    Assert.IsFalse(viewer.IsLoaded);
                });
            });
        }

        [TestMethod]
        public void HudModeButtonsAcceptCommands()
        {
            RunWindow(window =>
            {
                window.LoadSample();
                Pump(window);
                var viewer = window.Viewer;
                foreach (string name in new[] { "ModePanZoom", "ModeEditRoi", "ModeBrushMask", "BrushErase", "BrushAdd" })
                {
                    var button = (Button)viewer.Template.FindName("PART_" + name + "Button", viewer);
                    Assert.IsNotNull(button.Command);
                    Assert.IsTrue(button.IsEnabled, name + " disabled: " + button.CommandParameter);
                    button.Command.Execute(button.CommandParameter);
                    Assert.AreEqual(button.CommandParameter, name.StartsWith("Mode", StringComparison.Ordinal)
                        ? (object)viewer.InteractionMode : viewer.BrushAction);
                }
            });
        }

        [TestMethod]
        public void WpfDependencyAndCatchBoundaries()
        {
            var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Veyora.sln"))) root = root.Parent;
            Assert.IsNotNull(root);
            var banned = new Regex(@"System\.Windows\.Forms|WindowsFormsHost|HWindowControlWPF|HandyControl|Application\.DoEvents|hcanvas\.dll", RegexOptions.IgnoreCase);
            var emptyCatch = new Regex(@"catch\s*(?:\([^)]*\))?\s*\{\s*\}");
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*", SearchOption.AllDirectories))
            {
                if (Regex.IsMatch(file, @"\\(obj|bin)\\") || !Regex.IsMatch(file, @"\.(cs|csproj|xaml)$")) continue;
                string source = Regex.Replace(File.ReadAllText(file), @"(?s)<!--.*?-->|/\*.*?\*/|(?m:^\s*//[^\r\n]*)", "");
                if (file.Contains(@"\Veyora.Wpf.Common\"))
                {
                    Assert.IsFalse(emptyCatch.IsMatch(source), file);
                }
                var hit = banned.Match(source);
                Assert.IsFalse(hit.Success, file + ": " + hit.Value);
            }
        }
    }
}
