using Veyora.Wpf.Common.ViewModels;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>
    /// Veyora 工程师编辑端主窗口视图模型骨架。
    /// </summary>
    public sealed class StudioWindowViewModel : ViewModelBase
    {
        /// <summary>
        /// 初始化工程师编辑端主窗口视图模型。
        /// </summary>
        public StudioWindowViewModel()
        {
            StatusMessage = "Veyora Studio Phase 0 深色工作台骨架就绪";
        }

        /// <summary>
        /// 窗口标题。
        /// </summary>
        public string WindowTitle => "Veyora Studio 2.0 — 工程师视觉编辑端";
    }
}
