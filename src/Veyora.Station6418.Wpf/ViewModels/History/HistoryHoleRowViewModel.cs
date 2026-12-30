using System;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;

using Veyora.Station6418.Domain.Archive;
using Veyora.Wpf.Common.Controls;

namespace Veyora.Station6418.Wpf.ViewModels.History
{
    /// <summary>
    /// 历史追溯页单孔行视图模型：只读投影 <see cref="TraceHoleRecord"/>，提供表格展示文本与语义状态。
    /// 缺失数值统一显示 "—"，绝不伪造 0.00。
    /// </summary>
    public sealed class HistoryHoleRowViewModel : ObservableObject
    {
        private bool _isSelected;

        /// <summary>由归档孔位明细创建行视图模型。</summary>
        public HistoryHoleRowViewModel(TraceHoleRecord hole)
        {
            Hole = hole ?? new TraceHoleRecord();
            string key = Hole.Key ?? string.Empty;
            string slot = null;
            string faceKey = key;
            int colon = key.IndexOf(':');
            if (colon >= 0)
            {
                slot = colon > 0 ? key.Substring(0, colon) : null;
                faceKey = colon + 1 < key.Length ? key.Substring(colon + 1) : string.Empty;
            }

            int slash = faceKey.IndexOf('/');
            if (slash >= 0)
            {
                Face = faceKey.Substring(0, slash);
                HoleLabel = slash + 1 < faceKey.Length ? faceKey.Substring(slash + 1) : string.Empty;
            }
            else
            {
                Face = faceKey;
                HoleLabel = key;
            }

            PartSlot = slot;
            HoleKey = key;
            Target = Hole.Target ?? string.Empty;
            Before = Hole.Before ?? string.Empty;
            After = Hole.After ?? string.Empty;
            Detail = Hole.Detail ?? string.Empty;
            IsPass = Hole.Pass;
        }

        /// <summary>原始归档孔位明细（只读消费）。</summary>
        public TraceHoleRecord Hole { get; }

        /// <summary>孔位联合键（保留前导零与双件槽位前缀）。</summary>
        public string HoleKey { get; }

        /// <summary>面标识（A / B）。</summary>
        public string Face { get; }

        /// <summary>孔位短标签（如 01）。</summary>
        public string HoleLabel { get; }

        /// <summary>双件载具槽位（L / R）；单件为 null。</summary>
        public string PartSlot { get; }

        /// <summary>目标钉色文本。</summary>
        public string Target { get; }

        /// <summary>锁前状态码。</summary>
        public string Before { get; }

        /// <summary>锁后状态码。</summary>
        public string After { get; }

        /// <summary>判定说明。</summary>
        public string Detail { get; }

        /// <summary>本孔是否通过。</summary>
        public bool IsPass { get; }

        /// <summary>锁前与锁后均跳过（缺项）。</summary>
        public bool IsSkipped
        {
            get { return string.Equals(Before, "SKIP", StringComparison.Ordinal) && string.Equals(After, "SKIP", StringComparison.Ordinal); }
        }

        /// <summary>表格结果文本。</summary>
        public string ResultText
        {
            get { return IsSkipped ? "SKIP" : (IsPass ? "OK" : "NG"); }
        }

        /// <summary>结果语义等级。</summary>
        public StatusSeverity ResultSeverity
        {
            get { return IsSkipped ? StatusSeverity.Skip : (IsPass ? StatusSeverity.Ok : StatusSeverity.Ng); }
        }

        /// <summary>锁前孔偏移展示文本（px）；缺失为 "—"。</summary>
        public string PreText
        {
            get { return FormatNullable(Hole.Pre); }
        }

        /// <summary>锁后钉偏移展示文本（px）；缺失为 "—"。</summary>
        public string PostText
        {
            get { return FormatNullable(Hole.Post); }
        }

        /// <summary>亮度均值展示文本；缺失为 "—"。</summary>
        public string MeanText
        {
            get { return FormatNullable(Hole.Mean); }
        }

        /// <summary>亮度峰值展示文本；缺失为 "—"。</summary>
        public string MaxText
        {
            get { return FormatNullable(Hole.Max); }
        }

        /// <summary>当前是否被选中（与孔位图 / 表格 / 明细区联动）。</summary>
        public bool IsSelected
        {
            get { return _isSelected; }
            set { SetProperty(ref _isSelected, value); }
        }

        /// <summary>数值统一按不变文化两位小数格式化；缺失显示 "—"。</summary>
        public static string FormatNullable(double? value)
        {
            if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
            {
                return "—";
            }

            return value.Value.ToString("F2", CultureInfo.InvariantCulture);
        }
    }
}
