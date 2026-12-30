using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>StatusPill 状态胶囊默认值、模板与语义配色测试。</summary>
    [TestClass]
    public sealed class StatusPillTests
    {
        private static StatusPill CreatePill(ResourceDictionary generic, VeyoraThemeMode mode)
        {
            StatusPill pill = new StatusPill();
            ThemeTestHelper.ApplyThemeAndStyle(pill, generic, mode);
            return pill;
        }

        [TestMethod]
        public void Defaults_AreNeutralSoftWithDotVisible()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                StatusPill pill = CreatePill(generic, VeyoraThemeMode.Light);
                Assert.AreEqual(StatusSeverity.Neutral, pill.Severity);
                Assert.AreEqual(string.Empty, pill.Text);
                Assert.IsFalse(pill.IsSolid);
                Assert.IsTrue(pill.ShowDot);
            });
        }

        [TestMethod]
        public void Template_DisplaysTextAndNamedParts()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                StatusPill pill = CreatePill(generic, VeyoraThemeMode.Light);
                pill.Text = "OK 27/27";
                Assert.IsTrue(pill.ApplyTemplate());

                Border border = pill.Template.FindName("Pill", pill) as Border;
                TextBlock label = pill.Template.FindName("Label", pill) as TextBlock;
                Ellipse dot = pill.Template.FindName("Dot", pill) as Ellipse;
                Assert.IsNotNull(border);
                Assert.IsNotNull(label);
                Assert.IsNotNull(dot);
                Assert.AreEqual("OK 27/27", label.Text);
                Assert.AreEqual(6.0, dot.Width);
                Assert.AreEqual(6.0, dot.Height);
            });
        }

        [TestMethod]
        public void SeverityOk_AppliesSoftOkBrushesFromThemeScope()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                StatusPill pill = CreatePill(generic, VeyoraThemeMode.Light);
                pill.Severity = StatusSeverity.Ok;
                Assert.IsTrue(pill.ApplyTemplate());

                Border border = pill.Template.FindName("Pill", pill) as Border;
                TextBlock label = pill.Template.FindName("Label", pill) as TextBlock;
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ok.SoftBg"]).Color, ((SolidColorBrush)border.Background).Color);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ok.Border"]).Color, ((SolidColorBrush)border.BorderBrush).Color);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ok.Text"]).Color, ((SolidColorBrush)label.Foreground).Color);
            });
        }

        [TestMethod]
        public void SeverityNg_AppliesNgBrushesFromDarkThemeScope()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary dark = ThemeTestHelper.Load(ThemeTestHelper.ThemeDarkUri);
                StatusPill pill = CreatePill(generic, VeyoraThemeMode.Dark);
                pill.Severity = StatusSeverity.Ng;
                Assert.IsTrue(pill.ApplyTemplate());

                Border border = pill.Template.FindName("Pill", pill) as Border;
                TextBlock label = pill.Template.FindName("Label", pill) as TextBlock;
                Assert.AreEqual(((SolidColorBrush)dark["Brush.Status.Ng.SoftBg"]).Color, ((SolidColorBrush)border.Background).Color);
                Assert.AreEqual(((SolidColorBrush)dark["Brush.Status.Ng.Text"]).Color, ((SolidColorBrush)label.Foreground).Color);
            });
        }

        [TestMethod]
        public void IsSolid_SwitchesToSolidBackgroundAndOnAccentText()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                StatusPill pill = CreatePill(generic, VeyoraThemeMode.Light);
                pill.Severity = StatusSeverity.Ng;
                pill.IsSolid = true;
                Assert.IsTrue(pill.ApplyTemplate());

                Border border = pill.Template.FindName("Pill", pill) as Border;
                TextBlock label = pill.Template.FindName("Label", pill) as TextBlock;
                Assert.AreEqual(((SolidColorBrush)light["Brush.Status.Ng.Solid"]).Color, ((SolidColorBrush)border.Background).Color);
                Assert.AreEqual(((SolidColorBrush)light["Brush.Text.OnAccent"]).Color, ((SolidColorBrush)label.Foreground).Color);
            });
        }

        [TestMethod]
        public void ShowDotFalse_CollapsesDot()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                StatusPill pill = CreatePill(generic, VeyoraThemeMode.Light);
                pill.ShowDot = false;
                Assert.IsTrue(pill.ApplyTemplate());
                Ellipse dot = pill.Template.FindName("Dot", pill) as Ellipse;
                Assert.AreEqual(Visibility.Collapsed, dot.Visibility);
            });
        }
    }
}
