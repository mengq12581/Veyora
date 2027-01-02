using System;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.BuildPp
{
    /// <summary>
    /// 点点构建（<see cref="ToolTypeIds.BuildPp"/>）算子参数编辑器工厂：
    /// 创建只读写深拷贝草稿、支持 Literal ↔ Link 双态坐标与试算只读摘要的二级参数编辑器。
    /// </summary>
    public sealed class BuildPpOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.BuildPp; }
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
                ToolTypeIds.BuildPp,
                "点点构建",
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

            return new BuildPpOperatorEditorViewModel(context);
        }
    }
}
