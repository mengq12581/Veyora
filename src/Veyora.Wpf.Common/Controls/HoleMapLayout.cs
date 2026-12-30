using System;
using System.Collections.Generic;
using System.Windows;
using Veyora.Wpf.Common.Models;

namespace Veyora.Wpf.Common.Controls
{
    /// <summary>单个孔位节点的布局结果（DIP 坐标）。</summary>
    public sealed class HoleMapNodeLayout
    {
        /// <summary>创建节点布局。</summary>
        public HoleMapNodeLayout(HoleMapItem item, Rect bounds, bool isCoordinateMode)
        {
            Item = item;
            Bounds = bounds;
            IsCoordinateMode = isCoordinateMode;
        }

        /// <summary>对应的孔位节点。</summary>
        public HoleMapItem Item { get; }

        /// <summary>节点外接矩形（DIP）。</summary>
        public Rect Bounds { get; }

        /// <summary>true 表示按归一化物理坐标定位；false 表示自动网格定位。</summary>
        public bool IsCoordinateMode { get; }

        /// <summary>节点中心点（DIP）。</summary>
        public Point Center
        {
            get { return new Point(Bounds.X + Bounds.Width * 0.5, Bounds.Y + Bounds.Height * 0.5); }
        }
    }

    /// <summary>工件 / 分面轮廓框布局结果（DIP 坐标）。</summary>
    public sealed class HoleMapFrameLayout
    {
        /// <summary>创建轮廓框布局。</summary>
        public HoleMapFrameLayout(Rect bounds, string label, bool isPartFrame, string partSlot, string face)
        {
            Bounds = bounds;
            Label = label ?? string.Empty;
            IsPartFrame = isPartFrame;
            PartSlot = partSlot ?? string.Empty;
            Face = face ?? string.Empty;
        }

        /// <summary>轮廓框矩形（DIP）。</summary>
        public Rect Bounds { get; }

        /// <summary>轮廓框标签，如 "左件 L" / "A 面"。</summary>
        public string Label { get; }

        /// <summary>是否为整件轮廓框（false 为分面轮廓框）。</summary>
        public bool IsPartFrame { get; }

        /// <summary>所属件槽位。</summary>
        public string PartSlot { get; }

        /// <summary>所属面标识。</summary>
        public string Face { get; }
    }

    /// <summary>孔位分布布局计算结果。</summary>
    public sealed class HoleMapLayoutResult
    {
        /// <summary>创建布局结果。</summary>
        public HoleMapLayoutResult(IReadOnlyList<HoleMapNodeLayout> nodes, IReadOnlyList<HoleMapFrameLayout> frames)
        {
            Nodes = nodes;
            Frames = frames;
        }

        /// <summary>全部可见孔位节点。</summary>
        public IReadOnlyList<HoleMapNodeLayout> Nodes { get; }

        /// <summary>全部轮廓框（先绘制于底层）。</summary>
        public IReadOnlyList<HoleMapFrameLayout> Frames { get; }
    }

    /// <summary>
    /// 纯几何布局引擎：与视觉树无关，便于无界面 STA 单元测试直接验证 27 / 54 孔排布、分面过滤与归一化坐标映射。
    /// 布局规则：
    /// 1. 双件模式下按 PartSlot 左右并排隔离为多个整件面板，各件内部按面（A|B）再分栏；
    /// 2. 同一面内全部孔位具备有限归一化坐标时按坐标等比映射，否则自动按 ceil(sqrt(n)) 列等距网格排列；
    /// 3. 节点直径钳制在 [MinNodeDiameter, MaxNodeDiameter]，默认区间内不重叠。
    /// </summary>
    public static class HoleMapLayoutEngine
    {
        /// <summary>节点最小直径（DIP）。</summary>
        public const double MinNodeDiameter = 22.0;

        /// <summary>节点最大直径（DIP）。</summary>
        public const double MaxNodeDiameter = 34.0;

        /// <summary>坐标模式下的默认节点直径（DIP）。</summary>
        public const double PreferredNodeDiameter = 26.0;

        /// <summary>画布外边距（DIP）。</summary>
        public const double CanvasPadding = 12.0;

        /// <summary>双件面板间距（DIP）。</summary>
        public const double PartGap = 16.0;

        /// <summary>分面栏间距（DIP）。</summary>
        public const double FaceGap = 10.0;

        /// <summary>件 / 面标签预留高度（DIP）。</summary>
        public const double LabelHeight = 16.0;

