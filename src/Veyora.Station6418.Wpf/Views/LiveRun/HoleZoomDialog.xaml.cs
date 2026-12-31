using System.Windows;
using Veyora.Halcon;

namespace Veyora.Station6418.Wpf.Views.LiveRun
{
    /// <summary>单孔大视野放大复查模态窗；关闭时释放由调用方移交的独立图像副本与画布。</summary>
    public partial class HoleZoomDialog : Window
    {
        public HoleZoomDialog(VisionFrameSnapshot frame)
        {
            InitializeComponent();
            Canvas.FrameSnapshot = frame;
            Closed += (sender, args) => Canvas.Dispose();
        }
    }
}
