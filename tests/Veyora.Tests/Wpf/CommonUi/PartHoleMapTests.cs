using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;
using Veyora.Wpf.Common.Themes;
using WpfCanvas = System.Windows.Controls.Canvas;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>PartHoleMapControl 布局引擎、27/54 孔渲染、点击联动与状态更新测试。</summary>
    [TestClass]
    public sealed class PartHoleMapTests
    {
        private static List<HoleMapItem> CreateSinglePart27()
        {
            List<HoleMapItem> items = new List<HoleMapItem>();
            for (int i = 1; i <= 27; i++)
            {
                string face = i <= 14 ? "A" : "B";
                string label = i.ToString("D2");
                items.Add(new HoleMapItem(face + "/" + label, face, label));
            }

            return items;
        }

        private static List<HoleMapItem> CreateDualPart54()
        {
            List<HoleMapItem> items = new List<HoleMapItem>();
            foreach (string slot in new[] { "L", "R" })
            {
                for (int i = 1; i <= 27; i++)
                {
                    string face = i <= 14 ? "A" : "B";
                    string label = i.ToString("D2");
                    items.Add(new HoleMapItem(slot + "/" + face + "/" + label, face, label, slot));
                }
            }

            return items;
        }

        private static PartHoleMapControl CreateControl(ResourceDictionary generic, IEnumerable<HoleMapItem> items, bool dual)
        {
            PartHoleMapControl control = new PartHoleMapControl
            {
                ItemsSource = items,
                IsDualPartMode = dual
            };
            ThemeTestHelper.ApplyThemeAndStyle(control, generic, VeyoraThemeMode.Light);
            control.ApplyTemplate();
            ThemeTestHelper.Arrange(control, 800.0, 400.0);
            return control;
        }

        private static List<FrameworkElement> GetHoleNodes(PartHoleMapControl control)
        {
            WpfCanvas canvas = control.Template.FindName("PART_HoleCanvas", control) as WpfCanvas;
            Assert.IsNotNull(canvas, "模板缺少 PART_HoleCanvas。");
            return canvas.Children.OfType<FrameworkElement>().Where(e => e.Tag is HoleMapItem).ToList();
        }

        [TestMethod]
        public void Model_HoleMapItem_DefaultsAndRaisesPropertyChanged()
        {
            StaTestHost.Run(() =>
            {
                HoleMapItem item = new HoleMapItem("A/01", "A", "01");
                Assert.AreEqual(HoleMapStatus.Pending, item.Status);
                Assert.IsFalse(item.HasNormalizedPosition);
                Assert.IsTrue(double.IsNaN(item.NormalizedX));
                Assert.IsTrue(double.IsNaN(item.NormalizedY));
                Assert.IsNull(item.PartSlot);

                List<string> changed = new List<string>();
                item.PropertyChanged += (sender, args) => changed.Add(args.PropertyName);
                item.Status = HoleMapStatus.Ok;
                item.StatusCode = "OK";
                item.IsSelected = true;
                CollectionAssert.Contains(changed, nameof(HoleMapItem.Status));
                CollectionAssert.Contains(changed, nameof(HoleMapItem.StatusCode));
                CollectionAssert.Contains(changed, nameof(HoleMapItem.IsSelected));

                HoleMapItem positioned = new HoleMapItem("A/02", "A", "02", "L", 0.25, 0.75);
                Assert.IsTrue(positioned.HasNormalizedPosition);
                Assert.AreEqual("L", positioned.PartSlot);
            });
        }

        [TestMethod]
        public void Layout_SinglePart27_AutoGrid_NoOverlapAndWithinBounds()
        {
            StaTestHost.Run(() =>
            {
                HoleMapLayoutResult result = HoleMapLayoutEngine.Compute(CreateSinglePart27(), false, null, 800.0, 400.0);
                Assert.AreEqual(27, result.Nodes.Count);
                Assert.IsTrue(result.Frames.Count >= 2, "应绘制 A / B 分面轮廓框。");

                foreach (HoleMapNodeLayout node in result.Nodes)
                {
                    Assert.IsFalse(node.IsCoordinateMode);
                    Assert.IsTrue(node.Bounds.Width >= HoleMapLayoutEngine.MinNodeDiameter);
                    Assert.IsTrue(node.Bounds.Left >= 0.0 && node.Bounds.Top >= 0.0);
                    Assert.IsTrue(node.Bounds.Right <= 800.0 && node.Bounds.Bottom <= 400.0);
                }

                for (int i = 0; i < result.Nodes.Count; i++)
                {
                    for (int j = i + 1; j < result.Nodes.Count; j++)
                    {
                        double dx = result.Nodes[i].Center.X - result.Nodes[j].Center.X;
                        double dy = result.Nodes[i].Center.Y - result.Nodes[j].Center.Y;
                        double distance = Math.Sqrt(dx * dx + dy * dy);
                        double minDiameter = Math.Min(result.Nodes[i].Bounds.Width, result.Nodes[j].Bounds.Width);
                        Assert.IsTrue(distance >= minDiameter - 0.01, "孔位节点重叠：" + result.Nodes[i].Item.HoleKey + " 与 " + result.Nodes[j].Item.HoleKey);
                    }
                }
            });
        }

        [TestMethod]
        public void Layout_DualPart54_LeftAndRightPartsAreIsolated()
        {
            StaTestHost.Run(() =>
            {
                HoleMapLayoutResult result = HoleMapLayoutEngine.Compute(CreateDualPart54(), true, null, 1280.0, 800.0);
                Assert.AreEqual(54, result.Nodes.Count);

                List<HoleMapNodeLayout> left = result.Nodes.Where(n => n.Item.PartSlot == "L").ToList();
                List<HoleMapNodeLayout> right = result.Nodes.Where(n => n.Item.PartSlot == "R").ToList();
                Assert.AreEqual(27, left.Count);
                Assert.AreEqual(27, right.Count);
                Assert.IsTrue(left.Max(n => n.Bounds.Right) < right.Min(n => n.Bounds.Left), "左右件面板必须清晰隔离不重叠。");
                Assert.IsTrue(result.Frames.Any(f => f.IsPartFrame && f.PartSlot == "L"));
                Assert.IsTrue(result.Frames.Any(f => f.IsPartFrame && f.PartSlot == "R"));

                for (int i = 0; i < result.Nodes.Count; i++)
                {
                    for (int j = i + 1; j < result.Nodes.Count; j++)
                    {
                        double dx = result.Nodes[i].Center.X - result.Nodes[j].Center.X;
                        double dy = result.Nodes[i].Center.Y - result.Nodes[j].Center.Y;
                        double distance = Math.Sqrt(dx * dx + dy * dy);
                        Assert.IsTrue(distance >= 22.0, "双件 54 孔节点重叠。");
                    }
                }
            });
        }

        [TestMethod]
        public void Layout_ActiveFaceFilter_ShowsOnlySelectedFace()
        {
            StaTestHost.Run(() =>
            {
                List<HoleMapItem> items = CreateSinglePart27();
                HoleMapLayoutResult faceA = HoleMapLayoutEngine.Compute(items, false, "A", 800.0, 400.0);
                HoleMapLayoutResult faceB = HoleMapLayoutEngine.Compute(items, false, "B", 800.0, 400.0);
                Assert.AreEqual(14, faceA.Nodes.Count);
                Assert.IsTrue(faceA.Nodes.All(n => n.Item.Face == "A"));
                Assert.AreEqual(13, faceB.Nodes.Count);
                Assert.IsTrue(faceB.Nodes.All(n => n.Item.Face == "B"));

                HoleMapLayoutResult lowerCase = HoleMapLayoutEngine.Compute(items, false, " a ", 800.0, 400.0);
                Assert.AreEqual(14, lowerCase.Nodes.Count);
            });
        }

        [TestMethod]
        public void Layout_NormalizedCoordinates_MapProportionallyWithinFacePanel()
        {
            StaTestHost.Run(() =>
            {
                List<HoleMapItem> items = new List<HoleMapItem>
                {
                    new HoleMapItem("A/01", "A", "01", null, 0.0, 0.0),
                    new HoleMapItem("A/02", "A", "02", null, 1.0, 0.0),
                    new HoleMapItem("A/03", "A", "03", null, 0.0, 1.0),
                    new HoleMapItem("A/04", "A", "04", null, 1.0, 1.0),
                    new HoleMapItem("A/05", "A", "05", null, 0.5, 0.5)
                };
                HoleMapLayoutResult result = HoleMapLayoutEngine.Compute(items, false, null, 800.0, 400.0);
                Assert.AreEqual(5, result.Nodes.Count);
                Assert.IsTrue(result.Nodes.All(n => n.IsCoordinateMode));

                HoleMapNodeLayout topLeft = result.Nodes.Single(n => n.Item.HoleKey == "A/01");
                HoleMapNodeLayout topRight = result.Nodes.Single(n => n.Item.HoleKey == "A/02");
                HoleMapNodeLayout bottomLeft = result.Nodes.Single(n => n.Item.HoleKey == "A/03");
                HoleMapNodeLayout bottomRight = result.Nodes.Single(n => n.Item.HoleKey == "A/04");
                HoleMapNodeLayout center = result.Nodes.Single(n => n.Item.HoleKey == "A/05");

                Assert.IsTrue(topRight.Center.X > topLeft.Center.X);
                Assert.AreEqual(topLeft.Center.Y, topRight.Center.Y, 0.01);
                Assert.IsTrue(bottomLeft.Center.Y > topLeft.Center.Y);
                Assert.AreEqual(topLeft.Center.X, bottomLeft.Center.X, 0.01);
                Assert.IsTrue(bottomRight.Center.X > bottomLeft.Center.X);
                Assert.IsTrue(center.Center.X > topLeft.Center.X && center.Center.X < topRight.Center.X);
                Assert.IsTrue(center.Center.Y > topLeft.Center.Y && center.Center.Y < bottomLeft.Center.Y);
                Assert.AreEqual(26.0, topLeft.Bounds.Width);
            });
        }

        [TestMethod]
        public void Layout_MixedCoordinatesInFace_FallsBackToGrid()
        {
            StaTestHost.Run(() =>
            {
                List<HoleMapItem> items = new List<HoleMapItem>
                {
                    new HoleMapItem("A/01", "A", "01", null, 0.2, 0.2),
                    new HoleMapItem("A/02", "A", "02")
                };
                HoleMapLayoutResult result = HoleMapLayoutEngine.Compute(items, false, null, 800.0, 400.0);
                Assert.AreEqual(2, result.Nodes.Count);
                Assert.IsTrue(result.Nodes.All(n => !n.IsCoordinateMode));
            });
        }

        [TestMethod]
        public void Layout_InvalidSizeOrEmptyItems_ReturnsEmptyResult()
        {
            StaTestHost.Run(() =>
            {
                Assert.AreEqual(0, HoleMapLayoutEngine.Compute(CreateSinglePart27(), false, null, 0.0, 400.0).Nodes.Count);
                Assert.AreEqual(0, HoleMapLayoutEngine.Compute(null, false, null, 800.0, 400.0).Nodes.Count);
                Assert.AreEqual(0, HoleMapLayoutEngine.Compute(CreateSinglePart27(), false, "Z", 800.0, 400.0).Nodes.Count);
            });
        }

        [TestMethod]
        public void Control_Renders27HoleNodes_ForSinglePart()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                PartHoleMapControl control = CreateControl(generic, CreateSinglePart27(), false);
                List<FrameworkElement> nodes = GetHoleNodes(control);
                Assert.AreEqual(27, nodes.Count);
                Assert.AreEqual(27, control.LastLayout.Nodes.Count);

                TextBlock empty = control.Template.FindName("PART_EmptyText", control) as TextBlock;
                Assert.IsNotNull(empty);
                Assert.AreEqual(Visibility.Collapsed, empty.Visibility);
            });
        }

        [TestMethod]
        public void Control_Renders54HoleNodes_ForDualPartMode()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                PartHoleMapControl control = CreateControl(generic, CreateDualPart54(), true);
                List<FrameworkElement> nodes = GetHoleNodes(control);
                Assert.AreEqual(54, nodes.Count);
                Assert.AreEqual(54, control.LastLayout.Nodes.Count);
            });
        }

        [TestMethod]
        public void Control_ActiveFaceFilter_UpdatesRenderedNodes()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                PartHoleMapControl control = CreateControl(generic, CreateSinglePart27(), false);
                Assert.AreEqual(27, GetHoleNodes(control).Count);

                control.ActiveFaceFilter = "A";
                Assert.AreEqual(14, GetHoleNodes(control).Count);

                control.ActiveFaceFilter = "B";
                Assert.AreEqual(13, GetHoleNodes(control).Count);

                control.ActiveFaceFilter = null;
                Assert.AreEqual(27, GetHoleNodes(control).Count);
            });
        }

        [TestMethod]
        public void Control_ClickSelectsHole_UpdatesSelectedHoleKeyAndSelectedHole()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                List<HoleMapItem> items = CreateSinglePart27();
                PartHoleMapControl control = CreateControl(generic, items, false);
                HoleMapItem target = items[3];
                FrameworkElement node = GetHoleNodes(control).Single(n => ReferenceEquals(n.Tag, target));

                MouseButtonEventArgs args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                    Source = node
                };
                node.RaiseEvent(args);

                Assert.AreSame(target, control.SelectedHole);
                Assert.AreEqual(target.HoleKey, control.SelectedHoleKey);
                Assert.IsTrue(target.IsSelected);
                Assert.AreEqual(1, items.Count(i => i.IsSelected));
            });
        }

        [TestMethod]
        public void Control_SelectedHoleKeyExternal_SyncsSelectedHoleAndItemFlag()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                List<HoleMapItem> items = CreateSinglePart27();
                PartHoleMapControl control = CreateControl(generic, items, false);
                HoleMapItem expected = items.Single(i => i.HoleKey == "B/20");

                control.SelectedHoleKey = "B/20";

                Assert.AreSame(expected, control.SelectedHole);
                Assert.IsTrue(expected.IsSelected);
                Assert.AreEqual(1, items.Count(i => i.IsSelected));
            });
        }

        [TestMethod]
        public void Control_SelectedHoleExternal_SyncsSelectedHoleKey()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                List<HoleMapItem> items = CreateSinglePart27();
                PartHoleMapControl control = CreateControl(generic, items, false);
                HoleMapItem expected = items[10];

                control.SelectedHole = expected;

                Assert.AreEqual(expected.HoleKey, control.SelectedHoleKey);
                Assert.IsTrue(expected.IsSelected);
            });
        }

        [TestMethod]
        public void Control_ClearSelection_ResetsState()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                List<HoleMapItem> items = CreateSinglePart27();
                PartHoleMapControl control = CreateControl(generic, items, false);
                control.SelectHole(items[0], false);
                Assert.IsNotNull(control.SelectedHole);

                control.ClearSelection();

                Assert.IsNull(control.SelectedHole);
                Assert.IsNull(control.SelectedHoleKey);
                Assert.AreEqual(0, items.Count(i => i.IsSelected));
            });
        }

        [TestMethod]
        public void Control_HoleClicked_RaisesRoutedEventAndInvokesCommand()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                List<HoleMapItem> items = CreateSinglePart27();
                PartHoleMapControl control = CreateControl(generic, items, false);
                RecordingCommand command = new RecordingCommand();
                control.HoleClickedCommand = command;

                HoleMapItem eventHole = null;
                control.HoleClicked += (sender, args) => eventHole = args.Hole;

                HoleMapItem target = items[5];
                FrameworkElement node = GetHoleNodes(control).Single(n => ReferenceEquals(n.Tag, target));
                node.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                    Source = node
                });

                Assert.AreSame(target, eventHole);
                Assert.AreEqual(1, command.Executed.Count);
                Assert.AreSame(target, command.Executed[0]);
            });
        }

        [TestMethod]
        public void Control_StatusChange_UpdatesNodeVisualBrushesAndRing()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                List<HoleMapItem> items = CreateSinglePart27();
                PartHoleMapControl control = CreateControl(generic, items, false);
                HoleMapItem target = items[0];
                Grid node = (Grid)GetHoleNodes(control).Single(n => ReferenceEquals(n.Tag, target));
                Ellipse ring = (Ellipse)node.Children[0];
                Ellipse body = (Ellipse)node.Children[1];

                Assert.AreEqual(HoleMapStatus.Pending, target.Status);
                Assert.AreEqual(Visibility.Collapsed, ring.Visibility);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Border.Strong"]).Color, ((SolidColorBrush)body.Stroke).Color);

                target.Status = HoleMapStatus.Ng;
                Assert.AreEqual(Visibility.Visible, ring.Visibility);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ng.Solid"]).Color, ((SolidColorBrush)body.Fill).Color);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ng.Solid"]).Color, ((SolidColorBrush)ring.Stroke).Color);

                target.Status = HoleMapStatus.Ok;
                Assert.AreEqual(Visibility.Collapsed, ring.Visibility);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ok.Solid"]).Color, ((SolidColorBrush)body.Fill).Color);

                target.Status = HoleMapStatus.Skip;
                Assert.IsNotNull(body.StrokeDashArray);

                target.Status = HoleMapStatus.Running;
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Info.Solid"]).Color, ((SolidColorBrush)body.Stroke).Color);
            });
        }

        [TestMethod]
        public void Control_SelectedHole_ShowsFocusRingAndScale()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                List<HoleMapItem> items = CreateSinglePart27();
                PartHoleMapControl control = CreateControl(generic, items, false);
                HoleMapItem target = items[1];

                control.SelectHole(target, false);

                Grid node = (Grid)GetHoleNodes(control).Single(n => ReferenceEquals(n.Tag, target));
                Ellipse ring = (Ellipse)node.Children[0];
                Assert.AreEqual(Visibility.Visible, ring.Visibility);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Border.Focus"]).Color, ((SolidColorBrush)ring.Stroke).Color);
                Assert.IsInstanceOfType(node.RenderTransform, typeof(ScaleTransform));
            });
        }

        [TestMethod]
        public void Control_EmptyItems_ShowsEmptyPlaceholder()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                PartHoleMapControl control = CreateControl(generic, new List<HoleMapItem>(), false);
                Assert.AreEqual(0, GetHoleNodes(control).Count);
                TextBlock empty = control.Template.FindName("PART_EmptyText", control) as TextBlock;
                Assert.IsNotNull(empty);
                Assert.AreEqual(Visibility.Visible, empty.Visibility);
            });
        }

        [TestMethod]
        public void Layout_TinyCanvas_NeverThrowsAndProducesNonNegativeBounds()
        {
            StaTestHost.Run(() =>
            {
                List<HoleMapItem> single = CreateSinglePart27();
                List<HoleMapItem> dual = CreateDualPart54();
                Size[] sizes =
                {
                    new Size(1, 1),
                    new Size(20, 20),
                    new Size(40, 40),
                    new Size(120, 50),
                    new Size(80, 60),
                    new Size(160, 48)
                };
                foreach (Size size in sizes)
                {
                    HoleMapLayoutResult singleResult = HoleMapLayoutEngine.Compute(single, false, null, size.Width, size.Height);
                    Assert.IsNotNull(singleResult);
                    foreach (HoleMapNodeLayout node in singleResult.Nodes)
                    {
                        Assert.IsTrue(node.Bounds.Width >= 0.0 && node.Bounds.Height >= 0.0, "单件布局出现负尺寸节点。");
                    }

                    foreach (HoleMapFrameLayout frame in singleResult.Frames)
                    {
                        Assert.IsTrue(frame.Bounds.Width >= 0.0 && frame.Bounds.Height >= 0.0, "单件布局出现负尺寸轮廓框。");
                    }

                    HoleMapLayoutResult dualResult = HoleMapLayoutEngine.Compute(dual, true, null, size.Width, size.Height);
                    Assert.IsNotNull(dualResult);
                    foreach (HoleMapNodeLayout node in dualResult.Nodes)
                    {
                        Assert.IsTrue(node.Bounds.Width >= 0.0 && node.Bounds.Height >= 0.0, "双件布局出现负尺寸节点。");
                    }
                }
            });
        }

        [TestMethod]
        public void Control_HoleNode_IsHitTestableViaInputHitTest_AndClickSelects()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                List<HoleMapItem> items = CreateSinglePart27();
                PartHoleMapControl control = new PartHoleMapControl { ItemsSource = items };
                ThemeTestHelper.ApplyThemeAndStyle(control, generic, VeyoraThemeMode.Light);
                control.ApplyTemplate();

                HwndSourceParameters parameters = new HwndSourceParameters("VeyoraHoleMapHitTestHost")
                {
                    Width = 800,
                    Height = 400
                };
                using (HwndSource source = new HwndSource(parameters))
                {
                    source.RootVisual = control;
                    control.Measure(new Size(800.0, 400.0));
                    control.Arrange(new Rect(0.0, 0.0, 800.0, 400.0));
                    control.UpdateLayout();

                    HoleMapNodeLayout targetLayout = control.LastLayout.Nodes[5];
                    Point center = targetLayout.Center;
                    IInputElement hit = control.InputHitTest(center);
                    Assert.IsNotNull(hit, "孔位节点必须可被真实 InputHitTest 命中（Grid 需显式透明背景）。");
                    FrameworkElement hitElement = hit as FrameworkElement;
                    Assert.IsNotNull(hitElement);
                    Assert.AreSame(targetLayout.Item, hitElement.Tag, "InputHitTest 命中元素应绑定对应孔位节点。");

                    hitElement.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                        Source = hitElement
                    });

                    Assert.AreSame(targetLayout.Item, control.SelectedHole);
                    Assert.AreEqual(targetLayout.Item.HoleKey, control.SelectedHoleKey);
                }
            });
        }

        [TestMethod]
        public void Control_RebuildVisuals_DetachesOldNodeEventHandlers()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                List<HoleMapItem> items = CreateSinglePart27();
                PartHoleMapControl control = CreateControl(generic, items, false);
                FrameworkElement staleNode = GetHoleNodes(control).Single(n => ReferenceEquals(n.Tag, items[2]));

                control.ActiveFaceFilter = "A";
                control.ClearSelection();

                staleNode.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                    Source = staleNode
                });

                Assert.IsNull(control.SelectedHole, "旧节点已从画布移除，其点击处理器必须已解绑。");
                Assert.IsNull(control.SelectedHoleKey);
            });
        }

        private sealed class RecordingCommand : ICommand
        {
            public readonly List<object> Executed = new List<object>();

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
                Executed.Add(parameter);
            }
        }
    }
}
