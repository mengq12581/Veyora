using CommunityToolkit.Mvvm.ComponentModel;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>工具端口行（模块结果/参数浮窗只读展示）：数值列在无真实结果时恒为空态“—”。</summary>
    public sealed class PortRowViewModel : ObservableObject
    {
        /// <summary>由端口描述构造只读端口行。</summary>
        public PortRowViewModel(PortDescriptor descriptor, string valueText)
        {
            Name = descriptor != null ? descriptor.Name : string.Empty;
            DisplayName = descriptor != null ? descriptor.DisplayName : string.Empty;
            KindText = StudioPortKindText.Format(descriptor != null ? descriptor.ValueKind : ToolPortValueKind.Any);
            ValueText = valueText ?? "—";
        }

        /// <summary>端口名（@id:port 引用中的端口部分）。</summary>
        public string Name { get; }

        /// <summary>端口显示名。</summary>
        public string DisplayName { get; }

        /// <summary>强类型值种类中文文本。</summary>
        public string KindText { get; }

        /// <summary>端口值文本（无真实结果时为空态“—”）。</summary>
        public string ValueText { get; }

        /// <summary>是否有真实结果值。</summary>
        public bool HasValue => ValueText != "—";
    }

    /// <summary>参数只读键值行（来自节点真实 Parameters 的扁平展示）。</summary>
    public sealed class ParameterRowViewModel : ObservableObject
    {
        /// <summary>由参数路径与格式化值构造。</summary>
        public ParameterRowViewModel(string key, string valueText)
        {
            Key = key ?? string.Empty;
            ValueText = valueText ?? string.Empty;
        }

        /// <summary>参数键/路径。</summary>
        public string Key { get; }

        /// <summary>参数值展示文本（保留原始 JSON 文本语义）。</summary>
        public string ValueText { get; }
    }

    /// <summary>端口值种类到中文说明的统一映射。</summary>
    public static class StudioPortKindText
    {
        /// <summary>把端口值种类转换为界面中文说明。</summary>
        public static string Format(ToolPortValueKind kind)
        {
            switch (kind)
            {
                case ToolPortValueKind.Number:
                    return "数值";
                case ToolPortValueKind.Integer:
                    return "整数";
                case ToolPortValueKind.Boolean:
                    return "布尔";
                case ToolPortValueKind.Text:
                    return "文本";
                case ToolPortValueKind.Image:
                    return "图像";
                case ToolPortValueKind.Pose:
                    return "位姿";
                case ToolPortValueKind.Circle:
                    return "圆";
                case ToolPortValueKind.Point:
                    return "点";
                case ToolPortValueKind.Line:
                    return "直线";
                case ToolPortValueKind.Region:
                    return "区域";
                case ToolPortValueKind.AffineMatrix:
                    return "仿射矩阵";
                default:
                    return "任意";
            }
        }
    }
}
