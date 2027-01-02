using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf.Controls
{
    /// <summary>
    /// Veyora Studio 二级参数编辑器宿主控件：承载顶部信息与只读/脏标徽章、校验首错条、
    /// 动态 Schema 页签、草稿试算状态与底部操作栏；仅通过 <see cref="IOperatorEditorHostViewModel"/>
    /// 与事务层交互，不直接依赖具体算子视图或工程文档。
    /// </summary>
    public partial class OperatorEditorHostControl : UserControl
    {
        /// <summary>初始化宿主控件并加载自身主题资源。</summary>
        public OperatorEditorHostControl()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 外层 PopupBorder（标题栏 X / Esc）关闭协同钩子：
        /// 存在订阅者时由外层统一协调关闭（含脏草稿确认）；无订阅者时控件把 Esc 直接转发给 CancelCommand。
        /// </summary>
        public event EventHandler CloseRequested;

        /// <summary>当前绑定的宿主视图模型（DataContext 未实现契约时返回 null）。</summary>
        public IOperatorEditorHostViewModel ViewModel
        {
            get { return DataContext as IOperatorEditorHostViewModel; }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
            {
                return;
            }

            IOperatorEditorHostViewModel viewModel = ViewModel;
            if (viewModel == null)
            {
                return;
            }

            e.Handled = true;
            EventHandler handler = CloseRequested;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
                return;
            }

            ICommand cancelCommand = viewModel.CancelCommand;
            if (cancelCommand != null && cancelCommand.CanExecute(null))
            {
                cancelCommand.Execute(null);
            }
        }
    }

    /// <summary>
    /// 只读/降级感知的按钮可用性转换器（确定、重置）：仅当既非只读保护也非无工厂降级时返回 true；
    /// 即使底层命令 CanExecute 为真，只读或降级状态下也由控件层强制禁用写入类按钮。
    /// </summary>
    public sealed class OperatorEditorReadOnlyAwareEnabledConverter : IMultiValueConverter
    {
        /// <inheritdoc />
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool isReadOnly = values.Length > 0 && values[0] is bool && (bool)values[0];
            bool isFallback = values.Length > 1 && values[1] is bool && (bool)values[1];
            return !isReadOnly && !isFallback;
        }

        /// <inheritdoc />
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return CreateUnsetValues(targetTypes);
        }

        internal static object[] CreateUnsetValues(Type[] targetTypes)
        {
            if (targetTypes == null)
            {
                return new object[0];
            }

            var result = new object[targetTypes.Length];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = Binding.DoNothing;
            }

            return result;
        }
    }

    /// <summary>
    /// 试算切换按钮（执行试算 ↔ 停止试算）可用性转换器：
    /// 试算在途时始终允许“停止试算”；否则仅非只读、非降级状态可用。
    /// </summary>
    public sealed class OperatorEditorTrialToggleEnabledConverter : IMultiValueConverter
    {
        /// <inheritdoc />
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool isTrialRunning = values.Length > 0 && values[0] is bool && (bool)values[0];
            bool isReadOnly = values.Length > 1 && values[1] is bool && (bool)values[1];
            bool isFallback = values.Length > 2 && values[2] is bool && (bool)values[2];
            return isTrialRunning || (!isReadOnly && !isFallback);
        }

        /// <inheritdoc />
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return OperatorEditorReadOnlyAwareEnabledConverter.CreateUnsetValues(targetTypes);
        }
    }

    /// <summary>只读/降级徽章文案转换器：无工厂降级优先显示“只读降级”，否则只读显示“只读保护”。</summary>
    public sealed class OperatorEditorReadOnlyTextConverter : IMultiValueConverter
    {
        /// <inheritdoc />
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool isReadOnly = values.Length > 0 && values[0] is bool && (bool)values[0];
            bool isFallback = values.Length > 1 && values[1] is bool && (bool)values[1];
            if (isFallback)
            {
                return "只读降级";
            }

            return isReadOnly ? "只读保护" : string.Empty;
        }

        /// <inheritdoc />
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return OperatorEditorReadOnlyAwareEnabledConverter.CreateUnsetValues(targetTypes);
        }
    }

    /// <summary>只读/降级徽章可见性转换器：只读保护或无工厂降级任一为真时显示徽章。</summary>
    public sealed class OperatorEditorReadOnlyVisibilityConverter : IMultiValueConverter
    {
        /// <inheritdoc />
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool isReadOnly = values.Length > 0 && values[0] is bool && (bool)values[0];
            bool isFallback = values.Length > 1 && values[1] is bool && (bool)values[1];
            return (isReadOnly || isFallback) ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <inheritdoc />
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return OperatorEditorReadOnlyAwareEnabledConverter.CreateUnsetValues(targetTypes);
        }
    }

    /// <summary>非空白字符串到可见性转换器（空串、纯空白或非字符串折叠，用于原因/耗时等可选文案）。</summary>
    public sealed class OperatorEditorNonEmptyVisibilityConverter : IValueConverter
    {
        /// <inheritdoc />
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string text = value as string;
            return string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <inheritdoc />
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }
}
