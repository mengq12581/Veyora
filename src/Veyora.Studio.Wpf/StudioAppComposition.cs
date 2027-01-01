using System;
using System.Collections.Generic;

using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf
{
    /// <summary>
    /// Studio 组合根辅助：集中提供工具目录描述加载（来自通用平台工具注册表，不含任何 6418 域扩展）。
    /// App 启动与 STA 视觉测试共用同一装配来源，避免测试与运行时目录漂移。
    /// </summary>
    public static class StudioAppComposition
    {
        /// <summary>从通用平台工具注册表加载首期 15 个内置工具描述（不含 ScrewResult 等外部域扩展）。</summary>
        public static IReadOnlyList<VisionToolDescriptor> LoadPlatformToolDescriptors()
        {
            using (var modelCache = new HalconModelCache())
            {
                PlatformToolRegistry registry = PlatformToolRegistry.Create(null, modelCache, null);
                return registry.Descriptors;
            }
        }
    }
}
