using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;

using Veyora.Core.Overlay;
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

    /// <summary>
    /// 单个叠加图层的样式覆写（不可变值对象；所有字段均为可选，null 表示沿用描述符原值）。
    /// </summary>
    public sealed class OverlayLayerStyleOverride : IEquatable<OverlayLayerStyleOverride>
    {
        /// <summary>
        /// 不含任何覆写字段的空覆写值。
        /// </summary>
        public static readonly OverlayLayerStyleOverride Empty = new OverlayLayerStyleOverride();

        /// <summary>
        /// 初始化单个叠加图层的样式覆写。
        /// </summary>
        /// <param name="colorHexOverride">颜色覆写（<c>#RRGGBB</c> 或 <c>#AARRGGBB</c>）；null 表示沿用原色。</param>
        /// <param name="lineWidthPxOverride">线宽覆写（单位：px，须大于 0）；null 表示沿用原线宽。</param>
        /// <param name="fontSizePtOverride">字号覆写（单位：pt，须大于 0）；null 表示沿用原字号。</param>
        public OverlayLayerStyleOverride(
            string colorHexOverride = null,
            double? lineWidthPxOverride = null,
            double? fontSizePtOverride = null)
        {
            if (colorHexOverride != null)
            {
                string normalized;
                if (!HalconColorNormalizer.TryNormalize(colorHexOverride, out normalized))
                {
                    throw new ArgumentException("颜色覆写必须为 #RRGGBB 或 #AARRGGBB 十六进制文本。", nameof(colorHexOverride));
                }

                colorHexOverride = colorHexOverride.Trim();
            }

            if (lineWidthPxOverride.HasValue)
            {
                double width = lineWidthPxOverride.Value;
                if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0.0)
                {
                    throw new ArgumentOutOfRangeException(nameof(lineWidthPxOverride), width, "线宽覆写必须是大于 0 的有限数值。");
                }
            }

            if (fontSizePtOverride.HasValue)
            {
                double fontSize = fontSizePtOverride.Value;
                if (double.IsNaN(fontSize) || double.IsInfinity(fontSize) || fontSize <= 0.0)
                {
                    throw new ArgumentOutOfRangeException(nameof(fontSizePtOverride), fontSize, "字号覆写必须是大于 0 的有限数值。");
                }
            }

            ColorHexOverride = colorHexOverride;
            LineWidthPxOverride = lineWidthPxOverride;
            FontSizePtOverride = fontSizePtOverride;
        }

        /// <summary>颜色覆写（十六进制文本）；null 表示沿用描述符颜色。</summary>
        public string ColorHexOverride { get; }

        /// <summary>线宽覆写（单位：px）；null 表示沿用描述符线宽。</summary>
        public double? LineWidthPxOverride { get; }

        /// <summary>字号覆写（单位：pt）；null 表示沿用描述符字号。</summary>
        public double? FontSizePtOverride { get; }

        /// <summary>是否未覆写任何字段。</summary>
        public bool IsEmpty =>
            ColorHexOverride == null && !LineWidthPxOverride.HasValue && !FontSizePtOverride.HasValue;

        /// <inheritdoc />
        public bool Equals(OverlayLayerStyleOverride other)
        {
            if (ReferenceEquals(other, null))
            {
                return false;
            }

            if (ReferenceEquals(other, this))
            {
                return true;
            }

            return string.Equals(ColorHexOverride, other.ColorHexOverride, StringComparison.OrdinalIgnoreCase)
                && Nullable.Equals(LineWidthPxOverride, other.LineWidthPxOverride)
                && Nullable.Equals(FontSizePtOverride, other.FontSizePtOverride);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return Equals(obj as OverlayLayerStyleOverride);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = ColorHexOverride != null
                    ? StringComparer.OrdinalIgnoreCase.GetHashCode(ColorHexOverride)
                    : 0;
                hashCode = (hashCode * 397) ^ (LineWidthPxOverride.HasValue ? LineWidthPxOverride.Value.GetHashCode() : 0);
                hashCode = (hashCode * 397) ^ (FontSizePtOverride.HasValue ? FontSizePtOverride.Value.GetHashCode() : 0);
                return hashCode;
            }
        }
    }

    /// <summary>
    /// 不可变叠加图层渲染配置快照（图层显隐 + 样式覆写 + OK/NG 语义色）。
    /// 变更本对象仅触发画布重绘，绝不触发算法重跑或改变画布帧所有权。
    /// </summary>
    public sealed class CanvasOverlayRenderOptions : IEquatable<CanvasOverlayRenderOptions>
    {
        /// <summary>默认合格（OK）语义色（工业绿）。</summary>
        public const string DefaultOkColorHex = "#00FF7F";

        /// <summary>默认不合格（NG）语义色（工业橙红）。</summary>
        public const string DefaultNgColorHex = "#FF4500";

        private static readonly CanvasOverlayRenderOptions DefaultInstance = new CanvasOverlayRenderOptions();

        private readonly ReadOnlyDictionary<OverlayLayer, bool> _layerVisibility;
        private readonly ReadOnlyDictionary<OverlayLayer, OverlayLayerStyleOverride> _styleOverrides;

        /// <summary>
        /// 全部 6 个图层默认显示、无样式覆写、沿用默认 OK/NG 语义色的不可变配置。
        /// </summary>
        public static CanvasOverlayRenderOptions Default => DefaultInstance;

        /// <summary>
        /// 初始化不可变叠加图层渲染配置快照。
        /// </summary>
        /// <param name="layerVisibility">图层显隐覆写；未列出的图层默认显示。</param>
        /// <param name="styleOverrides">图层样式覆写；null 或空覆写项视为沿用描述符原值。</param>
        /// <param name="okColorHex">OK 语义色（十六进制文本）。</param>
        /// <param name="ngColorHex">NG 语义色（十六进制文本）。</param>
        public CanvasOverlayRenderOptions(
            IReadOnlyDictionary<OverlayLayer, bool> layerVisibility = null,
            IReadOnlyDictionary<OverlayLayer, OverlayLayerStyleOverride> styleOverrides = null,
            string okColorHex = DefaultOkColorHex,
            string ngColorHex = DefaultNgColorHex)
        {
            Dictionary<OverlayLayer, bool> visibility = CreateAllVisibleMap();
            if (layerVisibility != null)
            {
                foreach (KeyValuePair<OverlayLayer, bool> pair in layerVisibility)
                {
                    EnsureDefinedLayer(pair.Key, nameof(layerVisibility));
                    visibility[pair.Key] = pair.Value;
                }
            }

            Dictionary<OverlayLayer, OverlayLayerStyleOverride> styles = new Dictionary<OverlayLayer, OverlayLayerStyleOverride>();
            if (styleOverrides != null)
            {
                foreach (KeyValuePair<OverlayLayer, OverlayLayerStyleOverride> pair in styleOverrides)
                {
                    EnsureDefinedLayer(pair.Key, nameof(styleOverrides));
                    if (pair.Value != null && !pair.Value.IsEmpty)
                    {
                        styles[pair.Key] = pair.Value;
                    }
                }
            }

            _layerVisibility = new ReadOnlyDictionary<OverlayLayer, bool>(visibility);
            _styleOverrides = new ReadOnlyDictionary<OverlayLayer, OverlayLayerStyleOverride>(styles);
            OkColorHex = ValidateColorHex(okColorHex, nameof(okColorHex));
            NgColorHex = ValidateColorHex(ngColorHex, nameof(ngColorHex));
        }

        /// <summary>全部 6 个图层的显隐字典（未显式覆写的图层默认 true）。</summary>
        public IReadOnlyDictionary<OverlayLayer, bool> LayerVisibility => _layerVisibility;

        /// <summary>已设置样式覆写的图层字典（仅包含非空覆写项）。</summary>
        public IReadOnlyDictionary<OverlayLayer, OverlayLayerStyleOverride> StyleOverrides => _styleOverrides;

        /// <summary>OK 语义色（十六进制文本）。</summary>
        public string OkColorHex { get; }

        /// <summary>NG 语义色（十六进制文本）。</summary>
        public string NgColorHex { get; }

        /// <summary>
        /// 查询指定图层是否可见。
        /// </summary>
        public bool IsLayerVisible(OverlayLayer layer)
        {
            EnsureDefinedLayer(layer, nameof(layer));
            bool isVisible;
            return _layerVisibility.TryGetValue(layer, out isVisible) && isVisible;
        }

        /// <summary>
        /// 获取指定图层的样式覆写；未设置时返回 null。
        /// </summary>
        public OverlayLayerStyleOverride GetStyleOverride(OverlayLayer layer)
        {
            EnsureDefinedLayer(layer, nameof(layer));
            OverlayLayerStyleOverride style;
            return _styleOverrides.TryGetValue(layer, out style) ? style : null;
        }

        /// <summary>
        /// 返回仅修改单个图层显隐的新不可变配置（不修改当前实例）。
        /// </summary>
        public CanvasOverlayRenderOptions WithLayerVisibility(OverlayLayer layer, bool isVisible)
        {
            EnsureDefinedLayer(layer, nameof(layer));
            Dictionary<OverlayLayer, bool> visibility = new Dictionary<OverlayLayer, bool>(_layerVisibility);
            visibility[layer] = isVisible;
            return new CanvasOverlayRenderOptions(visibility, _styleOverrides, OkColorHex, NgColorHex);
        }

        /// <summary>
        /// 返回仅修改单个图层样式覆写的新不可变配置（传入 null 或空覆写表示移除该图层覆写）。
        /// </summary>
        public CanvasOverlayRenderOptions WithLayerStyleOverride(OverlayLayer layer, OverlayLayerStyleOverride styleOverride)
        {
            EnsureDefinedLayer(layer, nameof(layer));
            Dictionary<OverlayLayer, OverlayLayerStyleOverride> styles = new Dictionary<OverlayLayer, OverlayLayerStyleOverride>(_styleOverrides);
            if (styleOverride == null || styleOverride.IsEmpty)
            {
                styles.Remove(layer);
            }
            else
            {
                styles[layer] = styleOverride;
            }

            return new CanvasOverlayRenderOptions(_layerVisibility, styles, OkColorHex, NgColorHex);
        }

        /// <summary>
        /// 返回仅修改 OK/NG 语义色的新不可变配置。
        /// </summary>
        public CanvasOverlayRenderOptions WithSemanticColors(string okColorHex, string ngColorHex)
        {
            return new CanvasOverlayRenderOptions(_layerVisibility, _styleOverrides, okColorHex, ngColorHex);
        }

        /// <summary>
        /// 按合格标志解析语义色。
        /// </summary>
        public string ResolveSemanticColorHex(bool isOk)
        {
            return isOk ? OkColorHex : NgColorHex;
        }

        /// <summary>
        /// 解析指定图层叠加元素的最终绘制颜色：样式覆写优先；结果与文本层按默认 OK/NG 语义色映射；其余沿用描述符颜色。
        /// </summary>
        public string ResolveColorHex(OverlayLayer layer, string descriptorColorHex)
        {
            EnsureDefinedLayer(layer, nameof(layer));
            OverlayLayerStyleOverride style;
            if (_styleOverrides.TryGetValue(layer, out style) && style.ColorHexOverride != null)
            {
                return style.ColorHexOverride;
            }

            string normalized = HalconColorNormalizer.NormalizeOrDefault(descriptorColorHex, DefaultOkColorHex);
            if (layer == OverlayLayer.ResultContour || layer == OverlayLayer.Annotation)
            {
                if (string.Equals(normalized, DefaultOkColorHex, StringComparison.OrdinalIgnoreCase))
                {
                    return OkColorHex;
                }

                if (string.Equals(normalized, DefaultNgColorHex, StringComparison.OrdinalIgnoreCase))
                {
                    return NgColorHex;
                }
            }

            return normalized;
        }

        /// <summary>
        /// 解析指定图层叠加元素的有效线宽（单位：DIP，最小 1.0）。
        /// </summary>
        public double ResolveLineWidthPx(OverlayLayer layer, double descriptorLineWidthPx)
        {
            EnsureDefinedLayer(layer, nameof(layer));
            OverlayLayerStyleOverride style;
            double width = _styleOverrides.TryGetValue(layer, out style) && style.LineWidthPxOverride.HasValue
                ? style.LineWidthPxOverride.Value
                : descriptorLineWidthPx;
            if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0.0)
            {
                width = 1.0;
            }

            return Math.Max(1.0, width);
        }

        /// <summary>
        /// 解析指定图层文本的有效字号（单位：pt，钳制至 [8, 72]）。
        /// </summary>
        public double ResolveFontSizePt(OverlayLayer layer, double descriptorFontSizePt)
        {
            EnsureDefinedLayer(layer, nameof(layer));
            OverlayLayerStyleOverride style;
            double fontSize = _styleOverrides.TryGetValue(layer, out style) && style.FontSizePtOverride.HasValue
                ? style.FontSizePtOverride.Value
                : descriptorFontSizePt;
            if (double.IsNaN(fontSize) || double.IsInfinity(fontSize))
            {
                fontSize = 12.0;
            }

            return Math.Max(8.0, Math.Min(72.0, fontSize));
        }

        /// <inheritdoc />
        public bool Equals(CanvasOverlayRenderOptions other)
        {
            if (ReferenceEquals(other, null))
            {
                return false;
            }

            if (ReferenceEquals(other, this))
            {
                return true;
            }

            if (!string.Equals(OkColorHex, other.OkColorHex, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(NgColorHex, other.NgColorHex, StringComparison.OrdinalIgnoreCase)
                || _layerVisibility.Count != other._layerVisibility.Count
                || _styleOverrides.Count != other._styleOverrides.Count)
            {
                return false;
            }

            foreach (KeyValuePair<OverlayLayer, bool> pair in _layerVisibility)
            {
                bool otherVisible;
                if (!other._layerVisibility.TryGetValue(pair.Key, out otherVisible) || otherVisible != pair.Value)
                {
                    return false;
                }
            }

            foreach (KeyValuePair<OverlayLayer, OverlayLayerStyleOverride> pair in _styleOverrides)
            {
                OverlayLayerStyleOverride otherStyle;
                if (!other._styleOverrides.TryGetValue(pair.Key, out otherStyle) || !pair.Value.Equals(otherStyle))
                {
                    return false;
                }
            }

            return true;
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return Equals(obj as CanvasOverlayRenderOptions);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = StringComparer.OrdinalIgnoreCase.GetHashCode(OkColorHex ?? string.Empty);
                hashCode = (hashCode * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(NgColorHex ?? string.Empty);
                foreach (KeyValuePair<OverlayLayer, bool> pair in _layerVisibility)
                {
                    if (!pair.Value)
                    {
                        hashCode = (hashCode * 397) ^ ((int)pair.Key + 1);
                    }
                }

                foreach (KeyValuePair<OverlayLayer, OverlayLayerStyleOverride> pair in _styleOverrides)
                {
                    hashCode = (hashCode * 397) ^ ((int)pair.Key * 31 + pair.Value.GetHashCode());
                }

                return hashCode;
            }
        }

        private static Dictionary<OverlayLayer, bool> CreateAllVisibleMap()
        {
            Dictionary<OverlayLayer, bool> map = new Dictionary<OverlayLayer, bool>();
            Array layers = Enum.GetValues(typeof(OverlayLayer));
            for (int i = 0; i < layers.Length; i++)
            {
                map[(OverlayLayer)layers.GetValue(i)] = true;
            }

            return map;
        }

        private static void EnsureDefinedLayer(OverlayLayer layer, string paramName)
        {
            if (!Enum.IsDefined(typeof(OverlayLayer), layer))
            {
                throw new ArgumentOutOfRangeException(paramName, layer, "未定义的叠加图层。");
            }
        }

        private static string ValidateColorHex(string colorHex, string paramName)
        {
            string normalized;
            if (!HalconColorNormalizer.TryNormalize(colorHex, out normalized))
            {
                throw new ArgumentException("颜色必须为 #RRGGBB 或 #AARRGGBB 十六进制文本。", paramName);
            }

            return colorHex.Trim();
        }
    }

    /// <summary>
    /// 圆卡尺交互模型（TBD-16：零硬编码演示值；全部几何单位为图像像素 px 与弧度 rad）。
    /// </summary>
    public sealed class CircleCaliperHandleModel : IEquatable<CircleCaliperHandleModel>
    {
        private const double TwoPi = Math.PI * 2.0;
        private const double SweepEpsilon = 1e-9;

        /// <summary>
        /// 初始化不可变圆卡尺交互模型。
        /// </summary>
        /// <param name="id">圆卡尺唯一标识。</param>
        /// <param name="centerRowPx">圆心行坐标（单位：px）。</param>
        /// <param name="centerColumnPx">圆心列坐标（单位：px）。</param>
        /// <param name="radiusPx">中心半径（单位：px，须大于 0）。</param>
        /// <param name="halfLength1Px">径向半长（单位：px，须大于 0，决定搜索带厚度）。</param>
        /// <param name="halfLength2Px">切向半宽（单位：px，须大于 0，决定单个卡尺采样框宽度）。</param>
        /// <param name="startPhiRad">扇环起始角（单位：rad）。</param>
        /// <param name="endPhiRad">扇环结束角（单位：rad）。</param>
        /// <param name="caliperCount">卡尺采样框数量（须大于等于 0）。</param>
        public CircleCaliperHandleModel(
            string id,
            double centerRowPx,
            double centerColumnPx,
            double radiusPx,
            double halfLength1Px,
            double halfLength2Px,
            double startPhiRad,
            double endPhiRad,
            int caliperCount)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("圆卡尺标识不能为空白。", nameof(id));
            }

            RequireFinite(centerRowPx, nameof(centerRowPx), "圆心行坐标");
            RequireFinite(centerColumnPx, nameof(centerColumnPx), "圆心列坐标");
            RequirePositiveFinite(radiusPx, nameof(radiusPx), "中心半径");
            RequirePositiveFinite(halfLength1Px, nameof(halfLength1Px), "卡尺径向半长");
            RequirePositiveFinite(halfLength2Px, nameof(halfLength2Px), "卡尺切向半宽");
            RequireFinite(startPhiRad, nameof(startPhiRad), "扇环起始角");
            RequireFinite(endPhiRad, nameof(endPhiRad), "扇环结束角");
            if (caliperCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(caliperCount), caliperCount, "卡尺采样框数量不能为负数。");
            }

            Id = id;
            CenterRowPx = centerRowPx;
            CenterColumnPx = centerColumnPx;
            RadiusPx = radiusPx;
            HalfLength1Px = halfLength1Px;
            HalfLength2Px = halfLength2Px;
            StartPhiRad = startPhiRad;
            EndPhiRad = endPhiRad;
            CaliperCount = caliperCount;
        }

        /// <summary>圆卡尺唯一标识。</summary>
        public string Id { get; }

        /// <summary>圆心行坐标（单位：px）。</summary>
        public double CenterRowPx { get; }

        /// <summary>圆心列坐标（单位：px）。</summary>
        public double CenterColumnPx { get; }

        /// <summary>中心半径（单位：px）。</summary>
        public double RadiusPx { get; }

        /// <summary>径向半长（单位：px）。</summary>
        public double HalfLength1Px { get; }

        /// <summary>切向半宽（单位：px）。</summary>
        public double HalfLength2Px { get; }

        /// <summary>扇环起始角（单位：rad）。</summary>
        public double StartPhiRad { get; }

        /// <summary>扇环结束角（单位：rad）。</summary>
        public double EndPhiRad { get; }

        /// <summary>卡尺采样框数量。</summary>
        public int CaliperCount { get; }

        /// <summary>内径半径（单位：px，<c>Math.Max(0.0, RadiusPx - HalfLength1Px)</c>）。</summary>
        public double InnerRadiusPx => Math.Max(0.0, RadiusPx - HalfLength1Px);

        /// <summary>外径半径（单位：px，<c>RadiusPx + HalfLength1Px</c>）。</summary>
        public double OuterRadiusPx => RadiusPx + HalfLength1Px;

        /// <summary>
        /// 规范化的扇环扫掠角（单位：rad）：正值直接采用并按 2π 封顶；零或负值按逆时针绕回处理，重合角视为整圆 2π。
        /// </summary>
        public double SweepRad
        {
            get
            {
                double sweep = EndPhiRad - StartPhiRad;
                if (sweep > TwoPi)
                {
                    return TwoPi;
                }

                if (sweep > SweepEpsilon)
                {
                    return sweep;
                }

                double wrapped = sweep % TwoPi;
                if (wrapped < 0.0)
                {
                    wrapped += TwoPi;
                }

                return wrapped <= SweepEpsilon ? TwoPi : wrapped;
            }
        }

        /// <summary>扇环中值角（单位：rad），两端点手柄与环带携带手柄均位于该径向线上。</summary>
        public double MidPhiRad => StartPhiRad + SweepRad * 0.5;

        /// <summary>内径端点行坐标（单位：px）。</summary>
        public double InnerEndpointRowPx => CenterRowPx + InnerRadiusPx * Math.Sin(MidPhiRad);

        /// <summary>内径端点列坐标（单位：px）。</summary>
        public double InnerEndpointColumnPx => CenterColumnPx + InnerRadiusPx * Math.Cos(MidPhiRad);

        /// <summary>外径端点行坐标（单位：px）。</summary>
        public double OuterEndpointRowPx => CenterRowPx + OuterRadiusPx * Math.Sin(MidPhiRad);

        /// <summary>外径端点列坐标（单位：px）。</summary>
        public double OuterEndpointColumnPx => CenterColumnPx + OuterRadiusPx * Math.Cos(MidPhiRad);

        /// <summary>
        /// 返回仅平移圆心的新模型（保持半径、半长、半宽、起止角与采样框数量不变）。
        /// </summary>
        public CircleCaliperHandleModel WithCenter(double centerRowPx, double centerColumnPx)
        {
            return new CircleCaliperHandleModel(
                Id,
                centerRowPx,
                centerColumnPx,
                RadiusPx,
                HalfLength1Px,
                HalfLength2Px,
                StartPhiRad,
                EndPhiRad,
                CaliperCount);
        }

        /// <inheritdoc />
        public bool Equals(CircleCaliperHandleModel other)
        {
            if (ReferenceEquals(other, null))
            {
                return false;
            }

            if (ReferenceEquals(other, this))
            {
                return true;
            }

            return string.Equals(Id, other.Id, StringComparison.Ordinal)
                && CenterRowPx.Equals(other.CenterRowPx)
                && CenterColumnPx.Equals(other.CenterColumnPx)
                && RadiusPx.Equals(other.RadiusPx)
                && HalfLength1Px.Equals(other.HalfLength1Px)
                && HalfLength2Px.Equals(other.HalfLength2Px)
                && StartPhiRad.Equals(other.StartPhiRad)
                && EndPhiRad.Equals(other.EndPhiRad)
                && CaliperCount == other.CaliperCount;
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return Equals(obj as CircleCaliperHandleModel);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = StringComparer.Ordinal.GetHashCode(Id);
                hashCode = (hashCode * 397) ^ CenterRowPx.GetHashCode();
                hashCode = (hashCode * 397) ^ CenterColumnPx.GetHashCode();
                hashCode = (hashCode * 397) ^ RadiusPx.GetHashCode();
                hashCode = (hashCode * 397) ^ HalfLength1Px.GetHashCode();
                hashCode = (hashCode * 397) ^ HalfLength2Px.GetHashCode();
                hashCode = (hashCode * 397) ^ StartPhiRad.GetHashCode();
                hashCode = (hashCode * 397) ^ EndPhiRad.GetHashCode();
                hashCode = (hashCode * 397) ^ CaliperCount;
                return hashCode;
            }
        }

        private static void RequireFinite(double value, string paramName, string label)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(paramName, value, label + "必须是有限数值。");
            }
        }

        private static void RequirePositiveFinite(double value, string paramName, string label)
        {
            RequireFinite(value, paramName, label);
            if (value <= 0.0)
            {
                throw new ArgumentOutOfRangeException(paramName, value, label + "必须大于 0。");
            }
        }
    }

    /// <summary>
    /// 圆卡尺几何或交互状态变更事件参数。
    /// </summary>
    public sealed class CircleCaliperChangedEventArgs : EventArgs
    {
        /// <summary>内径端点拖拽导致的几何变更。</summary>
        public const string ReasonEndpointInner = "endpoint-inner";

        /// <summary>外径端点拖拽导致的几何变更。</summary>
        public const string ReasonEndpointOuter = "endpoint-outer";

        /// <summary>环带内部拖拽导致的整体平移。</summary>
        public const string ReasonTranslate = "translate";

        /// <summary>程序化更新导致的几何变更。</summary>
        public const string ReasonProgrammatic = "programmatic";

        /// <summary>
        /// 初始化圆卡尺变更事件参数。
        /// </summary>
        public CircleCaliperChangedEventArgs(CircleCaliperHandleModel caliper, string changeReason)
        {
            Caliper = caliper ?? throw new ArgumentNullException(nameof(caliper));
            ChangeReason = string.IsNullOrWhiteSpace(changeReason) ? ReasonProgrammatic : changeReason;
        }

        /// <summary>变更后的不可变圆卡尺模型。</summary>
        public CircleCaliperHandleModel Caliper { get; }

        /// <summary>变更原因标识："endpoint-inner" | "endpoint-outer" | "translate" | "programmatic"。</summary>
        public string ChangeReason { get; }
    }
}
