using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Veyora.Wpf.Common.Controls;

namespace Veyora.Studio.Wpf.Editors.PositionCorrection
{
    /// <summary>
    /// 位置修正参数编辑器视图：同一视图按 <see cref="TabKey"/> 切换呈现 basic（基本参数）或 limits（偏移限幅）面板；
    /// Code-behind 仅负责页签面板显隐与首错字段聚焦适配，不承载业务逻辑。
    /// </summary>
    public partial class PositionCorrectionOperatorEditorView : UserControl
    {
        /// <summary>当前呈现的页签键（basic / limits）。</summary>
        public static readonly DependencyProperty TabKeyProperty = DependencyProperty.Register(
            nameof(TabKey),
            typeof(string),
            typeof(PositionCorrectionOperatorEditorView),
            new PropertyMetadata("basic", OnTabKeyChanged));

        /// <summary>初始化视图。</summary>
        public PositionCorrectionOperatorEditorView()
        {
            InitializeComponent();
            UpdatePanelVisibility();
        }

        /// <summary>当前呈现的页签键（basic / limits）。</summary>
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
                case "mCoordName":
                    return FocusControl(CoordLinkBox);
                case "mUseCoord":
                    return FocusControl(UseCoordCheckBox);
                case "mPositionX":
                    return FocusControl(PositionXEditor);
                case "mPositionY":
                    return FocusControl(PositionYEditor);
                case "mPositionPhi":
                    return FocusControl(PositionPhiEditor);
                case "mAngleInDegrees":
                    return FocusControl(AngleInDegreesCheckBox);
                case "mReference":
                case "mReference.X":
                    return FocusControl(ReferenceXBox);
                case "mReference.Y":
                    return FocusControl(ReferenceYBox);
                case "mReference.Phi":
                    return FocusControl(ReferencePhiBox);
                case "mCorrectImage":
                    return FocusControl(CorrectImageCheckBox);
                case "mMaxOffsetX":
                    return FocusControl(MaxOffsetXBox);
                case "mMaxOffsetY":
                    return FocusControl(MaxOffsetYBox);
                case "mMaxOffsetPhi":
                    return FocusControl(MaxOffsetPhiBox);
                default:
                    return false;
            }
        }

        private static void OnTabKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var view = d as PositionCorrectionOperatorEditorView;
            if (view != null)
            {
                view.UpdatePanelVisibility();
            }
        }

        private void UpdatePanelVisibility()
        {
            if (BasicPanel == null || LimitsPanel == null)
            {
                return;
            }

            bool showLimits = string.Equals(TabKey, PositionCorrectionOperatorEditorViewModel.LimitsTabKey, System.StringComparison.Ordinal);
            BasicPanel.Visibility = showLimits ? Visibility.Collapsed : Visibility.Visible;
            LimitsPanel.Visibility = showLimits ? Visibility.Visible : Visibility.Collapsed;
        }

        private static bool FocusControl(FrameworkElement element)
        {
            if (element == null || element.Visibility != Visibility.Visible || !element.IsEnabled)
            {
                return false;
            }

            var editor = element as ParameterValueEditorControl;
            if (editor != null)
            {
                editor.ApplyTemplate();
                var literalBox = editor.Template == null
                    ? null
                    : editor.Template.FindName("PART_LiteralBox", editor) as TextBox;
                if (literalBox != null)
                {
                    if (literalBox.Focus())
                    {
                        Keyboard.Focus(literalBox);
                    }

                    return true;
                }

                editor.Focus();
                return true;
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
                control.Focus();
                return true;
            }

            return element.Focus();
        }
    }
}
