using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;

using Veyora.Core.Geometry;
using Veyora.Core.Roi;
using Veyora.Devices;
using Veyora.Halcon;

namespace Veyora.Studio.Wpf.Media
{
    /// <summary>
    /// 图像源稳定键：按节点运行时键（v3 为 NodeId，legacy 为 NodeName）与端口名唯一标识一个可显示图像源。
    /// 采用大小写敏感（<see cref="StringComparer.Ordinal"/>）比较，避免仅大小写不同的节点键被误判为同一图像源。
    /// </summary>
    public sealed class StudioImageSourceKey : IEquatable<StudioImageSourceKey>
    {
        /// <summary>
        /// 初始化图像源键。
        /// </summary>
        /// <param name="nodeKey">节点运行时键（非空）。</param>
        /// <param name="portName">端口名（非空，如 "Image"、"ROI"）。</param>
        public StudioImageSourceKey(string nodeKey, string portName)
        {
            if (string.IsNullOrWhiteSpace(nodeKey))
            {
                throw new ArgumentException("图像源节点运行时键不能为空。", nameof(nodeKey));
            }

            if (string.IsNullOrWhiteSpace(portName))
            {
                throw new ArgumentException("图像源端口名不能为空。", nameof(portName));
            }

            NodeKey = nodeKey;
            PortName = portName;
            KeyText = nodeKey + ":" + portName;
        }

        /// <summary>节点运行时键（v3 为 NodeId，legacy 为 NodeName）。</summary>
        public string NodeKey { get; }

        /// <summary>图像端口名（如 "Image"、"ROI"）。</summary>
        public string PortName { get; }

        /// <summary>稳定键文本，形如 <c>"nodeKey:portName"</c>。</summary>
        public string KeyText { get; }

        /// <inheritdoc />
        public bool Equals(StudioImageSourceKey other)
        {
            if (ReferenceEquals(other, null))
            {
                return false;
            }

            if (ReferenceEquals(this, other))
            {
                return true;
            }

            return string.Equals(NodeKey, other.NodeKey, StringComparison.Ordinal)
                && string.Equals(PortName, other.PortName, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return Equals(obj as StudioImageSourceKey);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                return (StringComparer.Ordinal.GetHashCode(NodeKey) * 397) ^ StringComparer.Ordinal.GetHashCode(PortName);
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return KeyText;
        }

        /// <summary>比较两个图像源键是否相等（按节点键与端口名序数比较）。</summary>
        public static bool operator ==(StudioImageSourceKey left, StudioImageSourceKey right)
        {
            if (ReferenceEquals(left, null))
            {
                return ReferenceEquals(right, null);
            }

            return left.Equals(right);
        }

        /// <summary>比较两个图像源键是否不等。</summary>
        public static bool operator !=(StudioImageSourceKey left, StudioImageSourceKey right)
        {
            return !(left == right);
        }
    }

    /// <summary>
    /// 右侧图像源下拉项（不可变描述）：包含稳定键、节点/端口显示名、展示标签与图像元数据。
    /// </summary>
    public sealed class StudioImageSourceItem
    {
        /// <summary>
        /// 初始化图像源下拉项。
        /// </summary>
        /// <param name="key">图像源稳定键。</param>
        /// <param name="nodeName">节点显示名。</param>
        /// <param name="portDisplayName">端口显示名。</param>
        /// <param name="widthPx">图像宽度（单位：px）。</param>
        /// <param name="heightPx">图像高度（单位：px）。</param>
        /// <param name="channelCount">通道数。</param>
        /// <param name="hasReducedDomain">原始帧是否带降域（仅用于展示诊断，不影响显示帧副本）。</param>
        public StudioImageSourceItem(
            StudioImageSourceKey key,
            string nodeName,
            string portDisplayName,
            int widthPx,
            int heightPx,
            int channelCount,
            bool hasReducedDomain)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (string.IsNullOrWhiteSpace(nodeName))
            {
                throw new ArgumentException("图像源节点显示名不能为空。", nameof(nodeName));
            }

