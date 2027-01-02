using System;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.MeasureCircle
{
    /// <summary>
    /// 测圆（<see cref="ToolTypeIds.MeasureCircle"/>）算子参数编辑器工厂：
    /// 注入 <c>onDisplayConfigChanged</c> 供宿主在显示配置变化时仅触发画布重绘（绝不重跑算子/写历史），
    /// 注入 <c>onDraftCaliperChanged</c> 供宿主把草稿圆卡尺几何实时推送到画布手柄做双向同步。
    /// </summary>
    public sealed class MeasureCircleOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        private readonly Action<MeasureCircleDisplayConfig> _onDisplayConfigChanged;
        private readonly Action<CircleCaliperGeometryDto> _onDraftCaliperChanged;

        /// <summary>初始化测圆编辑器工厂。</summary>
        /// <param name="onDisplayConfigChanged">显示配置变更回调（仅渲染层重绘）。</param>
        /// <param name="onDraftCaliperChanged">草稿圆卡尺几何变更回调（推送画布手柄）。</param>
        public MeasureCircleOperatorEditorFactory(
            Action<MeasureCircleDisplayConfig> onDisplayConfigChanged = null,
            Action<CircleCaliperGeometryDto> onDraftCaliperChanged = null)
        {
            _onDisplayConfigChanged = onDisplayConfigChanged;
            _onDraftCaliperChanged = onDraftCaliperChanged;
        }

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.MeasureCircle; }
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
                ToolTypeIds.MeasureCircle,
                "测圆",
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

            return new MeasureCircleOperatorEditorViewModel(context, _onDisplayConfigChanged, _onDraftCaliperChanged);
        }
    }
}
