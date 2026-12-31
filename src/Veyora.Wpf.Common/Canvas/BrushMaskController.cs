using System;
using System.Collections.Generic;
using System.Diagnostics;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Halcon;

namespace Veyora.Wpf.Common.Canvas
{
    /// <summary>
    /// 纯事件驱动的非阻塞掩膜笔刷控制器（100% 废除旧版阻塞循环与 <c>DoEvents</c>）。
    /// 支持涂抹（<see cref="BrushMaskAction.Add"/>）、擦除（<see cref="BrushMaskAction.Erase"/>）、
    /// 线段胶囊插值防断续、清空以及基于 <see cref="HalconObjectGuard{TObject}"/> 的独立深拷贝导出。
    /// </summary>
    public sealed class BrushMaskController : IDisposable
    {
        /// <summary>默认笔刷半径（单位：px）。</summary>
        public const double DefaultBrushRadiusPx = 20.0;

        /// <summary>最小笔刷半径（单位：px）。</summary>
        public const double MinBrushRadiusPx = 2.0;

        /// <summary>最大笔刷半径（单位：px）。</summary>
        public const double MaxBrushRadiusPx = 200.0;

        private readonly List<ImageCoordinate> _activeStrokePoints = new List<ImageCoordinate>();
        private HRegion _maskRegion;
        private bool _isStrokeActive;
        private double _activeRadiusPx = DefaultBrushRadiusPx;
        private BrushMaskAction _activeAction = BrushMaskAction.Add;
        private double _lastRowPx;
        private double _lastColumnPx;
        private bool _disposed;

        /// <summary>
        /// 掩膜区域完成一笔或被清空后触发。
        /// </summary>
        public event EventHandler<BrushMaskChangedEventArgs> MaskChanged;

        /// <summary>当前是否处于按住鼠标拖动的笔划中。</summary>
        public bool IsStrokeActive => _isStrokeActive;

        /// <summary>当前笔划半径（单位：px）。</summary>
        public double ActiveRadiusPx => _activeRadiusPx;

        /// <summary>当前笔划动作。</summary>
        public BrushMaskAction ActiveAction => _activeAction;

        /// <summary>当前进行中笔划的采样点序列（用于 WPF 矢量层实时预览）。</summary>
        public IReadOnlyList<ImageCoordinate> ActiveStrokePoints => _activeStrokePoints;

        /// <summary>当前是否包含面积大于 0 的有效掩膜区域。</summary>
        public bool HasMask => !_disposed && GetMaskAreaPxInternal() > 0L;

        /// <summary>当前掩膜区域总面积（单位：px²）。</summary>
        public long MaskAreaPx => _disposed ? 0L : GetMaskAreaPxInternal();

        /// <summary>
        /// 钳制笔刷半径至合法区间 [2, 200] px。
        /// </summary>
        public static double ClampRadiusPx(double radiusPx)
        {
            if (double.IsNaN(radiusPx) || double.IsInfinity(radiusPx))
            {
                return DefaultBrushRadiusPx;
            }

            if (radiusPx < MinBrushRadiusPx)
            {
                return MinBrushRadiusPx;
            }

            if (radiusPx > MaxBrushRadiusPx)
            {
                return MaxBrushRadiusPx;
            }

            return radiusPx;
        }

        /// <summary>
        /// 鼠标左键按下：开始一次新的非阻塞涂抹/擦除笔划。
        /// </summary>
        public bool BeginStroke(double rowPx, double columnPx, double radiusPx, BrushMaskAction action)
        {
            if (_disposed || !IsFinite(rowPx) || !IsFinite(columnPx))
            {
                return false;
            }

            HalconRuntime.EnsureInitialized();
            _activeRadiusPx = ClampRadiusPx(radiusPx);
            _activeAction = action;
            _isStrokeActive = true;
            _lastRowPx = rowPx;
            _lastColumnPx = columnPx;
            _activeStrokePoints.Clear();
            _activeStrokePoints.Add(new ImageCoordinate(rowPx, columnPx));

            ApplyCircleStamp(rowPx, columnPx, _activeRadiusPx, _activeAction);
            return true;
        }

