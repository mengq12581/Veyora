using System;
using System.Globalization;

using Newtonsoft.Json.Linq;

namespace Veyora.Studio.Wpf.Editors.MeasureCircle
{
    /// <summary>
    /// 测圆圆卡尺几何纯值 DTO（供编辑器与画布圆卡尺手柄双向同步，零演示数值硬编码）：
    /// 几何坐标单位 px、角度单位 rad；内外径映射：<see cref="InnerRadiusPx"/> = max(0, Radius - HalfLength1)，
    /// <see cref="OuterRadiusPx"/> = Radius + HalfLength1。
    /// </summary>
    public sealed class CircleCaliperGeometryDto : IEquatable<CircleCaliperGeometryDto>
    {
        /// <summary>初始化圆卡尺几何 DTO。</summary>
        public CircleCaliperGeometryDto(
            double centerXPx,
            double centerYPx,
            double radiusPx,
            double halfLength1Px,
            double halfLength2Px,
            double startPhiRad,
            double endPhiRad,
            double caliperSpacingPx = 0.0)
        {
            CenterXPx = centerXPx;
            CenterYPx = centerYPx;
            RadiusPx = radiusPx;
            HalfLength1Px = halfLength1Px;
            HalfLength2Px = halfLength2Px;
            StartPhiRad = startPhiRad;
            EndPhiRad = endPhiRad;
            CaliperSpacingPx = caliperSpacingPx;
        }

        /// <summary>圆心 X（图像列坐标，单位 px）。</summary>
        public double CenterXPx { get; }

        /// <summary>圆心 Y（图像行坐标，单位 px）。</summary>
        public double CenterYPx { get; }

        /// <summary>名义圆半径（单位 px）。</summary>
        public double RadiusPx { get; }

        /// <summary>卡尺径向半长（对应 mMeasInfo.Length1，单位 px）。</summary>
        public double HalfLength1Px { get; }

        /// <summary>卡尺切向半宽（对应 mMeasInfo.Length2，单位 px）。</summary>
        public double HalfLength2Px { get; }

        /// <summary>起止角起点（单位 rad）。</summary>
        public double StartPhiRad { get; }

        /// <summary>起止角终点（单位 rad）。</summary>
        public double EndPhiRad { get; }

        /// <summary>卡尺间距（对应 mMeasInfo.MeasDis，单位 px）。</summary>
        public double CaliperSpacingPx { get; }

        /// <summary>内径映射：max(0, Radius - HalfLength1)（单位 px）。</summary>
        public double InnerRadiusPx
        {
            get { return Math.Max(0.0, RadiusPx - HalfLength1Px); }
        }

        /// <summary>外径映射：Radius + HalfLength1（单位 px）。</summary>
        public double OuterRadiusPx
        {
            get { return RadiusPx + HalfLength1Px; }
        }

        /// <summary>全部数值是否为有限数。</summary>
        public bool IsFinite
        {
            get
            {
                return IsFiniteNumber(CenterXPx)
                    && IsFiniteNumber(CenterYPx)
                    && IsFiniteNumber(RadiusPx)
                    && IsFiniteNumber(HalfLength1Px)
                    && IsFiniteNumber(HalfLength2Px)
                    && IsFiniteNumber(StartPhiRad)
                    && IsFiniteNumber(EndPhiRad)
                    && IsFiniteNumber(CaliperSpacingPx);
            }
        }

        /// <inheritdoc />
        public bool Equals(CircleCaliperGeometryDto other)
        {
            if (ReferenceEquals(other, null))
            {
                return false;
            }

            return CenterXPx.Equals(other.CenterXPx)
                && CenterYPx.Equals(other.CenterYPx)
                && RadiusPx.Equals(other.RadiusPx)
                && HalfLength1Px.Equals(other.HalfLength1Px)
                && HalfLength2Px.Equals(other.HalfLength2Px)
                && StartPhiRad.Equals(other.StartPhiRad)
                && EndPhiRad.Equals(other.EndPhiRad)
                && CaliperSpacingPx.Equals(other.CaliperSpacingPx);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return Equals(obj as CircleCaliperGeometryDto);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = CenterXPx.GetHashCode();
                hash = (hash * 397) ^ CenterYPx.GetHashCode();
                hash = (hash * 397) ^ RadiusPx.GetHashCode();
                hash = (hash * 397) ^ HalfLength1Px.GetHashCode();
                hash = (hash * 397) ^ HalfLength2Px.GetHashCode();
                hash = (hash * 397) ^ StartPhiRad.GetHashCode();
                hash = (hash * 397) ^ EndPhiRad.GetHashCode();
                hash = (hash * 397) ^ CaliperSpacingPx.GetHashCode();
                return hash;
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "Center=({0:R},{1:R}) px, R={2:R} px, L1={3:R} px, L2={4:R} px, Phi=[{5:R},{6:R}] rad, Spacing={7:R} px",
                CenterXPx,
                CenterYPx,
                RadiusPx,
                HalfLength1Px,
                HalfLength2Px,
                StartPhiRad,
                EndPhiRad,
                CaliperSpacingPx);
        }