        /// <summary>面板内边距（DIP）。</summary>
        public const double PanelInnerMargin = 8.0;

        /// <summary>
        /// 计算孔位布局。宽度或高度非正时返回空布局。
        /// </summary>
        public static HoleMapLayoutResult Compute(
            IEnumerable<HoleMapItem> items,
            bool isDualPartMode,
            string activeFaceFilter,
            double width,
            double height)
        {
            List<HoleMapNodeLayout> nodeLayouts = new List<HoleMapNodeLayout>();
            List<HoleMapFrameLayout> frames = new List<HoleMapFrameLayout>();
            HoleMapLayoutResult empty = new HoleMapLayoutResult(nodeLayouts, frames);
            if (items == null || double.IsNaN(width) || double.IsNaN(height) || width <= 0.0 || height <= 0.0)
            {
                return empty;
            }

            string filter = string.IsNullOrWhiteSpace(activeFaceFilter) ? null : activeFaceFilter.Trim();
            List<HoleMapItem> visible = new List<HoleMapItem>();
            foreach (HoleMapItem item in items)
            {
                if (item == null)
                {
                    continue;
                }

                if (filter != null && !string.Equals(item.Face ?? string.Empty, filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                visible.Add(item);
            }

            if (visible.Count == 0)
            {
                return empty;
            }

            // 按件槽位分组；单件模式全部归入空槽位。
            List<string> partOrder = new List<string>();
            Dictionary<string, List<HoleMapItem>> partGroups = new Dictionary<string, List<HoleMapItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (HoleMapItem item in visible)
            {
                string slot = isDualPartMode ? (item.PartSlot ?? string.Empty) : string.Empty;
                List<HoleMapItem> list;
                if (!partGroups.TryGetValue(slot, out list))
                {
                    list = new List<HoleMapItem>();
                    partGroups[slot] = list;
                    partOrder.Add(slot);
                }

                list.Add(item);
            }

            partOrder.Sort(StringComparer.OrdinalIgnoreCase);

            double contentX = CanvasPadding;
            double contentY = CanvasPadding;
            double contentW = width - 2.0 * CanvasPadding;
            double contentH = height - 2.0 * CanvasPadding;
            if (contentW <= 0.0 || contentH <= 0.0)
            {
                return empty;
            }

            int partCount = partOrder.Count;
            double panelW = (contentW - PartGap * (partCount - 1)) / partCount;
            if (panelW <= 0.0)
            {
                return empty;
            }

            for (int p = 0; p < partCount; p++)
            {
                string slot = partOrder[p];
                Rect panelRect = new Rect(contentX + p * (panelW + PartGap), contentY, panelW, contentH);
                string partLabel = FormatPartLabel(slot, partCount);
                if (partLabel.Length > 0)
                {
                    frames.Add(new HoleMapFrameLayout(panelRect, partLabel, true, slot, null));
                }

                double panelInnerX = panelRect.X + PanelInnerMargin;
                double panelInnerY = panelRect.Y + PanelInnerMargin + (partLabel.Length > 0 ? LabelHeight : 0.0);
                double panelInnerW = panelRect.Width - 2.0 * PanelInnerMargin;
                double panelInnerH = panelRect.Height - 2.0 * PanelInnerMargin - (partLabel.Length > 0 ? LabelHeight : 0.0);
                if (panelInnerW <= 0.0 || panelInnerH <= 0.0)
                {
                    continue;
                }

                // 按面分组（A / B ...）。
                List<string> faceOrder = new List<string>();
                Dictionary<string, List<HoleMapItem>> faceGroups = new Dictionary<string, List<HoleMapItem>>(StringComparer.OrdinalIgnoreCase);
                foreach (HoleMapItem item in partGroups[slot])
                {
                    string face = item.Face ?? string.Empty;
                    List<HoleMapItem> list;
                    if (!faceGroups.TryGetValue(face, out list))
                    {
                        list = new List<HoleMapItem>();
                        faceGroups[face] = list;
                        faceOrder.Add(face);
                    }

                    list.Add(item);
                }

                faceOrder.Sort(StringComparer.OrdinalIgnoreCase);
                int faceCount = faceOrder.Count;
                double faceW = (panelInnerW - FaceGap * (faceCount - 1)) / faceCount;
                if (faceW <= 0.0)
                {
                    continue;
                }

                for (int f = 0; f < faceCount; f++)
                {
                    string face = faceOrder[f];
                    Rect faceRect = new Rect(panelInnerX + f * (faceW + FaceGap), panelInnerY, faceW, panelInnerH);
                    string faceLabel = face.Length > 0 ? face + " 面" : string.Empty;
                    if (faceLabel.Length > 0)
                    {
                        frames.Add(new HoleMapFrameLayout(faceRect, faceLabel, false, slot, face));
                    }

                    double labelSpace = faceLabel.Length > 0 ? LabelHeight : 0.0;
                    // 极小画布下减边距可能得到负宽高，构造 Rect 前必须先钳制为非负，避免 ArgumentException。
                    double faceContentW = Math.Max(0.0, faceRect.Width - 8.0);
                    double faceContentH = Math.Max(0.0, faceRect.Height - labelSpace - 6.0);
                    if (faceContentW <= 0.0 || faceContentH <= 0.0)
                    {
                        continue;
                    }

                    Rect contentRect = new Rect(
                        faceRect.X + 4.0,
                        faceRect.Y + labelSpace + 2.0,
                        faceContentW,
                        faceContentH);

                    List<HoleMapItem> faceItems = faceGroups[face];
                    bool coordinateMode = true;
                    foreach (HoleMapItem item in faceItems)
                    {
                        if (!item.HasNormalizedPosition)
                        {
                            coordinateMode = false;
                            break;
                        }
                    }

                    if (coordinateMode)
                    {
                        AddCoordinateNodes(faceItems, contentRect, nodeLayouts);
                    }
                    else
                    {
                        AddGridNodes(faceItems, contentRect, nodeLayouts);
                    }
                }
            }

            return new HoleMapLayoutResult(nodeLayouts, frames);
        }

        private static string FormatPartLabel(string slot, int partCount)
        {
            if (partCount <= 1 && string.IsNullOrEmpty(slot))
            {
                return string.Empty;
            }

            if (string.IsNullOrEmpty(slot))
            {
                return string.Empty;
            }

            if (string.Equals(slot, "L", StringComparison.OrdinalIgnoreCase))
            {
                return "左件 L";
            }

            if (string.Equals(slot, "R", StringComparison.OrdinalIgnoreCase))
            {
                return "右件 R";
            }

            return slot;
        }

        private static void AddCoordinateNodes(List<HoleMapItem> items, Rect contentRect, List<HoleMapNodeLayout> output)
        {
            double diameter = PreferredNodeDiameter;
            double radius = diameter * 0.5;
            double usableW = Math.Max(0.0, contentRect.Width - diameter);
            double usableH = Math.Max(0.0, contentRect.Height - diameter);
            foreach (HoleMapItem item in items)
            {
                double nx = Clamp01(item.NormalizedX);
                double ny = Clamp01(item.NormalizedY);
                double cx = contentRect.X + radius + nx * usableW;
                double cy = contentRect.Y + radius + ny * usableH;
                output.Add(new HoleMapNodeLayout(
                    item,
                    new Rect(cx - radius, cy - radius, diameter, diameter),
                    true));
            }
        }

        private static void AddGridNodes(List<HoleMapItem> items, Rect contentRect, List<HoleMapNodeLayout> output)
        {
            int count = items.Count;
            if (count == 0)
            {
                return;
            }

            int columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(count)));
            int rows = (int)Math.Ceiling((double)count / columns);
            double cellW = contentRect.Width / columns;
            double cellH = contentRect.Height / rows;
            double diameter = Math.Min(MaxNodeDiameter, Math.Min(cellW, cellH) - 4.0);
            if (diameter < MinNodeDiameter)
            {
                diameter = MinNodeDiameter;
            }

            double radius = diameter * 0.5;
            for (int i = 0; i < count; i++)
            {
                int row = i / columns;
                int col = i % columns;
                int rowStart = row * columns;
                int rowCount = Math.Min(columns, count - rowStart);
                double rowOffset = (columns - rowCount) * 0.5 * cellW;
                double cx = contentRect.X + rowOffset + (col + 0.5) * cellW;
                double cy = contentRect.Y + (row + 0.5) * cellH;
                output.Add(new HoleMapNodeLayout(
                    items[i],
                    new Rect(cx - radius, cy - radius, diameter, diameter),
                    false));
            }
        }

        private static double Clamp01(double value)
        {
            if (double.IsNaN(value))
            {
                return 0.0;
            }

            if (value < 0.0)
            {
                return 0.0;
            }

            if (value > 1.0)
            {
                return 1.0;
            }

            return value;
        }
    }
}
