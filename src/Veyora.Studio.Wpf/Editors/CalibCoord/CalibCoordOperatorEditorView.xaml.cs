using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Veyora.Wpf.Common.Controls;

namespace Veyora.Studio.Wpf.Editors.CalibCoord
{
    /// <summary>
    /// 九点标定参数编辑器视图：同一视图按 <see cref="TabKey"/> 切换呈现
    /// basic（基本参数）/ points（独立标定草稿与计算）/ advanced（高级参数）；
    /// Code-behind 仅负责页签面板显隐与首错字段聚焦适配，不承载业务逻辑。
    /// </summary>
    public partial class CalibCoordOperatorEditorView : UserControl
    {
        /// <summary>当前呈现的页签键（basic / points / advanced）。</summary>
        public static readonly DependencyProperty TabKeyProperty = DependencyProperty.Register(
            nameof(TabKey),
            typeof(string),
            typeof(CalibCoordOperatorEditorView),
            new PropertyMetadata("basic", OnTabKeyChanged));

        /// <summary>初始化视图。</summary>
        public CalibCoordOperatorEditorView()
        {
            InitializeComponent();
            UpdatePanelVisibility();
        }

        /// <summary>当前呈现的页签键（basic / points / advanced）。</summary>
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
                case "CalibrationRef":
                    return FocusControl(CalibrationRefBox);
                case "mInputX":
                    return FocusControl(InputXEditor);
                case "mInputY":
                    return FocusControl(InputYEditor);
                case "mPointType":
                    return FocusControl(PointTypeCombo);
                case "mCalType":
                    return FocusControl(CalTypeCombo);
                case "mCamerType":
                case "mCameraType":
                    return FocusControl(CameraTypeCombo);
                case "mAngleType":
                    return FocusControl(AngleTypeCombo);
                case "mDeviceID":
                case "mDeviceId":
                    return FocusControl(DeviceIdBox);
                case "mLikeQueue":
                    return FocusControl(LikeQueueBox);
                case "mCalibPoints":
                    return FocusControl(AddPointButton);
                case "mRotationPoints":
                    return FocusControl(AddRotationPointButton);
                case "mValidCalibSummary":
                    return FocusControl(CalculateCalibrationButton);
                case "mSpaceX":
                    return FocusControl(SpaceXBox);
                case "mSpaceY":
                    return FocusControl(SpaceYBox);
                case "mBaseX":
                    return FocusControl(BaseXBox);
                case "mBaseY":
                    return FocusControl(BaseYBox);
                case "mBaseAngle":
                    return FocusControl(BaseAngleBox);
                case "mMarkX":
                    return FocusControl(MarkXBox);
                case "mMarkY":
                    return FocusControl(MarkYBox);
                case "mRotateAngle":
                    return FocusControl(RotateAngleBox);
                case "mPhiSingle":
                    return FocusControl(PhiSingleBox);
                case "mRotateCenterX":
                    return FocusControl(RotateCenterXBox);
                case "mRotateCenterY":
                    return FocusControl(RotateCenterYBox);
                case "mAngleNot":
                    return FocusControl(AngleNotCheckBox);
                case "mRotateCentre":
                    return FocusControl(RotateCentreCheckBox);
                case "mAutoClear":
                    return FocusControl(AutoClearCheckBox);
                case "mCheckCalResult":
                    return FocusControl(CheckCalResultCheckBox);
                default:
                    return false;
            }
        }

        private static void OnTabKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var view = d as CalibCoordOperatorEditorView;
            if (view != null)
            {
                view.UpdatePanelVisibility();
            }
        }

        private void UpdatePanelVisibility()
        {
            if (BasicScroll == null || PointsScroll == null || AdvancedScroll == null)
            {
                return;
            }

            string tabKey = TabKey ?? string.Empty;
            bool showBasic = string.Equals(tabKey, CalibCoordOperatorEditorViewModel.BasicTabKey, System.StringComparison.Ordinal);
            bool showPoints = string.Equals(tabKey, CalibCoordOperatorEditorViewModel.PointsTabKey, System.StringComparison.Ordinal);
            bool showAdvanced = string.Equals(tabKey, CalibCoordOperatorEditorViewModel.AdvancedTabKey, System.StringComparison.Ordinal);
            if (!showBasic && !showPoints && !showAdvanced)
            {
                showBasic = true;
            }

            BasicScroll.Visibility = showBasic ? Visibility.Visible : Visibility.Collapsed;
            PointsScroll.Visibility = showPoints ? Visibility.Visible : Visibility.Collapsed;
            AdvancedScroll.Visibility = showAdvanced ? Visibility.Visible : Visibility.Collapsed;
        }

        private static bool FocusControl(FrameworkElement element)
        {
            if (element == null || element.Visibility != Visibility.Visible)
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
