using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>
    /// Veyora 纯 WPF 弹窗基座（替代全部 WinForms MessageBox 与 FormBase）：
    /// 支持 Esc 取消、Enter 默认确认、统一标题栏与底部操作区、继承宿主主题作用域、CenterOwner，
    /// 窗口关闭时自动清空事件订阅。模板位于 Themes/Controls/VeyoraDialog.xaml。
    /// </summary>
    public class VeyoraDialogWindow : Window
    {
        /// <summary>确认命令（模板底部主按钮绑定）。</summary>
        public static readonly RoutedCommand ConfirmDialogCommand = new RoutedCommand(
            nameof(ConfirmDialogCommand),
            typeof(VeyoraDialogWindow));

        /// <summary>取消命令（模板底部次按钮绑定）。</summary>
        public static readonly RoutedCommand CancelDialogCommand = new RoutedCommand(
            nameof(CancelDialogCommand),
            typeof(VeyoraDialogWindow));

        /// <summary>是否显示标题栏。</summary>
        public static readonly DependencyProperty ShowHeaderProperty = DependencyProperty.Register(
            nameof(ShowHeader),
            typeof(bool),
            typeof(VeyoraDialogWindow),
            new PropertyMetadata(true));

        /// <summary>是否显示底部操作区。</summary>
        public static readonly DependencyProperty ShowFooterProperty = DependencyProperty.Register(
            nameof(ShowFooter),
            typeof(bool),
            typeof(VeyoraDialogWindow),
            new PropertyMetadata(true));

        /// <summary>确认按钮文本，默认 "确定"。</summary>
        public static readonly DependencyProperty ConfirmTextProperty = DependencyProperty.Register(
            nameof(ConfirmText),
            typeof(string),
            typeof(VeyoraDialogWindow),
            new PropertyMetadata("确定"));

        /// <summary>取消按钮文本，默认 "取消"。</summary>
        public static readonly DependencyProperty CancelTextProperty = DependencyProperty.Register(
            nameof(CancelText),
            typeof(string),
            typeof(VeyoraDialogWindow),
            new PropertyMetadata("取消"));

        /// <summary>是否显示取消按钮。</summary>
        public static readonly DependencyProperty ShowCancelButtonProperty = DependencyProperty.Register(
            nameof(ShowCancelButton),
            typeof(bool),
            typeof(VeyoraDialogWindow),
            new PropertyMetadata(true));

        /// <summary>是否允许 Enter 触发确认，默认 true。</summary>
        public static readonly DependencyProperty ConfirmOnEnterProperty = DependencyProperty.Register(
            nameof(ConfirmOnEnter),
            typeof(bool),
            typeof(VeyoraDialogWindow),
            new PropertyMetadata(true));

        /// <summary>是否允许 Esc 触发取消，默认 true。</summary>
        public static readonly DependencyProperty CancelOnEscapeProperty = DependencyProperty.Register(
            nameof(CancelOnEscape),
            typeof(bool),
            typeof(VeyoraDialogWindow),
            new PropertyMetadata(true));

        /// <summary>底部操作区左侧附加内容。</summary>
        public static readonly DependencyProperty FooterContentProperty = DependencyProperty.Register(
            nameof(FooterContent),
            typeof(object),
            typeof(VeyoraDialogWindow),
            new PropertyMetadata(null));

        private FrameworkElement _titleBarElement;

        static VeyoraDialogWindow()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(VeyoraDialogWindow),
                new FrameworkPropertyMetadata(typeof(VeyoraDialogWindow)));
        }

        /// <summary>初始化弹窗基座默认窗口属性与命令绑定。</summary>
        public VeyoraDialogWindow()
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            SnapsToDevicePixels = true;

            CommandBindings.Add(new CommandBinding(ConfirmDialogCommand, OnConfirmExecuted, OnConfirmCanExecute));
            CommandBindings.Add(new CommandBinding(CancelDialogCommand, OnCancelExecuted, OnCancelCanExecute));
        }

        /// <summary>用户确认（点击确认、Enter 或调用 <see cref="Confirm"/>）后触发。</summary>
        public event EventHandler Confirmed;

        /// <summary>用户取消（点击取消、Esc 或调用 <see cref="Cancel"/>）后触发。</summary>
        public event EventHandler Cancelled;

        /// <summary>是否显示标题栏。</summary>
        public bool ShowHeader
        {
            get { return (bool)GetValue(ShowHeaderProperty); }
            set { SetValue(ShowHeaderProperty, value); }
        }

        /// <summary>是否显示底部操作区。</summary>
        public bool ShowFooter
        {
            get { return (bool)GetValue(ShowFooterProperty); }
            set { SetValue(ShowFooterProperty, value); }
        }

        /// <summary>确认按钮文本。</summary>
        public string ConfirmText
        {
            get { return (string)GetValue(ConfirmTextProperty); }
            set { SetValue(ConfirmTextProperty, value); }
        }

        /// <summary>取消按钮文本。</summary>
        public string CancelText
        {
            get { return (string)GetValue(CancelTextProperty); }
            set { SetValue(CancelTextProperty, value); }
        }

        /// <summary>是否显示取消按钮。</summary>
        public bool ShowCancelButton
        {
            get { return (bool)GetValue(ShowCancelButtonProperty); }
            set { SetValue(ShowCancelButtonProperty, value); }
        }

        /// <summary>是否允许 Enter 触发确认。</summary>
        public bool ConfirmOnEnter
        {
            get { return (bool)GetValue(ConfirmOnEnterProperty); }
            set { SetValue(ConfirmOnEnterProperty, value); }
        }

        /// <summary>是否允许 Esc 触发取消。</summary>
        public bool CancelOnEscape
        {
            get { return (bool)GetValue(CancelOnEscapeProperty); }
            set { SetValue(CancelOnEscapeProperty, value); }
        }

        /// <summary>底部操作区左侧附加内容。</summary>
        public object FooterContent
        {
            get { return GetValue(FooterContentProperty); }
            set { SetValue(FooterContentProperty, value); }
        }

        /// <summary>触发确认：先通知订阅者，再按模态 / 非模态方式关闭窗口。</summary>
        public void Confirm()
        {
            EventHandler handler = Confirmed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }

            CloseWithResult(true);
        }

        /// <summary>触发取消：先通知订阅者，再按模态 / 非模态方式关闭窗口。</summary>
        public void Cancel()
        {
            EventHandler handler = Cancelled;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }

            CloseWithResult(false);
        }

        /// <inheritdoc />
        public override void OnApplyTemplate()
        {
            DetachTitleBarHandler();
            base.OnApplyTemplate();
            _titleBarElement = GetTemplateChild("PART_TitleBar") as FrameworkElement;
            if (_titleBarElement != null)
            {
                _titleBarElement.MouseLeftButtonDown += OnTitleBarMouseLeftButtonDown;
            }
        }

        /// <inheritdoc />
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            InheritOwnerTheme();
        }

        /// <inheritdoc />
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && CancelOnEscape)
            {
                e.Handled = true;
                Cancel();
                return;
            }

            if (e.Key == Key.Enter && ConfirmOnEnter)
            {
                // 焦点在按钮（尤其是取消按钮）上时，Enter 必须交给按钮自身执行其命令，
                // 否则预览阶段抢先确认会导致按取消按钮却触发确认。
                object source = e.OriginalSource ?? Keyboard.FocusedElement;
                if (!IsTextInputAcceptingEnter(source) && !IsButtonElement(source))
                {
                    e.Handled = true;
                    Confirm();
                    return;
                }
            }

            base.OnPreviewKeyDown(e);
        }

        /// <inheritdoc />
        protected override void OnClosed(EventArgs e)
        {
            // 关闭后自动释放事件订阅，避免外部窗体持有弹窗委托造成泄漏。
            DetachTitleBarHandler();
            Confirmed = null;
            Cancelled = null;
            base.OnClosed(e);
        }

        private static bool IsTextInputAcceptingEnter(object source)
        {
            TextBoxBase textBox = source as TextBoxBase;
            if (textBox != null && textBox.AcceptsReturn)
            {
                return true;
            }

            ComboBox comboBox = source as ComboBox;
            return comboBox != null && comboBox.IsDropDownOpen;
        }

        private static bool IsButtonElement(object source)
        {
            DependencyObject current = source as DependencyObject;
            while (current != null)
            {
                if (current is ButtonBase)
                {
                    return true;
                }

                Visual visual = current as Visual;
                current = visual != null
                    ? VisualTreeHelper.GetParent(visual)
                    : LogicalTreeHelper.GetParent(current);
            }

            return false;
        }

        private void InheritOwnerTheme()
        {
            FrameworkElement owner = Owner as FrameworkElement;
            if (owner == null)
            {
                return;
            }

            VeyoraThemeMode mode;
            if (ThemeManager.TryGetAppliedTheme(Resources, out mode))
            {
                return;
            }

            if (ThemeManager.TryGetAppliedTheme(owner.Resources, out mode))
            {
                ThemeManager.ApplyTo(Resources, mode);
            }
        }

        private void DetachTitleBarHandler()
        {
            if (_titleBarElement != null)
            {
                _titleBarElement.MouseLeftButtonDown -= OnTitleBarMouseLeftButtonDown;
                _titleBarElement = null;
            }
        }

        private void OnTitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed || e.ClickCount > 1)
            {
                return;
            }

            try
            {
                DragMove();
            }
            catch (InvalidOperationException ex)
            {
                // 鼠标已松开或窗口尚未显示时 DragMove 会抛 InvalidOperationException：显式记录后放弃本次拖拽。
                Trace.TraceWarning("VeyoraDialogWindow.DragMove 已跳过：" + ex.Message);
            }
        }

        private void OnConfirmExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            Confirm();
        }

        private void OnConfirmCanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = true;
            e.Handled = true;
        }

        private void OnCancelExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            Cancel();
        }

        private void OnCancelCanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = true;
            e.Handled = true;
        }

        private void CloseWithResult(bool result)
        {
            if (ComponentDispatcher.IsThreadModal)
            {
                try
                {
                    DialogResult = result;
                    return;
                }
                catch (InvalidOperationException ex)
                {
                    // 非 ShowDialog 模态循环时 DialogResult 不可写：显式记录并降级为 Close 收尾。
                    Trace.TraceWarning("VeyoraDialogWindow.DialogResult 不可写，降级为 Close：" + ex.Message);
                }
            }

            Close();
        }
    }
}
