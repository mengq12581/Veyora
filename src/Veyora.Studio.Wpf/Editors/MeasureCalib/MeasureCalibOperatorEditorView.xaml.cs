using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Veyora.Studio.Wpf.Editors.MeasureCalib
{
    /// <summary>
    /// 测量标定参数编辑器视图：呈现唯一 basic 页签（标定图像选源、标定板参数与试算结果摘要）；
    /// Code-behind 仅负责按字段定位键聚焦对应输入控件，不承载业务逻辑。
    /// </summary>
    public partial class MeasureCalibOperatorEditorView : UserControl
    {
        /// <summary>当前呈现的页签键（固定 basic）。</summary>
        public static readonly DependencyProperty TabKeyProperty = DependencyProperty.Register(
            nameof(TabKey),
            typeof(string),
            typeof(MeasureCalibOperatorEditorView),
            new PropertyMetadata("basic"));

        /// <summary>初始化视图。</summary>
        public MeasureCalibOperatorEditorView()
        {
            InitializeComponent();
        }

        /// <summary>当前呈现的页签键（固定 basic）。</summary>
        public string TabKey
        {
            get { return (string)GetValue(TabKeyProperty); }
            set { SetValue(TabKeyProperty, value); }
        }

        /// <summary>按字段定位键聚焦对应输入控件；字段不存在或不可聚焦返回 false。</summary>
        public bool TryFocusField(string fieldKey)
        {
            if (string.IsNullOrWhiteSpace(fieldKey))
            {
                return false;
            }

            switch (fieldKey.Trim())
            {
                case "mImages":
                    return FocusControl(ImageLinkBox);
                case "BoardType":
                    return FocusControl(BoardTypeBox);
                case "Threshold":
                    return FocusControl(ThresholdBox);
                case "Distance":
                    return FocusControl(DistanceBox);
                default:
                    return false;
            }
        }

        private static bool FocusControl(FrameworkElement element)
        {
            if (element == null || element.Visibility != Visibility.Visible)
            {
                return false;
            }

            var textBox = element as TextBox;
            if (textBox != null)
            {
                if (!textBox.IsEnabled)
                {
                    return false;
                }

                if (textBox.Focus())
                {
                    Keyboard.Focus(textBox);
                }

                return true;
            }

            var control = element as Control;
            if (control != null)
            {
                if (!control.IsEnabled)
                {
                    return false;
                }

                if (!control.Focusable)
                {
                    control.Focusable = true;
                }

                control.Focus();
                return true;
            }

            return element.Focus();
        }
    }
}
