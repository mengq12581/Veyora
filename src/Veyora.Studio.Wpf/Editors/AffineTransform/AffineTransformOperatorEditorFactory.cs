using System;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.AffineTransform
{
    /// <summary>
    /// 仿射变换（<see cref="ToolTypeIds.AffineTransform"/>）算子参数编辑器工厂：
    /// 创建支持刚体起止位姿 / 显式 2×3 矩阵双模式、deg/rad 单位明示与试算只读摘要的二级参数编辑器。
    /// </summary>
    public sealed class AffineTransformOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.AffineTransform; }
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
                ToolTypeIds.AffineTransform,
                "仿射变换",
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

            return new AffineTransformOperatorEditorViewModel(context);
        }
    }
}