        private static bool IsFiniteNumber(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    /// <summary>
    /// 测圆结果显示配置纯值对象（对应节点参数 <c>mDisplayOverlay</c>，仅渲染层消费）：
    /// 1. 6 图层显隐开关：SearchRoi / Caliper / FeaturePoint / ResultContour / ReferenceDatum / Annotation（默认全开）；
    /// 2. 样式覆写：OK / NG 颜色、线宽（px）、字号（pt）；
    /// 3. 动态文本锚点 TextAnchorX / TextAnchorY（在 DisplayOverlay 阶段允许自绑定当前节点自身 CenterX / CenterY）与文本模板；
    /// 4. 修改本配置仅回调重绘，绝不触发算子重跑或写入历史；未知历史键写入时原位保留。
    /// </summary>
    public sealed class MeasureCircleDisplayConfig : IEquatable<MeasureCircleDisplayConfig>
    {
        /// <summary>节点参数中显示配置的键名。</summary>
        public const string DisplayOverlayKey = "mDisplayOverlay";

        /// <summary>图层键：搜索圆/区域。</summary>
        public const string KeySearchRoi = "SearchRoi";

        /// <summary>图层键：卡尺。</summary>
        public const string KeyCaliper = "Caliper";

        /// <summary>图层键：特征点。</summary>
        public const string KeyFeaturePoint = "FeaturePoint";

        /// <summary>图层键：结果轮廓。</summary>
        public const string KeyResultContour = "ResultContour";

        /// <summary>图层键：参考基准。</summary>
        public const string KeyReferenceDatum = "ReferenceDatum";

        /// <summary>图层键：文本标注。</summary>
        public const string KeyAnnotation = "Annotation";

        /// <summary>样式键：OK 颜色。</summary>
        public const string KeyOkColor = "OkColor";

        /// <summary>样式键：NG 颜色。</summary>
        public const string KeyNgColor = "NgColor";

        /// <summary>样式键：线宽（px）。</summary>
        public const string KeyLineWidthPx = "LineWidthPx";

        /// <summary>样式键：字号（pt）。</summary>
        public const string KeyFontSizePt = "FontSizePt";

        /// <summary>文本标注键：X 锚点表达式。</summary>
        public const string KeyTextAnchorX = "TextAnchorX";

        /// <summary>文本标注键：Y 锚点表达式。</summary>
        public const string KeyTextAnchorY = "TextAnchorY";

        /// <summary>文本标注键：文本模板。</summary>
        public const string KeyTextTemplate = "TextTemplate";

        /// <summary>默认 OK 颜色（对齐 Studio 运行态通过色）。</summary>
        public const string DefaultOkColorHex = "#FF4DB07A";

        /// <summary>默认 NG 颜色（对齐 Studio 运行态失败色）。</summary>
        public const string DefaultNgColorHex = "#FFE0665C";

        /// <summary>默认线宽（单位 px）。</summary>
        public const double DefaultLineWidthPx = 1.5;

        /// <summary>默认字号（单位 pt）。</summary>
        public const double DefaultFontSizePt = 11.0;

        /// <summary>默认文本模板。</summary>
        public const string DefaultTextTemplate = "{CenterX:F2}, {CenterY:F2}";

        /// <summary>默认配置（6 图层全开）。</summary>
        public static MeasureCircleDisplayConfig Default { get; } = new MeasureCircleDisplayConfig();

        /// <summary>初始化测圆结果显示配置。</summary>
        public MeasureCircleDisplayConfig(
            bool showSearchRoi = true,
            bool showCaliper = true,
            bool showFeaturePoint = true,
            bool showResultContour = true,
            bool showReferenceDatum = true,
            bool showAnnotation = true,
            string okColorHex = DefaultOkColorHex,
            string ngColorHex = DefaultNgColorHex,
            double lineWidthPx = DefaultLineWidthPx,
            double fontSizePt = DefaultFontSizePt,
            string textAnchorX = "",
            string textAnchorY = "",
            string textTemplate = DefaultTextTemplate)
        {
            ShowSearchRoi = showSearchRoi;
            ShowCaliper = showCaliper;
            ShowFeaturePoint = showFeaturePoint;
            ShowResultContour = showResultContour;
            ShowReferenceDatum = showReferenceDatum;
            ShowAnnotation = showAnnotation;
            OkColorHex = string.IsNullOrWhiteSpace(okColorHex) ? DefaultOkColorHex : okColorHex.Trim();
            NgColorHex = string.IsNullOrWhiteSpace(ngColorHex) ? DefaultNgColorHex : ngColorHex.Trim();
            LineWidthPx = lineWidthPx;
            FontSizePt = fontSizePt;
            TextAnchorX = (textAnchorX ?? string.Empty).Trim();
            TextAnchorY = (textAnchorY ?? string.Empty).Trim();
            TextTemplate = textTemplate ?? string.Empty;
        }

        /// <summary>搜索圆/区域图层是否显示。</summary>
        public bool ShowSearchRoi { get; }

        /// <summary>卡尺图层是否显示。</summary>
        public bool ShowCaliper { get; }

        /// <summary>特征点图层是否显示。</summary>
        public bool ShowFeaturePoint { get; }

        /// <summary>结果轮廓图层是否显示。</summary>
        public bool ShowResultContour { get; }

        /// <summary>参考基准图层是否显示。</summary>
        public bool ShowReferenceDatum { get; }

        /// <summary>文本标注图层是否显示。</summary>
        public bool ShowAnnotation { get; }

        /// <summary>OK 颜色覆写（十六进制，如 #FF4DB07A）。</summary>
        public string OkColorHex { get; }

        /// <summary>NG 颜色覆写（十六进制，如 #FFE0665C）。</summary>
        public string NgColorHex { get; }

        /// <summary>线宽覆写（单位 px）。</summary>
        public double LineWidthPx { get; }

        /// <summary>字号覆写（单位 pt）。</summary>
        public double FontSizePt { get; }

        /// <summary>动态文本 X 锚点表达式（DisplayOverlay 阶段允许自绑定 @节点ID:CenterX）。</summary>
        public string TextAnchorX { get; }

        /// <summary>动态文本 Y 锚点表达式（DisplayOverlay 阶段允许自绑定 @节点ID:CenterY）。</summary>
        public string TextAnchorY { get; }

        /// <summary>动态文本模板（如 {CenterX:F2}, {CenterY:F2}）。</summary>
        public string TextTemplate { get; }

        /// <summary>从 mDisplayOverlay JObject 读取配置；缺失字段回落默认值，未知键忽略（由写回时原位保留）。</summary>
        public static MeasureCircleDisplayConfig FromJObject(JObject overlay)
        {
            if (overlay == null)
            {
                return Default;
            }

            return new MeasureCircleDisplayConfig(
                ReadBool(overlay, KeySearchRoi, true),
                ReadBool(overlay, KeyCaliper, true),
                ReadBool(overlay, KeyFeaturePoint, true),
                ReadBool(overlay, KeyResultContour, true),
                ReadBool(overlay, KeyReferenceDatum, true),
                ReadBool(overlay, KeyAnnotation, true),
                ReadString(overlay, KeyOkColor, DefaultOkColorHex),
                ReadString(overlay, KeyNgColor, DefaultNgColorHex),
                ReadDouble(overlay, KeyLineWidthPx, DefaultLineWidthPx),
                ReadDouble(overlay, KeyFontSizePt, DefaultFontSizePt),
                ReadString(overlay, KeyTextAnchorX, string.Empty),
                ReadString(overlay, KeyTextAnchorY, string.Empty),
                ReadString(overlay, KeyTextTemplate, DefaultTextTemplate));
        }

        /// <summary>把配置写入目标 JObject（仅覆盖已知键，目标内未知历史键原位保留）。</summary>
        public void WriteInto(JObject overlay)
        {
            if (overlay == null)
            {
                throw new ArgumentNullException(nameof(overlay));
            }

            overlay[KeySearchRoi] = ShowSearchRoi;
            overlay[KeyCaliper] = ShowCaliper;
            overlay[KeyFeaturePoint] = ShowFeaturePoint;
            overlay[KeyResultContour] = ShowResultContour;
            overlay[KeyReferenceDatum] = ShowReferenceDatum;
            overlay[KeyAnnotation] = ShowAnnotation;
            overlay[KeyOkColor] = OkColorHex ?? DefaultOkColorHex;
            overlay[KeyNgColor] = NgColorHex ?? DefaultNgColorHex;
            overlay[KeyLineWidthPx] = LineWidthPx;
            overlay[KeyFontSizePt] = FontSizePt;
            overlay[KeyTextAnchorX] = TextAnchorX ?? string.Empty;
            overlay[KeyTextAnchorY] = TextAnchorY ?? string.Empty;
            overlay[KeyTextTemplate] = TextTemplate ?? string.Empty;
        }

        /// <summary>生成新的 JObject 快照。</summary>
        public JObject ToJObject()
        {
            var overlay = new JObject();
            WriteInto(overlay);
            return overlay;
        }

        /// <inheritdoc />
        public bool Equals(MeasureCircleDisplayConfig other)
        {
            if (ReferenceEquals(other, null))
            {
                return false;
            }

            return ShowSearchRoi == other.ShowSearchRoi
                && ShowCaliper == other.ShowCaliper
                && ShowFeaturePoint == other.ShowFeaturePoint
                && ShowResultContour == other.ShowResultContour
                && ShowReferenceDatum == other.ShowReferenceDatum
                && ShowAnnotation == other.ShowAnnotation
                && string.Equals(OkColorHex, other.OkColorHex, StringComparison.Ordinal)
                && string.Equals(NgColorHex, other.NgColorHex, StringComparison.Ordinal)
                && LineWidthPx.Equals(other.LineWidthPx)
                && FontSizePt.Equals(other.FontSizePt)
                && string.Equals(TextAnchorX, other.TextAnchorX, StringComparison.Ordinal)
                && string.Equals(TextAnchorY, other.TextAnchorY, StringComparison.Ordinal)
                && string.Equals(TextTemplate, other.TextTemplate, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return Equals(obj as MeasureCircleDisplayConfig);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = ShowSearchRoi.GetHashCode();
                hash = (hash * 397) ^ ShowCaliper.GetHashCode();
                hash = (hash * 397) ^ ShowFeaturePoint.GetHashCode();
                hash = (hash * 397) ^ ShowResultContour.GetHashCode();
                hash = (hash * 397) ^ ShowReferenceDatum.GetHashCode();
                hash = (hash * 397) ^ ShowAnnotation.GetHashCode();
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(OkColorHex ?? string.Empty);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(NgColorHex ?? string.Empty);
                hash = (hash * 397) ^ LineWidthPx.GetHashCode();
                hash = (hash * 397) ^ FontSizePt.GetHashCode();
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(TextAnchorX ?? string.Empty);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(TextAnchorY ?? string.Empty);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(TextTemplate ?? string.Empty);
                return hash;
            }
        }

        private static string ReadString(JObject obj, string key, string defaultValue)
        {
            JToken token;
            if (!obj.TryGetValue(key, out token) || token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }

            var value = token as JValue;
            if (value == null)
            {
                return defaultValue;
            }

            if (value.Type == JTokenType.String)
            {
                return ((string)value.Value ?? string.Empty).Trim();
            }

            return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? defaultValue;
        }

        private static bool ReadBool(JObject obj, string key, bool defaultValue)
        {
            JToken token;
            if (!obj.TryGetValue(key, out token) || token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }

            if (token.Type == JTokenType.Boolean)
            {
                return (bool)token;
            }

            if (token.Type == JTokenType.String)
            {
                bool parsed;
                if (bool.TryParse(((string)token ?? string.Empty).Trim(), out parsed))
                {
                    return parsed;
                }
            }

            if (token.Type == JTokenType.Integer)
            {
                return (long)token != 0L;
            }

            return defaultValue;
        }

        private static double ReadDouble(JObject obj, string key, double defaultValue)
        {
            JToken token;
            if (!obj.TryGetValue(key, out token) || token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return defaultValue;
            }

            if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer)
            {
                double value = token.Value<double>();
                return double.IsNaN(value) || double.IsInfinity(value) ? defaultValue : value;
            }

            if (token.Type == JTokenType.String)
            {
                double parsed;
                if (double.TryParse(((string)token ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
                    && !double.IsNaN(parsed)
                    && !double.IsInfinity(parsed))
                {
                    return parsed;
                }
            }

            return defaultValue;
        }
    }
}
