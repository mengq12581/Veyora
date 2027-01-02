using System;
using System.Threading;
using System.Windows;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 圆卡尺鼠标交互目标类型。
    /// </summary>
    public enum CircleCaliperDragTarget
    {
        /// <summary>无激活交互。</summary>
        None = 0,

        /// <summary>内径端点手柄。</summary>
        EndpointInner = 1,

        /// <summary>外径端点手柄。</summary>
        EndpointOuter = 2,

        /// <summary>环带内部（整体平移）。</summary>
        Body = 3
    }

    /// <summary>
    /// 纯托管圆卡尺交互控制器（落实 TBD-16）：
    /// 1. 两端点手柄（内径端点、外径端点）严格优先于环带内部命中，命中半径按屏幕 DIP 计量（<see cref="CaliperEndpointHitRadiusDip"/> = 9.0），缩放缩小依然可点；
    /// 2. 环带内部拖拽仅执行整体平移（保持半径/半长/半宽/起止角不变），须先跨越 <see cref="BodyDragThresholdDip"/> = 3.0 屏幕拖拽阈值防单击误触；
    /// 3. 端点拖拽实时调整搜索带内外径（保持圆心、半宽、起止角与采样框数量不变），并保证带厚不小于 <see cref="MinRadialWidthPx"/>。
    /// </summary>
    public sealed class CircleCaliperController : IDisposable
    {
        /// <summary>端点手柄屏幕空间命中半径（单位：DIP，不随缩放缩小而失效）。</summary>
        public const double CaliperEndpointHitRadiusDip = 9.0;

        /// <summary>环带内部整体平移的屏幕拖拽起效阈值（单位：DIP）。</summary>
        public const double BodyDragThresholdDip = 3.0;

        /// <summary>搜索带最小径向厚度（单位：px），防止内外径退化重合。</summary>
        public const double MinRadialWidthPx = 1.0;

        private const double TwoPi = Math.PI * 2.0;
        private const double GeometryEpsilon = 1e-9;

        private CircleCaliperHandleModel _caliper;
        private CircleCaliperDragTarget _dragTarget = CircleCaliperDragTarget.None;
        private CircleCaliperHandleModel _dragOrigin;
        private Point _dragStartDipPoint;
        private double _dragStartPointerRowPx;
        private double _dragStartPointerColumnPx;
        private bool _bodyThresholdCrossed;
        private int _disposed;

        /// <summary>圆卡尺几何因交互拖拽或程序化更新发生变更时触发。</summary>
        public event EventHandler<CircleCaliperChangedEventArgs> CaliperChanged;

        /// <summary>当前是否已挂载圆卡尺模型。</summary>
        public bool HasCaliper => Volatile.Read(ref _disposed) == 0 && _caliper != null;

        /// <summary>当前圆卡尺不可变模型；未挂载或已释放时为 null。</summary>
        public CircleCaliperHandleModel Current => Volatile.Read(ref _disposed) == 0 ? _caliper : null;

        /// <summary>当前是否处于鼠标按下交互会话中（含尚未跨越阈值的环带内部按住状态）。</summary>
        public bool IsInteracting => _dragTarget != CircleCaliperDragTarget.None;

        /// <summary>当前是否已实际产生几何拖拽（端点按下即生效；环带内部须先跨越 <see cref="BodyDragThresholdDip"/> 阈值）。</summary>
        public bool IsDragging => IsInteracting && (_dragTarget != CircleCaliperDragTarget.Body || _bodyThresholdCrossed);

        /// <summary>当前激活的交互目标类型。</summary>
        public CircleCaliperDragTarget ActiveDragTarget => _dragTarget;

        /// <summary>
        /// 程序化设置或替换当前圆卡尺模型（仅更新状态并取消进行中的交互，不触发 <see cref="CaliperChanged"/> 以免与外部双向同步形成回环）。
        /// 传入 null 等价于 <see cref="ClearCaliper"/>。
        /// </summary>
        public void SetCaliper(CircleCaliperHandleModel caliper)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (caliper == null)
            {
                ClearCaliper();
                return;
            }

            CancelInteraction();
            _caliper = caliper;
        }

        /// <summary>
        /// 程序化清空当前圆卡尺模型并取消进行中的交互（不触发 <see cref="CaliperChanged"/>）。
        /// </summary>
        public void ClearCaliper()
        {
            CancelInteraction();
            _caliper = null;
        }

        /// <summary>
        /// 获取当前圆卡尺模型；未挂载时返回 null。
        /// </summary>
        public CircleCaliperHandleModel GetCaliper()
        {
            return Current;
        }

        /// <summary>
        /// 程序化应用新的圆卡尺模型，若与当前模型不同则以 "programmatic" 原因触发 <see cref="CaliperChanged"/>。
        /// </summary>
        public bool TryApplyProgrammaticEdit(CircleCaliperHandleModel caliper)
        {
            if (caliper == null)
            {
                throw new ArgumentNullException(nameof(caliper));
            }

            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            if (Equals(_caliper, caliper))
            {
                return false;
            }

            CancelInteraction();
            _caliper = caliper;
            CaliperChanged?.Invoke(
                this,
                new CircleCaliperChangedEventArgs(caliper, CircleCaliperChangedEventArgs.ReasonProgrammatic));
            return true;
        }

        /// <summary>
        /// 鼠标按下命中检测：优先检查内径/外径两端点手柄（屏幕 DIP 距离 &lt;= 9.0，取最近端点），
        /// 两者均未命中时才检查环带内部区域进入待平移状态。
        /// </summary>
        public bool TryBeginInteraction(Point dipPoint, CanvasViewportTransform transform)
        {
            if (Volatile.Read(ref _disposed) != 0 || _caliper == null || transform == null || !transform.IsValid)
            {
                return false;
            }

            if (double.IsNaN(dipPoint.X) || double.IsInfinity(dipPoint.X)
                || double.IsNaN(dipPoint.Y) || double.IsInfinity(dipPoint.Y))
            {
                return false;
            }

            CircleCaliperHandleModel caliper = _caliper;

            // 1. 两端点手柄严格优先于环带内部：屏幕空间命中半径（>= 9 DIP，不随缩小而失效）。
            Point innerEndpointDip;
            Point outerEndpointDip;
            bool hasInnerEndpoint = transform.TryImageToDip(
                caliper.InnerEndpointRowPx,
                caliper.InnerEndpointColumnPx,
                out innerEndpointDip);
            bool hasOuterEndpoint = transform.TryImageToDip(
                caliper.OuterEndpointRowPx,
                caliper.OuterEndpointColumnPx,
                out outerEndpointDip);

            double innerDistance = hasInnerEndpoint ? DistanceDip(dipPoint, innerEndpointDip) : double.PositiveInfinity;
            double outerDistance = hasOuterEndpoint ? DistanceDip(dipPoint, outerEndpointDip) : double.PositiveInfinity;
            CircleCaliperDragTarget target = CircleCaliperDragTarget.None;
            if (innerDistance <= CaliperEndpointHitRadiusDip || outerDistance <= CaliperEndpointHitRadiusDip)
            {
                target = innerDistance <= outerDistance
                    ? CircleCaliperDragTarget.EndpointInner
                    : CircleCaliperDragTarget.EndpointOuter;
            }
            else
            {
                // 2. 其次命中环带内部（图像像素空间几何判定）。
                double rowPx;
                double columnPx;
                if (!transform.TryDipToImage(dipPoint, out rowPx, out columnPx))
                {
                    return false;
                }

                if (!IsPointInsideBand(caliper, rowPx, columnPx))
                {
                    return false;
                }

                target = CircleCaliperDragTarget.Body;
            }

            double startRowPx;
            double startColumnPx;
            if (!transform.TryDipToImage(dipPoint, out startRowPx, out startColumnPx))
            {
                return false;
            }

            _dragTarget = target;
            _dragOrigin = caliper;
            _dragStartDipPoint = dipPoint;
            _dragStartPointerRowPx = startRowPx;
            _dragStartPointerColumnPx = startColumnPx;
            _bodyThresholdCrossed = target != CircleCaliperDragTarget.Body;
            return true;
        }

        /// <summary>
        /// 鼠标移动期间更新进行中的圆卡尺交互；仅在几何实际变化时更新模型并触发 <see cref="CaliperChanged"/>。
        /// </summary>
        public bool UpdateInteraction(Point dipPoint, CanvasViewportTransform transform)
        {
            if (Volatile.Read(ref _disposed) != 0
                || _caliper == null
                || !IsInteracting
                || _dragOrigin == null
                || transform == null
                || !transform.IsValid)
            {
                return false;
            }

            double rowPx;
            double columnPx;
            if (!transform.TryDipToImage(dipPoint, out rowPx, out columnPx))
            {
                return false;
            }

            CircleCaliperHandleModel updated;
            string reason;
            if (_dragTarget == CircleCaliperDragTarget.Body)
            {
                if (!_bodyThresholdCrossed)
                {
                    double dx = dipPoint.X - _dragStartDipPoint.X;
                    double dy = dipPoint.Y - _dragStartDipPoint.Y;
                    if (dx * dx + dy * dy < BodyDragThresholdDip * BodyDragThresholdDip)
                    {
                        return false;
                    }

                    _bodyThresholdCrossed = true;
                }

                double deltaRowPx = rowPx - _dragStartPointerRowPx;
                double deltaColumnPx = columnPx - _dragStartPointerColumnPx;
                updated = _dragOrigin.WithCenter(
                    _dragOrigin.CenterRowPx + deltaRowPx,
                    _dragOrigin.CenterColumnPx + deltaColumnPx);
                reason = CircleCaliperChangedEventArgs.ReasonTranslate;
            }
            else
            {
                double pointerRadiusPx = DistancePx(
                    _dragOrigin.CenterRowPx,
                    _dragOrigin.CenterColumnPx,
                    rowPx,
                    columnPx);
                double innerRadiusPx = _dragOrigin.InnerRadiusPx;
                double outerRadiusPx = _dragOrigin.OuterRadiusPx;
                if (_dragTarget == CircleCaliperDragTarget.EndpointInner)
                {
                    double maxInner = Math.Max(0.0, outerRadiusPx - MinRadialWidthPx);
                    innerRadiusPx = Math.Max(0.0, Math.Min(pointerRadiusPx, maxInner));
                    reason = CircleCaliperChangedEventArgs.ReasonEndpointInner;
                }
                else
                {
                    outerRadiusPx = Math.Max(pointerRadiusPx, innerRadiusPx + MinRadialWidthPx);
                    reason = CircleCaliperChangedEventArgs.ReasonEndpointOuter;
                }

                double radiusPx = (innerRadiusPx + outerRadiusPx) * 0.5;
                double halfLength1Px = Math.Max(MinRadialWidthPx * 0.5, (outerRadiusPx - innerRadiusPx) * 0.5);
                updated = new CircleCaliperHandleModel(
                    _dragOrigin.Id,
                    _dragOrigin.CenterRowPx,
                    _dragOrigin.CenterColumnPx,
                    radiusPx,
                    halfLength1Px,
                    _dragOrigin.HalfLength2Px,
                    _dragOrigin.StartPhiRad,
                    _dragOrigin.EndPhiRad,
                    _dragOrigin.CaliperCount);
            }

            if (updated.Equals(_caliper))
            {
                return false;
            }

            _caliper = updated;
            CaliperChanged?.Invoke(this, new CircleCaliperChangedEventArgs(updated, reason));
            return true;
        }

        /// <summary>
        /// 结束当前鼠标交互会话（不触发事件；松手后文本避让由画布重绘按原始锚点恢复）。
        /// </summary>
        public void EndInteraction()
        {
            CancelInteraction();
        }

        /// <summary>
        /// 获取当前拖拽中“活跃手柄”的图像像素坐标（用于拖动期文本避让）：
        /// 端点拖拽返回对应端点；环带内部拖拽跨越阈值后返回扇环中值角处的中径手柄点。
        /// </summary>
        public bool TryGetActiveHandleImagePoint(out double rowPx, out double columnPx)
        {
            rowPx = double.NaN;
            columnPx = double.NaN;
            if (Volatile.Read(ref _disposed) != 0 || !IsInteracting || _caliper == null)
            {
                return false;
            }

            switch (_dragTarget)
            {
                case CircleCaliperDragTarget.EndpointInner:
                    rowPx = _caliper.InnerEndpointRowPx;
                    columnPx = _caliper.InnerEndpointColumnPx;
                    return true;

                case CircleCaliperDragTarget.EndpointOuter:
                    rowPx = _caliper.OuterEndpointRowPx;
                    columnPx = _caliper.OuterEndpointColumnPx;
                    return true;

                case CircleCaliperDragTarget.Body:
                    if (!_bodyThresholdCrossed)
                    {
                        return false;
                    }

                    double midPhiRad = _caliper.MidPhiRad;
                    rowPx = _caliper.CenterRowPx + _caliper.RadiusPx * Math.Sin(midPhiRad);
                    columnPx = _caliper.CenterColumnPx + _caliper.RadiusPx * Math.Cos(midPhiRad);
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// 终态释放（幂等安全）：取消交互、清空模型并释放事件订阅。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _caliper = null;
            _dragOrigin = null;
            _dragTarget = CircleCaliperDragTarget.None;
            _bodyThresholdCrossed = false;
        }

        private void CancelInteraction()
        {
            _dragTarget = CircleCaliperDragTarget.None;
            _dragOrigin = null;
            _bodyThresholdCrossed = false;
        }

        private static bool IsPointInsideBand(CircleCaliperHandleModel caliper, double rowPx, double columnPx)
        {
            double deltaRow = rowPx - caliper.CenterRowPx;
            double deltaColumn = columnPx - caliper.CenterColumnPx;
            double radius = Math.Sqrt(deltaRow * deltaRow + deltaColumn * deltaColumn);
            double innerRadius = caliper.InnerRadiusPx;
            double outerRadius = caliper.OuterRadiusPx;
            if (radius < innerRadius - GeometryEpsilon || radius > outerRadius + GeometryEpsilon)
            {
                return false;
            }

            if (radius <= GeometryEpsilon)
            {
                return innerRadius <= GeometryEpsilon;
            }

            double sweep = caliper.SweepRad;
            if (sweep >= TwoPi - GeometryEpsilon)
            {
                return true;
            }

            double phi = Math.Atan2(deltaRow, deltaColumn);
            double delta = phi - caliper.StartPhiRad;
            while (delta < 0.0)
            {
                delta += TwoPi;
            }

            while (delta >= TwoPi)
            {
                delta -= TwoPi;
            }

            return delta <= sweep + GeometryEpsilon;
        }

        private static double DistanceDip(Point first, Point second)
        {
            double dx = first.X - second.X;
            double dy = first.Y - second.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static double DistancePx(double row1, double column1, double row2, double column2)
        {
            double deltaRow = row1 - row2;
            double deltaColumn = column1 - column2;
            return Math.Sqrt(deltaRow * deltaRow + deltaColumn * deltaColumn);
        }
    }
}
