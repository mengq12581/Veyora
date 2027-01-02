using System;

using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Studio.Wpf.Editors.CalibCoord
{
    /// <summary>
    /// 九点 / 坐标标定（<see cref="ToolTypeIds.CalibCoord"/>）算子参数编辑器工厂：
    /// 支持可选注入 <see cref="INinePointCalibrationService"/> 供「计算/验证标定」真实计算；
    /// 无参构造默认使用真实的 <see cref="NinePointCalibrationService"/>（总装步可注入统一服务实例）。
    /// </summary>
    public sealed class CalibCoordOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        private readonly INinePointCalibrationService _calibrationService;

        /// <summary>初始化九点标定编辑器工厂，默认使用真实 <see cref="NinePointCalibrationService"/>。</summary>
        public CalibCoordOperatorEditorFactory()
            : this(null)
        {
        }

        /// <summary>初始化九点标定编辑器工厂并注入标定服务；为 null 时回退真实服务。</summary>
        public CalibCoordOperatorEditorFactory(INinePointCalibrationService ninePointCalibrationService)
        {
            _calibrationService = ninePointCalibrationService ?? new NinePointCalibrationService();
        }

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.CalibCoord; }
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
                ToolTypeIds.CalibCoord,
                "九点标定",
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

            return new CalibCoordOperatorEditorViewModel(context, _calibrationService);
        }
    }
}
