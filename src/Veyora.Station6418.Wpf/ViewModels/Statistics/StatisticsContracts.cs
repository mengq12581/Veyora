using System;
using System.Collections.Generic;

using Microsoft.Win32;

using Veyora.Wpf.Common.Controls;

namespace Veyora.Station6418.Wpf.ViewModels.Statistics
{
    /// <summary>生产统计页快捷日期选项。</summary>
    public enum StatisticsDatePreset
    {
        /// <summary>今日（00:00 起至明日 00:00 前）。</summary>
        Today = 0,

        /// <summary>近 7 天（默认，今日往前 6 天至今日结束）。</summary>
        Last7Days = 1,

        /// <summary>近 30 天（今日往前 29 天至今日结束）。</summary>
        Last30Days = 2,

        /// <summary>自定义起止日期。</summary>
        Custom = 3
    }

    /// <summary>
    /// 导出保存文件对话框适配契约：由宿主决定目标 ZIP 路径；抽象后可单测。
    /// </summary>
    public interface IStatisticsExportDialogAdapter
    {
        /// <summary>弹出保存对话框并返回目标 ZIP 路径；用户取消时返回 null 或空串。</summary>
        string PickExportPath(string suggestedFileName);
    }

    /// <summary>默认原生 WPF 保存文件对话框适配器（禁用内置覆盖提示，由 ViewModel 显式拒覆既有报表）。</summary>
    public sealed class SystemStatisticsExportDialogAdapter : IStatisticsExportDialogAdapter
    {
        /// <inheritdoc />
        public string PickExportPath(string suggestedFileName)
        {
            SaveFileDialog dialog = new SaveFileDialog
            {
                Title = "导出生产统计报表",
                Filter = "ZIP 压缩包 (*.zip)|*.zip",
                DefaultExt = ".zip",
                AddExtension = true,
                OverwritePrompt = false,
                FileName = string.IsNullOrWhiteSpace(suggestedFileName) ? "statistics.zip" : suggestedFileName
            };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }
    }

    /// <summary>KPI 概览大卡 DTO（不可变快照，整卡替换时统一通知）。</summary>
    public sealed class StatisticsKpiCard
    {
        /// <summary>创建 KPI 卡片快照。</summary>
        public StatisticsKpiCard(
            string title,
            string value,
            string subtitle,
            string badgeText = "",
            StatusSeverity badgeSeverity = StatusSeverity.Neutral,
            bool hasBadge = false)
        {
            Title = title ?? string.Empty;
            Value = value ?? string.Empty;
            Subtitle = subtitle ?? string.Empty;
            BadgeText = badgeText ?? string.Empty;
            BadgeSeverity = badgeSeverity;
            HasBadge = hasBadge;
        }

        /// <summary>卡片标题。</summary>
        public string Title { get; }

        /// <summary>大号主值文本。</summary>
        public string Value { get; }

        /// <summary>次行说明文本。</summary>
        public string Subtitle { get; }

        /// <summary>右上角达标徽标文本。</summary>
        public string BadgeText { get; }

        /// <summary>右上角达标徽标语义等级。</summary>
        public StatusSeverity BadgeSeverity { get; }

        /// <summary>是否显示达标徽标。</summary>
        public bool HasBadge { get; }
    }

    /// <summary>统计表单元格语义分类（供着色与单测断言）。</summary>
    public enum StatisticsCellLevel
    {
        /// <summary>普通数值或文本。</summary>
        Normal = 0,

        /// <summary>"达到"（语义绿）。</summary>
        Reached = 1,

        /// <summary>"低于"（语义红）。</summary>
        Below = 2,

        /// <summary>"样本不足"（警告）。</summary>
        Insufficient = 3,

        /// <summary>"零方差"（中性）。</summary>
        ZeroVariance = 4
    }

    /// <summary>统计表单元格语义分类纯函数。</summary>
    public static class StatisticsCellSemantics
    {
        /// <summary>达到参考值。</summary>
        public const string Reached = "达到";

        /// <summary>低于参考值。</summary>
        public const string Below = "低于";

        /// <summary>样本不足，不作达标判断。</summary>
        public const string Insufficient = "样本不足";

        /// <summary>标准差为零，无法计算 Cpk。</summary>
        public const string ZeroVariance = "零方差";

        /// <summary>按单元格文本判定语义等级。</summary>
        public static StatisticsCellLevel Classify(string cellText)
        {
            switch ((cellText ?? string.Empty).Trim())
            {
                case Reached:
                    return StatisticsCellLevel.Reached;
                case Below:
                    return StatisticsCellLevel.Below;
                case Insufficient:
                    return StatisticsCellLevel.Insufficient;
                case ZeroVariance:
                    return StatisticsCellLevel.ZeroVariance;
                default:
                    return StatisticsCellLevel.Normal;
            }
        }
    }

    /// <summary>
    /// 虚拟化统计表行模型：一行固定为字符串数组，列由 XAML 按索引绑定（零动态列重建）。
    /// </summary>
    public sealed class StatisticsRowViewModel
    {
        private readonly string[] _cells;

        /// <summary>由统计表原始行创建行模型（复制数组，避免外部篡改）。</summary>
        public StatisticsRowViewModel(string[] cells)
        {
            if (cells == null)
            {
                _cells = Array.Empty<string>();
            }
            else
            {
                _cells = new string[cells.Length];
                Array.Copy(cells, _cells, cells.Length);
            }
        }

        /// <summary>行单元格文本（按列索引）。</summary>
        public IReadOnlyList<string> Cells
        {
            get { return _cells; }
        }

        /// <summary>按列索引读取单元格文本；越界返回空串。</summary>
        public string GetCell(int index)
        {
            return index >= 0 && index < _cells.Length ? _cells[index] ?? string.Empty : string.Empty;
        }
    }
}
