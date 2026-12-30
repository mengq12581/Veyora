using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;

namespace Veyora.Wpf.Common.Themes
{
    /// <summary>Veyora 双主题枚举。</summary>
    public enum VeyoraThemeMode
    {
        /// <summary>浅色现代工控（产线操作端默认）。</summary>
        Light = 0,

        /// <summary>深色专业视觉工作站（工程师编辑端默认）。</summary>
        Dark = 1
    }

    /// <summary>
    /// 主题色板词典标记类型，仅用于精准识别并原地替换主题槽位，绝不误伤宿主其他资源词典。
    /// </summary>
    public sealed class VeyoraThemePaletteDictionary : ResourceDictionary
    {
        /// <summary>本词典承载的主题模式。</summary>
        public VeyoraThemeMode ThemeMode { get; set; }
    }

    /// <summary>
    /// 作用域隔离的主题切换服务接口（按宿主 Application 或指定 Window/FrameworkElement 独立管理）。
    /// </summary>
    public interface IThemeService
    {
        /// <summary>当前生效主题。</summary>
        VeyoraThemeMode CurrentTheme { get; }

        /// <summary>主题实际发生切换后触发，参数为新主题。</summary>
        event EventHandler<VeyoraThemeMode> ThemeChanged;

        /// <summary>
        /// 在目标资源词典作用域内原地替换色板词典；同主题重复调用为幂等空操作。
        /// </summary>
        void ApplyTheme(VeyoraThemeMode mode);

        /// <summary>在深/浅主题之间一键切换。</summary>
        VeyoraThemeMode ToggleTheme();
    }

    /// <summary>
    /// 纯 WPF 原生主题管理器：通过 DynamicResource + 冻结画刷 + 单次索引原地替换实现无闪烁切换。
    /// 不持有任何静态可变状态与静态事件；实例只操作构造时注入的目标 <see cref="ResourceDictionary"/>。
    /// </summary>
    public sealed class ThemeManager : IThemeService
    {
        private const string ThemeDarkUri = "/Veyora.Wpf.Common;component/Themes/Tokens/ThemeDark.xaml";
        private const string ThemeLightUri = "/Veyora.Wpf.Common;component/Themes/Tokens/ThemeLight.xaml";

        private readonly ResourceDictionary _targetResources;
        private VeyoraThemeMode _currentTheme;

        /// <summary>
        /// 创建作用于指定资源词典的主题管理器。
        /// 构造时若目标作用域内缺少色板或色板与 <paramref name="initialTheme"/> 不一致，会立即应用初始主题。
        /// </summary>
        public ThemeManager(ResourceDictionary targetResources, VeyoraThemeMode initialTheme = VeyoraThemeMode.Light)
        {
            if (targetResources == null)
            {
                throw new ArgumentNullException(nameof(targetResources));
            }

            EnsureValidMode(initialTheme);
            _targetResources = targetResources;
            _currentTheme = initialTheme;

            int index;
            VeyoraThemePaletteDictionary existing;
            if (!TryFindLocalPalette(targetResources, out index, out existing) || existing.ThemeMode != initialTheme)
            {
                ReplaceOrInsertPalette(targetResources, CreatePalette(initialTheme));
            }
        }

        /// <inheritdoc />
        public VeyoraThemeMode CurrentTheme
        {
            get { return _currentTheme; }
        }

        /// <inheritdoc />
        public event EventHandler<VeyoraThemeMode> ThemeChanged;

        /// <inheritdoc />
        public void ApplyTheme(VeyoraThemeMode mode)
        {
            EnsureValidMode(mode);

            int index;
            VeyoraThemePaletteDictionary existing;
            bool found = TryFindLocalPalette(_targetResources, out index, out existing);
            if (mode == _currentTheme && found && existing.ThemeMode == mode)
            {
                // 同主题重复调用必须为幂等空操作，避免无意义的重绘与资源失效。
                return;
            }

            VeyoraThemePaletteDictionary next = CreatePalette(mode);
            if (found)
            {
                // 单次索引原地替换：WPF 只触发一轮资源失效，杜绝 Remove + Add 造成的白屏闪烁。
                _targetResources.MergedDictionaries[index] = next;
            }
            else
            {
                // 严格只在目标词典本地槽位追加，绝不递归改写可能被兄弟窗口共享的嵌套词典。
                _targetResources.MergedDictionaries.Add(next);
            }

            bool changed = mode != _currentTheme;
            _currentTheme = mode;
            if (changed)
            {
                RaiseThemeChanged(mode);
            }
        }

        /// <inheritdoc />
        public VeyoraThemeMode ToggleTheme()
        {
            VeyoraThemeMode next = _currentTheme == VeyoraThemeMode.Dark ? VeyoraThemeMode.Light : VeyoraThemeMode.Dark;
            ApplyTheme(next);
            return next;
        }

