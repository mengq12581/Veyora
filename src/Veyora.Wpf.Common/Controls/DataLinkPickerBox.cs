using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Veyora.Wpf.Common.Models;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>
    /// 嵌入式数据链接选择框：只读表达式文本框 + 类型标签 + "选择链接…" 按钮 + "清除" 按钮，
    /// 方便 Phase 4 算子参数视图一行 XAML 复用。
    /// </summary>
    public class DataLinkPickerBox : Control
    {
        private static readonly DependencyPropertyKey SelectedTypeTextPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(SelectedTypeText),
            typeof(string),
            typeof(DataLinkPickerBox),
            new PropertyMetadata("未选择"));

        /// <summary>选中候选项的类型标签文本（只读计算属性）。</summary>
        public static readonly DependencyProperty SelectedTypeTextProperty = SelectedTypeTextPropertyKey.DependencyProperty;

        /// <summary>候选项集合依赖属性。</summary>
        public static readonly DependencyProperty CandidatesProperty = DependencyProperty.Register(
            nameof(Candidates),
            typeof(IEnumerable<DataLinkCandidate>),
            typeof(DataLinkPickerBox),
            new PropertyMetadata(null, OnSelectionInputChanged));

        /// <summary>期望类型集合依赖属性。</summary>
        public static readonly DependencyProperty ExpectedKindsProperty = DependencyProperty.Register(
            nameof(ExpectedKinds),
            typeof(IReadOnlyCollection<DataLinkValueKind>),
            typeof(DataLinkPickerBox),
            new PropertyMetadata(null));

        /// <summary>当前选中表达式依赖属性（双向绑定）。</summary>
        public static readonly DependencyProperty SelectedExpressionProperty = DependencyProperty.Register(
            nameof(SelectedExpression),
            typeof(string),
            typeof(DataLinkPickerBox),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSelectionInputChanged));

        /// <summary>是否在弹出选择器中显示不兼容端口。</summary>
        public static readonly DependencyProperty ShowIncompatibleProperty = DependencyProperty.Register(
            nameof(ShowIncompatible),
            typeof(bool),
            typeof(DataLinkPickerBox),
            new PropertyMetadata(false));

        /// <summary>弹出选择器标题。</summary>
        public static readonly DependencyProperty DialogTitleProperty = DependencyProperty.Register(
            nameof(DialogTitle),
            typeof(string),
            typeof(DataLinkPickerBox),
            new PropertyMetadata(DataLinkPickerDialog.DefaultTitle));

        private readonly RelayCommand _pickCommand;
        private readonly RelayCommand _clearCommand;

        static DataLinkPickerBox()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(DataLinkPickerBox),
                new FrameworkPropertyMetadata(typeof(DataLinkPickerBox)));
        }

        /// <summary>初始化选择框与命令。</summary>
        public DataLinkPickerBox()
        {
            _pickCommand = new RelayCommand(ExecutePick);
            _clearCommand = new RelayCommand(ExecuteClear, CanClear);
        }

        /// <summary>候选项集合。</summary>
        public IEnumerable<DataLinkCandidate> Candidates
        {
            get { return (IEnumerable<DataLinkCandidate>)GetValue(CandidatesProperty); }
            set { SetValue(CandidatesProperty, value); }
        }

        /// <summary>期望类型集合。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedKinds
        {
            get { return (IReadOnlyCollection<DataLinkValueKind>)GetValue(ExpectedKindsProperty); }
            set { SetValue(ExpectedKindsProperty, value); }
        }

        /// <summary>当前选中表达式（双向绑定）。</summary>
        public string SelectedExpression
        {
            get { return (string)GetValue(SelectedExpressionProperty); }
            set { SetValue(SelectedExpressionProperty, value); }
        }

        /// <summary>是否在弹出选择器中显示不兼容端口。</summary>
        public bool ShowIncompatible
        {
            get { return (bool)GetValue(ShowIncompatibleProperty); }
            set { SetValue(ShowIncompatibleProperty, value); }
        }

        /// <summary>弹出选择器标题。</summary>
        public string DialogTitle
        {
            get { return (string)GetValue(DialogTitleProperty); }
            set { SetValue(DialogTitleProperty, value); }
        }

        /// <summary>选中表达式对应候选的类型标签文本。</summary>
        public string SelectedTypeText
        {
            get { return (string)GetValue(SelectedTypeTextProperty); }
        }

        /// <summary>打开选择器命令。</summary>
        public ICommand PickCommand
        {
            get { return _pickCommand; }
        }

        /// <summary>清除链接命令。</summary>
        public ICommand ClearCommand
        {
            get { return _clearCommand; }
        }

        /// <summary>解析当前表达式对应的候选项；找不到返回 null。</summary>
        public DataLinkCandidate ResolveSelectedCandidate()
        {
            string expression = SelectedExpression;
            if (string.IsNullOrWhiteSpace(expression))
            {
                return null;
            }

            string trimmed = expression.Trim();
            IEnumerable<DataLinkCandidate> source = Candidates;
            if (source == null)
            {
                return null;
            }

            foreach (DataLinkCandidate candidate in source)
            {
                if (candidate != null && string.Equals(candidate.Expression, trimmed, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// 弹出选择器对话框。默认创建 <see cref="DataLinkPickerDialog"/> 并以当前窗口为 Owner；
        /// 测试可重写本方法以模拟选择结果而不启动模态消息循环。
        /// </summary>
        protected virtual void ShowPickerDialog()
        {
            DataLinkPickerDialog dialog = new DataLinkPickerDialog(Candidates, ExpectedKinds, SelectedExpression);
            dialog.Title = DialogTitle;
            dialog.ShowIncompatible = ShowIncompatible;
            Window owner = Window.GetWindow(this);
            if (owner != null)
            {
                dialog.Owner = owner;
            }

            bool? result = dialog.ShowDialog();
            if (result == true)
            {
                SetCurrentValue(SelectedExpressionProperty, dialog.ResultExpression);
            }
        }

        private static void OnSelectionInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            DataLinkPickerBox box = (DataLinkPickerBox)d;
            box.UpdateSelectedTypeText();
            box._clearCommand.NotifyCanExecuteChanged();
        }

        private bool CanClear()
        {
            return !string.IsNullOrEmpty(SelectedExpression);
        }

        private void ExecutePick()
        {
            ShowPickerDialog();
        }

        private void ExecuteClear()
        {
            SetCurrentValue(SelectedExpressionProperty, null);
        }

        private void UpdateSelectedTypeText()
        {
            DataLinkCandidate candidate = ResolveSelectedCandidate();
            if (candidate == null)
            {
                SetValue(SelectedTypeTextPropertyKey, string.IsNullOrEmpty(SelectedExpression) ? "未选择" : "未知类型");
                return;
            }

            string text = string.IsNullOrEmpty(candidate.Unit)
                ? candidate.TypeDisplayName
                : candidate.TypeDisplayName + " (" + candidate.Unit + ")";
            SetValue(SelectedTypeTextPropertyKey, text);
        }
    }
}
