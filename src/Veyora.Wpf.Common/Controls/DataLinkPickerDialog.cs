using System;
using System.Collections.Generic;
using System.Windows;
using Veyora.Wpf.Common.Models;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>
    /// 强类型数据链接选择对话框：基于 <see cref="VeyoraDialogWindow"/>，内嵌 <see cref="DataLinkPickerControl"/>。
    /// 点击取消或按 Esc 时 <see cref="ResultExpression"/> 为 null 且不改动调用方原始值（取消零副作用）；
    /// 候选列表展示可达性徽章（条件分支 / 自身输出 / 不可达），不可达项灰显不可选且确认时拒绝返回。
    /// </summary>
    public class DataLinkPickerDialog : VeyoraDialogWindow
    {
        /// <summary>默认对话框标题。</summary>
        public const string DefaultTitle = "选择数据链接";

        private readonly DataLinkPickerControl _picker;

        /// <summary>创建空参数对话框（供 XAML 或测试使用）。</summary>
        public DataLinkPickerDialog()
            : this(null, null, null)
        {
        }

        /// <summary>创建数据链接选择对话框。</summary>
        public DataLinkPickerDialog(
            IEnumerable<DataLinkCandidate> candidates,
            IReadOnlyCollection<DataLinkValueKind> expectedKinds,
            string initialExpression = null)
        {
            Title = DefaultTitle;
            Width = 780.0;
            Height = 560.0;
            MinWidth = 560.0;
            MinHeight = 420.0;
            ConfirmText = "确定";
            CancelText = "取消";
            InitialExpression = initialExpression;
            ResultExpression = null;

            _picker = new DataLinkPickerControl();
            if (candidates != null)
            {
                _picker.Candidates = candidates;
            }

            if (expectedKinds != null)
            {
                _picker.ExpectedKinds = expectedKinds;
            }

            if (!string.IsNullOrEmpty(initialExpression))
            {
                _picker.SelectedExpression = initialExpression;
            }

            _picker.CandidateActivated += OnPickerCandidateActivated;
            Content = _picker;

            Confirmed += OnDialogConfirmed;
            Cancelled += OnDialogCancelled;
        }

        /// <summary>内嵌的数据链接选择控件。</summary>
        public DataLinkPickerControl Picker
        {
            get { return _picker; }
        }

        /// <summary>打开对话框时传入的原始表达式（用于对照取消零副作用）。</summary>
        public string InitialExpression { get; private set; }

        /// <summary>确认后返回的新表达式；取消时为 null。</summary>
        public string ResultExpression { get; private set; }

        /// <summary>候选项集合（转发至内嵌选择控件）。</summary>
        public IEnumerable<DataLinkCandidate> Candidates
        {
            get { return _picker.Candidates; }
            set { _picker.Candidates = value; }
        }

        /// <summary>期望类型集合（转发至内嵌选择控件）。</summary>
        public IReadOnlyCollection<DataLinkValueKind> ExpectedKinds
        {
            get { return _picker.ExpectedKinds; }
            set { _picker.ExpectedKinds = value; }
        }

        /// <summary>是否显示不兼容端口（转发至内嵌选择控件）。</summary>
        public bool ShowIncompatible
        {
            get { return _picker.ShowIncompatible; }
            set { _picker.ShowIncompatible = value; }
        }

        /// <summary>当前选中表达式（转发至内嵌选择控件）。</summary>
        public string SelectedExpression
        {
            get { return _picker.SelectedExpression; }
            set { _picker.SelectedExpression = value; }
        }

        /// <summary>模态弹出选择器；取消返回 null，确认返回选中的标准表达式。</summary>
        public static string ShowPicker(
            Window owner,
            IEnumerable<DataLinkCandidate> candidates,
            IReadOnlyCollection<DataLinkValueKind> expectedKinds,
            string initialExpression = null)
        {
            DataLinkPickerDialog dialog = new DataLinkPickerDialog(candidates, expectedKinds, initialExpression);
            if (owner != null)
            {
                dialog.Owner = owner;
            }

            bool? result = dialog.ShowDialog();
            return result == true ? dialog.ResultExpression : null;
        }

        /// <inheritdoc />
        protected override void OnClosed(EventArgs e)
        {
            DetachPickerEvents();
            base.OnClosed(e);
        }

        private void DetachPickerEvents()
        {
            if (_picker != null)
            {
                _picker.CandidateActivated -= OnPickerCandidateActivated;
            }
        }

        private void OnDialogConfirmed(object sender, EventArgs e)
        {
            DetachPickerEvents();
            // 确认前再次校验候选项仍存在、类型兼容且可达，绝不返回失效、不兼容或不可达链接。
            DataLinkCandidate candidate = _picker.SelectedCandidate;
            string expression = _picker.SelectedExpression;
            bool valid = candidate != null
                && candidate.Reachability != DataLinkReachability.Unreachable
                && _picker.IsSelectableCandidate(candidate)
                && !string.IsNullOrWhiteSpace(expression)
                && string.Equals(candidate.Expression, expression.Trim(), StringComparison.Ordinal);
            ResultExpression = valid ? candidate.Expression : null;
        }

        private void OnDialogCancelled(object sender, EventArgs e)
        {
            DetachPickerEvents();
            // 取消必须零副作用：不采纳选择控件中的临时选择。
            ResultExpression = null;
        }

        private void OnPickerCandidateActivated(object sender, DataLinkCandidate candidate)
        {
            Confirm();
        }
    }
}
