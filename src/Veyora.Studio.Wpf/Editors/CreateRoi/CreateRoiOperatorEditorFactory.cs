using System;

using Veyora.Core.Roi;
using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.CreateRoi
{
    /// <summary>
    /// CreateROI 参数编辑器工厂：返回 basic（输入图像/位置修正/动态中心/形状切换）与 geometry（当前形状几何参数）两页签。
    /// 可选注入草稿 ROI 变更回调，供宿主把编辑器几何同步到画布；<see cref="CreateRoiOperatorEditorViewModel.ApplyRoiFromCanvas"/>
    /// 提供画布到编辑器的反向回填。
    /// </summary>
    public sealed class CreateRoiOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        private readonly Action<RoiShape> _onDraftRoiChanged;

        /// <summary>初始化 CreateROI 编辑器工厂。</summary>
        /// <param name="onDraftRoiChanged">编辑几何或切换形状后推送当前草稿 ROI 的回调；可为 null。</param>
        public CreateRoiOperatorEditorFactory(Action<RoiShape> onDraftRoiChanged = null)
        {
            _onDraftRoiChanged = onDraftRoiChanged;
        }

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.CreateROI; }
        }

        /// <summary>纯 C# 旧注册入口：Studio 事务宿主统一经 <see cref="CreateStudioEditor"/> 创建编辑器。</summary>
        public object CreateEditor(ProjectNode node)
        {
            return null;
        }

        /// <inheritdoc />
        public IStudioOperatorEditor CreateStudioEditor(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            return new CreateRoiOperatorEditorViewModel(context, _onDraftRoiChanged);
        }
    }
}
