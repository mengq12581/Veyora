using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Veyora.Halcon;
using Veyora.Station6418.Wpf.Views.Dialogs;
using Veyora.Station6418.Wpf.Views.LiveRun;
using Veyora.Tests.Station6418.SubPages;
using Veyora.Wpf.Common.Canvas;

namespace Veyora.Tests.Station6418.Verification
{
    [TestClass, DoNotParallelize]
    public sealed class StationWindowTests : StationFixture
    {
        private FrameworkElement Page => (FrameworkElement)Host.FindName("LiveView");

        [TestMethod]
        public void SwitchViaSelectorAndDisposeOwnedWindows() => Run(async () =>
        {
            await PrepareAsync("6418-products", "shift");
            await InspectAsync(true);
            var frame = Live.Pre;
            RealDialogs = true;
            var combo = (ComboBox)Page.FindName("Recipe");
            foreach (bool confirm in new[] { false, true })
            {
                combo.SelectedIndex = 1;
                await UntilAsync(() => Host.OwnedWindows.OfType<RecipeSwitchConfirmDialog>().Any());
                var dialog = Host.OwnedWindows.OfType<RecipeSwitchConfirmDialog>().Single();
                try
                {
                    dialog.UpdateLayout();
                    Assert.IsFalse(dialog.ConfirmOnEnter);
                    var button = (Button)dialog.Template.FindName(confirm ? "ConfirmButton" : "CancelButton", dialog);
                    Assert.IsTrue(button.IsEnabled && button.IsVisible);
                    ((RoutedCommand)button.Command).Execute(null, button);
                }
                finally
                {
                    if (dialog.IsVisible)
                        dialog.Close();
                }
                await UntilAsync(() => !Live.IsBusy);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.AreEqual(confirm ? 1 : 0, combo.SelectedIndex);
                Assert.AreSame(combo.SelectedItem, Live.Session.CurrentRecipe);
                if (!confirm)
                {
                    Assert.AreSame(frame, Live.Pre);
                    Assert.AreEqual(Samples + "shift.tsv", Live.Session.ManifestOverridePath);
                }
            }
            Assert.ThrowsException<ObjectDisposedException>(() => { var image = frame.Image; });
            Live.SetManifest(Samples + "good.tsv");
            await InspectAsync(true);
            VisionFrameSnapshot copy = null;
            var close = Host.Dispatcher.InvokeAsync(() =>
            {
                var zoom = Host.OwnedWindows.OfType<HoleZoomDialog>().Single();
                try
                {
                    copy = ((VisionCanvasControl)zoom.Content).FrameSnapshot;
                    Assert.AreNotSame(Live.Pre, copy);
                }
                finally { zoom.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            ((Button)Page.FindName("ZoomBefore")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await close;
            Assert.IsNotNull(copy);
            Assert.ThrowsException<ObjectDisposedException>(() => { var image = copy.Image; });
            Assert.IsTrue(Live.Pre.Image.IsInitialized());
            foreach (var name in new[] { "HistoryTool", "StatisticsTool" })
                ((Button)Host.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.AreEqual(2, Host.OwnedWindows.Count);
            var views = Host.OwnedWindows.Cast<Window>().Select(w => ((ScrollViewer)w.Content).Content).ToArray();
            Host.Close();
            await UntilAsync(() => !Host.IsVisible);
            Assert.IsTrue(views.OfType<Veyora.Station6418.Wpf.Views.History.HistoryView>().Single().IsDisposed);
            Assert.IsTrue(views.OfType<Veyora.Station6418.Wpf.Views.Statistics.StatisticsView>().Single().IsDisposed);
            Live.Dispose();
        });

        [TestMethod]
        public void EmptyWpfExitControl()
        {
            for (int i = 0; i < 8; i++)
                StaSubPageRunner.Run(() =>
                {
                    var input = new TextBox { Text = "测试" };
                    var window = new Window { Content = input, Left = -2500, Top = -2000,
                        Width = 320, Height = 200, ShowInTaskbar = false };
                    window.Show();
                    input.Focus();
                    window.UpdateLayout();
                    window.Close();
                });
        }
    }
}
