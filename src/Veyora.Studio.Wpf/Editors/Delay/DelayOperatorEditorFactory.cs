using System;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.Delay
{
    /// <summary>
    /// 延时（<see cref="ToolTypeIds.Delay"/>）算子参数编辑器工厂：
    /// 为节点创建可独立读写 <c>durationMs</c> 并清理历史别名 <c>mDelayTime</c>/<c>delayMs</c>/<c>duration</c> 的二级编辑器。
    /// </summary>
    public sealed class DelayOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Delay; }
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
                ToolTypeIds.Delay,
                "延时",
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

            return new DelayOperatorEditorViewModel(context);
        }
    }
}
