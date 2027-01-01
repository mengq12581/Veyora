using System;

namespace Veyora.Studio.Wpf.Editing.Drop
{
    /// <summary>工具卡拖拽开始/移动事件参数：携带当前落点的画布内外判定与世界坐标。</summary>
    public sealed class ToolDragEventArgs : EventArgs
    {
        internal ToolDragEventArgs(
            string toolTypeId,
            bool isInsideCanvas,
            bool hasValidWorldPosition,
            double worldX,
            double worldY,
            double hostX,
            double hostY)
        {
            ToolTypeId = toolTypeId ?? string.Empty;
            IsInsideCanvas = isInsideCanvas;
            HasValidWorldPosition = hasValidWorldPosition;
            WorldX = worldX;
            WorldY = worldY;
            HostX = hostX;
            HostY = hostY;
        }

        /// <summary>正在拖拽的工具类型标识。</summary>
        public string ToolTypeId { get; }

        /// <summary>当前指针是否位于流程画布宿主范围内。</summary>
        public bool IsInsideCanvas { get; }

        /// <summary>当前落点是否已成功换算为有限世界坐标。</summary>
        public bool HasValidWorldPosition { get; }

        /// <summary>当前落点世界坐标 X（DIP，仅 <see cref="HasValidWorldPosition"/> 为 true 时有效）。</summary>
        public double WorldX { get; }

        /// <summary>当前落点世界坐标 Y（DIP，仅 <see cref="HasValidWorldPosition"/> 为 true 时有效）。</summary>
        public double WorldY { get; }

        /// <summary>当前指针相对画布宿主网格的 X 坐标（DIP）。</summary>
        public double HostX { get; }

        /// <summary>当前指针相对画布宿主网格的 Y 坐标（DIP）。</summary>
        public double HostY { get; }
    }

    /// <summary>工具卡拖入完成（成功创建或被拒绝）事件参数：强类型结果交接口。</summary>
    public sealed class ToolNodeDropEventArgs : EventArgs
    {
        internal ToolNodeDropEventArgs(ToolDropResult result)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            Result = result;
        }

        /// <summary>完整的拖入结果（Created 或 Rejected）。</summary>
        public ToolDropResult Result { get; }
    }

    /// <summary>工具卡拖拽取消事件参数。</summary>
    public sealed class ToolDragCanceledEventArgs : EventArgs
    {
        internal ToolDragCanceledEventArgs(ToolDragCancelReason reason, string toolTypeId)
        {
            Reason = reason;
            ToolTypeId = toolTypeId ?? string.Empty;
        }

        /// <summary>取消原因。</summary>
        public ToolDragCancelReason Reason { get; }

        /// <summary>被取消拖拽的工具类型标识。</summary>
        public string ToolTypeId { get; }
    }
}
