using System;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Veyora.Halcon;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.ViewModels.LiveRun;

namespace Veyora.Station6418.Wpf.Views.LiveRun
{
    /// <summary>产线主操作页视图：Code-behind 仅处理文件对话框、布局分栏与画布放大窗生命周期。</summary>
    public partial class LiveRunView : UserControl, IDisposable
    {
        private bool _disposed;
        public LiveRunView() => InitializeComponent();

        private LiveRunViewModel Model => DataContext as LiveRunViewModel;

        private void ArrangeSections(object sender, SizeChangedEventArgs e)
        {
            // 保留孔位图和双画布的最低可读宽度，窄屏把详情移到下一排。
            bool narrow = e.NewSize.Width < 1100;
            Sections.MinHeight = narrow ? 1080 : 550;
            Sections.ColumnDefinitions[3].Width = new GridLength(narrow ? 0 : 6);
            var column = Sections.ColumnDefinitions[4];
            column.MinWidth = narrow ? 0 : 312;
            column.Width = narrow ? new GridLength(0) : new GridLength(28, GridUnitType.Star);
            DetailsSplitter.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetRow(Details, narrow ? 1 : 0);
            Grid.SetColumn(Details, narrow ? 0 : 4);
            Grid.SetColumnSpan(Details, narrow ? 3 : 1);
            Details.Height = narrow ? 530 : double.NaN;
        }

        private async void OpenProject(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new OpenFileDialog { Filter = "Veyora 工程包|*.VY|旧版 JSON 工程|*.rvproj.json|全部工程|*.VY;*.rvproj.json" };
                if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                    await Model.LoadAsync(dialog.FileName);
            }
            catch (Exception ex)
            {
                Model.RecordFailure("工程或配方操作", ex);
            }
        }

        private async void ChangeRecipe(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                var target = Recipe.SelectedItem as StationRecipeCatalogItem;
                if (target != null && Model?.CanEdit == true && target != Model.PendingSelectedRecipe)
                {
                    await Model.SwitchAsync(target);
                    await Dispatcher.InvokeAsync(() => Recipe.GetBindingExpression(ComboBox.SelectedItemProperty)?.UpdateTarget());
                }
            }
            catch (Exception ex)
            {
                Model.RecordFailure("工程或配方操作", ex);
            }
        }

        private void PickManifest(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "离线清单|*.tsv", Title = Model.IsDual ? "选择左件清单" : "选择清单" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
                return;
            string first = dialog.FileName;
            if (Model.IsDual)
            {
                dialog.Title = "选择右件清单";
                if (dialog.ShowDialog(Window.GetWindow(this)) != true)
                    return;
            }
            Model.SetManifest(first, Model.IsDual ? dialog.FileName : null);
        }

        private void ResetManifest(object sender, RoutedEventArgs e) => Model.SetManifest(null);

        private void ScrollSelection(object sender, SelectionChangedEventArgs e)
        {
            if (Table.SelectedItem != null)
                Table.ScrollIntoView(Table.SelectedItem);
        }

        private void Zoom(object sender, RoutedEventArgs e)
        {
            var frame = ((Button)sender).Tag as VisionFrameSnapshot;
            if (frame == null)
                return;
            var copy = VisionFrameSnapshot.CreateOwnedCopy(frame.Image, frame.SourceNodeName);
            if (!copy.IsSuccess)
            {
                Model.ShowError(copy.Message);
                return;
            }
            using (var owned = copy.Value)
                new HoleZoomDialog(owned) { Owner = Window.GetWindow(this) }.ShowDialog();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            try { PreCanvas.Dispose(); }
            finally { PostCanvas.Dispose(); }
        }
    }
}
