using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Veyora.Studio.Wpf.Editors.MeasureCircle
{
    /// <summary>
    /// 测圆参数编辑器视图：同一视图按 <see cref="TabKey"/> 切换呈现 basic（基本参数）/ caliper（卡尺参数）/ display（结果显示）；
    /// Code-behind 仅负责页签面板显隐与首错字段聚焦适配，不承载业务逻辑。
    /// </summary>
    public partial class MeasureCircleOperatorEditorView : UserControl
    {
        /// <summary>当前呈现的页签键（basic / caliper / display）。</summary>
        public static readonly DependencyProperty TabKeyProperty = DependencyProperty.Register(
            nameof(TabKey),
            typeof(string),
            typeof(MeasureCircleOperatorEditorView),
            new PropertyMetadata("basic", OnTabKeyChanged));

        /// <summary>初始化视图。</summary>
        public MeasureCircleOperatorEditorView()
        {
            InitializeComponent();
            UpdatePanelVisibility();
        }

        /// <summary>当前呈现的页签键（basic / caliper / display）。</summary>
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
                case "m_IsCorrect":
                    return FocusControl(IsCorrectCheckBox);
                case "mCoordName":
                    return FocusControl(CoordLinkBox);
                case "mIntCircle":
                case "CenterX":
                    return FocusControl(CenterXBox);
                case "CenterY":
                    return FocusControl(CenterYBox);
                case "Radius":
                    return FocusControl(RadiusBox);
                case "StartPhi":
                    return FocusControl(StartPhiBox);
                case "EndPhi":
                    return FocusControl(EndPhiBox);
                case "PointOrder":
                    return FocusControl(PointOrderCombo);
                case "Status":
                    return FocusControl(CircleStatusCheckBox);
                case "Type":
                    return FocusControl(CircleTypeBox);
                case "Color":
                    return FocusControl(CircleColorBox);
                case "mMeasInfo":
                case "Length1":
                    return FocusControl(Length1Box);
                case "Length2":
                    return FocusControl(Length2Box);
                case "MeasDis":
                    return FocusControl(MeasDisBox);
                case "PointsOrder":
                    return FocusControl(PointsOrderBox);
                case "Threshold":
                    return FocusControl(ThresholdBox);
                case "mDisplayOverlay":
                case "OkColor":
                    return FocusControl(OkColorBox);
                case "NgColor":
                    return FocusControl(NgColorBox);
                case "LineWidthPx":
                    return FocusControl(LineWidthBox);
                case "FontSizePt":
                    return FocusControl(FontSizeBox);
                case "TextAnchorX":
                    return FocusControl(TextAnchorXBox);
                case "TextAnchorY":
                    return FocusControl(TextAnchorYBox);
                case "TextTemplate":
                    return FocusControl(TextTemplateBox);
                default:
                    return false;
            }
        }

        private static void OnTabKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var view = d as MeasureCircleOperatorEditorView;
            if (view != null)
            {
                view.UpdatePanelVisibility();
            }
        }

        private void UpdatePanelVisibility()
        {
            if (BasicPanel == null || CaliperPanel == null || DisplayPanel == null)
            {
                return;
            }

            string tabKey = TabKey ?? string.Empty;
            BasicPanel.Visibility = string.Equals(tabKey, MeasureCircleOperatorEditorViewModel.BasicTabKey, System.StringComparison.Ordinal)
                ? Visibility.Visible
                : Visibility.Collapsed;
            CaliperPanel.Visibility = string.Equals(tabKey, MeasureCircleOperatorEditorViewModel.CaliperTabKey, System.StringComparison.Ordinal)
                ? Visibility.Visible
                : Visibility.Collapsed;
            DisplayPanel.Visibility = string.Equals(tabKey, MeasureCircleOperatorEditorViewModel.DisplayTabKey, System.StringComparison.Ordinal)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private static bool FocusControl(FrameworkElement element)
        {
            if (element == null || element.Visibility != Visibility.Visible || !element.IsEnabled)
            {
                return false;
            }

            var textBox = element as TextBox;
            if (textBox != null)
            {
                if (textBox.Focus())
                {
                    Keyboard.Focus(textBox);
                }

                return true;
            }

            var control = element as Control;
            if (control != null)
            {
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