        /// <summary>无状态辅助：向任意目标 ResourceDictionary 应用指定主题而不持有全局单例状态。</summary>
        public static void ApplyTo(ResourceDictionary targetResources, VeyoraThemeMode mode)
        {
            if (targetResources == null)
            {
                throw new ArgumentNullException(nameof(targetResources));
            }

            EnsureValidMode(mode);
            ReplaceOrInsertPalette(targetResources, CreatePalette(mode));
        }

        /// <summary>
        /// 只读查询资源作用域（含嵌套合并词典）中生效的 Veyora 色板模式，供弹窗继承宿主主题作用域。
        /// 本方法不修改任何词典；按 WPF 资源优先级（后合并的词典优先）返回实际生效的色板。
        /// </summary>
        public static bool TryGetAppliedTheme(ResourceDictionary resources, out VeyoraThemeMode mode)
        {
            mode = VeyoraThemeMode.Light;
            if (resources == null)
            {
                return false;
            }

            HashSet<ResourceDictionary> visited = new HashSet<ResourceDictionary>();
            VeyoraThemePaletteDictionary palette = FindPaletteReadOnly(resources, visited);
            if (palette == null)
            {
                return false;
            }

            mode = palette.ThemeMode;
            return true;
        }

        private void RaiseThemeChanged(VeyoraThemeMode mode)
        {
            EventHandler<VeyoraThemeMode> handler = ThemeChanged;
            if (handler != null)
            {
                handler(this, mode);
            }
        }

        private static void EnsureValidMode(VeyoraThemeMode mode)
        {
            if (mode != VeyoraThemeMode.Light && mode != VeyoraThemeMode.Dark)
            {
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "不支持的 Veyora 主题模式。");
            }
        }

        private static void ReplaceOrInsertPalette(ResourceDictionary targetResources, VeyoraThemePaletteDictionary palette)
        {
            int index;
            VeyoraThemePaletteDictionary existing;
            if (TryFindLocalPalette(targetResources, out index, out existing))
            {
                targetResources.MergedDictionaries[index] = palette;
            }
            else
            {
                targetResources.MergedDictionaries.Add(palette);
            }
        }

        private static VeyoraThemePaletteDictionary CreatePalette(VeyoraThemeMode mode)
        {
            VeyoraThemePaletteDictionary palette = new VeyoraThemePaletteDictionary
            {
                ThemeMode = mode
            };
            Uri source = new Uri(
                mode == VeyoraThemeMode.Dark ? ThemeDarkUri : ThemeLightUri,
                UriKind.Relative);
            palette.MergedDictionaries.Add(new ResourceDictionary { Source = source });
            EnsureFrozen(palette);
            return palette;
        }

        /// <summary>
        /// 仅在目标词典自身的 MergedDictionaries 本地槽位查找色板；绝不递归进入嵌套词典，
        /// 避免误改被其他窗口共享的基样式 / 主题词典。
        /// </summary>
        private static bool TryFindLocalPalette(
            ResourceDictionary targetResources,
            out int index,
            out VeyoraThemePaletteDictionary palette)
        {
            index = -1;
            palette = null;
            if (targetResources == null)
            {
                return false;
            }

            Collection<ResourceDictionary> merged = targetResources.MergedDictionaries;
            for (int i = 0; i < merged.Count; i++)
            {
                VeyoraThemePaletteDictionary candidate = merged[i] as VeyoraThemePaletteDictionary;
                if (candidate != null)
                {
                    index = i;
                    palette = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 只读递归查找：按 WPF 资源解析优先级（后合并的词典优先）返回生效色板，不修改任何词典。
        /// </summary>
        private static VeyoraThemePaletteDictionary FindPaletteReadOnly(
            ResourceDictionary current,
            HashSet<ResourceDictionary> visited)
        {
            if (current == null || !visited.Add(current))
            {
                return null;
            }

            Collection<ResourceDictionary> merged = current.MergedDictionaries;
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                VeyoraThemePaletteDictionary candidate = merged[i] as VeyoraThemePaletteDictionary;
                if (candidate != null)
                {
                    return candidate;
                }
            }

            for (int i = merged.Count - 1; i >= 0; i--)
            {
                VeyoraThemePaletteDictionary nested = FindPaletteReadOnly(merged[i], visited);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        /// <summary>
        /// 校验并补冻色板内全部 Freezable，确保 DynamicResource 切换不会因未冻结画刷产生事件订阅泄漏。
        /// </summary>
        private static void EnsureFrozen(ResourceDictionary dictionary)
        {
            List<object> keys = new List<object>();
            foreach (object key in dictionary.Keys)
            {
                keys.Add(key);
            }

            foreach (object key in keys)
            {
                Freezable freezable = dictionary[key] as Freezable;
                if (freezable == null || freezable.IsFrozen)
                {
                    continue;
                }

                if (!freezable.CanFreeze)
                {
                    throw new InvalidOperationException(
                        "主题色板资源 '" + key + "' 无法冻结，请检查是否被绑定或动态资源占用。");
                }

                freezable.Freeze();
            }

            foreach (ResourceDictionary merged in dictionary.MergedDictionaries)
            {
                EnsureFrozen(merged);
            }
        }
    }
}
