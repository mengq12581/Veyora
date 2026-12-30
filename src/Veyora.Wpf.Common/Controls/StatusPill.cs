using System.Windows;
using System.Windows.Controls;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>状态胶囊语义等级。</summary>
    public enum StatusSeverity
    {
        Neutral = 0,
        Ok = 1,
        Ng = 2,
        Warning = 3,
        Info = 4,
        Skip = 5
    }

    /// <summary>
    /// 状态胶囊控件：展示单孔状态码、设备连接态或流程运行态。
    /// 外观由 Themes/Controls/StatusPill.xaml 中的模板按 Severity / IsSolid 触发器切换，全部画刷使用 DynamicResource。
    /// </summary>
    public class StatusPill : Control
    {
        /// <summary>语义等级依赖属性。</summary>
        public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
            nameof(Severity),
            typeof(StatusSeverity),
            typeof(StatusPill),
            new PropertyMetadata(StatusSeverity.Neutral));

        /// <summary>显示文本依赖属性。</summary>
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text),
            typeof(string),
            typeof(StatusPill),
            new PropertyMetadata(string.Empty));

        /// <summary>是否使用实心高对比配色（默认 false 为软底描边）。</summary>
        public static readonly DependencyProperty IsSolidProperty = DependencyProperty.Register(
            nameof(IsSolid),
            typeof(bool),
            typeof(StatusPill),
            new PropertyMetadata(false));

        /// <summary>是否显示左侧 6px 语义状态圆点（默认 true）。</summary>
        public static readonly DependencyProperty ShowDotProperty = DependencyProperty.Register(
            nameof(ShowDot),
            typeof(bool),
            typeof(StatusPill),
            new PropertyMetadata(true));

        static StatusPill()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(StatusPill),
                new FrameworkPropertyMetadata(typeof(StatusPill)));
        }

        /// <summary>语义等级。</summary>
        public StatusSeverity Severity
        {
            get { return (StatusSeverity)GetValue(SeverityProperty); }
            set { SetValue(SeverityProperty, value); }
        }

        /// <summary>显示文本。</summary>
        public string Text
        {
            get { return (string)GetValue(TextProperty); }
            set { SetValue(TextProperty, value); }
        }

        /// <summary>是否实心高对比。</summary>
        public bool IsSolid
        {
            get { return (bool)GetValue(IsSolidProperty); }
            set { SetValue(IsSolidProperty, value); }
        }

        /// <summary>是否显示状态圆点。</summary>
        public bool ShowDot
        {
            get { return (bool)GetValue(ShowDotProperty); }
            set { SetValue(ShowDotProperty, value); }
        }
    }
}
