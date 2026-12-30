using CommunityToolkit.Mvvm.ComponentModel;

namespace Veyora.Wpf.Common.ViewModels
{
    /// <summary>
    /// WPF 视图模型公共基类，基于 <see cref="ObservableObject"/> 提供忙碌态与状态栏文本契约。
    /// </summary>
    public abstract class ViewModelBase : ObservableObject
    {
        private bool _isBusy;
        private string _statusMessage = string.Empty;

        /// <summary>
        /// 指示当前视图是否处于互斥异步任务执行中。
        /// </summary>
        public bool IsBusy
        {
            get => _isBusy;
            protected set => SetProperty(ref _isBusy, value);
        }

        /// <summary>
        /// 当前界面状态提示文本。
        /// </summary>
        public string StatusMessage
        {
            get => _statusMessage;
            protected set => SetProperty(ref _statusMessage, value ?? string.Empty);
        }
    }
}
