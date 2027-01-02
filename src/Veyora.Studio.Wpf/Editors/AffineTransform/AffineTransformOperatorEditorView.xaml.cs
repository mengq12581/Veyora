using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Veyora.Wpf.Common.Controls;

namespace Veyora.Studio.Wpf.Editors.AffineTransform
{
    /// <summary>
    /// 仿射变换参数编辑器视图：同一视图按 <see cref="TabKey"/> 切换呈现 transform（变换模式与单位）或 point（待变换点与试算摘要）面板；
    /// Code-behind 仅负责页签面板显隐与首错字段聚焦适配，不承载业务逻辑。
    /// </summary>
    public partial class AffineTransformOperatorEditorView : UserControl
    {
        /// <summary>当前呈现的页签键（transform / point）。</summary>
        public static readonly DependencyProperty TabKeyProperty = DependencyProperty.Register(
            nameof(TabKey),
            typeof(string),
            typeof(AffineTransformOperatorEditorView),
            new PropertyMetadata("transform", OnTabKeyChanged));

        /// <summary>初始化视图。</summary>
        public AffineTransformOperatorEditorView()
        {
            InitializeComponent();
            UpdatePanelVisibility();
        }

        /// <summary>当前呈现的页签键（transform / point）。</summary>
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

            bool transformVisible = TransformPage != null && TransformPage.Visibility == Visibility.Visible;
            bool pointVisible = PointPage != null && PointPage.Visibility == Visibility.Visible;
            bool rigidVisible = transformVisible && RigidSection != null && RigidSection.Visibility == Visibility.Visible;
            bool matrixVisible = transformVisible && MatrixSection != null && MatrixSection.Visibility == Visibility.Visible;

            switch (fieldKey.Trim())
            {
                case "mTransformMode":
                    return transformVisible && FocusControl(TransformModeCombo);
                case "mAngleDisplayUnit":
                    return transformVisible && FocusControl(AngleUnitCombo);
                case "mImages":
                    return transformVisible && FocusControl(ImageLinkBox);
                case "matrix":
                case "mMatrix":
                    return matrixVisible && FocusControl(MatrixM00Box);
                case "mFormX":
                    return rigidVisible && FocusControl(FormXEditor);
                case "mFormY":
                    return rigidVisible && FocusControl(FormYEditor);
                case "mFormR":
                    return rigidVisible && FocusControl(FormREditor);
                case "mToX":
                    return rigidVisible && FocusControl(ToXEditor);
                case "mToY":
                    return rigidVisible && FocusControl(ToYEditor);
                case "mToR":
                    return rigidVisible && FocusControl(ToREditor);
                case "mMapPointX":
                    return pointVisible && FocusControl(MapPointXEditor);
                case "mMapPointY":
                    return pointVisible && FocusControl(MapPointYEditor);
                default:
                    return false;
            }
        }

        private static void OnTabKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var view = d as AffineTransformOperatorEditorView;
            if (view != null)
            {
                view.UpdatePanelVisibility();
            }
        }

        private void UpdatePanelVisibility()
        {
            if (TransformPage == null || PointPage == null)
            {
                return;
            }

            bool showPoint = string.Equals(TabKey, AffineTransformOperatorEditorViewModel.PointTabKey, StringComparison.Ordinal);
            TransformPage.Visibility = showPoint ? Visibility.Collapsed : Visibility.Visible;
            PointPage.Visibility = showPoint ? Visibility.Visible : Visibility.Collapsed;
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
