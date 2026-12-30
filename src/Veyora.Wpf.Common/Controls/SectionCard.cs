using System.Windows;
using System.Windows.Controls;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>
    /// 信息卡片容器：统一替代手写多层 Border + Grid。
    /// 继承 <see cref="HeaderedContentControl"/>，Header 为标题，Subtitle 为次级说明，
    /// HeaderActionContent 可放右上角快捷操作按钮或 <see cref="StatusPill"/>。
    /// </summary>
    public class SectionCard : HeaderedContentControl
    {
        /// <summary>次级说明依赖属性。</summary>
        public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
            nameof(Subtitle),
            typeof(string),
            typeof(SectionCard),
            new PropertyMetadata(string.Empty));

        /// <summary>右上角操作区内容依赖属性。</summary>
        public static readonly DependencyProperty HeaderActionContentProperty = DependencyProperty.Register(
            nameof(HeaderActionContent),
            typeof(object),
            typeof(SectionCard),
            new PropertyMetadata(null));

        /// <summary>卡片内边距依赖属性，默认 16。</summary>
        public static readonly DependencyProperty CardPaddingProperty = DependencyProperty.Register(
            nameof(CardPadding),
            typeof(Thickness),
            typeof(SectionCard),
            new PropertyMetadata(new Thickness(16)));

        /// <summary>可选左侧 3px 语义强调竖条。</summary>
        public static readonly DependencyProperty AccentSeverityProperty = DependencyProperty.Register(
            nameof(AccentSeverity),
            typeof(StatusSeverity?),
            typeof(SectionCard),
            new PropertyMetadata(null));

        static SectionCard()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(SectionCard),
                new FrameworkPropertyMetadata(typeof(SectionCard)));
        }

        /// <summary>次级说明文本。</summary>
        public string Subtitle
        {
            get { return (string)GetValue(SubtitleProperty); }
            set { SetValue(SubtitleProperty, value); }
        }

        /// <summary>右上角快捷操作内容。</summary>
        public object HeaderActionContent
        {
            get { return GetValue(HeaderActionContentProperty); }
            set { SetValue(HeaderActionContentProperty, value); }
        }

        /// <summary>卡片内边距。</summary>
        public Thickness CardPadding
        {
            get { return (Thickness)GetValue(CardPaddingProperty); }
            set { SetValue(CardPaddingProperty, value); }
        }

        /// <summary>左侧语义强调竖条等级；null 表示不显示。</summary>
        public StatusSeverity? AccentSeverity
        {
            get { return (StatusSeverity?)GetValue(AccentSeverityProperty); }
            set { SetValue(AccentSeverityProperty, value); }
        }
    }
}
