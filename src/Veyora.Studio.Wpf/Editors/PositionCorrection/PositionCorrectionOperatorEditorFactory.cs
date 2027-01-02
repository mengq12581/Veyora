using System;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core.Geometry;
using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.PositionCorrection
{
    /// <summary>
    /// 位置修正（<see cref="ToolTypeIds.PositionCorrection"/>）算子参数编辑器工厂：
    /// 通过可注入的 <c>captureUpstreamPoseAsync</c> 读取当前上游位姿，供编辑器一键创建基准参考位姿。
    /// 未注入回调时编辑器仍可打开并手动填写基准，点击一键按钮会给出明确提示而不污染原基准。
    /// </summary>
    public sealed class PositionCorrectionOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        private readonly Func<CancellationToken, Task<ImagePosePx?>> _captureUpstreamPoseAsync;

        /// <summary>初始化位置修正编辑器工厂。</summary>
        /// <param name="captureUpstreamPoseAsync">上游位姿捕获委托；为 null 时编辑器显式提示未接入。</param>
        public PositionCorrectionOperatorEditorFactory(Func<CancellationToken, Task<ImagePosePx?>> captureUpstreamPoseAsync = null)
        {
            _captureUpstreamPoseAsync = captureUpstreamPoseAsync;
        }

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.PositionCorrection; }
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
                ToolTypeIds.PositionCorrection,
                "位置修正",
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

            return new PositionCorrectionOperatorEditorViewModel(context, _captureUpstreamPoseAsync);
        }
    }
}
