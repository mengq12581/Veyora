using System;

using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf.Editing.Drop
{
    /// <summary>
    /// 工具卡拖入流程画布时的几何快照：指针相对画布宿主网格的坐标（DIP）、宿主可见尺寸与当前流程视口参数。
    /// 仅描述视图层测量结果，不携带任何工程业务数据；视图层负责采集，纯逻辑层只做换算与判定。
    /// </summary>
    public struct DropSurface
    {
        /// <summary>创建工具卡拖入落点几何快照。</summary>
        public DropSurface(
            double hostX,
            double hostY,
            double hostWidth,
            double hostHeight,
            double viewportOffsetX,
            double viewportOffsetY,
            double viewportZoom)
        {
            HostX = hostX;
            HostY = hostY;
            HostWidth = hostWidth;
            HostHeight = hostHeight;
            ViewportOffsetX = viewportOffsetX;
            ViewportOffsetY = viewportOffsetY;
            ViewportZoom = viewportZoom;
        }

        /// <summary>指针相对流程画布宿主网格的 X 坐标（DIP，可为负或超出宿主范围）。</summary>
        public double HostX { get; }

        /// <summary>指针相对流程画布宿主网格的 Y 坐标（DIP，可为负或超出宿主范围）。</summary>
        public double HostY { get; }

        /// <summary>流程画布宿主网格当前宽度（DIP）。</summary>
        public double HostWidth { get; }

        /// <summary>流程画布宿主网格当前高度（DIP）。</summary>
        public double HostHeight { get; }

        /// <summary>当前流程视口水平平移（DIP）。</summary>
        public double ViewportOffsetX { get; }

        /// <summary>当前流程视口垂直平移（DIP）。</summary>
        public double ViewportOffsetY { get; }

        /// <summary>当前流程视口缩放倍率（必须大于 0）。</summary>
        public double ViewportZoom { get; }
    }

    /// <summary>
    /// 拖入坐标换算纯逻辑：宿主网格坐标与流程画布世界坐标互转、画布内外判定与节点左上角定位。
    /// 世界坐标与画布现有平移/缩放/节点拖动一致：world = (host - offset) / zoom（单位均为 DIP）。
    /// </summary>
    public static class DropPointMapper
    {
        /// <summary>判断数值是否为有限数（排除 NaN 与正负无穷）。</summary>
        public static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        /// <summary>
        /// 判断几何快照是否可用于换算：全部数值有限、宿主尺寸大于 0 且缩放倍率大于 0。
        /// 宿主尚未完成布局（尺寸为 0）视为无效，避免把落点误判为画布外取消。
        /// </summary>
        public static bool IsSurfaceValid(DropSurface surface)
        {
            return IsFinite(surface.HostX)
                && IsFinite(surface.HostY)
                && IsFinite(surface.HostWidth)
                && IsFinite(surface.HostHeight)
                && IsFinite(surface.ViewportOffsetX)
                && IsFinite(surface.ViewportOffsetY)
                && IsFinite(surface.ViewportZoom)
                && surface.HostWidth > 0.0
                && surface.HostHeight > 0.0
                && surface.ViewportZoom > 0.0;
        }

        /// <summary>判断指针是否位于流程画布宿主可见范围内（左/上边界与右/下边界均视为范围内）。</summary>
        public static bool IsInsideHost(DropSurface surface)
        {
            if (!IsSurfaceValid(surface))
            {
                return false;
            }

            return surface.HostX >= 0.0
                && surface.HostX <= surface.HostWidth
                && surface.HostY >= 0.0
                && surface.HostY <= surface.HostHeight;
        }

        /// <summary>把宿主网格坐标换算为流程画布世界坐标；几何无效或结果非有限时返回 false。</summary>
        public static bool TryMapToWorld(DropSurface surface, out double worldX, out double worldY)
        {
            worldX = 0.0;
            worldY = 0.0;
            if (!IsSurfaceValid(surface))
            {
                return false;
            }

            double mappedX = (surface.HostX - surface.ViewportOffsetX) / surface.ViewportZoom;
            double mappedY = (surface.HostY - surface.ViewportOffsetY) / surface.ViewportZoom;
            if (!IsFinite(mappedX) || !IsFinite(mappedY))
            {
                return false;
            }

            worldX = mappedX;
            worldY = mappedY;
            return true;
        }

        /// <summary>
        /// 计算以指针为中心放置节点时的节点左上角世界坐标（与 <see cref="StudioCanvasMetrics"/> 的节点尺寸一致），
        /// 左上角不小于 0（与节点拖动的最小坐标约束一致）。
        /// </summary>
        public static bool TryMapToNodeOrigin(DropSurface surface, out double nodeX, out double nodeY)
        {
            nodeX = 0.0;
            nodeY = 0.0;
            double worldX;
            double worldY;
            if (!TryMapToWorld(surface, out worldX, out worldY))
            {
                return false;
            }

            double x = worldX - StudioCanvasMetrics.NodeWidth / 2.0;
            double y = worldY - StudioCanvasMetrics.NodeHeight / 2.0;
            if (!IsFinite(x) || !IsFinite(y))
            {
                return false;
            }

            nodeX = Math.Max(0.0, x);
            nodeY = Math.Max(0.0, y);
            return true;
        }
    }
}
