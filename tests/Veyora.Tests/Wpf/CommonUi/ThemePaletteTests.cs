using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>双主题色板 Token 完整性、冻结性与 Phase 0 旧键兼容测试。</summary>
    [TestClass]
    public sealed class ThemePaletteTests
    {
        private static readonly Dictionary<string, string[]> ExpectedBrushes = new Dictionary<string, string[]>
        {
            { "Bg.Window", new[] { "#FF0F141B", "#FFF2F5F9" } },
            { "Bg.Surface", new[] { "#FF171E29", "#FFFFFFFF" } },
            { "Bg.Elevated", new[] { "#FF1F2937", "#FFFFFFFF" } },
            { "Bg.Subtle", new[] { "#FF131A24", "#FFE9EFF6" } },
            { "Bg.Input", new[] { "#FF0D1219", "#FFFFFFFF" } },
            { "Bg.Canvas", new[] { "#FF090D14", "#FF111827" } },
            { "Bg.CanvasOverlay", new[] { "#D9141C26", "#E6111827" } },
            { "Border.Subtle", new[] { "#FF232E3F", "#FFE2E8F0" } },
            { "Border.Default", new[] { "#FF314056", "#FFCBD5E1" } },
            { "Border.Strong", new[] { "#FF475B78", "#FF94A3B8" } },
            { "Border.Focus", new[] { "#FF3B82F6", "#FF2563EB" } },
            { "Text.Primary", new[] { "#FFF1F5F9", "#FF0F172A" } },
            { "Text.Secondary", new[] { "#FFB8C4D4", "#FF334155" } },
            { "Text.Muted", new[] { "#FF7F90A6", "#FF64748B" } },
            { "Text.Disabled", new[] { "#FF4F5E73", "#FF94A3B8" } },
            { "Text.OnAccent", new[] { "#FFFFFFFF", "#FFFFFFFF" } },
            { "Text.OnCanvasHud", new[] { "#FFF1F5F9", "#FFF1F5F9" } },
            { "Accent.Default", new[] { "#FF3B82F6", "#FF2563EB" } },
            { "Accent.Hover", new[] { "#FF60A5FA", "#FF1D4ED8" } },
            { "Accent.Pressed", new[] { "#FF2563EB", "#FF1E40AF" } },
            { "Accent.Subtle", new[] { "#2E3B82F6", "#1F2563EB" } },
            { "Accent.Disabled", new[] { "#FF27364B", "#FFBFDBFE" } },
            { "Control.Hover", new[] { "#FF253245", "#FFE2E8F0" } },
            { "Control.Pressed", new[] { "#FF2E3E56", "#FFCBD5E1" } },
            { "Control.Disabled", new[] { "#FF1A2230", "#FFF1F5F9" } },
            { "Status.Ok.Solid", new[] { "#FF22C55E", "#FF16A34A" } },
            { "Status.Ok.SoftBg", new[] { "#2922C55E", "#FFDCFCE7" } },
            { "Status.Ok.Border", new[] { "#FF22C55E", "#FF86EFAC" } },
            { "Status.Ok.Text", new[] { "#FF86EFAC", "#FF166534" } },
            { "Status.Ng.Solid", new[] { "#FFEF4444", "#FFDC2626" } },
            { "Status.Ng.SoftBg", new[] { "#2EEF4444", "#FFFEE2E2" } },
            { "Status.Ng.Border", new[] { "#FFEF4444", "#FFFCA5A5" } },
            { "Status.Ng.Text", new[] { "#FFFCA5A5", "#FF991B1B" } },
            { "Status.Warning.Solid", new[] { "#FFF59E0B", "#FFD97706" } },
            { "Status.Warning.SoftBg", new[] { "#29F59E0B", "#FFFEF3C7" } },
            { "Status.Warning.Border", new[] { "#FFF59E0B", "#FFFCD34D" } },
            { "Status.Warning.Text", new[] { "#FFFDE68A", "#FF92400E" } },
            { "Status.Info.Solid", new[] { "#FF38BDF8", "#FF0284C7" } },
            { "Status.Info.SoftBg", new[] { "#2938BDF8", "#FFE0F2FE" } },
            { "Status.Info.Border", new[] { "#FF38BDF8", "#FF7DD3FC" } },
            { "Status.Info.Text", new[] { "#FFBAE6FD", "#FF075985" } },
            { "Status.Skip.Solid", new[] { "#FF64748B", "#FF64748B" } },
            { "Status.Skip.SoftBg", new[] { "#2964748B", "#FFF1F5F9" } },
            { "Status.Skip.Border", new[] { "#FF475569", "#FFCBD5E1" } },
            { "Status.Skip.Text", new[] { "#FFCBD5E1", "#FF475569" } }
        };

        [TestMethod]
        public void ThemeDark_ContainsAllExpectedBrushAndColorTokens()
        {
            StaTestHost.Run(() => AssertPalette(ThemeTestHelper.Load(ThemeTestHelper.ThemeDarkUri), 0));
        }

        [TestMethod]
        public void ThemeLight_ContainsAllExpectedBrushAndColorTokens()
        {
            StaTestHost.Run(() => AssertPalette(ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri), 1));
        }

        [TestMethod]
        public void ThemeDark_AllBrushesAreFrozen()
        {
            StaTestHost.Run(() => AssertAllFrozen(ThemeTestHelper.Load(ThemeTestHelper.ThemeDarkUri)));
        }

        [TestMethod]
        public void ThemeLight_AllBrushesAreFrozen()
        {
            StaTestHost.Run(() => AssertAllFrozen(ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri)));
        }

        [TestMethod]
        public void ThemeDarkAndLight_HaveIdenticalKeySets()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary dark = ThemeTestHelper.Load(ThemeTestHelper.ThemeDarkUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                Assert.AreEqual(dark.Keys.Count, light.Keys.Count, "深浅主题色板键数量必须一致。");
                foreach (object key in dark.Keys)
                {
                    Assert.IsTrue(light.Contains(key), "浅色主题缺少键：" + key);
                }
            });
        }

        [TestMethod]
        public void CanvasBackground_IsDarkInBothThemes()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary dark = ThemeTestHelper.Load(ThemeTestHelper.ThemeDarkUri);
                ResourceDictionary light = ThemeTestHelper.Load(ThemeTestHelper.ThemeLightUri);
                Color darkCanvas = ((SolidColorBrush)dark["Brush.Bg.Canvas"]).Color;
                Color lightCanvas = ((SolidColorBrush)light["Brush.Bg.Canvas"]).Color;
                Assert.IsTrue(darkCanvas.R < 40 && darkCanvas.G < 40 && darkCanvas.B < 60, "深色主题画布底色必须为深炭。");
                Assert.IsTrue(lightCanvas.R < 40 && lightCanvas.G < 40 && lightCanvas.B < 60, "浅色主题画布底色同样必须保持深炭。");
            });
        }

        [TestMethod]
        public void TypographyAndMetrics_DefinesExpectedTokens()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary metrics = ThemeTestHelper.Load(ThemeTestHelper.TypographyUri);
                Assert.IsInstanceOfType(metrics["Font.Family.Ui"], typeof(FontFamily));
                Assert.IsInstanceOfType(metrics["Font.Family.Mono"], typeof(FontFamily));
                Assert.AreEqual(11.0, (double)metrics["Font.Size.Caption"]);
                Assert.AreEqual(12.0, (double)metrics["Font.Size.BodySm"]);
                Assert.AreEqual(13.0, (double)metrics["Font.Size.Body"]);
                Assert.AreEqual(14.0, (double)metrics["Font.Size.Subtitle"]);
                Assert.AreEqual(16.0, (double)metrics["Font.Size.Title"]);
                Assert.AreEqual(20.0, (double)metrics["Font.Size.Headline"]);
                Assert.AreEqual(28.0, (double)metrics["Font.Size.Display"]);
                Assert.AreEqual(36.0, (double)metrics["Font.Size.Banner"]);
                Assert.AreEqual(2.0, (double)metrics["Space.2xs"]);
                Assert.AreEqual(4.0, (double)metrics["Space.Xs"]);
                Assert.AreEqual(8.0, (double)metrics["Space.Sm"]);
                Assert.AreEqual(12.0, (double)metrics["Space.Md"]);
                Assert.AreEqual(16.0, (double)metrics["Space.Lg"]);
                Assert.AreEqual(24.0, (double)metrics["Space.Xl"]);
                Assert.AreEqual(new Thickness(16), (Thickness)metrics["Padding.Card"]);
                Assert.AreEqual(new Thickness(10, 6, 10, 6), (Thickness)metrics["Padding.Control"]);
                Assert.AreEqual(new CornerRadius(4), (CornerRadius)metrics["Radius.Sm"]);
                Assert.AreEqual(new CornerRadius(6), (CornerRadius)metrics["Radius.Md"]);
                Assert.AreEqual(new CornerRadius(8), (CornerRadius)metrics["Radius.Lg"]);
                Assert.AreEqual(new CornerRadius(999), (CornerRadius)metrics["Radius.Pill"]);
                Assert.AreEqual(28.0, (double)metrics["Size.ButtonHeight.Sm"]);
                Assert.AreEqual(34.0, (double)metrics["Size.ButtonHeight.Md"]);
                Assert.AreEqual(40.0, (double)metrics["Size.ButtonHeight.Lg"]);
            });
        }

        [TestMethod]
        public void VeyoraColors_PreservesAllPhase0LegacyKeys()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary legacy = ThemeTestHelper.Load(ThemeTestHelper.ColorsUri);
                string[] keys =
                {
                    "VeyoraDarkBackgroundColor", "VeyoraDarkSurfaceColor", "VeyoraDarkBorderColor",
                    "VeyoraDarkForegroundColor", "VeyoraMutedForegroundColor",
                    "VeyoraOperatorBackgroundColor", "VeyoraOperatorSurfaceColor",
                    "VeyoraOperatorBorderColor", "VeyoraOperatorForegroundColor",
                    "VeyoraAccentColor", "VeyoraOkColor", "VeyoraNgColor",
                    "VeyoraDarkBackgroundBrush", "VeyoraDarkSurfaceBrush", "VeyoraDarkBorderBrush",
                    "VeyoraDarkForegroundBrush", "VeyoraMutedForegroundBrush",
                    "VeyoraOperatorBackgroundBrush", "VeyoraOperatorSurfaceBrush",
                    "VeyoraOperatorBorderBrush", "VeyoraOperatorForegroundBrush",
                    "VeyoraAccentBrush", "VeyoraOkBrush", "VeyoraNgBrush"
                };
                foreach (string key in keys)
                {
                    Assert.IsTrue(legacy.Contains(key), "Phase 0 旧键缺失：" + key);
                }
            });
        }

        [TestMethod]
        public void VeyoraTheme_MergesLegacyAndNewTokensAndPaletteSlot()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary theme = ThemeTestHelper.Load(ThemeTestHelper.ThemeUri);
                Assert.IsTrue(theme.Contains("VeyoraCardBorderStyle"));
                Assert.IsTrue(theme.Contains("VeyoraDarkBackgroundBrush"));
                Assert.IsTrue(theme.Contains("VeyoraAccentBrush"));
                Assert.IsTrue(theme.Contains("Brush.Bg.Window"));
                Assert.IsTrue(theme.Contains("Brush.Status.Ng.Solid"));
                Assert.IsTrue(theme.Contains("Font.Size.Banner"));
                Assert.IsTrue(theme.Contains("VeyoraPrimaryButtonStyle"));

                VeyoraThemeMode mode;
                Assert.IsTrue(ThemeManager.TryGetAppliedTheme(theme, out mode));
                Assert.AreEqual(VeyoraThemeMode.Light, mode);

                SolidColorBrush windowBrush = (SolidColorBrush)theme["Brush.Bg.Window"];
                Assert.AreEqual(ThemeTestHelper.ParseColor("#FFF2F5F9"), windowBrush.Color);
            });
        }

        private static void AssertPalette(ResourceDictionary palette, int themeIndex)
        {
            foreach (KeyValuePair<string, string[]> pair in ExpectedBrushes)
            {
                string colorKey = "Color." + pair.Key;
                string brushKey = "Brush." + pair.Key;
                Assert.IsTrue(palette.Contains(colorKey), "缺少颜色 Token：" + colorKey);
                Assert.IsTrue(palette.Contains(brushKey), "缺少画刷 Token：" + brushKey);
                Color expected = ThemeTestHelper.ParseColor(pair.Value[themeIndex]);
                Assert.AreEqual(expected, (Color)palette[colorKey], colorKey + " 颜色值不符。");
                SolidColorBrush brush = palette[brushKey] as SolidColorBrush;
                Assert.IsNotNull(brush, brushKey + " 必须为 SolidColorBrush。");
                Assert.AreEqual(expected, brush.Color, brushKey + " 颜色值不符。");
            }
        }

        private static void AssertAllFrozen(ResourceDictionary dictionary)
        {
            List<Freezable> freezables = ThemeTestHelper.CollectFreezables(dictionary);
            Assert.IsTrue(freezables.Count >= ExpectedBrushes.Count, "冻结资源数量不足。");
            foreach (Freezable freezable in freezables)
            {
                Assert.IsTrue(freezable.IsFrozen, "主题色板资源未冻结：" + freezable.GetType().Name);
            }
        }
    }
}
