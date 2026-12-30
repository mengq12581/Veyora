using Veyora.Station6418.Domain;
using Veyora.Wpf.Common.ViewModels;

namespace Veyora.Station6418.Wpf.ViewModels
{
    /// <summary>
    /// 6418 产线操作端主窗口视图模型骨架。
    /// </summary>
    public sealed class MainWindowViewModel : ViewModelBase
    {
        private InspectionVerdict _lastVerdict = InspectionVerdict.Unknown;

        /// <summary>
        /// 初始化产线操作端主窗口视图模型。
        /// </summary>
        public MainWindowViewModel()
        {
            StatusMessage = "Phase 0 骨架就绪（未连接实机设备）";
        }

        /// <summary>
        /// 窗口标题。
        /// </summary>
        public string WindowTitle => "Veyora 2.0 — 6418 产线操作端";

        /// <summary>
        /// 最近一次检测结论。
        /// </summary>
        public InspectionVerdict LastVerdict
        {
            get => _lastVerdict;
            set => SetProperty(ref _lastVerdict, value);
        }
    }
}
