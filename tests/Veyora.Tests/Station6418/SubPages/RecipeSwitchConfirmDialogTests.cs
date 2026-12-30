using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Station6418.Wpf.ViewModels.Dialogs;
using Veyora.Station6418.Wpf.Views.Dialogs;
using Veyora.Tests.Wpf.Canvas;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Station6418.SubPages
{
    /// <summary>
    /// 换型二次确认防呆弹窗测试：配方对照文案、ConfirmOnEnter=False（Enter 不误触发确认）、
    /// Esc / 取消返回 false 且零副作用、显式确认返回 true、继承宿主浅/深主题。
    /// </summary>
    [TestClass]
    public sealed class RecipeSwitchConfirmDialogTests
    {
        private static RecipeSwitchConfirmViewModel CreateViewModel()
        {
            return new RecipeSwitchConfirmViewModel("SIM-27 · V1", "SIM-54 · V2", 27, 54);
        }

        private static Window CreateThemedOwner(VeyoraThemeMode mode)
        {
            var owner = new Window
            {
                Width = 240,
                Height = 120,
                Left = -3000,
                Top = -2200,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                Resources = new ResourceDictionary()
            };
            ThemeManager.ApplyTo(owner.Resources, mode);
            owner.Show();
            return owner;
        }

        private static KeyEventArgs CreateKeyEvent(UIElement source, PresentationSource presentationSource, Key key, RoutedEvent routedEvent)
        {
            return new KeyEventArgs(Keyboard.PrimaryDevice, presentationSource, 0, key)
            {
                RoutedEvent = routedEvent,
                Source = source
            };
        }

        [TestMethod]
        public void ViewModel_BuildsComparisonHoleDeltaAndWarningText()
        {
            var vm = new RecipeSwitchConfirmViewModel("SIM-27 · V1", "SIM-54 · V2", 27, 54);
            Assert.AreEqual("换型确认", vm.Title);
            Assert.AreEqual("SIM-27 · V1", vm.CurrentRecipe);
            Assert.AreEqual("SIM-54 · V2", vm.TargetRecipe);
            Assert.AreEqual(27, vm.CurrentHoleCount);
            Assert.AreEqual(54, vm.TargetHoleCount);
            StringAssert.Contains(vm.HoleCountText, "27");
            StringAssert.Contains(vm.HoleCountText, "54");
            StringAssert.Contains(vm.HoleCountText, "增加 27 孔");
            StringAssert.Contains(vm.WarningText, "清空当前画面");
            StringAssert.Contains(vm.WarningText, "载具与料号");

            var same = new RecipeSwitchConfirmViewModel("A", "B", 27, 27);
            StringAssert.Contains(same.HoleCountText, "孔数不变");

            var fewer = new RecipeSwitchConfirmViewModel("A", "B", 54, 27);
            StringAssert.Contains(fewer.HoleCountText, "减少 27 孔");

            var blank = new RecipeSwitchConfirmViewModel("  ", null, -5, 0);
            Assert.AreEqual("（未选择）", blank.CurrentRecipe);
            Assert.AreEqual("（未选择）", blank.TargetRecipe);
            Assert.AreEqual(0, blank.CurrentHoleCount);
            Assert.AreEqual(0, blank.TargetHoleCount);
        }

        [TestMethod]
        public void Dialog_ConfiguresAntiMistouchProperties()
        {
            StaSubPageRunner.Run(() =>
            {
                Window owner = CreateThemedOwner(VeyoraThemeMode.Light);
                var dialog = new RecipeSwitchConfirmDialog(CreateViewModel());
                try
                {
                    dialog.Owner = owner;
                    dialog.Show();
                    dialog.UpdateLayout();
                    WpfStaTestHelper.PumpEventsOnce(dialog.Dispatcher);

                    Assert.IsFalse(dialog.ConfirmOnEnter, "换型弹窗必须禁用回车确认防呆。");
                    Assert.IsTrue(dialog.CancelOnEscape);
                    Assert.AreEqual("确认换型", dialog.ConfirmText);
                    Assert.AreEqual("保持当前配方", dialog.CancelText);
                    Assert.IsTrue(dialog.ShowCancelButton);
                    Assert.IsInstanceOfType(dialog.DataContext, typeof(RecipeSwitchConfirmViewModel));
                    Assert.AreEqual("换型确认", dialog.Title);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }

                    owner.Close();
                }
            });
        }

        [TestMethod]
        public void Dialog_Escape_ReturnsFalse_ZeroSideEffects()
        {
            StaSubPageRunner.Run(() =>
            {
                Window owner = CreateThemedOwner(VeyoraThemeMode.Light);
                RecipeSwitchConfirmViewModel vm = CreateViewModel();
                var dialog = new RecipeSwitchConfirmDialog(vm) { Owner = owner };
                int confirmed = 0;
                int cancelled = 0;
                bool escapeHandled = false;
                dialog.Confirmed += (sender, e) => confirmed++;
                dialog.Cancelled += (sender, e) => cancelled++;
                try
                {
                    dialog.ContentRendered += (sender, e) =>
                    {
                        dialog.Dispatcher.BeginInvoke(
                            DispatcherPriority.ApplicationIdle,
                            new Action(() =>
                            {
                                PresentationSource source = PresentationSource.FromVisual(dialog);
                                if (source != null)
                                {
                                    KeyEventArgs args = CreateKeyEvent(dialog, source, Key.Escape, Keyboard.PreviewKeyDownEvent);
                                    dialog.RaiseEvent(args);
                                    escapeHandled = args.Handled;
                                }
                            }));
                    };

                    bool? result = dialog.ShowDialog();

                    Assert.AreEqual(false, result, "Esc 取消必须返回 false。");
                    Assert.IsTrue(escapeHandled);
                    Assert.AreEqual(0, confirmed);
                    Assert.AreEqual(1, cancelled);
                    Assert.AreEqual("SIM-27 · V1", vm.CurrentRecipe, "取消不得产生任何换型副作用。");
                    Assert.AreEqual("SIM-54 · V2", vm.TargetRecipe);
                    Assert.AreEqual(27, vm.CurrentHoleCount);
                    Assert.AreEqual(54, vm.TargetHoleCount);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }

                    owner.Close();
                }
            });
        }

        [TestMethod]
        public void Dialog_CancelButton_ReturnsFalse()
        {
            StaSubPageRunner.Run(() =>
            {
                Window owner = CreateThemedOwner(VeyoraThemeMode.Light);
                var dialog = new RecipeSwitchConfirmDialog(CreateViewModel()) { Owner = owner };
                int confirmed = 0;
                int cancelled = 0;
                bool foundButton = false;
                dialog.Confirmed += (sender, e) => confirmed++;
                dialog.Cancelled += (sender, e) => cancelled++;
                try
                {
                    dialog.ContentRendered += (sender, e) =>
                    {
                        dialog.Dispatcher.BeginInvoke(
                            DispatcherPriority.ApplicationIdle,
                            new Action(() =>
                            {
                                Button cancelButton = dialog.Template.FindName("CancelButton", dialog) as Button;
                                if (cancelButton == null)
                                {
                                    dialog.Cancel();
                                    return;
                                }

                                foundButton = true;
                                cancelButton.Focus();
                                PresentationSource source = PresentationSource.FromVisual(dialog);
                                if (source != null)
                                {
                                    cancelButton.RaiseEvent(CreateKeyEvent(cancelButton, source, Key.Enter, Keyboard.KeyDownEvent));
                                }
                            }));
                    };

                    bool? result = dialog.ShowDialog();

                    Assert.IsTrue(foundButton, "模板缺少 CancelButton。");
                    Assert.AreEqual(false, result);
                    Assert.AreEqual(0, confirmed);
                    Assert.AreEqual(1, cancelled);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }

                    owner.Close();
                }
            });
        }

        [TestMethod]
        public void Dialog_Enter_DoesNotConfirm_AndKeepsDialogOpen()
        {
            StaSubPageRunner.Run(() =>
            {
                Window owner = CreateThemedOwner(VeyoraThemeMode.Light);
                var dialog = new RecipeSwitchConfirmDialog(CreateViewModel()) { Owner = owner };
                int confirmed = 0;
                int cancelled = 0;
                bool stillOpenAfterEnter = false;
                bool enterHandled = false;
                dialog.Confirmed += (sender, e) => confirmed++;
                dialog.Cancelled += (sender, e) => cancelled++;
                try
                {
                    dialog.ContentRendered += (sender, e) =>
                    {
                        dialog.Dispatcher.BeginInvoke(
                            DispatcherPriority.ApplicationIdle,
                            new Action(() =>
                            {
                                PresentationSource source = PresentationSource.FromVisual(dialog);
                                if (source != null)
                                {
                                    KeyEventArgs preview = CreateKeyEvent(dialog, source, Key.Enter, Keyboard.PreviewKeyDownEvent);
                                    dialog.RaiseEvent(preview);
                                    enterHandled = preview.Handled;
                                    dialog.RaiseEvent(CreateKeyEvent(dialog, source, Key.Enter, Keyboard.KeyDownEvent));
                                }

                                stillOpenAfterEnter = dialog.IsVisible && confirmed == 0;
                                dialog.Cancel();
                            }));
                    };

                    bool? result = dialog.ShowDialog();

                    Assert.IsTrue(stillOpenAfterEnter, "ConfirmOnEnter=False 时按 Enter 不得确认或关闭弹窗。");
                    Assert.IsFalse(enterHandled);
                    Assert.AreEqual(0, confirmed);
                    Assert.AreEqual(1, cancelled);
                    Assert.AreEqual(false, result);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }

                    owner.Close();
                }
            });
        }

        [TestMethod]
        public void Dialog_ExplicitConfirm_ReturnsTrue()
        {
            StaSubPageRunner.Run(() =>
            {
                Window owner = CreateThemedOwner(VeyoraThemeMode.Light);
                var dialog = new RecipeSwitchConfirmDialog(CreateViewModel()) { Owner = owner };
                int confirmed = 0;
                int cancelled = 0;
                bool foundButton = false;
                dialog.Confirmed += (sender, e) => confirmed++;
                dialog.Cancelled += (sender, e) => cancelled++;
                try
                {
                    dialog.ContentRendered += (sender, e) =>
                    {
                        dialog.Dispatcher.BeginInvoke(
                            DispatcherPriority.ApplicationIdle,
                            new Action(() =>
                            {
                                Button confirmButton = dialog.Template.FindName("ConfirmButton", dialog) as Button;
                                if (confirmButton == null)
                                {
                                    dialog.Close();
                                    return;
                                }

                                foundButton = true;
                                confirmButton.Focus();
                                PresentationSource source = PresentationSource.FromVisual(dialog);
                                if (source != null)
                                {
                                    confirmButton.RaiseEvent(CreateKeyEvent(confirmButton, source, Key.Enter, Keyboard.KeyDownEvent));
                                }
                            }));
                    };

                    bool? result = dialog.ShowDialog();

                    Assert.IsTrue(foundButton, "模板缺少 ConfirmButton。");
                    Assert.AreEqual(true, result, "显式点击确认必须返回 true。");
                    Assert.AreEqual(1, confirmed);
                    Assert.AreEqual(0, cancelled);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }

                    owner.Close();
                }
            });
        }

        [TestMethod]
        public void Dialog_InheritsOwnerLightAndDarkTheme()
        {
            StaSubPageRunner.Run(() =>
            {
                AssertDialogInheritsTheme(VeyoraThemeMode.Light, Color.FromRgb(0xF2, 0xF5, 0xF9));
                AssertDialogInheritsTheme(VeyoraThemeMode.Dark, Color.FromRgb(0x0F, 0x14, 0x1B));
            });
        }

        private static void AssertDialogInheritsTheme(VeyoraThemeMode mode, Color expectedWindowBackground)
        {
            Window owner = CreateThemedOwner(mode);
            var dialog = new RecipeSwitchConfirmDialog(CreateViewModel());
            try
            {
                dialog.Owner = owner;
                dialog.Show();
                dialog.UpdateLayout();
                WpfStaTestHelper.PumpEventsOnce(dialog.Dispatcher);

                VeyoraThemeMode applied;
                Assert.IsTrue(
                    ThemeManager.TryGetAppliedTheme(dialog.Resources, out applied),
                    mode + " 弹窗 Resources 未继承宿主色板。");
                Assert.AreEqual(mode, applied, "弹窗应继承宿主当前 " + mode + " 主题。");

                SolidColorBrush brush = dialog.TryFindResource("Brush.Bg.Window") as SolidColorBrush;
                Assert.IsNotNull(brush, mode + " 弹窗缺少 Brush.Bg.Window 资源。");
                Assert.AreEqual(expectedWindowBackground, brush.Color, mode + " 弹窗背景色未与宿主主题一致。");
            }
            finally
            {
                if (dialog.IsVisible)
                {
                    dialog.Close();
                }

                owner.Close();
            }
        }
    }
}
