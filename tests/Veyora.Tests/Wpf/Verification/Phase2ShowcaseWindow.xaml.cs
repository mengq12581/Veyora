using System;
using System.Linq;
using System.Windows;
using Veyora.Core.Roi;
using Veyora.Halcon;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Models;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.Verification
{
    /// <summary>仅承载离线验证数据，不启动工站或设备。</summary>
    public partial class Phase2ShowcaseWindow : Window
    {
        internal const string Samples = @"E:\jst\6418\artifacts\screw-samples";
        internal ThemeManager Themes { get; }

        public Phase2ShowcaseWindow()
        {
            InitializeComponent();
            Themes = new ThemeManager(Resources);
            SetParts(false);
            Closed += (sender, args) => Viewer.Dispose();
        }

        internal void LoadSample()
        {
            var read = new HalconImageService().ReadImageFromFile(Samples + @"\before\01.png");
            if (!read.IsSuccess) throw new InvalidOperationException(read.Message);
            using (var source = read.Value)
            {
                var frame = VisionFrameSnapshot.CreateOwnedCopy(source.Value, "CAM 01");
                if (!frame.IsSuccess) throw new InvalidOperationException(frame.Message);
                Viewer.SetFrame(frame.Value);
            }

            var result = Viewer.SetRois(CreateShapes());
            if (!result.IsSuccess) throw new InvalidOperationException(result.Message);
        }

        internal static RoiShape[] CreateShapes()
        {
            return new RoiShape[]
            {
                new CircleRoiShape("circle", 140, 125, 42),
                new Rectangle1RoiShape("box", 100, 248, 180, 368),
                new Rectangle2RoiShape("rotated", 140, 505, 0.32, 56, 30),
                new LineRoiShape("line", 340, 68, 287, 178),
                new AnnulusRoiShape("ring", 310, 315, 26, 54),
                new PointRoiShape("point", 310, 506)
            };
        }

        internal void SetParts(bool dual)
        {
            int count = dual ? 54 : 27;
            Map.IsDualPartMode = dual;
            Map.ItemsSource = Enumerable.Range(0, count).Select(i => new HoleMapItem(
                "H" + i, "A", (i % 27 + 1).ToString("00"), i < 27 ? "01" : "02")
            {
                Status = HoleMapStatus.Ok
            }).ToArray();
            Banner.MetaText = $"{count} / {count} 孔合格";
            SwitchParts.Content = dual ? "切换至 27 孔" : "切换至 54 孔";
        }

        private void ToggleParts(object sender, RoutedEventArgs e) => SetParts(!Map.IsDualPartMode);

        private void ToggleTheme(object sender, RoutedEventArgs e) => Themes.ToggleTheme();

        internal DataLinkPickerDialog CreatePicker()
        {
            var dialog = new DataLinkPickerDialog(new[]
            {
                DataLinkCandidate.NodePort("测圆", "半径", DataLinkValueKind.Number, "数值", "px", "42"),
                DataLinkCandidate.NodePort("相机", "图像", DataLinkValueKind.Image)
            }, new[] { DataLinkValueKind.Number }) { Owner = this };
            dialog.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = Resources.MergedDictionaries[0].Source });
            ThemeManager.ApplyTo(dialog.Resources, Themes.CurrentTheme);
            return dialog;
        }

        private void PickLink(object sender, RoutedEventArgs e)
        {
            var dialog = CreatePicker();
            if (dialog.ShowDialog() == true) Link.Content = dialog.ResultExpression;
        }
    }
}
