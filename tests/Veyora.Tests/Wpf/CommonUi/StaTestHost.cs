using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Wpf.CommonUi
{
    /// <summary>在独立 STA 线程中执行 WPF 测试动作，并把异常原样抛回 MSTest 线程。</summary>
    internal static class StaTestHost
    {
        static StaTestHost()
        {
            // 触发 System.IO.Packaging 注册 pack:// URI 解析器，确保无 Application 的 STA 测试线程可加载组件资源。
            GC.KeepAlive(System.IO.Packaging.PackUriHelper.UriSchemePack);
        }

        public static void Run(Action action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            Exception captured = null;
            Thread thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            thread.Join();
            if (captured != null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }
    }

    /// <summary>主题 / 样式测试公共辅助。</summary>
    internal static class ThemeTestHelper
    {
        public const string ThemeDarkUri = "/Veyora.Wpf.Common;component/Themes/Tokens/ThemeDark.xaml";
        public const string ThemeLightUri = "/Veyora.Wpf.Common;component/Themes/Tokens/ThemeLight.xaml";
        public const string TypographyUri = "/Veyora.Wpf.Common;component/Themes/Tokens/TypographyAndMetrics.xaml";
        public const string ColorsUri = "/Veyora.Wpf.Common;component/Themes/VeyoraColors.xaml";
        public const string ThemeUri = "/Veyora.Wpf.Common;component/Themes/VeyoraTheme.xaml";
        public const string GenericUri = "/Veyora.Wpf.Common;component/Themes/Generic.xaml";
        public const string BaseControlsUri = "/Veyora.Wpf.Common;component/Themes/Controls/BaseControls.xaml";

        private static readonly object ResourceAssemblyLock = new object();
        private static bool _resourceAssemblyInitialized;

        public static ResourceDictionary Load(string uri)
        {
            lock (ResourceAssemblyLock)
            {
                if (!_resourceAssemblyInitialized)
                {
                    // 无 Application 的测试进程需显式指定组件资源程序集，Application.LoadComponent 才能解析相对 pack URI。
                    Application.ResourceAssembly = typeof(ThemeManager).Assembly;
                    _resourceAssemblyInitialized = true;
                }
            }

            return (ResourceDictionary)Application.LoadComponent(new Uri(uri, UriKind.Relative));
        }

        /// <summary>把色板与度量资源挂到控件自身资源作用域，供 DynamicResource 解析。</summary>
        public static void ApplyThemeResources(FrameworkElement element, VeyoraThemeMode mode)
        {
            ResourceDictionary scope = new ResourceDictionary();
            scope.MergedDictionaries.Add(Load(mode == VeyoraThemeMode.Dark ? ThemeDarkUri : ThemeLightUri));
            scope.MergedDictionaries.Add(Load(TypographyUri));
            element.Resources = scope;
        }

        /// <summary>从 Generic.xaml 取指定类型的隐式样式（测试中显式挂载以规避无宿主树样式延迟）。</summary>
        public static Style LoadTypeStyle(ResourceDictionary generic, Type targetType)
        {
            Type current = targetType;
            while (current != null)
            {
                Style style = generic[current] as Style;
                if (style != null)
                {
                    return style;
                }

                current = current.BaseType;
            }

            throw new InvalidOperationException("Generic.xaml 中未找到类型样式：" + targetType.FullName);
        }

        public static void ApplyThemeAndStyle(FrameworkElement element, ResourceDictionary generic, VeyoraThemeMode mode)
        {
            ApplyThemeResources(element, mode);
            element.Style = LoadTypeStyle(generic, element.GetType());
        }

        public static void Arrange(FrameworkElement element, double width, double height)
        {
            element.Measure(new Size(width, height));
            element.Arrange(new Rect(0.0, 0.0, width, height));
            element.UpdateLayout();
        }

        public static Color ParseColor(string hex)
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }

        public static List<Freezable> CollectFreezables(ResourceDictionary dictionary)
        {
            List<Freezable> result = new List<Freezable>();
            CollectFreezablesCore(dictionary, result);
            return result;
        }

        private static void CollectFreezablesCore(ResourceDictionary dictionary, List<Freezable> output)
        {
            foreach (object key in dictionary.Keys)
            {
                Freezable freezable = dictionary[key] as Freezable;
                if (freezable != null)
                {
                    output.Add(freezable);
                }
            }

            foreach (ResourceDictionary merged in dictionary.MergedDictionaries)
            {
                CollectFreezablesCore(merged, output);
            }
        }
    }
}
