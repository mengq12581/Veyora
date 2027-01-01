using System;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.Wpf.Editing.Drop
{
    /// <summary>
    /// 工具卡拖拽状态机与强类型事件交接：按住卡片后需移动超过阈值才进入拖拽（避免点击误创建）；
    /// 按下期间按 Esc、在画布外释放或丢失鼠标捕获一律取消且不触碰文档；
    /// 在画布内释放时把创建委托给 <see cref="ToolNodeCreationService"/> 并按结果发出 Created / Rejected / Cancelled 事件。
    /// 纯逻辑、无 WPF 依赖，可在无窗口测试中按事件序列验证；同一实例非线程安全，仅在界面线程使用。
    /// </summary>
    public sealed class ToolDropController
    {
        /// <summary>进入拖拽态的位移阈值（DIP），与画布已有节点拖动阈值一致。</summary>
        public const double DragThresholdDip = 3.0;

        private readonly ToolNodeCreationService _service;
        private string _toolTypeId;
        private double _dragStartHostX;
        private double _dragStartHostY;

        /// <summary>绑定节点创建服务构造拖拽状态机。</summary>
        public ToolDropController(ToolNodeCreationService service)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
        }

        /// <summary>拖拽开始（位移超过阈值）时触发，供界面显示拖拽预览与落点提示。</summary>
        public event EventHandler<ToolDragEventArgs> DragStarted;

        /// <summary>拖拽过程中指针移动时触发，携带当前落点内外判定与世界坐标。</summary>
        public event EventHandler<ToolDragEventArgs> DragMoved;

        /// <summary>在画布内释放并成功创建节点后触发，携带强类型创建结果。</summary>
        public event EventHandler<ToolNodeDropEventArgs> DropCompleted;

        /// <summary>在画布内释放但被校验拒绝时触发，文档未被修改。</summary>
        public event EventHandler<ToolNodeDropEventArgs> DropRejected;

        /// <summary>拖拽被取消（Esc、画布外释放、丢失捕获或未超过阈值）时触发，文档未被修改。</summary>
        public event EventHandler<ToolDragCanceledEventArgs> DragCanceled;

        /// <summary>是否存在进行中的按下/拖拽过程。</summary>
        public bool IsActive => _toolTypeId != null;

        /// <summary>是否已超过位移阈值进入拖拽态。</summary>
        public bool IsDragging { get; private set; }

        /// <summary>当前进行中的工具类型标识（空闲时为空字符串）。</summary>
        public string ActiveToolTypeId => _toolTypeId ?? string.Empty;

        /// <summary>
        /// 开始跟踪一次卡片按下。已有进行中的拖拽或工具类型为空/起点坐标非有限时返回 false 且不改变状态。
        /// </summary>
        public bool BeginDrag(string toolTypeId, DropSurface startSurface)
        {
            if (IsActive || string.IsNullOrWhiteSpace(toolTypeId))
            {
                return false;
            }

            if (!DropPointMapper.IsFinite(startSurface.HostX) || !DropPointMapper.IsFinite(startSurface.HostY))
            {
                return false;
            }

            _toolTypeId = toolTypeId.Trim();
            _dragStartHostX = startSurface.HostX;
            _dragStartHostY = startSurface.HostY;
            IsDragging = false;
            return true;
        }

        /// <summary>更新指针落点：位移超过阈值时首次进入拖拽态并触发 DragStarted，随后每次移动触发 DragMoved。</summary>
        public void Move(DropSurface surface)
        {
            if (!IsActive)
            {
                return;
            }

            if (!DropPointMapper.IsFinite(surface.HostX) || !DropPointMapper.IsFinite(surface.HostY))
            {
                return;
            }

            if (!IsDragging)
            {
                double deltaX = surface.HostX - _dragStartHostX;
                double deltaY = surface.HostY - _dragStartHostY;
                if (Math.Abs(deltaX) <= DragThresholdDip && Math.Abs(deltaY) <= DragThresholdDip)
                {
                    return;
                }

                IsDragging = true;
                EventHandler<ToolDragEventArgs> started = DragStarted;
                if (started != null)
                {
                    started(this, CreateDragArgs(_toolTypeId, surface));
                }
            }

            EventHandler<ToolDragEventArgs> moved = DragMoved;
            if (moved != null)
            {
                moved(this, CreateDragArgs(_toolTypeId, surface));
            }
        }

        /// <summary>
        /// 释放完成一次拖拽。无进行中的拖拽返回 null；未超过阈值按点击取消（BelowThreshold）；
        /// 其他情况委托创建服务：Created 触发 DropCompleted，Rejected 触发 DropRejected，
        /// Cancelled（如画布外释放）触发 DragCanceled；创建服务抛出可恢复意外异常时同样转为 Rejected(CreateFailed) 并触发 DropRejected，
        /// 确保界面退出拖拽视觉、释放鼠标捕获并显式提示失败。返回最终结果（供调用方直接查看）。
        /// </summary>
        public ToolDropResult Complete(
            DropSurface surface,
            StudioProjectSessionData session,
            ProjectFlow<JObject> currentFlow)
        {
            if (!IsActive)
            {
                return null;
            }

            string toolTypeId = _toolTypeId;
            if (!IsDragging)
            {
                Reset();
                EventHandler<ToolDragCanceledEventArgs> belowThreshold = DragCanceled;
                if (belowThreshold != null)
                {
                    belowThreshold(this, new ToolDragCanceledEventArgs(ToolDragCancelReason.BelowThreshold, toolTypeId));
                }

                return ToolDropResult.Cancelled(ToolDragCancelReason.BelowThreshold, toolTypeId);
            }

            ToolDropResult result;
            try
            {
                try
                {
                    result = _service.CreateNode(session, currentFlow, toolTypeId, surface);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    // 创建服务意外异常也必须转为显式 Rejected 并通知界面（撤回拖拽浮层/释放捕获/提示失败）；
                    // 非可恢复异常不在此吞掉，但仍由 finally 退出拖拽态。
                    result = ToolDropResult.Rejected(
                        ToolDropErrorCodes.CreateFailed,
                        "创建节点失败：" + ex.GetType().Name + "：" + ex.Message,
                        toolTypeId);
                }
            }
            finally
            {
                // 无论创建成功、被拒绝还是意外异常，都必须退出拖拽态，避免后续鼠标事件被旧状态吞掉。
                Reset();
            }

            if (result == null)
            {
                // 创建服务契约要求返回强类型结果；未返回结果按显式失败处理，避免后续 NullReferenceException 直穿界面事件。
                result = ToolDropResult.Rejected(
                    ToolDropErrorCodes.CreateFailed,
                    "节点创建服务未返回结果。",
                    toolTypeId);
            }

            switch (result.Status)
            {
                case ToolDropStatus.Created:
                    EventHandler<ToolNodeDropEventArgs> completed = DropCompleted;
                    if (completed != null)
                    {
                        completed(this, new ToolNodeDropEventArgs(result));
                    }

                    break;
                case ToolDropStatus.Cancelled:
                    EventHandler<ToolDragCanceledEventArgs> cancelled = DragCanceled;
                    if (cancelled != null)
                    {
                        cancelled(this, new ToolDragCanceledEventArgs(
                            result.CancelReason ?? ToolDragCancelReason.OutsideCanvas,
                            toolTypeId));
                    }

                    break;
                default:
                    EventHandler<ToolNodeDropEventArgs> rejected = DropRejected;
                    if (rejected != null)
                    {
                        rejected(this, new ToolNodeDropEventArgs(result));
                    }

                    break;
            }

            return result;
        }

        /// <summary>按指定原因取消当前按下/拖拽并触发 DragCanceled；无进行中的拖拽时忽略。</summary>
        public void Cancel(ToolDragCancelReason reason)
        {
            if (!IsActive)
            {
                return;
            }

            string toolTypeId = _toolTypeId;
            Reset();
            EventHandler<ToolDragCanceledEventArgs> cancelled = DragCanceled;
            if (cancelled != null)
            {
                cancelled(this, new ToolDragCanceledEventArgs(reason, toolTypeId));
            }
        }

        private void Reset()
        {
            _toolTypeId = null;
            _dragStartHostX = 0.0;
            _dragStartHostY = 0.0;
            IsDragging = false;
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }

        private static ToolDragEventArgs CreateDragArgs(string toolTypeId, DropSurface surface)
        {
            bool inside = DropPointMapper.IsInsideHost(surface);
            double worldX;
            double worldY;
            bool hasWorld = DropPointMapper.TryMapToWorld(surface, out worldX, out worldY);
            return new ToolDragEventArgs(
                toolTypeId,
                inside,
                hasWorld,
                hasWorld ? worldX : 0.0,
                hasWorld ? worldY : 0.0,
                surface.HostX,
                surface.HostY);
        }
    }
}
