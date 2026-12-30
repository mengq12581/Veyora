using System.Windows;
using System.Windows.Controls;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>大号判定横幅状态。</summary>
    public enum VerdictBannerState
    {
        Idle = 0,
        Running = 1,
        Pass = 2,
        Fail = 3,
        Fault = 4
    }

    /// <summary>
    /// 产线操作端顶部核心 OK / NG / IDLE / RUNNING / FAULT 横幅，2 米外高辨识度。
    /// 主判定字使用 Font.Size.Banner（36pt Bold），状态配色由模板触发器切换。
    /// </summary>
    public class VerdictBanner : Control
    {
        /// <summary>判定状态依赖属性。</summary>
        public static readonly DependencyProperty VerdictProperty = DependencyProperty.Register(
            nameof(Verdict),
            typeof(VerdictBannerState),
            typeof(VerdictBanner),
            new PropertyMetadata(VerdictBannerState.Idle));

        /// <summary>主判定字依赖属性，如 "OK" / "NG" / "检测中"。</summary>
        public static readonly DependencyProperty PrimaryTextProperty = DependencyProperty.Register(
            nameof(PrimaryText),
            typeof(string),
            typeof(VerdictBanner),
            new PropertyMetadata(string.Empty));

        /// <summary>次级说明依赖属性，如 "A/03 锁偏 · B/12 错钉"。</summary>
        public static readonly DependencyProperty SecondaryTextProperty = DependencyProperty.Register(
            nameof(SecondaryText),
            typeof(string),
            typeof(VerdictBanner),
            new PropertyMetadata(string.Empty));

        /// <summary>等宽元信息依赖属性，如 "载具 C54-0001 · 耗时 282.67 ms"。</summary>
        public static readonly DependencyProperty MetaTextProperty = DependencyProperty.Register(
            nameof(MetaText),
            typeof(string),
            typeof(VerdictBanner),
            new PropertyMetadata(string.Empty));

        /// <summary>右侧可挂载内容（如 NG 孔快捷跳转胶囊区）。</summary>
        public static readonly DependencyProperty ActionContentProperty = DependencyProperty.Register(
            nameof(ActionContent),
            typeof(object),
            typeof(VerdictBanner),
            new PropertyMetadata(null));

        static VerdictBanner()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(VerdictBanner),
                new FrameworkPropertyMetadata(typeof(VerdictBanner)));
        }

        /// <summary>判定状态。</summary>
        public VerdictBannerState Verdict
        {
            get { return (VerdictBannerState)GetValue(VerdictProperty); }
            set { SetValue(VerdictProperty, value); }
        }

        /// <summary>主判定字。</summary>
        public string PrimaryText
        {
            get { return (string)GetValue(PrimaryTextProperty); }
            set { SetValue(PrimaryTextProperty, value); }
        }

        /// <summary>次级说明。</summary>
        public string SecondaryText
        {
            get { return (string)GetValue(SecondaryTextProperty); }
            set { SetValue(SecondaryTextProperty, value); }
        }

        /// <summary>等宽元信息。</summary>
        public string MetaText
        {
            get { return (string)GetValue(MetaTextProperty); }
            set { SetValue(MetaTextProperty, value); }
        }

        /// <summary>右侧操作区内容。</summary>
        public object ActionContent
        {
            get { return GetValue(ActionContentProperty); }
            set { SetValue(ActionContentProperty, value); }
        }
    }
}