        /// <summary>
        /// 鼠标移动：对上一采样点到当前点执行线段胶囊插值并合并进累计掩膜区域。
        /// </summary>
        public bool ContinueStroke(double rowPx, double columnPx)
        {
            if (_disposed || !_isStrokeActive || !IsFinite(rowPx) || !IsFinite(columnPx))
            {
                return false;
            }

            double dRow = rowPx - _lastRowPx;
            double dCol = columnPx - _lastColumnPx;
            if (dRow * dRow + dCol * dCol < 0.25)
            {
                return false;
            }

            ApplyCapsuleSegment(_lastRowPx, _lastColumnPx, rowPx, columnPx, _activeRadiusPx, _activeAction);
            _lastRowPx = rowPx;
            _lastColumnPx = columnPx;
            _activeStrokePoints.Add(new ImageCoordinate(rowPx, columnPx));
            return true;
        }

        /// <summary>
        /// 鼠标松开或交互中断：结束当前笔划并向外发出 <see cref="MaskChanged"/> 通知。
        /// </summary>
        public bool EndStroke()
        {
            if (_disposed || !_isStrokeActive)
            {
                return false;
            }

            _isStrokeActive = false;
            _activeStrokePoints.Clear();
            RaiseMaskChanged(_activeAction);
            return true;
        }

        /// <summary>
        /// 模式切换、鼠标离开或瞬态卸载时优雅收敛进行中的笔划。
        /// </summary>
        public bool CancelActiveStroke()
        {
            return EndStroke();
        }

        /// <summary>
        /// 清空全部已涂抹掩膜并立即释放内部 <c>HRegion</c> 句柄。
        /// </summary>
        public void Clear()
        {
            if (_disposed)
            {
                return;
            }

            HalconRuntime.EnsureInitialized();
            bool hadContent = _isStrokeActive || HasMask;
            _isStrokeActive = false;
            _activeStrokePoints.Clear();
            DisposeMaskRegion();

            if (hadContent)
            {
                RaiseMaskChanged(BrushMaskAction.Erase);
            }
        }

        /// <summary>
        /// 深拷贝（<c>CopyObj(1, -1)</c>）当前掩膜区域并通过 <see cref="HalconObjectGuard{TObject}"/> 移交独立所有权。
        /// 调用方释放返回的守卫不会影响控制器内部持有区域。
        /// </summary>
        public OperationResult<HalconObjectGuard<HRegion>> ExportMaskRegion()
        {
            if (_disposed)
            {
                return OperationResult<HalconObjectGuard<HRegion>>.Fail(
                    OperationFailureKind.ValidationError,
                    "BRUSH_CONTROLLER_DISPOSED",
                    "掩膜笔刷控制器已释放。");
            }

            HalconRuntime.EnsureInitialized();
            if (_maskRegion == null || !_maskRegion.IsInitialized() || GetMaskAreaPxInternal() <= 0L)
            {
                return OperationResult<HalconObjectGuard<HRegion>>.Fail(
                    OperationFailureKind.ValidationError,
                    "BRUSH_MASK_EMPTY",
                    "当前尚未绘制任何有效掩膜区域。");
            }

            HRegion copied = null;
            try
            {
                copied = _maskRegion.CopyObj(1, -1);
                HalconObjectGuard<HRegion> guard = new HalconObjectGuard<HRegion>(copied);
                copied = null;
                return OperationResult<HalconObjectGuard<HRegion>>.Ok(guard);
            }
            catch (Exception ex)
            {
                copied?.Dispose();
                return OperationResult<HalconObjectGuard<HRegion>>.FromException(ex, "导出掩膜区域");
            }
        }

        /// <summary>
        /// 创建一份供画布单帧批量渲染使用的临时掩膜拷贝；无有效掩膜时返回 false。
        /// </summary>
        internal bool TryCreateDisplayRegionCopy(out HRegion copy)
        {
            copy = null;
            HalconRuntime.EnsureInitialized();
            if (_disposed || _maskRegion == null || !_maskRegion.IsInitialized() || GetMaskAreaPxInternal() <= 0L)
            {
                return false;
            }

            copy = _maskRegion.CopyObj(1, -1);
            return true;
        }

        /// <summary>
        /// 释放内部累计的 <c>HRegion</c> 句柄（幂等安全）。
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isStrokeActive = false;
            _activeStrokePoints.Clear();
            DisposeMaskRegion();
        }

        private void ApplyCircleStamp(double rowPx, double colPx, double radiusPx, BrushMaskAction action)
        {
            ExecuteWithUnclippedRegions(() =>
            {
                using (HRegion stamp = new HRegion())
                {
                    stamp.GenCircle(rowPx, colPx, radiusPx);
                    MergeStampIntoMask(stamp, action);
                }
            });
        }

