using System;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.Loop
{
    /// <summary>
    /// 循环块（<see cref="ToolTypeIds.Loop"/>）算子参数编辑器工厂：
    /// 为节点创建支持递增/递减/无限模式、起止边界双态与安全上限校验（含零次循环与无限无上限非阻断 Warning）的二级编辑器。
    /// </summary>
    public sealed class LoopOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Loop; }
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
                ToolTypeIds.Loop,
                "循环块",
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

            return new LoopOperatorEditorViewModel(context);
        }
    }
}
