using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Veyora.Wpf.Common.Controls;

namespace Veyora.Studio.Wpf.Editors.BuildPp
{
    /// <summary>
    /// 点点构建参数编辑器视图：仅呈现 basic（输入坐标与试算摘要）面板；
    /// Code-behind 仅负责页签面板显隐与首错字段聚焦适配，不承载业务逻辑。
    /// </summary>
    public partial class BuildPpOperatorEditorView : UserControl
    {
        /// <summary>当前呈现的页签键（basic）。</summary>
        public static readonly DependencyProperty TabKeyProperty = DependencyProperty.Register(
            nameof(TabKey),
            typeof(string),
            typeof(BuildPpOperatorEditorView),
            new PropertyMetadata("basic", OnTabKeyChanged));

        /// <summary>初始化视图。</summary>
        public BuildPpOperatorEditorView()
        {
            InitializeComponent();
            UpdatePanelVisibility();
        }

        /// <summary>当前呈现的页签键（basic）。</summary>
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
                case "mPointX1":
                    return FocusControl(PointX1Editor);
                case "mPointY1":
                    return FocusControl(PointY1Editor);
                case "mPointX2":
                    return FocusControl(PointX2Editor);
                case "mPointY2":
                    return FocusControl(PointY2Editor);
                default:
                    return false;
            }
        }

        private static void OnTabKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var view = d as BuildPpOperatorEditorView;
            if (view != null)
            {
                view.UpdatePanelVisibility();
            }
        }

        private void UpdatePanelVisibility()
        {
            if (BasicPage == null)
            {
                return;
            }

            bool showBasic = string.Equals(TabKey, BuildPpOperatorEditorViewModel.BasicTabKey, StringComparison.Ordinal);
            BasicPage.Visibility = showBasic ? Visibility.Visible : Visibility.Collapsed;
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