        private void ApplyCapsuleSegment(
            double startRowPx,
            double startColPx,
            double endRowPx,
            double endColPx,
            double radiusPx,
            BrushMaskAction action)
        {
            int r1 = ClampToInt(startRowPx);
            int c1 = ClampToInt(startColPx);
            int r2 = ClampToInt(endRowPx);
            int c2 = ClampToInt(endColPx);

            if (r1 == r2 && c1 == c2)
            {
                ApplyCircleStamp(endRowPx, endColPx, radiusPx, action);
                return;
            }

            ExecuteWithUnclippedRegions(() =>
            {
                using (HRegion line = new HRegion())
                {
                    line.GenRegionLine(r1, c1, r2, c2);
                    using (HRegion capsule = line.DilationCircle(Math.Max(1.0, radiusPx)))
                    {
                        MergeStampIntoMask(capsule, action);
                    }
                }
            });
        }

        /// <summary>
        /// HALCON 18.11 在尚未载入大图时默认系统裁剪框为 128x128；临时关闭 clip_region 并在 finally 还原，
        /// 防止任意分辨率下的涂抹线段与圆斑被静默裁断。
        /// </summary>
        private static void ExecuteWithUnclippedRegions(Action action)
        {
            HalconRuntime.EnsureInitialized();
            HTuple previousClip = null;
            bool restoreTrue = false;
            try
            {
                HOperatorSet.GetSystem("clip_region", out previousClip);
                if (previousClip != null && previousClip.Length > 0
                    && string.Equals(previousClip.S, "true", StringComparison.OrdinalIgnoreCase))
                {
                    HOperatorSet.SetSystem("clip_region", "false");
                    restoreTrue = true;
                }

                action();
            }
            finally
            {
                if (restoreTrue)
                {
                    HOperatorSet.SetSystem("clip_region", "true");
                }

                previousClip?.Dispose();
            }
        }

        private void MergeStampIntoMask(HRegion stamp, BrushMaskAction action)
        {
            if (action == BrushMaskAction.Add)
            {
                if (_maskRegion == null || !_maskRegion.IsInitialized())
                {
                    _maskRegion = stamp.CopyObj(1, -1);
                    return;
                }

                HRegion merged = _maskRegion.Union2(stamp);
                DisposeMaskRegion();
                _maskRegion = merged;
                return;
            }

            if (_maskRegion == null || !_maskRegion.IsInitialized())
            {
                return;
            }

            HRegion subtracted = _maskRegion.Difference(stamp);
            DisposeMaskRegion();
            if (ReadRegionAreaPx(subtracted) > 0L)
            {
                _maskRegion = subtracted;
            }
            else
            {
                subtracted.Dispose();
            }
        }

        private long GetMaskAreaPxInternal()
        {
            if (_maskRegion == null || !_maskRegion.IsInitialized())
            {
                return 0L;
            }

            return ReadRegionAreaPx(_maskRegion);
        }

        private static long ReadRegionAreaPx(HRegion region)
        {
            if (region == null || !region.IsInitialized())
            {
                return 0L;
            }

            using (HTuple area = region.Area)
            {
                if (area == null || area.Length == 0)
                {
                    return 0L;
                }

                long total = 0L;
                for (int i = 0; i < area.Length; i++)
                {
                    total += (long)Math.Round(area[i].D);
                }

                return total > 0L ? total : 0L;
            }
        }

        private void DisposeMaskRegion()
        {
            HRegion current = _maskRegion;
            _maskRegion = null;
            if (current == null)
            {
                return;
            }

            try
            {
                current.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("释放掩膜 HRegion 失败：{0}", ex);
            }
        }

        private void RaiseMaskChanged(BrushMaskAction action)
        {
            long areaPx = GetMaskAreaPxInternal();
            MaskChanged?.Invoke(this, new BrushMaskChangedEventArgs(areaPx > 0L, areaPx, action));
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static int ClampToInt(double value)
        {
            double rounded = Math.Round(value);
            if (rounded <= int.MinValue)
            {
                return int.MinValue;
            }

            if (rounded >= int.MaxValue)
            {
                return int.MaxValue;
            }

            return (int)rounded;
        }
    }
}