            if (string.IsNullOrWhiteSpace(portDisplayName))
            {
                throw new ArgumentException("图像源端口显示名不能为空。", nameof(portDisplayName));
            }

            if (widthPx < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(widthPx), widthPx, "图像宽度不能为负数。");
            }

            if (heightPx < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(heightPx), heightPx, "图像高度不能为负数。");
            }

            if (channelCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(channelCount), channelCount, "图像通道数不能为负数。");
            }

            Key = key;
            NodeName = nodeName;
            PortDisplayName = portDisplayName;
            WidthPx = widthPx;
            HeightPx = heightPx;
            ChannelCount = channelCount;
            HasReducedDomain = hasReducedDomain;
            DisplayLabel = string.Format(
                CultureInfo.InvariantCulture,
                "{0}.{1} ({2}×{3})",
                NodeName,
                PortDisplayName,
                WidthPx,
                HeightPx);
        }

        /// <summary>图像源稳定键。</summary>
        public StudioImageSourceKey Key { get; }

        /// <summary>节点显示名。</summary>
        public string NodeName { get; }

        /// <summary>端口显示名。</summary>
        public string PortDisplayName { get; }

        /// <summary>下拉展示标签，形如 <c>"图像采集0.图像 (640×480)"</c>。</summary>
        public string DisplayLabel { get; }

        /// <summary>图像宽度（单位：px）。</summary>
        public int WidthPx { get; }

        /// <summary>图像高度（单位：px）。</summary>
        public int HeightPx { get; }

        /// <summary>通道数。</summary>
        public int ChannelCount { get; }

        /// <summary>原始帧是否带降域。</summary>
        public bool HasReducedDomain { get; }
    }

    /// <summary>
    /// 图像源条目：把展示元数据与单帧独立副本绑定，供 <see cref="StudioRunMediaSnapshot"/> 接管所有权。
    /// </summary>
    public sealed class StudioImageSourceEntry
    {
        /// <summary>
        /// 由独立帧副本与节点/端口信息构造图像源条目；构造成功后由接收方（<see cref="StudioRunMediaSnapshot"/>）接管帧所有权。
        /// </summary>
        /// <param name="nodeKey">节点运行时键。</param>
        /// <param name="nodeName">节点显示名（为空时回退节点运行时键）。</param>
        /// <param name="portName">端口名。</param>
        /// <param name="portDisplayName">端口显示名（为空时回退端口名）。</param>
        /// <param name="frame">独立帧副本（非空，所有权交由快照接管）。</param>
        /// <param name="hasReducedDomain">可选：显式标记原始帧是否带降域；为空时取 <paramref name="frame"/> 自带标记。</param>
        public StudioImageSourceEntry(
            string nodeKey,
            string nodeName,
            string portName,
            string portDisplayName,
            VisionFrameSnapshot frame,
            bool? hasReducedDomain = null)
        {
            if (frame == null)
            {
                throw new ArgumentNullException(nameof(frame));
            }

            var key = new StudioImageSourceKey(nodeKey, portName);
            string safeNodeName = string.IsNullOrWhiteSpace(nodeName) ? nodeKey : nodeName;
            string safePortDisplayName = string.IsNullOrWhiteSpace(portDisplayName) ? portName : portDisplayName;
            bool reduced = hasReducedDomain.HasValue ? hasReducedDomain.Value : frame.HasReducedDomain;

            Frame = frame;
            Item = new StudioImageSourceItem(
                key,
                safeNodeName,
                safePortDisplayName,
                frame.WidthPx,
                frame.HeightPx,
                frame.ChannelCount,
                reduced);
        }

        /// <summary>图像源下拉项元数据。</summary>
        public StudioImageSourceItem Item { get; }

        /// <summary>由快照接管的独立帧副本；调用方不得自行释放。</summary>
        public VisionFrameSnapshot Frame { get; }
    }

    /// <summary>
    /// 单个节点输出端口的不可变格式化值快照。
    /// </summary>
    public sealed class StudioPortValueSnapshot
    {
        /// <summary>
        /// 直接以已格式化文本构造端口值快照；<paramref name="hasValue"/> 为 false 时格式化文本恒为“—”。
        /// </summary>
        public StudioPortValueSnapshot(string nodeKey, string portName, string formattedValue, bool hasValue)
        {
            if (string.IsNullOrWhiteSpace(nodeKey))
            {
                throw new ArgumentException("端口值节点运行时键不能为空。", nameof(nodeKey));
            }

            if (string.IsNullOrWhiteSpace(portName))
            {
                throw new ArgumentException("端口值端口名不能为空。", nameof(portName));
            }

            NodeKey = nodeKey;
            PortName = portName;
            HasValue = hasValue;
            FormattedValue = hasValue && !string.IsNullOrEmpty(formattedValue)
                ? formattedValue
                : StudioPortValueFormatter.EmptyValueText;
        }

        /// <summary>节点运行时键。</summary>
        public string NodeKey { get; }

        /// <summary>端口名。</summary>
        public string PortName { get; }

        /// <summary>格式化后的展示文本；无真实值时恒为“—”。</summary>
        public string FormattedValue { get; }

        /// <summary>是否有真实端口值。</summary>
        public bool HasValue { get; }

        /// <summary>
        /// 由原始端口值（来自数据总线）经 <see cref="StudioPortValueFormatter"/> 格式化后构建快照；
        /// 原始值为 <c>null</c>、<see cref="DBNull"/> 或格式化结果为空态时标记为无值。
        /// </summary>
        public static StudioPortValueSnapshot Create(string nodeKey, string portName, object rawValue)
        {
            string formatted = StudioPortValueFormatter.Format(rawValue);
            bool hasValue = rawValue != null
                && !ReferenceEquals(rawValue, DBNull.Value)
                && !string.Equals(formatted, StudioPortValueFormatter.EmptyValueText, StringComparison.Ordinal);
            return new StudioPortValueSnapshot(nodeKey, portName, formatted, hasValue);
        }
    }

    /// <summary>
    /// 单轮运行的媒体与端口值快照：持有全部图像源独立帧副本与不可变端口值表；
    /// <see cref="Dispose"/> 幂等释放内部全部 <see cref="VisionFrameSnapshot"/>，调用方不得在释放后使用帧。
    /// </summary>
    public sealed class StudioRunMediaSnapshot : IDisposable
    {
        private readonly ReadOnlyCollection<StudioImageSourceItem> _imageSources;
        private readonly Dictionary<StudioImageSourceKey, VisionFrameSnapshot> _frames;
        private readonly Dictionary<PortKey, StudioPortValueSnapshot> _portValues;
        private int _disposed;

        /// <summary>
        /// 构造一次运行的媒体与端口值快照；构造成功后接管全部条目帧的所有权（构造失败时不接管，由调用方负责释放）。
        /// </summary>
        /// <param name="generationId">运行代际号（单调递增，用于过滤迟到快照）。</param>
        /// <param name="imageSources">图像源条目集合，可为空。</param>
        /// <param name="portValues">端口值快照集合，可为空；同一节点/端口重复登记将抛出异常。</param>
        public StudioRunMediaSnapshot(
            long generationId,
            IEnumerable<StudioImageSourceEntry> imageSources = null,
            IEnumerable<StudioPortValueSnapshot> portValues = null)
        {
            GenerationId = generationId;

            var items = new List<StudioImageSourceItem>();
            var frames = new Dictionary<StudioImageSourceKey, VisionFrameSnapshot>();
            if (imageSources != null)
            {
                foreach (StudioImageSourceEntry entry in imageSources)
                {
                    if (entry == null)
                    {
                        throw new ArgumentException("图像源条目不得为空。", nameof(imageSources));
                    }

                    if (frames.ContainsKey(entry.Item.Key))
                    {
                        throw new ArgumentException("图像源键重复：" + entry.Item.Key.KeyText, nameof(imageSources));
                    }

                    frames.Add(entry.Item.Key, entry.Frame);
                    items.Add(entry.Item);
                }
            }

            var values = new Dictionary<PortKey, StudioPortValueSnapshot>();
            if (portValues != null)
            {
                foreach (StudioPortValueSnapshot value in portValues)
                {
                    if (value == null)
                    {
                        throw new ArgumentException("端口值快照不得为空。", nameof(portValues));
                    }

                    var key = new PortKey(value.NodeKey, value.PortName);
                    if (values.ContainsKey(key))
                    {
                        throw new ArgumentException("端口值重复：" + value.NodeKey + ":" + value.PortName, nameof(portValues));
                    }

                    values.Add(key, value);
                }
            }

            _imageSources = Array.AsReadOnly(items.ToArray());
            _frames = frames;
            _portValues = values;
        }

        /// <summary>本次运行的代际号。</summary>
        public long GenerationId { get; }

        /// <summary>按构造顺序返回的只读图像源下拉项列表；无图像源时为空列表。</summary>
        public IReadOnlyList<StudioImageSourceItem> ImageSources
        {
            get { return _imageSources; }
        }

        /// <summary>
        /// 是否仍有图像源可显示。
        /// </summary>
        public bool HasImageSources
        {
            get { return _imageSources.Count > 0; }
        }

        /// <summary>
        /// 按图像源键获取独立帧副本引用（只读借用；所有权仍归本快照，调用方不得释放或缓存跨轮使用）。
        /// 键不存在或快照已释放时返回 false。
        /// </summary>
        public bool TryGetFrame(StudioImageSourceKey key, out VisionFrameSnapshot snapshot)
        {
            snapshot = null;
            if (key == null || Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            return _frames.TryGetValue(key, out snapshot) && snapshot != null;
        }

        /// <summary>
        /// 按节点运行时键与端口名获取端口格式化值。
        /// 显式登记的端口值优先；未登记但存在同名图像源帧时回退为图像摘要 <c>"W×H (Cch)"</c>；
        /// 无值、键不存在或快照已释放时返回 false。
        /// </summary>
        public bool TryGetPortValue(string nodeKey, string portName, out string formattedValue)
        {
            formattedValue = null;
            if (Volatile.Read(ref _disposed) != 0
                || string.IsNullOrWhiteSpace(nodeKey)
                || string.IsNullOrWhiteSpace(portName))
            {
                return false;
            }

            StudioPortValueSnapshot snapshot;
            if (_portValues.TryGetValue(new PortKey(nodeKey, portName), out snapshot))
            {
                if (!snapshot.HasValue)
                {
                    return false;
                }

                formattedValue = snapshot.FormattedValue;
                return true;
            }

            VisionFrameSnapshot frame;
            if (_frames.TryGetValue(new StudioImageSourceKey(nodeKey, portName), out frame) && frame != null)
            {
                formattedValue = StudioPortValueFormatter.FormatImageSummary(frame.WidthPx, frame.HeightPx, frame.ChannelCount);
                return true;
            }

            return false;
        }

        /// <summary>
        /// 幂等释放内部全部帧副本与端口值表；第二次及以后调用不执行任何操作。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            VisionFrameSnapshot[] frames = new VisionFrameSnapshot[_frames.Count];
            _frames.Values.CopyTo(frames, 0);
            _frames.Clear();
            _portValues.Clear();

            List<Exception> failures = null;
            for (int i = frames.Length - 1; i >= 0; i--)
            {
                VisionFrameSnapshot frame = frames[i];
                if (frame == null)
                {
                    continue;
                }

                try
                {
                    frame.Dispose();
                }
                catch (Exception ex)
                {
                    if (failures == null)
                    {
                        failures = new List<Exception>();
                    }

                    failures.Add(ex);
                }
            }

            if (failures != null)
            {
                throw new AggregateException("释放运行媒体快照时发生异常。", failures);
            }
        }

        private struct PortKey : IEquatable<PortKey>
        {
            public PortKey(string nodeKey, string portName)
            {
                NodeKey = nodeKey;
                PortName = portName;
            }

            public string NodeKey { get; }

            public string PortName { get; }

            public bool Equals(PortKey other)
            {
                return string.Equals(NodeKey, other.NodeKey, StringComparison.Ordinal)
                    && string.Equals(PortName, other.PortName, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is PortKey && Equals((PortKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (StringComparer.Ordinal.GetHashCode(NodeKey) * 397)
                        ^ StringComparer.Ordinal.GetHashCode(PortName);
                }
            }
        }
    }

    /// <summary>
    /// 端口值统一格式化器：把数据总线输出的原始对象转换为界面可读文本（纯静态、无状态、与区域设置无关）。
    /// </summary>
    public static class StudioPortValueFormatter
    {
        /// <summary>无值或空态占位文本。</summary>
        public const string EmptyValueText = "—";

        private const int MaxFractionDigits = 4;
        private const int MaxCollectionPreviewCount = 4;
        private const int MaxNestedCollectionDepth = 2;

        /// <summary>
        /// 格式化任意原始端口值：数值最多保留 4 位小数并去尾零，几何/图像/集合分别汇总展示，空值与 <see cref="DBNull"/> 返回“—”。
        /// </summary>
        public static string Format(object rawValue)
        {
            return FormatCore(rawValue, 0);
        }

        /// <summary>
        /// 把图像尺寸与通道数格式化为摘要文本，形如 <c>"640×480 (1ch)"</c>。
        /// </summary>
        public static string FormatImageSummary(int widthPx, int heightPx, int channelCount)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}×{1} ({2}ch)",
                widthPx,
                heightPx,
                channelCount);
        }

        private static string FormatCore(object rawValue, int depth)
        {
            if (rawValue == null || rawValue == DBNull.Value)
            {
                return EmptyValueText;
            }

            string text = rawValue as string;
            if (text != null)
            {
                return string.IsNullOrWhiteSpace(text) ? EmptyValueText : text;
            }

            if (rawValue is double)
            {
                return FormatDouble((double)rawValue);
            }

            if (rawValue is float)
            {
                return FormatDouble((float)rawValue);
            }

            if (rawValue is decimal)
            {
                return FormatDecimal((decimal)rawValue);
            }

            if (rawValue is bool)
            {
                return (bool)rawValue ? "true" : "false";
            }

            if (rawValue is int)
            {
                return ((int)rawValue).ToString(CultureInfo.InvariantCulture);
            }

            if (rawValue is long)
            {
                return ((long)rawValue).ToString(CultureInfo.InvariantCulture);
            }

            if (rawValue is short)
            {
                return ((short)rawValue).ToString(CultureInfo.InvariantCulture);
            }

            if (rawValue is byte)
            {
                return ((byte)rawValue).ToString(CultureInfo.InvariantCulture);
            }

            if (rawValue is sbyte)
            {
                return ((sbyte)rawValue).ToString(CultureInfo.InvariantCulture);
            }

            if (rawValue is uint)
            {
                return ((uint)rawValue).ToString(CultureInfo.InvariantCulture);
            }

            if (rawValue is ulong)
            {
                return ((ulong)rawValue).ToString(CultureInfo.InvariantCulture);
            }

            if (rawValue is ushort)
            {
                return ((ushort)rawValue).ToString(CultureInfo.InvariantCulture);
            }

            VisionFrameSnapshot frame = rawValue as VisionFrameSnapshot;
            if (frame != null)
            {
                return FormatImageSummary(frame.WidthPx, frame.HeightPx, frame.ChannelCount);
            }

            if (rawValue is ImageCoordinate)
            {
                ImageCoordinate coordinate = (ImageCoordinate)rawValue;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "行 {0}, 列 {1} px",
                    FormatDouble(coordinate.RowPx),
                    FormatDouble(coordinate.ColumnPx));
            }

            if (rawValue is Point2D)
            {
                Point2D point = (Point2D)rawValue;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "X {0}, Y {1} mm",
                    FormatDouble(point.XMm),
                    FormatDouble(point.YMm));
            }

            if (rawValue is ImagePosePx)
            {
                ImagePosePx pose = (ImagePosePx)rawValue;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "行 {0}, 列 {1}, 角度 {2}°",
                    FormatDouble(pose.RowPx),
                    FormatDouble(pose.ColumnPx),
                    FormatDouble(pose.AngleDeg));
            }

            if (rawValue is ImageCirclePx)
            {
                ImageCirclePx circle = (ImageCirclePx)rawValue;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "圆心(行 {0}, 列 {1}), 半径 {2} px",
                    FormatDouble(circle.CenterRowPx),
                    FormatDouble(circle.CenterColumnPx),
                    FormatDouble(circle.RadiusPx));
            }

            if (rawValue is ImageLinePx)
            {
                ImageLinePx line = (ImageLinePx)rawValue;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "(行 {0}, 列 {1}) → (行 {2}, 列 {3}) px",
                    FormatDouble(line.StartRowPx),
                    FormatDouble(line.StartColumnPx),
                    FormatDouble(line.EndRowPx),
                    FormatDouble(line.EndColumnPx));
            }

            if (rawValue is ImageRotatedRectPx)
            {
                ImageRotatedRectPx rect = (ImageRotatedRectPx)rawValue;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "中心(行 {0}, 列 {1}), 角度 {2}°, 半长 {3}×{4} px",
                    FormatDouble(rect.CenterRowPx),
                    FormatDouble(rect.CenterColumnPx),
                    FormatDouble(rect.PhiRad * (180.0 / Math.PI)),
                    FormatDouble(rect.HalfLength1Px),
                    FormatDouble(rect.HalfLength2Px));
            }

            if (rawValue is ImageRectanglePx)
            {
                ImageRectanglePx rectangle = (ImageRectanglePx)rawValue;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "行 {0}..{1}, 列 {2}..{3} px",
                    FormatDouble(rectangle.Row1Px),
                    FormatDouble(rectangle.Row2Px),
                    FormatDouble(rectangle.Column1Px),
                    FormatDouble(rectangle.Column2Px));
            }

            if (rawValue is AffineMatrix2D)
            {
                AffineMatrix2D matrix = (AffineMatrix2D)rawValue;
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "[{0}, {1}, {2}; {3}, {4}, {5}]",
                    FormatDouble(matrix.M00),
                    FormatDouble(matrix.M01),
                    FormatDouble(matrix.M02),
                    FormatDouble(matrix.M10),
                    FormatDouble(matrix.M11),
                    FormatDouble(matrix.M12));
            }

            RoiShape roi = rawValue as RoiShape;
            if (roi != null)
            {
                return FormatRoi(roi);
            }

            CapturedFrameInfo frameInfo = rawValue as CapturedFrameInfo;
            if (frameInfo != null)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "相机 {0}, 帧 #{1}, {2}×{3}",
                    string.IsNullOrWhiteSpace(frameInfo.CameraId) ? EmptyValueText : frameInfo.CameraId,
                    frameInfo.FrameSequence,
                    frameInfo.WidthPx,
                    frameInfo.HeightPx);
            }

            BoardPoint boardPoint = rawValue as BoardPoint;
            if (boardPoint != null)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "像素(行 {0}, 列 {1}) → X {2}, Y {3} mm",
                    FormatDouble(boardPoint.Pixel.RowPx),
                    FormatDouble(boardPoint.Pixel.ColumnPx),
                    FormatDouble(boardPoint.Physical.XMm),
                    FormatDouble(boardPoint.Physical.YMm));
            }

            IEnumerable enumerable = rawValue as IEnumerable;
            if (enumerable != null)
            {
                return FormatCollection(enumerable, depth);
            }

            string fallback = rawValue.ToString();
            return string.IsNullOrWhiteSpace(fallback) ? EmptyValueText : fallback;
        }

        private static string FormatRoi(RoiShape roi)
        {
            CircleRoiShape circle = roi as CircleRoiShape;
            if (circle != null)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "圆 ROI(行 {0}, 列 {1}, 半径 {2} px)",
                    FormatDouble(circle.CenterRowPx),
                    FormatDouble(circle.CenterColumnPx),
                    FormatDouble(circle.RadiusPx));
            }

            AnnulusRoiShape annulus = roi as AnnulusRoiShape;
            if (annulus != null)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "圆环 ROI(行 {0}, 列 {1}, 内径 {2}, 外径 {3} px)",
                    FormatDouble(annulus.CenterRowPx),
                    FormatDouble(annulus.CenterColumnPx),
                    FormatDouble(annulus.InnerRadiusPx),
                    FormatDouble(annulus.OuterRadiusPx));
            }

            Rectangle1RoiShape rectangle1 = roi as Rectangle1RoiShape;
            if (rectangle1 != null)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "矩形 ROI(行 {0}..{1}, 列 {2}..{3} px)",
                    FormatDouble(rectangle1.Row1Px),
                    FormatDouble(rectangle1.Row2Px),
                    FormatDouble(rectangle1.Column1Px),
                    FormatDouble(rectangle1.Column2Px));
            }

            Rectangle2RoiShape rectangle2 = roi as Rectangle2RoiShape;
            if (rectangle2 != null)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "旋转矩形 ROI(行 {0}, 列 {1}, 角度 {2}°, 半长 {3}×{4} px)",
                    FormatDouble(rectangle2.CenterRowPx),
                    FormatDouble(rectangle2.CenterColumnPx),
                    FormatDouble(rectangle2.PhiRad * (180.0 / Math.PI)),
                    FormatDouble(rectangle2.HalfLength1Px),
                    FormatDouble(rectangle2.HalfLength2Px));
            }

            LineRoiShape line = roi as LineRoiShape;
            if (line != null)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "线段 ROI(行 {0}, 列 {1} → 行 {2}, 列 {3} px)",
                    FormatDouble(line.StartRowPx),
                    FormatDouble(line.StartColumnPx),
                    FormatDouble(line.EndRowPx),
                    FormatDouble(line.EndColumnPx));
            }

            PointRoiShape point = roi as PointRoiShape;
            if (point != null)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "点 ROI(行 {0}, 列 {1} px)",
                    FormatDouble(point.RowPx),
                    FormatDouble(point.ColumnPx));
            }

            return "ROI(" + roi.Kind + ")";
        }

        private static string FormatCollection(IEnumerable items, int depth)
        {
            if (depth >= MaxNestedCollectionDepth)
            {
                return "…";
            }

            var preview = new List<string>();
            int total = 0;
            foreach (object item in items)
            {
                total++;
                if (preview.Count < MaxCollectionPreviewCount)
                {
                    preview.Add(FormatCore(item, depth + 1));
                }
            }

            if (total == 0)
            {
                return "[]";
            }

            string body = string.Join(", ", preview);
            return total > preview.Count ? "[" + body + ", …]" : "[" + body + "]";
        }

        private static string FormatDouble(double value)
        {
            if (double.IsNaN(value))
            {
                return "NaN";
            }

            if (double.IsPositiveInfinity(value))
            {
                return "+∞";
            }

            if (double.IsNegativeInfinity(value))
            {
                return "-∞";
            }

            double rounded = Math.Round(value, MaxFractionDigits, MidpointRounding.AwayFromZero);
            if (rounded == 0.0)
            {
                return "0";
            }

            return rounded.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static string FormatDecimal(decimal value)
        {
            decimal rounded = Math.Round(value, MaxFractionDigits, MidpointRounding.AwayFromZero);
            if (rounded == 0m)
            {
                return "0";
            }

            return rounded.ToString("0.####", CultureInfo.InvariantCulture);
        }
    }
}
