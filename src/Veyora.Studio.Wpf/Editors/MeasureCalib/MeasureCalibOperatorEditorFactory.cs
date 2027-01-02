using System;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.MeasureCalib
{
    /// <summary>
    /// 测量标定（<see cref="ToolTypeIds.MeasureCalib"/>）算子参数编辑器工厂：
    /// 创建纯逻辑视图模型并读写草稿节点参数，不接触工程文档或磁盘资源。
    /// </summary>
    public sealed class MeasureCalibOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.MeasureCalib; }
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
                ToolTypeIds.MeasureCalib,
                "测量标定",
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

            return new MeasureCalibOperatorEditorViewModel(context);
        }
    }
}
