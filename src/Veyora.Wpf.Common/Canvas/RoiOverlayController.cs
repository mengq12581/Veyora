using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;

using Veyora.Core;
using Veyora.Core.Roi;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 纯托管 WPF ROI 控制点交互角色枚举。
    /// </summary>
    internal enum RoiHandleRole
    {
        None = 0,
        MoveBody = 1,
        CircleRadius = 2,
        AnnulusOuterRadius = 3,
        AnnulusInnerRadius = 4,
        Rect1TopLeft = 5,
        Rect1TopRight = 6,
        Rect1BottomRight = 7,
        Rect1BottomLeft = 8,
        Rect2Length1 = 9,
        Rect2Length2 = 10,
        Rect2Rotate = 11,
        LineStart = 12,
        LineEnd = 13,
        PointAnchor = 14
    }

    /// <summary>
    /// ROI 交互控制点命中描述。
    /// </summary>
    internal sealed class RoiHandleDescriptor
    {
        public RoiHandleDescriptor(string roiId, RoiHandleRole role, double rowPx, double columnPx)
        {
            RoiId = roiId;
            Role = role;
            RowPx = rowPx;
            ColumnPx = columnPx;
        }

        public string RoiId { get; }

        public RoiHandleRole Role { get; }

        public double RowPx { get; }

        public double ColumnPx { get; }
    }

    /// <summary>
    /// 纯托管 WPF 全 6 种 <see cref="RoiShape"/> 交互控制器（零非托管回调、零 <c>AccessViolationException</c>）。
    /// 支持待命 ROI 队列、鼠标命中与拖拽/缩放/旋转更新、<see cref="Rectangle2RoiShape.PhiRad"/> 与 HALCON 角度符号对称
    /// （<c>-PhiRad</c>）以及 <see cref="AnnulusRoiShape"/> 同心双圆联动约束。
    /// </summary>
    internal sealed class RoiOverlayController : IDisposable
    {
        /// <summary>点 ROI 锚点可视化半径（单位：px）。</summary>
        internal const double PointAnchorRadiusPx = 6.0;

        /// <summary>矩形/线段防退化最小尺寸（单位：px）。</summary>
        internal const double MinGeometryExtentPx = 0.5;

        /// <summary>同心圆环内外半径最小间距（单位：px）。</summary>
        internal const double MinAnnulusGapPx = 1.0;

        /// <summary>控制点鼠标命中半径（单位：DIP）。</summary>
        internal const double HandleHitRadiusDip = 9.0;

        private readonly Dictionary<string, RoiShape> _entries = new Dictionary<string, RoiShape>(StringComparer.Ordinal);
        private readonly List<string> _order = new List<string>();
        private readonly List<RoiShape> _pendingRois = new List<RoiShape>();

        private bool _isSurfaceReady;
        private string _selectedRoiId;
        private string _draggingRoiId;
        private RoiHandleRole _draggingRole;
        private double _dragStartRowPx;
        private double _dragStartColPx;
        private RoiShape _dragOriginShape;
        private int _disposed;

        /// <summary>ROI 几何被拖拽/缩放/旋转或程序更新后触发。</summary>
        public event EventHandler<RoiChangedEventArgs> RoiChanged;

        /// <summary>ROI 被选中时触发。</summary>
        public event EventHandler<RoiSelectedEventArgs> RoiSelected;

        /// <summary>当前画布渲染表面是否已就绪。</summary>
        public bool IsSurfaceReady => Volatile.Read(ref _disposed) == 0 && _isSurfaceReady;

        /// <summary>当前已激活挂载的 ROI 数量。</summary>
        public int ActiveRoiCount => _entries.Count;

        /// <summary>画布就绪前暂存的待命 ROI 数量。</summary>
        public int PendingRoiCount => _pendingRois.Count;

        /// <summary>当前选中 ROI 标识（可为 null）。</summary>
        public string SelectedRoiId => _selectedRoiId;

        /// <summary>当前是否正在拖拽某个 ROI。</summary>
        public bool IsDragging => _draggingRole != RoiHandleRole.None && !string.IsNullOrEmpty(_draggingRoiId);

        /// <summary>
        /// 工程 <see cref="Rectangle2RoiShape.PhiRad"/> 与 HALCON 角度符号互换（对齐 <c>Veyora.Halcon/RoiCreation.cs:54</c>）。
        /// </summary>
        internal static double ToHalconRectangle2PhiRad(double shapePhiRad)
        {
            double value = -shapePhiRad;
            return Math.Abs(value) < 1e-12 ? 0.0 : value;
        }

        /// <summary>
        /// 将 HALCON <c>rectangle2</c> 角度还原为工程 <see cref="Rectangle2RoiShape.PhiRad"/>。
        /// </summary>
        internal static double FromHalconRectangle2PhiRad(double halconPhiRad)
        {
            double value = -halconPhiRad;
            return Math.Abs(value) < 1e-12 ? 0.0 : value;
        }

        /// <summary>
        /// 标记画布就绪并将此前暂存的全部 <c>_pendingRois</c> 一次性激活。
        /// </summary>
        public void MarkSurfaceReady()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _isSurfaceReady = true;
            if (_pendingRois.Count == 0)
            {
                return;
            }

            List<RoiShape> toActivate = new List<RoiShape>(_pendingRois);
            _pendingRois.Clear();
            foreach (RoiShape shape in toActivate)
            {
                if (!_entries.ContainsKey(shape.Id))
                {
                    _entries.Add(shape.Id, shape);
                    _order.Add(shape.Id);
                }
            }
        }

        /// <summary>
        /// 用指定集合整体替换当前全部 ROI（先校验再替换，失败不破坏原集合）。
        /// </summary>
        public OperationResult SetRois(IEnumerable<RoiShape> shapes)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return OperationResult.Fail(OperationFailureKind.ValidationError, "CANVAS_DISPOSED", "画布已释放，无法设置 ROI。");
            }

            List<RoiShape> validated = new List<RoiShape>();
            HashSet<string> seenIds = new HashSet<string>(StringComparer.Ordinal);
            if (shapes != null)
            {
                foreach (RoiShape shape in shapes)
                {
                    if (shape == null)
                    {
                        return OperationResult.Fail(OperationFailureKind.ValidationError, "ROI_NULL", "ROI 集合中包含空对象。");
                    }

                    if (!seenIds.Add(shape.Id))
                    {
                        return OperationResult.Fail(
                            OperationFailureKind.ValidationError,
                            "ROI_DUPLICATE_ID",
                            "ROI 标识重复：" + shape.Id);
                    }

                    validated.Add(shape);
                }
            }

            ClearRois();

            foreach (RoiShape shape in validated)
            {
                OperationResult<RoiShape> addRes = AddRoi(shape);
                if (!addRes.IsSuccess)
                {
                    ClearRois();
                    return OperationResult.Fail(addRes.FailureKind, addRes.ErrorCode, addRes.Message);
                }
            }

            return OperationResult.Ok();
        }

        /// <summary>
        /// 添加单个 ROI；画布就绪前暂存至待命队列。
        /// </summary>
        public OperationResult<RoiShape> AddRoi(RoiShape shape)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return OperationResult<RoiShape>.Fail(OperationFailureKind.ValidationError, "CANVAS_DISPOSED", "画布已释放，无法添加 ROI。");
            }

            if (shape == null)
            {
                return OperationResult<RoiShape>.Fail(OperationFailureKind.ValidationError, "ROI_NULL", "ROI 不能为空。");
            }

            if (ContainsId(shape.Id))
            {
                return OperationResult<RoiShape>.Fail(
                    OperationFailureKind.ValidationError,
                    "ROI_DUPLICATE_ID",
                    "已存在同标识 ROI：" + shape.Id);
            }

            if (!_isSurfaceReady)
            {
                _pendingRois.Add(shape);
                return OperationResult<RoiShape>.Ok(shape);
            }

            _entries.Add(shape.Id, shape);
            _order.Add(shape.Id);
            return OperationResult<RoiShape>.Ok(shape);
        }

        /// <summary>
        /// 按标识移除单个 ROI。
        /// </summary>
        public bool RemoveRoi(string roiId)
        {
            if (string.IsNullOrWhiteSpace(roiId))
            {
                return false;
            }

            if (string.Equals(_draggingRoiId, roiId, StringComparison.Ordinal))
            {
                CancelDrag();
            }

            if (string.Equals(_selectedRoiId, roiId, StringComparison.Ordinal))
            {
                _selectedRoiId = null;
            }

            if (_entries.Remove(roiId))
            {
                _order.Remove(roiId);
                return true;
            }

            for (int i = 0; i < _pendingRois.Count; i++)
            {
                if (string.Equals(_pendingRois[i].Id, roiId, StringComparison.Ordinal))
                {
                    _pendingRois.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 清空全部 ROI。
        /// </summary>
        public void ClearRois()
        {
            CancelDrag();
            _selectedRoiId = null;
            _pendingRois.Clear();
            _entries.Clear();
            _order.Clear();
        }

        /// <summary>
        /// 获取全部 ROI 只读快照列表（含待命队列）。
        /// </summary>
        public IReadOnlyList<RoiShape> GetRois()
        {
            List<RoiShape> result = new List<RoiShape>(_order.Count + _pendingRois.Count);
            for (int i = 0; i < _order.Count; i++)
            {
                RoiShape shape;
                if (_entries.TryGetValue(_order[i], out shape))
                {
                    result.Add(shape);
                }
            }

            result.AddRange(_pendingRois);
            return result.AsReadOnly();
        }

        /// <summary>
        /// 获取某 ROI 的全部可交互控制点（用于 WPF 矢量绘制与鼠标命中检测）。
        /// </summary>
        internal static IReadOnlyList<RoiHandleDescriptor> GetHandles(RoiShape shape)
        {
            List<RoiHandleDescriptor> handles = new List<RoiHandleDescriptor>();
            if (shape is CircleRoiShape circle)
            {
                handles.Add(new RoiHandleDescriptor(circle.Id, RoiHandleRole.MoveBody, circle.CenterRowPx, circle.CenterColumnPx));
                handles.Add(new RoiHandleDescriptor(circle.Id, RoiHandleRole.CircleRadius, circle.CenterRowPx, circle.CenterColumnPx + circle.RadiusPx));
            }
            else if (shape is AnnulusRoiShape annulus)
            {
                handles.Add(new RoiHandleDescriptor(annulus.Id, RoiHandleRole.MoveBody, annulus.CenterRowPx, annulus.CenterColumnPx));
                handles.Add(new RoiHandleDescriptor(annulus.Id, RoiHandleRole.AnnulusOuterRadius, annulus.CenterRowPx, annulus.CenterColumnPx + annulus.OuterRadiusPx));
                handles.Add(new RoiHandleDescriptor(annulus.Id, RoiHandleRole.AnnulusInnerRadius, annulus.CenterRowPx, annulus.CenterColumnPx - annulus.InnerRadiusPx));
            }
            else if (shape is Rectangle1RoiShape rect1)
            {
                handles.Add(new RoiHandleDescriptor(rect1.Id, RoiHandleRole.Rect1TopLeft, rect1.Row1Px, rect1.Column1Px));
                handles.Add(new RoiHandleDescriptor(rect1.Id, RoiHandleRole.Rect1TopRight, rect1.Row1Px, rect1.Column2Px));
                handles.Add(new RoiHandleDescriptor(rect1.Id, RoiHandleRole.Rect1BottomRight, rect1.Row2Px, rect1.Column2Px));
                handles.Add(new RoiHandleDescriptor(rect1.Id, RoiHandleRole.Rect1BottomLeft, rect1.Row2Px, rect1.Column1Px));
                handles.Add(new RoiHandleDescriptor(rect1.Id, RoiHandleRole.MoveBody, (rect1.Row1Px + rect1.Row2Px) * 0.5, (rect1.Column1Px + rect1.Column2Px) * 0.5));
            }
            else if (shape is Rectangle2RoiShape rect2)
            {
                // 对齐 Veyora.Halcon/RoiCreation.cs:54：halconPhi = -PhiRad，
                // 轴 1 单位向量为 (dRow = -sin(halconPhi) = sin(PhiRad), dCol = cos(halconPhi) = cos(PhiRad))。
                double cos = Math.Cos(rect2.PhiRad);
                double sin = Math.Sin(rect2.PhiRad);
                double len1Row = rect2.CenterRowPx + sin * rect2.HalfLength1Px;
                double len1Col = rect2.CenterColumnPx + cos * rect2.HalfLength1Px;
                double len2Row = rect2.CenterRowPx - cos * rect2.HalfLength2Px;
                double len2Col = rect2.CenterColumnPx + sin * rect2.HalfLength2Px;
                double rotOffset = rect2.HalfLength1Px + 18.0;
                double rotRow = rect2.CenterRowPx + sin * rotOffset;
                double rotCol = rect2.CenterColumnPx + cos * rotOffset;

                handles.Add(new RoiHandleDescriptor(rect2.Id, RoiHandleRole.MoveBody, rect2.CenterRowPx, rect2.CenterColumnPx));
                handles.Add(new RoiHandleDescriptor(rect2.Id, RoiHandleRole.Rect2Length1, len1Row, len1Col));
                handles.Add(new RoiHandleDescriptor(rect2.Id, RoiHandleRole.Rect2Length2, len2Row, len2Col));
                handles.Add(new RoiHandleDescriptor(rect2.Id, RoiHandleRole.Rect2Rotate, rotRow, rotCol));
            }
            else if (shape is LineRoiShape line)
            {
                handles.Add(new RoiHandleDescriptor(line.Id, RoiHandleRole.LineStart, line.StartRowPx, line.StartColumnPx));
                handles.Add(new RoiHandleDescriptor(line.Id, RoiHandleRole.LineEnd, line.EndRowPx, line.EndColumnPx));
                handles.Add(new RoiHandleDescriptor(line.Id, RoiHandleRole.MoveBody, (line.StartRowPx + line.EndRowPx) * 0.5, (line.StartColumnPx + line.EndColumnPx) * 0.5));
            }
            else if (shape is PointRoiShape point)
            {
                handles.Add(new RoiHandleDescriptor(point.Id, RoiHandleRole.PointAnchor, point.RowPx, point.ColumnPx));
            }

            return handles;
        }

        /// <summary>
        /// 鼠标按下命中检测并开启交互拖拽/缩放/旋转。
        /// </summary>
        internal bool TryBeginInteractiveDrag(Point dipPoint, CanvasViewportTransform transform)
        {
            if (Volatile.Read(ref _disposed) != 0 || transform == null || !transform.IsValid)
            {
                return false;
            }

            double rowPx;
            double colPx;
            if (!transform.TryDipToImage(dipPoint, out rowPx, out colPx))
            {
                return false;
            }

            // 1. 优先命中任意 ROI 的显式控制手柄（倒序优先顶层）
            for (int i = _order.Count - 1; i >= 0; i--)
            {
                RoiShape shape = _entries[_order[i]];
                IReadOnlyList<RoiHandleDescriptor> handles = GetHandles(shape);
                for (int h = 0; h < handles.Count; h++)
                {
                    Point handleDip;
                    if (!transform.TryImageToDip(handles[h].RowPx, handles[h].ColumnPx, out handleDip))
                    {
                        continue;
                    }

                    double dx = handleDip.X - dipPoint.X;
                    double dy = handleDip.Y - dipPoint.Y;
                    if (dx * dx + dy * dy <= HandleHitRadiusDip * HandleHitRadiusDip)
                    {
                        StartDrag(shape, handles[h].Role, rowPx, colPx);
                        return true;
                    }
                }
            }

            // 2. 其次命中 ROI 内部区域执行整体平移
            for (int i = _order.Count - 1; i >= 0; i--)
            {
                RoiShape shape = _entries[_order[i]];
                if (IsPointInsideOrNearShape(shape, rowPx, colPx, transform))
                {
                    StartDrag(shape, RoiHandleRole.MoveBody, rowPx, colPx);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 鼠标移动期间实时更新正在拖拽的 ROI 几何并触发 <see cref="RoiChanged"/>。
        /// </summary>
        internal bool UpdateInteractiveDrag(double currentRowPx, double currentColPx)
        {
            if (Volatile.Read(ref _disposed) != 0 || !IsDragging || _dragOriginShape == null)
            {
                return false;
            }

            RoiShape updated = ComputeUpdatedShape(
                _dragOriginShape,
                _draggingRole,
                _dragStartRowPx,
                _dragStartColPx,
                currentRowPx,
                currentColPx);

            if (updated == null)
            {
                return false;
            }

            _entries[updated.Id] = updated;
            string reason = _draggingRole == RoiHandleRole.MoveBody || _draggingRole == RoiHandleRole.PointAnchor
                ? "drag"
                : "resize";
            RoiChanged?.Invoke(this, new RoiChangedEventArgs(updated, reason));
            return true;
        }

        /// <summary>
        /// 结束当前拖拽交互。
        /// </summary>
        internal void EndInteractiveDrag()
        {
            CancelDrag();
        }

        /// <summary>
        /// 编程方式直接应用控制点交互更新（便于自动化测试与键盘微调复用完全相同的约束逻辑）。
        /// </summary>
        internal bool TryApplyInteractiveEdit(
            string roiId,
            RoiHandleRole role,
            double startRowPx,
            double startColPx,
            double targetRowPx,
            double targetColPx,
            out RoiShape updatedShape)
        {
            updatedShape = null;
            RoiShape existing;
            if (Volatile.Read(ref _disposed) != 0
                || string.IsNullOrWhiteSpace(roiId)
                || !_entries.TryGetValue(roiId, out existing))
            {
                return false;
            }

            RoiShape next = ComputeUpdatedShape(existing, role, startRowPx, startColPx, targetRowPx, targetColPx);
            if (next == null)
            {
                return false;
            }

            _entries[roiId] = next;
            updatedShape = next;
            string reason = role == RoiHandleRole.MoveBody || role == RoiHandleRole.PointAnchor ? "drag" : "resize";
            RoiChanged?.Invoke(this, new RoiChangedEventArgs(next, reason));
            return true;
        }

        /// <summary>
        /// 规范化轴对齐矩形对角点（防止用户反向拖过对角线导致 Row2 &lt;= Row1 或 Column2 &lt;= Column1）。
        /// </summary>
        internal static Rectangle1RoiShape NormalizeRectangle1(string id, double r1, double c1, double r2, double c2)
        {
            double minRow = Math.Min(r1, r2);
            double maxRow = Math.Max(r1, r2);
            double minCol = Math.Min(c1, c2);
            double maxCol = Math.Max(c1, c2);
            if (maxRow - minRow < MinGeometryExtentPx)
            {
                maxRow = minRow + MinGeometryExtentPx;
            }

            if (maxCol - minCol < MinGeometryExtentPx)
            {
                maxCol = minCol + MinGeometryExtentPx;
            }

            return new Rectangle1RoiShape(id, minRow, minCol, maxRow, maxCol);
        }

        /// <summary>
        /// 规范化线段端点（起点与终点重合时退避 0.5 px 保护，避免触发几何退化异常）。
        /// </summary>
        internal static LineRoiShape NormalizeLine(string id, double r1, double c1, double r2, double c2)
        {
            if (Math.Abs(r1 - r2) < 1e-9 && Math.Abs(c1 - c2) < 1e-9)
            {
                c2 = c1 + MinGeometryExtentPx;
            }

            return new LineRoiShape(id, r1, c1, r2, c2);
        }

        /// <summary>
        /// 规范化同心圆环内外半径约束，确保 <c>outerRadiusPx &gt; innerRadiusPx &gt;= 0</c> 且共享圆心。
        /// </summary>
        internal static AnnulusRoiShape NormalizeAnnulus(
            string id,
            double centerRowPx,
            double centerColPx,
            double innerRadiusPx,
            double outerRadiusPx,
            bool drivenByInner)
        {
            double inner = Math.Max(0.0, innerRadiusPx);
            double outer = Math.Max(MinAnnulusGapPx, outerRadiusPx);

            if (drivenByInner)
            {
                if (inner + MinAnnulusGapPx > outer)
                {
                    outer = inner + MinAnnulusGapPx;
                }
            }
            else
            {
                if (outer - MinAnnulusGapPx < inner)
                {
                    inner = Math.Max(0.0, outer - MinAnnulusGapPx);
                }
            }

            if (outer <= inner)
            {
                outer = inner + MinAnnulusGapPx;
            }

            return new AnnulusRoiShape(id, centerRowPx, centerColPx, inner, outer);
        }

        /// <summary>
        /// 终态释放，清理全部 ROI 与交互状态（幂等安全）。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _isSurfaceReady = false;
            ClearRois();
        }

        private void StartDrag(RoiShape shape, RoiHandleRole role, double startRowPx, double startColPx)
        {
            _selectedRoiId = shape.Id;
            _draggingRoiId = shape.Id;
            _draggingRole = role;
            _dragStartRowPx = startRowPx;
            _dragStartColPx = startColPx;
            _dragOriginShape = shape;
            RoiSelected?.Invoke(this, new RoiSelectedEventArgs(shape.Id, shape));
        }

        private void CancelDrag()
        {
            _draggingRoiId = null;
            _draggingRole = RoiHandleRole.None;
            _dragOriginShape = null;
        }

        private bool ContainsId(string roiId)
        {
            if (_entries.ContainsKey(roiId))
            {
                return true;
            }

            for (int i = 0; i < _pendingRois.Count; i++)
            {
                if (string.Equals(_pendingRois[i].Id, roiId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static RoiShape ComputeUpdatedShape(
            RoiShape origin,
            RoiHandleRole role,
            double startRow,
            double startCol,
            double targetRow,
            double targetCol)
        {
            double dRow = targetRow - startRow;
            double dCol = targetCol - startCol;

            if (origin is CircleRoiShape circle)
            {
                if (role == RoiHandleRole.CircleRadius)
                {
                    double r = Math.Sqrt(
                        (targetRow - circle.CenterRowPx) * (targetRow - circle.CenterRowPx)
                        + (targetCol - circle.CenterColumnPx) * (targetCol - circle.CenterColumnPx));
                    return new CircleRoiShape(circle.Id, circle.CenterRowPx, circle.CenterColumnPx, Math.Max(MinGeometryExtentPx, r));
                }

                return new CircleRoiShape(circle.Id, circle.CenterRowPx + dRow, circle.CenterColumnPx + dCol, circle.RadiusPx);
            }

            if (origin is AnnulusRoiShape annulus)
            {
                if (role == RoiHandleRole.AnnulusOuterRadius)
                {
                    double outer = Distance(annulus.CenterRowPx, annulus.CenterColumnPx, targetRow, targetCol);
                    return NormalizeAnnulus(annulus.Id, annulus.CenterRowPx, annulus.CenterColumnPx, annulus.InnerRadiusPx, outer, drivenByInner: false);
                }

                if (role == RoiHandleRole.AnnulusInnerRadius)
                {
                    double inner = Distance(annulus.CenterRowPx, annulus.CenterColumnPx, targetRow, targetCol);
                    return NormalizeAnnulus(annulus.Id, annulus.CenterRowPx, annulus.CenterColumnPx, inner, annulus.OuterRadiusPx, drivenByInner: true);
                }

                // 拖动圆心时同心双圆严格同步平移。
                return new AnnulusRoiShape(
                    annulus.Id,
                    annulus.CenterRowPx + dRow,
                    annulus.CenterColumnPx + dCol,
                    annulus.InnerRadiusPx,
                    annulus.OuterRadiusPx);
            }

            if (origin is Rectangle1RoiShape rect1)
            {
                switch (role)
                {
                    case RoiHandleRole.Rect1TopLeft:
                        return NormalizeRectangle1(rect1.Id, targetRow, targetCol, rect1.Row2Px, rect1.Column2Px);
                    case RoiHandleRole.Rect1TopRight:
                        return NormalizeRectangle1(rect1.Id, targetRow, rect1.Column1Px, rect1.Row2Px, targetCol);
                    case RoiHandleRole.Rect1BottomRight:
                        return NormalizeRectangle1(rect1.Id, rect1.Row1Px, rect1.Column1Px, targetRow, targetCol);
                    case RoiHandleRole.Rect1BottomLeft:
                        return NormalizeRectangle1(rect1.Id, rect1.Row1Px, targetCol, targetRow, rect1.Column2Px);
                    default:
                        return new Rectangle1RoiShape(
                            rect1.Id,
                            rect1.Row1Px + dRow,
                            rect1.Column1Px + dCol,
                            rect1.Row2Px + dRow,
                            rect1.Column2Px + dCol);
                }
            }

            if (origin is Rectangle2RoiShape rect2)
            {
                if (role == RoiHandleRole.Rect2Rotate)
                {
                    double nextPhi = Math.Atan2(targetRow - rect2.CenterRowPx, targetCol - rect2.CenterColumnPx);
                    return new Rectangle2RoiShape(
                        rect2.Id,
                        rect2.CenterRowPx,
                        rect2.CenterColumnPx,
                        nextPhi,
                        rect2.HalfLength1Px,
                        rect2.HalfLength2Px);
                }

                if (role == RoiHandleRole.Rect2Length1)
                {
                    double cos = Math.Cos(rect2.PhiRad);
                    double sin = Math.Sin(rect2.PhiRad);
                    double proj = Math.Abs((targetCol - rect2.CenterColumnPx) * cos + (targetRow - rect2.CenterRowPx) * sin);
                    return new Rectangle2RoiShape(
                        rect2.Id,
                        rect2.CenterRowPx,
                        rect2.CenterColumnPx,
                        rect2.PhiRad,
                        Math.Max(MinGeometryExtentPx, proj),
                        rect2.HalfLength2Px);
                }

                if (role == RoiHandleRole.Rect2Length2)
                {
                    double cos = Math.Cos(rect2.PhiRad);
                    double sin = Math.Sin(rect2.PhiRad);
                    double proj = Math.Abs((targetCol - rect2.CenterColumnPx) * sin - (targetRow - rect2.CenterRowPx) * cos);
                    return new Rectangle2RoiShape(
                        rect2.Id,
                        rect2.CenterRowPx,
                        rect2.CenterColumnPx,
                        rect2.PhiRad,
                        rect2.HalfLength1Px,
                        Math.Max(MinGeometryExtentPx, proj));
                }

                return new Rectangle2RoiShape(
                    rect2.Id,
                    rect2.CenterRowPx + dRow,
                    rect2.CenterColumnPx + dCol,
                    rect2.PhiRad,
                    rect2.HalfLength1Px,
                    rect2.HalfLength2Px);
            }

            if (origin is LineRoiShape line)
            {
                if (role == RoiHandleRole.LineStart)
                {
                    return NormalizeLine(line.Id, targetRow, targetCol, line.EndRowPx, line.EndColumnPx);
                }

                if (role == RoiHandleRole.LineEnd)
                {
                    return NormalizeLine(line.Id, line.StartRowPx, line.StartColumnPx, targetRow, targetCol);
                }

                return new LineRoiShape(
                    line.Id,
                    line.StartRowPx + dRow,
                    line.StartColumnPx + dCol,
                    line.EndRowPx + dRow,
                    line.EndColumnPx + dCol);
            }

            if (origin is PointRoiShape point)
            {
                return new PointRoiShape(point.Id, point.RowPx + dRow, point.ColumnPx + dCol);
            }

            return null;
        }

        private static bool IsPointInsideOrNearShape(RoiShape shape, double rowPx, double colPx, CanvasViewportTransform transform)
        {
            double tolPx = Math.Max(4.0, (HandleHitRadiusDip / Math.Max(1.0, transform.ViewportSizeDip.Width)) * transform.ImagePart.Width);

            if (shape is CircleRoiShape circle)
            {
                return Distance(circle.CenterRowPx, circle.CenterColumnPx, rowPx, colPx) <= circle.RadiusPx + tolPx;
            }

            if (shape is AnnulusRoiShape annulus)
            {
                return Distance(annulus.CenterRowPx, annulus.CenterColumnPx, rowPx, colPx) <= annulus.OuterRadiusPx + tolPx;
            }

            if (shape is Rectangle1RoiShape rect1)
            {
                return rowPx >= rect1.Row1Px - tolPx && rowPx <= rect1.Row2Px + tolPx
                    && colPx >= rect1.Column1Px - tolPx && colPx <= rect1.Column2Px + tolPx;
            }

            if (shape is Rectangle2RoiShape rect2)
            {
                double dx = colPx - rect2.CenterColumnPx;
                double dy = rowPx - rect2.CenterRowPx;
                double cos = Math.Cos(rect2.PhiRad);
                double sin = Math.Sin(rect2.PhiRad);
                double localX = Math.Abs(dx * cos + dy * sin);
                double localY = Math.Abs(-dx * sin + dy * cos);
                return localX <= rect2.HalfLength1Px + tolPx && localY <= rect2.HalfLength2Px + tolPx;
            }

            if (shape is LineRoiShape line)
            {
                return DistanceToSegment(rowPx, colPx, line.StartRowPx, line.StartColumnPx, line.EndRowPx, line.EndColumnPx) <= tolPx;
            }

            if (shape is PointRoiShape point)
            {
                return Distance(point.RowPx, point.ColumnPx, rowPx, colPx) <= PointAnchorRadiusPx + tolPx;
            }

            return false;
        }

        private static double Distance(double r1, double c1, double r2, double c2)
        {
            double dr = r1 - r2;
            double dc = c1 - c2;
            return Math.Sqrt(dr * dr + dc * dc);
        }

        private static double DistanceToSegment(double pr, double pc, double r1, double c1, double r2, double c2)
        {
            double dr = r2 - r1;
            double dc = c2 - c1;
            double lenSq = dr * dr + dc * dc;
            if (lenSq < 1e-9)
            {
                return Distance(pr, pc, r1, c1);
            }

            double t = ((pr - r1) * dr + (pc - c1) * dc) / lenSq;
            t = Math.Max(0.0, Math.Min(1.0, t));
            return Distance(pr, pc, r1 + t * dr, c1 + t * dc);
        }
    }
}
