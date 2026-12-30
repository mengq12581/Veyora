using System;
using System.Globalization;
using System.Runtime.CompilerServices;

using Veyora.Core.Roi;

[assembly: InternalsVisibleTo("Veyora.Tests")]

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 视觉画布互斥交互模式（对齐 GLOSSARY 与 ADR-001）。
    /// </summary>
    public enum CanvasInteractionMode
    {
        /// <summary>
        /// 漫游与缩放模式：允许左键拖拽平移、滚轮缩放、双击自适应；ROI 需按住 Shift 才可拖动以防误触。
        /// </summary>
        PanZoom = 0,

        /// <summary>
        /// ROI 编辑模式：锁定底图平移，允许直接拖拽与缩放 <c>HDrawingObject</c> 控制点。
        /// </summary>
        EditRoi = 1,

        /// <summary>
        /// 掩膜笔刷模式：锁定底图平移并屏蔽 ROI 误触，事件驱动涂抹或擦除屏蔽区。
        /// </summary>
        BrushMask = 2
    }

    /// <summary>
    /// 掩膜笔刷动作类型。
    /// </summary>
    public enum BrushMaskAction
    {
        /// <summary>
        /// 添加掩膜区域（Union2）。
        /// </summary>
        Add = 0,

        /// <summary>
        /// 擦除掩膜区域（Difference）。
        /// </summary>
        Erase = 1
    }

    /// <summary>
    /// 只读像素探针信息（严格使用图像像素坐标 Row/Column，绝不混淆 WPF DIP）。
    /// </summary>
    public sealed class CanvasPixelProbeInfo
    {
        /// <summary>
        /// 指针位于图像边界外或当前无图像时的不可变探针实例。
        /// </summary>
        public static readonly CanvasPixelProbeInfo Outside = new CanvasPixelProbeInfo(false, double.NaN, double.NaN, 0, "—");

        /// <summary>
        /// 初始化像素探针快照。
        /// </summary>
        public CanvasPixelProbeInfo(bool isInsideImage, double rowPx, double columnPx, int channelCount, string grayText)
        {
            IsInsideImage = isInsideImage;
            RowPx = rowPx;
            ColumnPx = columnPx;
            ChannelCount = channelCount;
            GrayText = string.IsNullOrEmpty(grayText) ? "—" : grayText;
        }

        /// <summary>
        /// 当前探针位置是否落在有效图像范围内。
        /// </summary>
        public bool IsInsideImage { get; }

        /// <summary>
        /// 图像行坐标（单位：px）；界外时为 <see cref="double.NaN"/>。
        /// </summary>
        public double RowPx { get; }

        /// <summary>
        /// 图像列坐标（单位：px）；界外时为 <see cref="double.NaN"/>。
        /// </summary>
        public double ColumnPx { get; }

        /// <summary>
        /// 当前图像通道数（如 1 表示灰度，3 表示 RGB）。
        /// </summary>
        public int ChannelCount { get; }

        /// <summary>
        /// 灰度/像素值展示文本（单通道如 "142"，RGB 如 "R:120 G:145 B:138"，界外 "—"）。
        /// </summary>
        public string GrayText { get; }

        /// <summary>
        /// 格式化状态条等宽展示文本。
        /// </summary>
        public string FormatDisplayText()
        {
            if (!IsInsideImage || double.IsNaN(RowPx) || double.IsNaN(ColumnPx))
            {
                return "Row: —  Col: —  Gray: —";
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "Row: {0:F1}  Col: {1:F1}  Gray: {2}",
                RowPx,
                ColumnPx,
                GrayText);
        }
    }

    /// <summary>
    /// ROI 几何发生变更时的事件参数。
    /// </summary>
    public sealed class RoiChangedEventArgs : EventArgs
    {
        /// <summary>
        /// 初始化 ROI 变更事件参数。
        /// </summary>
        public RoiChangedEventArgs(RoiShape shape, string changeReason)
        {
            Shape = shape ?? throw new ArgumentNullException(nameof(shape));
            ChangeReason = string.IsNullOrWhiteSpace(changeReason) ? "modified" : changeReason;
        }

        /// <summary>
        /// 变更后的不可变 ROI 几何模型。
        /// </summary>
        public RoiShape Shape { get; }

        /// <summary>
        /// 触发变更的原因标识（如 "drag"、"resize"、"programmatic"）。
        /// </summary>
        public string ChangeReason { get; }
    }

    /// <summary>
    /// ROI 被选中时的事件参数。
    /// </summary>
    public sealed class RoiSelectedEventArgs : EventArgs
    {
        /// <summary>
        /// 初始化 ROI 选中事件参数。
        /// </summary>
        public RoiSelectedEventArgs(string roiId, RoiShape shape)
        {
            RoiId = roiId ?? string.Empty;
            Shape = shape;
        }

        /// <summary>
        /// 被选中的 ROI 唯一标识。
        /// </summary>
        public string RoiId { get; }

        /// <summary>
        /// 当前选中 ROI 的几何快照；若取消选中则可为 null。
        /// </summary>
        public RoiShape Shape { get; }
    }

    /// <summary>
    /// 掩膜笔刷区域变更事件参数。
    /// </summary>
    public sealed class BrushMaskChangedEventArgs : EventArgs
    {
        /// <summary>
        /// 初始化掩膜变更事件参数。
        /// </summary>
        public BrushMaskChangedEventArgs(bool hasMask, long areaPx, BrushMaskAction lastAction)
        {
            HasMask = hasMask;
            AreaPx = areaPx < 0L ? 0L : areaPx;
            LastAction = lastAction;
        }

        /// <summary>
        /// 当前是否存在非空掩膜区域。
        /// </summary>
        public bool HasMask { get; }

        /// <summary>
        /// 掩膜总面积（单位：px²）。
        /// </summary>
        public long AreaPx { get; }

        /// <summary>
        /// 最近一次触发更新的笔刷动作。
        /// </summary>
        public BrushMaskAction LastAction { get; }
    }

    /// <summary>
    /// 画布内部运行异常显式上报事件参数，绝不静默吞掉 HALCON 或渲染故障。
    /// </summary>
    public sealed class CanvasErrorEventArgs : EventArgs
    {
        /// <summary>
        /// 初始化画布错误事件参数。
        /// </summary>
        public CanvasErrorEventArgs(string context, string errorCode, string message, Exception exception = null)
        {
            Context = context ?? string.Empty;
            ErrorCode = errorCode ?? string.Empty;
            Message = message ?? string.Empty;
            Exception = exception;
        }

        /// <summary>
        /// 错误发生的操作上下文。
        /// </summary>
        public string Context { get; }

        /// <summary>
        /// 结构化错误码。
        /// </summary>
        public string ErrorCode { get; }

        /// <summary>
        /// 可读错误说明。
        /// </summary>
        public string Message { get; }

        /// <summary>
        /// 原始异常实例（可选）。
        /// </summary>
        public Exception Exception { get; }
    }
}
