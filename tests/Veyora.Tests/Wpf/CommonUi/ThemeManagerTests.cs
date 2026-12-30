using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>ThemeManager 本地槽位原子替换、幂等、作用域隔离与 100 次切换零泄漏测试。</summary>
    [TestClass]
    public sealed class ThemeManagerTests
    {
        private static ResourceDictionary CreateHostTarget(out ResourceDictionary customSibling)
        {
            ResourceDictionary target = new ResourceDictionary();
            customSibling = new ResourceDictionary();
            customSibling["Host.Custom.Token"] = "keep-me";
            target.MergedDictionaries.Add(customSibling);
            return target;
        }

        private static VeyoraThemePaletteDictionary GetLocalPalette(ResourceDictionary target)
        {
            VeyoraThemePaletteDictionary palette = target.MergedDictionaries[target.MergedDictionaries.Count - 1] as VeyoraThemePaletteDictionary;
            Assert.IsNotNull(palette, "目标词典本地槽位缺少 VeyoraThemePaletteDictionary。");
            return palette;
        }

        [TestMethod]
        public void Constructor_AppendsLocalPaletteWhenMissing_KeepingHostDictionariesIntact()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary custom;
                ResourceDictionary target = CreateHostTarget(out custom);
                ThemeManager manager = new ThemeManager(target, VeyoraThemeMode.Light);

                Assert.AreEqual(VeyoraThemeMode.Light, manager.CurrentTheme);
                Assert.AreEqual(2, target.MergedDictionaries.Count);
                Assert.AreSame(custom, target.MergedDictionaries[0]);
                VeyoraThemePaletteDictionary palette = target.MergedDictionaries[1] as VeyoraThemePaletteDictionary;
                Assert.IsNotNull(palette);
                Assert.AreEqual(VeyoraThemeMode.Light, palette.ThemeMode);
                Assert.AreEqual("keep-me", target["Host.Custom.Token"]);
            });
        }

        [TestMethod]
        public void ApplyTheme_ReplacesLocalPaletteInPlace_KeepingMergedDictionaryCountConstant()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary custom;
                ResourceDictionary target = CreateHostTarget(out custom);
                ThemeManager manager = new ThemeManager(target, VeyoraThemeMode.Light);
                int countBefore = target.MergedDictionaries.Count;
                object oldPalette = target.MergedDictionaries[countBefore - 1];

                manager.ApplyTheme(VeyoraThemeMode.Dark);

                Assert.AreEqual(countBefore, target.MergedDictionaries.Count);
                Assert.AreNotSame(oldPalette, target.MergedDictionaries[countBefore - 1]);
                Assert.AreEqual(VeyoraThemeMode.Dark, manager.CurrentTheme);
                Assert.AreSame(custom, target.MergedDictionaries[0]);
                SolidColorBrush brush = (SolidColorBrush)target["Brush.Bg.Window"];
                Assert.AreEqual(ThemeTestHelper.ParseColor("#FF0F141B"), brush.Color);
            });
        }

        [TestMethod]
        public void ApplyTheme_SameThemeIsIdempotent_NoReplaceAndNoEvent()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary custom;
                ResourceDictionary target = CreateHostTarget(out custom);
                ThemeManager manager = new ThemeManager(target, VeyoraThemeMode.Light);
                object paletteBefore = GetLocalPalette(target);
                int events = 0;
                manager.ThemeChanged += (sender, mode) => events++;

                manager.ApplyTheme(VeyoraThemeMode.Light);
                manager.ApplyTheme(VeyoraThemeMode.Light);

                Assert.AreEqual(0, events);
                Assert.AreSame(paletteBefore, GetLocalPalette(target));
            });
        }

        [TestMethod]
        public void ToggleTheme_TogglesAndRaisesThemeChangedWithNewMode()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary custom;
                ResourceDictionary target = CreateHostTarget(out custom);
                ThemeManager manager = new ThemeManager(target, VeyoraThemeMode.Light);
                List<VeyoraThemeMode> observed = new List<VeyoraThemeMode>();
                manager.ThemeChanged += (sender, mode) => observed.Add(mode);

                VeyoraThemeMode first = manager.ToggleTheme();
                VeyoraThemeMode second = manager.ToggleTheme();

                Assert.AreEqual(VeyoraThemeMode.Dark, first);
                Assert.AreEqual(VeyoraThemeMode.Light, second);
                Assert.AreEqual(2, observed.Count);
                Assert.AreEqual(VeyoraThemeMode.Dark, observed[0]);
                Assert.AreEqual(VeyoraThemeMode.Light, observed[1]);
                Assert.AreEqual(VeyoraThemeMode.Light, manager.CurrentTheme);
            });
        }

        [TestMethod]
        public void ToggleTheme_100Times_KeepsMergedDictionaryCountConstantAndAllBrushesFrozen()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary custom;
                ResourceDictionary target = CreateHostTarget(out custom);
                ThemeManager manager = new ThemeManager(target, VeyoraThemeMode.Light);
                int expectedCount = target.MergedDictionaries.Count;
                int events = 0;
                manager.ThemeChanged += (sender, mode) => events++;

                for (int i = 0; i < 100; i++)
                {
                    VeyoraThemeMode mode = manager.ToggleTheme();
                    Assert.AreEqual(expectedCount, target.MergedDictionaries.Count, "第 " + (i + 1) + " 次切换后词典数变化。");
                    VeyoraThemePaletteDictionary palette = GetLocalPalette(target);
                    Assert.AreEqual(mode, palette.ThemeMode);
                    Assert.AreSame(custom, target.MergedDictionaries[0], "宿主自定义词典被误伤。");

                    List<Freezable> freezables = ThemeTestHelper.CollectFreezables(palette);
                    Assert.IsTrue(freezables.Count >= 45);
                    foreach (Freezable freezable in freezables)
                    {
                        Assert.IsTrue(freezable.IsFrozen, "切换后出现未冻结画刷。");
                    }
                }

                Assert.AreEqual(100, events);
                Assert.AreEqual(VeyoraThemeMode.Light, manager.CurrentTheme);
            });
        }

        [TestMethod]
        public void ApplyTheme_IsScopeIsolated_BetweenTwoTargets()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary customA;
                ResourceDictionary customB;
                ResourceDictionary targetA = CreateHostTarget(out customA);
                ResourceDictionary targetB = CreateHostTarget(out customB);
                ThemeManager managerA = new ThemeManager(targetA, VeyoraThemeMode.Light);
                ThemeManager managerB = new ThemeManager(targetB, VeyoraThemeMode.Light);

                managerA.ApplyTheme(VeyoraThemeMode.Dark);

                Assert.AreEqual(VeyoraThemeMode.Dark, managerA.CurrentTheme);
                Assert.AreEqual(VeyoraThemeMode.Light, managerB.CurrentTheme);
                Assert.AreEqual(VeyoraThemeMode.Light, GetLocalPalette(targetB).ThemeMode);
                SolidColorBrush brushB = (SolidColorBrush)targetB["Brush.Bg.Window"];
                Assert.AreEqual(ThemeTestHelper.ParseColor("#FFF2F5F9"), brushB.Color);
            });
        }

        [TestMethod]
        public void ApplyTheme_DoesNotModifyNestedPalette_AndLocalPaletteTakesPrecedence()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary theme = ThemeTestHelper.Load(ThemeTestHelper.ThemeUri);
                ResourceDictionary target = new ResourceDictionary();
                target.MergedDictionaries.Add(theme);
                ThemeManager manager = new ThemeManager(target, VeyoraThemeMode.Light);

                Assert.AreEqual(2, target.MergedDictionaries.Count, "应在目标本地槽位追加色板而非改写嵌套词典。");
                Assert.AreSame(theme, target.MergedDictionaries[0]);

                VeyoraThemeMode nestedMode;
                Assert.IsTrue(ThemeManager.TryGetAppliedTheme(theme, out nestedMode));
                Assert.AreEqual(VeyoraThemeMode.Light, nestedMode);

                manager.ApplyTheme(VeyoraThemeMode.Dark);

                Assert.AreEqual(2, target.MergedDictionaries.Count);
                Assert.AreSame(theme, target.MergedDictionaries[0]);

                VeyoraThemeMode appliedMode;
                Assert.IsTrue(ThemeManager.TryGetAppliedTheme(target, out appliedMode));
                Assert.AreEqual(VeyoraThemeMode.Dark, appliedMode);
                SolidColorBrush brush = (SolidColorBrush)target["Brush.Bg.Window"];
                Assert.AreEqual(ThemeTestHelper.ParseColor("#FF0F141B"), brush.Color);

                // 共享 VeyoraTheme 词典内嵌套的默认色板必须保持原样。
                Assert.IsTrue(ThemeManager.TryGetAppliedTheme(theme, out nestedMode));
                Assert.AreEqual(VeyoraThemeMode.Light, nestedMode);
            });
        }

        [TestMethod]
        public void TwoIndependentWindows_SharingBaseStyleDictionary_SwitchThemesWithoutInterference()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary sharedBase = ThemeTestHelper.Load(ThemeTestHelper.ThemeUri);
                Window windowA = new Window();
                Window windowB = new Window();
                windowA.Resources = new ResourceDictionary();
                windowB.Resources = new ResourceDictionary();
                windowA.Resources.MergedDictionaries.Add(sharedBase);
                windowB.Resources.MergedDictionaries.Add(sharedBase);

                ThemeManager managerA = new ThemeManager(windowA.Resources, VeyoraThemeMode.Light);
                ThemeManager managerB = new ThemeManager(windowB.Resources, VeyoraThemeMode.Light);

                Assert.AreEqual(2, windowA.Resources.MergedDictionaries.Count);
                Assert.AreEqual(2, windowB.Resources.MergedDictionaries.Count);
                Assert.AreSame(sharedBase, windowA.Resources.MergedDictionaries[0]);
                Assert.AreSame(sharedBase, windowB.Resources.MergedDictionaries[0]);

                managerA.ApplyTheme(VeyoraThemeMode.Dark);

                SolidColorBrush brushA = (SolidColorBrush)windowA.Resources["Brush.Bg.Window"];
                SolidColorBrush brushB = (SolidColorBrush)windowB.Resources["Brush.Bg.Window"];
                Assert.AreEqual(ThemeTestHelper.ParseColor("#FF0F141B"), brushA.Color, "窗口 A 应切到深色。");
                Assert.AreEqual(ThemeTestHelper.ParseColor("#FFF2F5F9"), brushB.Color, "窗口 B 不得被窗口 A 的主题切换影响。");
                Assert.AreEqual(VeyoraThemeMode.Dark, managerA.CurrentTheme);
                Assert.AreEqual(VeyoraThemeMode.Light, managerB.CurrentTheme);

                VeyoraThemeMode sharedMode;
                Assert.IsTrue(ThemeManager.TryGetAppliedTheme(sharedBase, out sharedMode));
                Assert.AreEqual(VeyoraThemeMode.Light, sharedMode, "共享基样式词典不得被原地改写。");

                managerB.ApplyTheme(VeyoraThemeMode.Dark);
                managerA.ApplyTheme(VeyoraThemeMode.Light);

                Assert.AreEqual(ThemeTestHelper.ParseColor("#FFF2F5F9"), ((SolidColorBrush)windowA.Resources["Brush.Bg.Window"]).Color);
                Assert.AreEqual(ThemeTestHelper.ParseColor("#FF0F141B"), ((SolidColorBrush)windowB.Resources["Brush.Bg.Window"]).Color);
                Assert.IsTrue(ThemeManager.TryGetAppliedTheme(sharedBase, out sharedMode));
                Assert.AreEqual(VeyoraThemeMode.Light, sharedMode);
            });
        }

        [TestMethod]
        public void ApplyTo_StaticHelper_ReplacesLocalPaletteWithoutInstanceState()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary custom;
                ResourceDictionary target = CreateHostTarget(out custom);
                ThemeManager.ApplyTo(target, VeyoraThemeMode.Dark);

                VeyoraThemeMode mode;
                Assert.IsTrue(ThemeManager.TryGetAppliedTheme(target, out mode));
                Assert.AreEqual(VeyoraThemeMode.Dark, mode);
                Assert.AreEqual(2, target.MergedDictionaries.Count);

                ThemeManager.ApplyTo(target, VeyoraThemeMode.Light);
                Assert.IsTrue(ThemeManager.TryGetAppliedTheme(target, out mode));
                Assert.AreEqual(VeyoraThemeMode.Light, mode);
                Assert.AreEqual(2, target.MergedDictionaries.Count);
                Assert.AreSame(custom, target.MergedDictionaries[0]);
            });
        }

        [TestMethod]
        public void OldPalette_IsCollectableAfterSwitch()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary custom;
                ResourceDictionary target = CreateHostTarget(out custom);
                ThemeManager manager = new ThemeManager(target, VeyoraThemeMode.Light);
                WeakReference weak = CaptureOldPaletteAndSwitch(manager, target);

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                Assert.IsFalse(weak.IsAlive, "被替换的旧色板词典仍被强引用，存在泄漏。");
            });
        }

        [TestMethod]
        public void TryGetAppliedTheme_ReturnsFalseWhenNoPalettePresent()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary resources = new ResourceDictionary();
                VeyoraThemeMode mode;
                Assert.IsFalse(ThemeManager.TryGetAppliedTheme(resources, out mode));
                Assert.IsFalse(ThemeManager.TryGetAppliedTheme(null, out mode));
            });
        }

        [TestMethod]
        public void ApplyTheme_InvalidMode_ThrowsArgumentOutOfRange()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary custom;
                ResourceDictionary target = CreateHostTarget(out custom);
                ThemeManager manager = new ThemeManager(target, VeyoraThemeMode.Light);
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => manager.ApplyTheme((VeyoraThemeMode)99));
            });
        }

        private static WeakReference CaptureOldPaletteAndSwitch(ThemeManager manager, ResourceDictionary target)
        {
            WeakReference weak = new WeakReference(target.MergedDictionaries[target.MergedDictionaries.Count - 1]);
            manager.ApplyTheme(VeyoraThemeMode.Dark);
            return weak;
        }
    }
}
