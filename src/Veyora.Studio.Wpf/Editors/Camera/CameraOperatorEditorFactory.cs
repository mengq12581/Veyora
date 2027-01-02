using System;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.Camera
{
    /// <summary>
    /// Camera 参数编辑器工厂：返回 basic（采集源与路径）与 device（相机参数与标定链接）两个页签的编辑器。
    /// 可选注入离线图像文件 / 文件目录选择委托；无参构造为生产默认行为（不依赖任何弹窗实现）。
    /// </summary>
    public sealed class CameraOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        private readonly Func<string, string> _pickImageFile;
        private readonly Func<string, string> _pickFolder;

        /// <summary>初始化 Camera 编辑器工厂。</summary>
        /// <param name="pickImageFile">图像文件选择委托：参数为当前路径文本，返回选中路径；取消返回 null/空串。</param>
        /// <param name="pickFolder">目录选择委托：参数为当前目录文本，返回选中目录；取消返回 null/空串。</param>
        public CameraOperatorEditorFactory(Func<string, string> pickImageFile = null, Func<string, string> pickFolder = null)
        {
            _pickImageFile = pickImageFile;
            _pickFolder = pickFolder;
        }

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Camera; }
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

            return new CameraOperatorEditorViewModel(context, _pickImageFile, _pickFolder);
        }
    }
}
