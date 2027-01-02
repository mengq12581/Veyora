using System;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.Condition
{
    /// <summary>
    /// 条件分支（<see cref="ToolTypeIds.Condition"/>）算子参数编辑器工厂：
    /// 为节点创建支持单条件与双条件 AND 组合、8 种中文比较符与历史数值/英文别名兼容加载的二级编辑器。
    /// </summary>
    public sealed class ConditionOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Condition; }
        }

        /// <summary>
        /// 旧式纯参数工厂入口：按节点构造独立上下文并返回编辑器实例（编辑器仅操作传入节点副本）。
        /// </summary>
        public object CreateEditor(ProjectNode node)
        {
            if (node == null)
            {
                throw new ArgumentNullException(nameof(node));
            }

            var context = new OperatorEditorContext(
                string.Empty,
                FlowNodeIdentity.GetRuntimeKey(node),
                node.Name ?? string.Empty,
                ToolTypeIds.Condition,
                "条件分支",
                false,
                string.Empty,
                node,
                null,
                null,
                null);
            return CreateStudioEditor(context);
        }

        /// <inheritdoc />
        public IStudioOperatorEditor CreateStudioEditor(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            return new ConditionOperatorEditorViewModel(context);
        }
    }
}
