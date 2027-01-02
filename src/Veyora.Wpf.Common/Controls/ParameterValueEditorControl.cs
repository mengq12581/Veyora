using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Veyora.Wpf.Common.Models;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>
    /// 参数值双态编辑控件（落地 TBD-03）：直接值（<see cref="ParameterValueMode.Literal"/>）↔ 引用链接（<see cref="ParameterValueMode.Link"/>）。
    /// <para>
    /// 契约要点：
    /// 1. 由独立链接图标按钮（<see cref="ToggleModeCommand"/>）显式切换双态，不靠文本猜测；
    /// 2. <see cref="LiteralText"/> 与 <see cref="LinkExpression"/> 各自保留槽位缓存，切换只改变当前生效模式，反复切换不丢手填数值；
    /// 3. 打开链接选择器点取消或按 Esc 时保持原模式与原表达式不变（零副作用）；
    /// 4. 只读模式（<see cref="IsReadOnly"/>）禁用直接值编辑与模式切换、链接选择与清除。
    /// 模板位于 Themes/Controls/ParameterValueEditor.xaml。
    /// </para>
    /// </summary>
    public class ParameterValueEditorControl : Control
    {
        /// <summary>直接值模式下模式切换按钮的提示文本。</summary>
        public const string LiteralModeToggleToolTip = "当前为直接值，点击切换为引用链接";

        /// <summary>引用链接模式下模式切换按钮的提示文本。</summary>
        public const string LinkModeToggleToolTip = "当前为引用链接，点击切换为直接值";

        /// <summary>链接为空时的类型标签文本。</summary>
        public const string NoSelectionTypeText = "未选择";

        /// <summary>表达式找不到匹配候选时的类型标签文本。</summary>
        public const string UnknownTypeText = "未知类型";

        /// <summary>悬空引用提示文本。</summary>
        public const string DanglingReferenceText = "悬空引用";

        private static readonly DependencyPropertyKey LinkDisplayTextPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(LinkDisplayText),
            typeof(string),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(string.Empty));

        private static readonly DependencyPropertyKey LinkTypeTextPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(LinkTypeText),
            typeof(string),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(NoSelectionTypeText));

        private static readonly DependencyPropertyKey IsDanglingLinkPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsDanglingLink),
            typeof(bool),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(false));

        private static readonly DependencyPropertyKey ToggleToolTipPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(ToggleToolTip),
            typeof(string),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(LiteralModeToggleToolTip));

        /// <summary>当前生效模式（双向绑定，默认直接值）。</summary>
        public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
            nameof(Mode),
            typeof(ParameterValueMode),
            typeof(ParameterValueEditorControl),
            new FrameworkPropertyMetadata(
                ParameterValueMode.Literal,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnModeChanged));

        /// <summary>直接值槽位文本（双向绑定）；切到链接模式后该槽位缓存保持不变。</summary>
        public static readonly DependencyProperty LiteralTextProperty = DependencyProperty.Register(
            nameof(LiteralText),
            typeof(string),
            typeof(ParameterValueEditorControl),
            new FrameworkPropertyMetadata(
                string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        /// <summary>引用链接槽位表达式（双向绑定，如 "@n_0001:Image" / "$Threshold"）；切回直接值后该槽位缓存保持不变。</summary>
        public static readonly DependencyProperty LinkExpressionProperty = DependencyProperty.Register(
            nameof(LinkExpression),
            typeof(string),
            typeof(ParameterValueEditorControl),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnLinkSourceChanged));

        /// <summary>工程单位显示文本（如 "px" / "us"）；无单位为空串。</summary>
        public static readonly DependencyProperty UnitTextProperty = DependencyProperty.Register(
            nameof(UnitText),
            typeof(string),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(string.Empty));

        /// <summary>可选链接候选项集合（转发给链接选择弹窗与友好标签解析）。</summary>
        public static readonly DependencyProperty CandidatesProperty = DependencyProperty.Register(
            nameof(Candidates),
            typeof(IEnumerable<DataLinkCandidate>),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(null, OnLinkSourceChanged));

        /// <summary>期望的强类型值种类集合（转发给链接选择弹窗做类型过滤）。</summary>
        public static readonly DependencyProperty ExpectedKindsProperty = DependencyProperty.Register(
            nameof(ExpectedKinds),
            typeof(IReadOnlyCollection<DataLinkValueKind>),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(null));

        /// <summary>是否只读：禁用编辑、模式切换与链接选择/清除。</summary>
        public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
            nameof(IsReadOnly),
            typeof(bool),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(false, OnIsReadOnlyChanged));

        /// <summary>校验错误文案。</summary>
        public static readonly DependencyProperty ValidationMessageProperty = DependencyProperty.Register(
            nameof(ValidationMessage),
            typeof(string),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(string.Empty));

        /// <summary>是否存在校验错误；为 true 时显示 <see cref="ValidationMessage"/> 并标红输入边框。</summary>
        public static readonly DependencyProperty HasValidationErrorProperty = DependencyProperty.Register(
            nameof(HasValidationError),
            typeof(bool),
            typeof(ParameterValueEditorControl),
            new PropertyMetadata(false));

        /// <summary>链接展示文本（只读计算属性）：@节点ID:端口 且有匹配候选时显示“友好名 (表达式)”。</summary>
        public static readonly DependencyProperty LinkDisplayTextProperty = LinkDisplayTextPropertyKey.DependencyProperty;

        /// <summary>链接类型标签文本（只读计算属性）：未选择 / 未知类型 / 类型名 (单位)。</summary>
        public static readonly DependencyProperty LinkTypeTextProperty = LinkTypeTextPropertyKey.DependencyProperty;

        /// <summary>当前链接表达式是否为找不到匹配候选的悬空引用（只读计算属性）。</summary>
        public static readonly DependencyProperty IsDanglingLinkProperty = IsDanglingLinkPropertyKey.DependencyProperty;

        /// <summary>模式切换按钮提示文本（只读计算属性）。</summary>
        public static readonly DependencyProperty ToggleToolTipProperty = ToggleToolTipPropertyKey.DependencyProperty;

        private readonly RelayCommand _toggleModeCommand;
        private readonly RelayCommand _pickLinkCommand;
        private readonly RelayCommand _clearLinkCommand;

        static ParameterValueEditorControl()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(ParameterValueEditorControl),
                new FrameworkPropertyMetadata(typeof(ParameterValueEditorControl)));
        }

        /// <summary>初始化双态编辑控件与命令。</summary>
        public ParameterValueEditorControl()
        {
            _toggleModeCommand = new RelayCommand(ExecuteToggleMode, CanToggleMode);
            _pickLinkCommand = new RelayCommand(ExecutePickLink, CanPickLink);
            _clearLinkCommand = new RelayCommand(ExecuteClearLink, CanClearLink);
        }

        /// <summary>当前生效模式（双向绑定）。</summary>
        public ParameterValueMode Mode
        {
            get { return (ParameterValueMode)GetValue(ModeProperty); }
            set { SetValue(ModeProperty, value); }
        }

        /// <summary>直接值槽位文本（双向绑定）。</summary>
        public string LiteralText
        {
            get { return (string)GetValue(LiteralTextProperty); }
            set { SetValue(LiteralTextProperty, value); }
        }

        /// <summary>引用链接槽位表达式（双向绑定）。</summary>
        public string LinkExpression
        {
            get { return (string)GetValue(LinkExpressionProperty); }
            set { SetValue(LinkExpressionProperty, value); }
        }

        /// <summary>工程单位显示文本。</summary>
        public string UnitText
        {
            get { return (string)GetValue(UnitTextProperty); }
            set { SetValue(UnitTextProperty, value); }
        }

        /// <summary>可选链接候选项集合。</summary>
        public IEnumerable<DataLinkCandidate> Candidates
        {
            get { return (IEnumerable<DataLinkCandidate>)GetValue(CandidatesProperty); }
            set { SetValue(CandidatesProperty, value); }
        }

        /// <summary>期望的强类型值种类集合。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedKinds
        {
            get { return (IReadOnlyCollection<DataLinkValueKind>)GetValue(ExpectedKindsProperty); }
            set { SetValue(ExpectedKindsProperty, value); }
        }

        /// <summary>是否只读。</summary>
        public bool IsReadOnly
        {
            get { return (bool)GetValue(IsReadOnlyProperty); }
            set { SetValue(IsReadOnlyProperty, value); }
        }

        /// <summary>校验错误文案。</summary>
        public string ValidationMessage
        {
            get { return (string)GetValue(ValidationMessageProperty); }
            set { SetValue(ValidationMessageProperty, value); }
        }

        /// <summary>是否存在校验错误。</summary>
        public bool HasValidationError
        {
            get { return (bool)GetValue(HasValidationErrorProperty); }
            set { SetValue(HasValidationErrorProperty, value); }
        }

        /// <summary>链接展示文本（只读计算属性）。</summary>
        public string LinkDisplayText
        {
            get { return (string)GetValue(LinkDisplayTextProperty); }
        }

        /// <summary>链接类型标签文本（只读计算属性）。</summary>
        public string LinkTypeText
        {
            get { return (string)GetValue(LinkTypeTextProperty); }
        }

        /// <summary>当前链接表达式是否为悬空引用（只读计算属性）。</summary>
        public bool IsDanglingLink
        {
            get { return (bool)GetValue(IsDanglingLinkProperty); }
        }

        /// <summary>模式切换按钮提示文本（只读计算属性）。</summary>
        public string ToggleToolTip
        {
            get { return (string)GetValue(ToggleToolTipProperty); }
        }

        /// <summary>切换 Literal ↔ Link 模式命令（只读时不可用）。</summary>
        public ICommand ToggleModeCommand
        {
            get { return _toggleModeCommand; }
        }

        /// <summary>打开链接选择弹窗命令（只读时不可用）。</summary>
        public ICommand PickLinkCommand
        {
            get { return _pickLinkCommand; }
        }

        /// <summary>清除当前链接表达式命令（无链接或只读时不可用）。</summary>
        public ICommand ClearLinkCommand
        {
            get { return _clearLinkCommand; }
        }

        /// <summary>
        /// 打开链接选择弹窗并返回选中表达式；取消或关闭返回 null（零副作用）。
        /// 默认创建 <see cref="DataLinkPickerDialog"/> 并模态弹出；测试可重写本方法以模拟选择结果而不启动消息循环。
        /// </summary>
        protected virtual string ShowLinkPickerDialog()
        {
            DataLinkPickerDialog dialog = new DataLinkPickerDialog(Candidates, ExpectedKinds, LinkExpression);
            Window owner = Window.GetWindow(this);
            if (owner != null)
            {
                dialog.Owner = owner;
            }

            bool? result = dialog.ShowDialog();
            return result == true ? dialog.ResultExpression : null;
        }

        private static void OnModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ParameterValueEditorControl control = (ParameterValueEditorControl)d;
            // 切换模式只改变生效槽位，LiteralText 与 LinkExpression 双槽缓存均保留，反复切换不丢手填数值。
            control.SetValue(
                ToggleToolTipPropertyKey,
                control.Mode == ParameterValueMode.Link ? LinkModeToggleToolTip : LiteralModeToggleToolTip);
        }

        private static void OnLinkSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ParameterValueEditorControl control = (ParameterValueEditorControl)d;
            control.UpdateLinkPresentation();
        }

        private static void OnIsReadOnlyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ParameterValueEditorControl control = (ParameterValueEditorControl)d;
            control.NotifyCommandsCanExecuteChanged();
        }

        private bool CanToggleMode()
        {
            return !IsReadOnly;
        }

        private void ExecuteToggleMode()
        {
            if (!CanToggleMode())
            {
                // 只读保护：即使命令被绕过 CanExecute 直接调用，也绝不切换模式。
                return;
            }

            ParameterValueMode next = Mode == ParameterValueMode.Literal ? ParameterValueMode.Link : ParameterValueMode.Literal;
            SetCurrentValue(ModeProperty, next);
        }

        private bool CanPickLink()
        {
            return !IsReadOnly;
        }

        private void ExecutePickLink()
        {
            if (!CanPickLink())
            {
                return;
            }

            string selected = ShowLinkPickerDialog();
            if (string.IsNullOrWhiteSpace(selected))
            {
                // 取消 / Esc：保持原模式与原表达式不变，双槽缓存亦不受影响（零副作用）。
                return;
            }

            SetCurrentValue(LinkExpressionProperty, selected.Trim());
            if (Mode != ParameterValueMode.Link)
            {
                SetCurrentValue(ModeProperty, ParameterValueMode.Link);
            }
        }

        private bool CanClearLink()
        {
            return !IsReadOnly && !string.IsNullOrWhiteSpace(LinkExpression);
        }

        private void ExecuteClearLink()
        {
            if (!CanClearLink())
            {
                return;
            }

            SetCurrentValue(LinkExpressionProperty, null);
        }

        private void UpdateLinkPresentation()
        {
            string expression = LinkExpression;
            bool hasExpression = !string.IsNullOrWhiteSpace(expression);
            DataLinkCandidate candidate = DataLinkCandidate.ResolveByExpression(Candidates, expression);
            SetValue(
                LinkDisplayTextPropertyKey,
                hasExpression ? DataLinkCandidate.FormatDisplayText(expression, candidate) : string.Empty);
            SetValue(IsDanglingLinkPropertyKey, hasExpression && candidate == null);
            if (candidate == null)
            {
                SetValue(LinkTypeTextPropertyKey, hasExpression ? UnknownTypeText : NoSelectionTypeText);
            }
            else
            {
                string typeText = string.IsNullOrEmpty(candidate.Unit)
                    ? candidate.TypeDisplayName
                    : candidate.TypeDisplayName + " (" + candidate.Unit + ")";
                SetValue(LinkTypeTextPropertyKey, typeText);
            }

            _clearLinkCommand.NotifyCanExecuteChanged();
        }

        private void NotifyCommandsCanExecuteChanged()
        {
            _toggleModeCommand.NotifyCanExecuteChanged();
            _pickLinkCommand.NotifyCanExecuteChanged();
            _clearLinkCommand.NotifyCanExecuteChanged();
        }
    }
}
