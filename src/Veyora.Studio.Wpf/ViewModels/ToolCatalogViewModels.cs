using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

using CommunityToolkit.Mvvm.ComponentModel;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>工具箱卡片：仅展示首期已注册工具描述（来自 PlatformToolRegistry，不内置 6418 专用工具）。</summary>
    public sealed class ToolCardViewModel : ObservableObject
    {
        /// <summary>由工具描述构造卡片。</summary>
        public ToolCardViewModel(VisionToolDescriptor descriptor)
        {
            ToolTypeId = descriptor.ToolTypeId;
            DisplayName = descriptor.DisplayName;
            CategoryName = descriptor.Category;
            CategoryKey = StudioToolCatalog.ResolveCategoryKey(CategoryName);
            IconKey = StudioToolCatalog.ResolveCategoryIconKey(CategoryKey);
        }

        /// <summary>稳定工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>工具显示名。</summary>
        public string DisplayName { get; }

        /// <summary>所属分类显示名。</summary>
        public string CategoryName { get; }

        /// <summary>分类键（颜色/图标映射）。</summary>
        public string CategoryKey { get; }

        /// <summary>图标键。</summary>
        public string IconKey { get; }
    }

    /// <summary>左侧工具栏分类视图模型：悬停展开三列工具卡浮层。</summary>
    public sealed class ToolCategoryViewModel : ObservableObject
    {
        /// <summary>由分类元数据与工具列表构造。</summary>
        public ToolCategoryViewModel(string key, string name, string description, string iconKey)
        {
            Key = key;
            Name = name;
            Description = description;
            IconKey = iconKey;
            Tools = new ObservableCollection<ToolCardViewModel>();
        }

        /// <summary>分类键。</summary>
        public string Key { get; }

        /// <summary>分类显示名。</summary>
        public string Name { get; }

        /// <summary>分类说明（浮层标题副文本）。</summary>
        public string Description { get; }

        /// <summary>分类图标键。</summary>
        public string IconKey { get; }

        /// <summary>分类下的工具卡。</summary>
        public ObservableCollection<ToolCardViewModel> Tools { get; }

        /// <summary>工具数量文本。</summary>
        public string CountText => Tools.Count + " 项";
    }

    /// <summary>
    /// 工具目录视图模型构建：按首期分类顺序把 <see cref="VisionToolDescriptor"/> 分组；
    /// 分类键/图标/说明为纯界面映射，未变化时保持确定性顺序。
    /// </summary>
    public static class StudioToolCatalog
    {
        private sealed class CategoryMeta
        {
            public CategoryMeta(string name, string key, string iconKey, string description)
            {
                Name = name;
                Key = key;
                IconKey = iconKey;
                Description = description;
            }

            public string Name { get; }

            public string Key { get; }

            public string IconKey { get; }

            public string Description { get; }
        }

        private static readonly CategoryMeta[] Categories =
        {
            new CategoryMeta("采集", "collect", "Camera", "图像来源与相机采集"),
            new CategoryMeta("定位", "locate", "Target", "模板匹配与位置修正"),
            new CategoryMeta("测量", "measure", "Circle", "测圆与亮度检查"),
            new CategoryMeta("数据", "data", "Data", "点点构建、变量赋值与数据计算"),
            new CategoryMeta("区域", "region", "Roi", "ROI 创建与裁剪"),
            new CategoryMeta("标定", "calib", "Calib", "测量标定、九点标定与仿射变换"),
            new CategoryMeta("控制", "control", "Branch", "条件、循环与延时")
        };

        /// <summary>把工具描述投影为左侧分类列表（未知名分类保序追加到末尾）。</summary>
        public static ObservableCollection<ToolCategoryViewModel> BuildCategories(IEnumerable<VisionToolDescriptor> descriptors)
        {
            var result = new ObservableCollection<ToolCategoryViewModel>();
            var byName = new Dictionary<string, ToolCategoryViewModel>(StringComparer.Ordinal);
            foreach (CategoryMeta meta in Categories)
            {
                var category = new ToolCategoryViewModel(meta.Name, meta.Name, meta.Description, meta.IconKey);
                byName[meta.Name] = category;
                result.Add(category);
            }

            foreach (VisionToolDescriptor descriptor in descriptors ?? Enumerable.Empty<VisionToolDescriptor>())
            {
                if (descriptor == null)
                {
                    continue;
                }

                string name = string.IsNullOrWhiteSpace(descriptor.Category) ? "其他" : descriptor.Category;
                ToolCategoryViewModel category;
                if (!byName.TryGetValue(name, out category))
                {
                    string key = ResolveCategoryKey(name);
                    category = new ToolCategoryViewModel(name, name, "扩展工具分类", ResolveCategoryIconKey(key));
                    byName[name] = category;
                    result.Add(category);
                }

                category.Tools.Add(new ToolCardViewModel(descriptor));
            }

            return result;
        }

        /// <summary>把分类显示名映射到分类键（未知分类使用“unknown”）。</summary>
        public static string ResolveCategoryKey(string categoryName)
        {
            if (string.IsNullOrWhiteSpace(categoryName))
            {
                return "unknown";
            }

            foreach (CategoryMeta meta in Categories)
            {
                if (string.Equals(meta.Name, categoryName, StringComparison.Ordinal))
                {
                    return meta.Key;
                }
            }

            return "unknown";
        }

        /// <summary>把分类键映射到图标键（未知分类使用 Unknown 图标）。</summary>
        public static string ResolveCategoryIconKey(string categoryKey)
        {
            foreach (CategoryMeta meta in Categories)
            {
                if (string.Equals(meta.Key, categoryKey, StringComparison.Ordinal))
                {
                    return meta.IconKey;
                }
            }

            return "Unknown";
        }
    }
}
