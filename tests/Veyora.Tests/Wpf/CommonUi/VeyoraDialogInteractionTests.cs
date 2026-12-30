using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>VeyoraDialogWindow 键盘交互回归测试：Enter 不抢占按钮焦点、Esc 取消、窗口级 Enter 确认。</summary>
    [TestClass]
    public sealed class VeyoraDialogInteractionTests
    {
        private static VeyoraDialogWindow CreateShownDialog(ResourceDictionary generic)
        {
            VeyoraDialogWindow dialog = new VeyoraDialogWindow
            {
                Width = 320.0,
                Height = 200.0
            };
            ThemeTestHelper.ApplyThemeResources(dialog, VeyoraThemeMode.Light);
            dialog.Style = ThemeTestHelper.LoadTypeStyle(generic, typeof(VeyoraDialogWindow));
            dialog.Show();
            dialog.UpdateLayout();
            return dialog;
        }

        [TestMethod]
        public void Dialog_EnterOnWindow_ConfirmsOnce()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                VeyoraDialogWindow dialog = CreateShownDialog(generic);
                int confirmed = 0;
                int cancelled = 0;
                dialog.Confirmed += (sender, e) => confirmed++;
                dialog.Cancelled += (sender, e) => cancelled++;
                try
                {
                    PresentationSource source = PresentationSource.FromVisual(dialog);
                    Assert.IsNotNull(source);
                    KeyEventArgs args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                        Source = dialog
                    };
                    dialog.RaiseEvent(args);

                    Assert.IsTrue(args.Handled);
                    Assert.AreEqual(1, confirmed);
                    Assert.AreEqual(0, cancelled);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }
            });
        }

        [TestMethod]
        public void Dialog_EnterOnCancelButton_CancelsInsteadOfConfirming()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                VeyoraDialogWindow dialog = CreateShownDialog(generic);
                int confirmed = 0;
                int cancelled = 0;
                dialog.Confirmed += (sender, e) => confirmed++;
                dialog.Cancelled += (sender, e) => cancelled++;
                try
                {
                    Button cancelButton = dialog.Template.FindName("CancelButton", dialog) as Button;
                    Assert.IsNotNull(cancelButton, "模板缺少 CancelButton。");
                    PresentationSource source = PresentationSource.FromVisual(dialog);
                    Assert.IsNotNull(source);

                    KeyEventArgs preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                        Source = cancelButton
                    };
                    cancelButton.RaiseEvent(preview);
                    Assert.IsFalse(preview.Handled, "焦点在按钮上时窗口预览阶段不得抢占 Enter 误确认。");

                    KeyEventArgs keyDown = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                    {
                        RoutedEvent = Keyboard.KeyDownEvent,
                        Source = cancelButton
                    };
                    cancelButton.RaiseEvent(keyDown);

                    Assert.AreEqual(0, confirmed, "焦点在取消按钮上按 Enter 不得触发确认。");
                    Assert.AreEqual(1, cancelled, "焦点在取消按钮上按 Enter 应由取消按钮执行取消。");
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }
            });
        }

        [TestMethod]
        public void Dialog_EnterOnConfirmButton_ConfirmsOnce()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                VeyoraDialogWindow dialog = CreateShownDialog(generic);
                int confirmed = 0;
                int cancelled = 0;
                dialog.Confirmed += (sender, e) => confirmed++;
                dialog.Cancelled += (sender, e) => cancelled++;
                try
                {
                    Button confirmButton = dialog.Template.FindName("ConfirmButton", dialog) as Button;
                    Assert.IsNotNull(confirmButton, "模板缺少 ConfirmButton。");
                    PresentationSource source = PresentationSource.FromVisual(dialog);
                    Assert.IsNotNull(source);

                    KeyEventArgs preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                        Source = confirmButton
                    };
                    confirmButton.RaiseEvent(preview);
                    Assert.IsFalse(preview.Handled, "焦点在按钮上时窗口预览阶段不得抢先确认。");

                    KeyEventArgs keyDown = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                    {
                        RoutedEvent = Keyboard.KeyDownEvent,
                        Source = confirmButton
                    };
                    confirmButton.RaiseEvent(keyDown);

                    Assert.AreEqual(1, confirmed);
                    Assert.AreEqual(0, cancelled);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }
            });
        }

        [TestMethod]
        public void Dialog_Escape_Cancels()
        {
            StaTestHost.Run(() =>
            {
                ResourceDictionary generic = ThemeTestHelper.Load(ThemeTestHelper.GenericUri);
                VeyoraDialogWindow dialog = CreateShownDialog(generic);
                int confirmed = 0;
                int cancelled = 0;
                dialog.Confirmed += (sender, e) => confirmed++;
                dialog.Cancelled += (sender, e) => cancelled++;
                try
                {
                    PresentationSource source = PresentationSource.FromVisual(dialog);
                    Assert.IsNotNull(source);
                    KeyEventArgs args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                        Source = dialog
                    };
                    dialog.RaiseEvent(args);

                    Assert.IsTrue(args.Handled);
                    Assert.AreEqual(0, confirmed);
                    Assert.AreEqual(1, cancelled);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }
            });
        }
    }
}
