using System;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.LumaCheck
{
    /// <summary>
    /// 亮度检查（<see cref="ToolTypeIds.LumaCheck"/>）算子参数编辑器工厂：
    /// 创建严格读写历史拼写键 mMinThreshod / mMaxThreshod、支持图像/区域选源与试算只读摘要的二级参数编辑器。
    /// </summary>
    public sealed class LumaCheckOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.LumaCheck; }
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
                ToolTypeIds.LumaCheck,
                "亮度检查",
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

            return new LumaCheckOperatorEditorViewModel(context);
        }
    }
}
