using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>
    /// 标准单行参数容器：标签（含必填星标）+ 内容区 + 可选单位 + 校验错误文案。
    /// 出错时（<see cref="HasError"/>）显示红框与错误文案，并支持按 <see cref="FieldKey"/> 定位聚焦到首个可编辑内容。
    /// 模板位于 Themes/Controls/ParameterValueEditor.xaml。
    /// </summary>
    public class ParameterFieldRow : ContentControl
    {
        /// <summary>字段标签文本。</summary>
        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
            nameof(Label),
            typeof(string),
            typeof(ParameterFieldRow),
            new PropertyMetadata(string.Empty));

        /// <summary>字段定位键（宿主按该键查找行并聚焦，如 "mMinScore"）。</summary>
        public static readonly DependencyProperty FieldKeyProperty = DependencyProperty.Register(
            nameof(FieldKey),
            typeof(string),
            typeof(ParameterFieldRow),
            new PropertyMetadata(string.Empty));

        /// <summary>是否必填（显示红色星标）。</summary>
        public static readonly DependencyProperty IsRequiredProperty = DependencyProperty.Register(
            nameof(IsRequired),
            typeof(bool),
            typeof(ParameterFieldRow),
            new PropertyMetadata(false));

        /// <summary>行尾单位文本；无单位为空串。</summary>
        public static readonly DependencyProperty UnitTextProperty = DependencyProperty.Register(
            nameof(UnitText),
            typeof(string),
            typeof(ParameterFieldRow),
            new PropertyMetadata(string.Empty));

        /// <summary>校验错误文案。</summary>
        public static readonly DependencyProperty ValidationMessageProperty = DependencyProperty.Register(
            nameof(ValidationMessage),
            typeof(string),
            typeof(ParameterFieldRow),
            new PropertyMetadata(string.Empty));

        /// <summary>是否存在校验错误；为 true 时显示红框与 <see cref="ValidationMessage"/>。</summary>
        public static readonly DependencyProperty HasErrorProperty = DependencyProperty.Register(
            nameof(HasError),
            typeof(bool),
            typeof(ParameterFieldRow),
            new PropertyMetadata(false));

        static ParameterFieldRow()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(ParameterFieldRow),
                new FrameworkPropertyMetadata(typeof(ParameterFieldRow)));
        }

        /// <summary>字段标签文本。</summary>
        public string Label
        {
            get { return (string)GetValue(LabelProperty); }
            set { SetValue(LabelProperty, value); }
        }

        /// <summary>字段定位键。</summary>
        public string FieldKey
        {
            get { return (string)GetValue(FieldKeyProperty); }
            set { SetValue(FieldKeyProperty, value); }
        }

        /// <summary>是否必填。</summary>
        public bool IsRequired
        {
            get { return (bool)GetValue(IsRequiredProperty); }
            set { SetValue(IsRequiredProperty, value); }
        }

        /// <summary>行尾单位文本。</summary>
        public string UnitText
        {
            get { return (string)GetValue(UnitTextProperty); }
            set { SetValue(UnitTextProperty, value); }
        }

        /// <summary>校验错误文案。</summary>
        public string ValidationMessage
        {
            get { return (string)GetValue(ValidationMessageProperty); }
            set { SetValue(ValidationMessageProperty, value); }
        }

        /// <summary>是否存在校验错误。</summary>
        public bool HasError
        {
            get { return (bool)GetValue(HasErrorProperty); }
            set { SetValue(HasErrorProperty, value); }
        }

        /// <summary>
        /// 查找 <see cref="Content"/> 内首个可聚焦内容（优先文本输入类控件）并尝试聚焦，同时写入本行的逻辑焦点域。
        /// 找到可聚焦内容并已尝试聚焦返回 true；内容缺失或无可聚焦元素返回 false。
        /// </summary>
        public bool FocusContent()
        {
            UIElement target = FindFocusableContent();
            if (target == null)
            {
                return false;
            }

            target.Focus();
            Keyboard.Focus(target);
            // 模板可能尚未应用到可视树（离屏 / 无窗口测试），使用本行作为逻辑焦点作用域记录焦点目标。
            DependencyObject scope = GetTemplateChild("PART_Root") as DependencyObject;
            if (scope != null)
            {
                FocusManager.SetFocusedElement(scope, target);
            }

            return true;
        }

        /// <summary>在逻辑树 + 可视树中按 <see cref="FieldKey"/> 精确查找参数行；未找到返回 null。</summary>
        public static ParameterFieldRow FindByFieldKey(DependencyObject root, string fieldKey)
        {
            if (root == null || string.IsNullOrWhiteSpace(fieldKey))
            {
                return null;
            }

            string target = fieldKey.Trim();
            HashSet<DependencyObject> visited = new HashSet<DependencyObject>();
            Queue<DependencyObject> pending = new Queue<DependencyObject>();
            pending.Enqueue(root);
            while (pending.Count > 0)
            {
                DependencyObject current = pending.Dequeue();
                if (current == null || !visited.Add(current))
                {
                    continue;
                }

                ParameterFieldRow row = current as ParameterFieldRow;
                if (row != null && string.Equals(row.FieldKey, target, StringComparison.Ordinal))
                {
                    return row;
                }

                EnqueueChildren(current, pending);
            }

            return null;
        }

        /// <summary>在指定根节点下按 <see cref="FieldKey"/> 查找参数行并聚焦其内容；未找到或无可聚焦内容返回 false。</summary>
        public static bool TryFocusField(DependencyObject root, string fieldKey)
        {
            ParameterFieldRow row = FindByFieldKey(root, fieldKey);
            return row != null && row.FocusContent();
        }

        private static void EnqueueChildren(DependencyObject current, Queue<DependencyObject> pending)
        {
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

        private UIElement FindFocusableContent()
        {
            DependencyObject content = Content as DependencyObject;
            if (content == null)
            {
                return null;
            }

            List<UIElement> candidates = new List<UIElement>();
            CollectFocusable(content, candidates, new HashSet<DependencyObject>());
            foreach (UIElement candidate in candidates)
            {
                if (IsPreferredInput(candidate))
                {
                    return candidate;
                }
            }

            return candidates.Count > 0 ? candidates[0] : null;
        }

        private static void CollectFocusable(DependencyObject current, List<UIElement> results, HashSet<DependencyObject> visited)
        {
            if (current == null || !visited.Add(current))
            {
                return;
            }

            UIElement element = current as UIElement;
            if (element != null && element.Focusable && element.IsEnabled && element.Visibility == Visibility.Visible)
            {
                results.Add(element);
            }

            Control control = current as Control;
            if (control != null)
            {
                // 自绘控件模板尚未激活时先实例化模板，才能检索到内部真实输入控件。
                control.ApplyTemplate();
            }

            foreach (object child in LogicalTreeHelper.GetChildren(current))
            {
                DependencyObject childObject = child as DependencyObject;
                if (childObject != null)
                {
                    CollectFocusable(childObject, results, visited);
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
                        CollectFocusable(childObject, results, visited);
                    }
                }
            }
        }

        private static bool IsPreferredInput(UIElement element)
        {
            return element is TextBoxBase || element is ComboBox || element is PasswordBox;
        }
    }
}
