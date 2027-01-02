using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

using Veyora.Wpf.Common.Controls;

namespace Veyora.Studio.Wpf.Editors.DataCompute
{
    /// <summary>
    /// 数据计算参数编辑器视图：单实例承载 basic 页签的可见内容。
    /// 页签切换由宿主 <c>OperatorEditorHostControl</c> 负责，本视图只负责绑定视图模型、同步公式光标位置、错误态呈现与字段聚焦。
    /// </summary>
    public partial class DataComputeOperatorEditorView : UserControl
    {
        /// <summary>初始化视图（设计时 / XAML 解析用无参构造）。</summary>
        public DataComputeOperatorEditorView()
        {
            InitializeComponent();
        }

        /// <summary>本视图实例承载的页签键（固定为 "basic"）。</summary>
        internal string TabKey { get; private set; } = DataComputeOperatorEditorViewModel.BasicTabKey;

        /// <summary>绑定视图模型并定位到 basic 页签。</summary>
        internal void Initialize(DataComputeOperatorEditorViewModel viewModel)
        {
            if (viewModel == null)
            {
                throw new ArgumentNullException(nameof(viewModel));
            }

            TabKey = DataComputeOperatorEditorViewModel.BasicTabKey;
            DataContext = viewModel;
            BasicPage.Visibility = Visibility.Visible;
        }

        /// <summary>把字段校验错误应用到当前可见页签的参数行。</summary>
        internal void ApplyValidation(IReadOnlyDictionary<string, string> errors)
        {
            ApplyValidationToRows(BasicPage, errors);
        }

        /// <summary>在当前可见页签内按字段键查找参数行并尝试聚焦。</summary>
        internal bool TryFocusField(string fieldKey)
        {
            return ParameterFieldRow.TryFocusField(BasicPage, fieldKey);
        }

        private void OnExpressionSelectionChanged(object sender, RoutedEventArgs e)
        {
            var viewModel = DataContext as DataComputeOperatorEditorViewModel;
            if (viewModel == null)
            {
                return;
            }

            // 把文本框当前光标位置同步给视图模型，供“插入端口/变量”在光标处插入。
            viewModel.InsertionIndex = ExpressionBox.CaretIndex;
        }

        private static void ApplyValidationToRows(DependencyObject root, IReadOnlyDictionary<string, string> errors)
        {
            if (root == null)
            {
                return;
            }

            List<ParameterFieldRow> rows = CollectRows(root);
            for (int i = 0; i < rows.Count; i++)
            {
                ParameterFieldRow row = rows[i];
                string message = null;
                bool hasError = errors != null
                    && !string.IsNullOrEmpty(row.FieldKey)
                    && errors.TryGetValue(row.FieldKey, out message)
                    && !string.IsNullOrEmpty(message);
                row.HasError = hasError;
                row.ValidationMessage = hasError ? message : string.Empty;
            }
        }

        private static List<ParameterFieldRow> CollectRows(DependencyObject root)
        {
            var rows = new List<ParameterFieldRow>();
            var visited = new HashSet<DependencyObject>();
            var pending = new Queue<DependencyObject>();
            pending.Enqueue(root);
            while (pending.Count > 0)
            {
                DependencyObject current = pending.Dequeue();
                if (current == null || !visited.Add(current))
                {
                    continue;
                }

                ParameterFieldRow row = current as ParameterFieldRow;
                if (row != null)
                {
                    rows.Add(row);
                    continue;
                }

                foreach (object child in LogicalTreeHelper.GetChildren(current))
                {
                    DependencyObject childObject = child as DependencyObject;
                    if (childObject != null)
                    {
                        pending.Enqueue(childObject);
                    }
                }

                if (current is Visual || current is Visual3D)
                {
                    int count = VisualTreeHelper.GetChildrenCount(current);
                    for (int i = 0; i < count; i++)
                    {
                        DependencyObject childObject = VisualTreeHelper.GetChild(current, i);
                        if (childObject != null)
                        {
                            pending.Enqueue(childObject);
                        }
                    }
                }
            }

            return rows;
        }
    }
}
