using System;

using Veyora.Flow;
using Veyora.Studio.Wpf.Managers;

namespace Veyora.Studio.Wpf.Services
{
    /// <summary>
    /// Studio 顶层工程扩展键白名单唯一真源：
    /// 仅 <c>studio.layout</c> 与 <c>studio.comms</c> 属于 Studio 已知边界（其余顶层扩展键均视为未知扩展，
    /// 触发只读保护或拒绝可能破坏引用的编辑操作）。
    /// </summary>
    internal static class StudioKnownExtensionKeys
    {
        /// <summary>判断给定顶层扩展键是否属于 Studio 已知边界（严格区分大小写）。</summary>
        public static bool IsKnownStudioKey(string key)
        {
            return string.Equals(key, StudioLayoutService.ExtensionKey, StringComparison.Ordinal)
                || string.Equals(key, StudioCommsConfigService.ExtensionKey, StringComparison.Ordinal);
        }
    }
}
