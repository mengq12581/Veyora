using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;

using Veyora.Core;
using Veyora.Core.Overlay;
using Veyora.Halcon;

namespace Veyora.Studio.Wpf.Media
{
    /// <summary>
    /// 右侧独立图像选源控制器：独占管理当前活跃 <see cref="StudioRunMediaSnapshot"/> 的生命周期与用户选源，
    /// 与画布节点选择完全解耦（点选画布节点绝不改变图像源）。
    /// 规则：
    /// 1. 新代际快照到达时释放旧快照；若用户先前选中的键仍存在则保持选中，否则（未选或旧键消失）默认选中第 1 项；无图像源时清空选中；
    /// 2. 过期代际号（小于当前已应用代际号，且非 <see cref="Clear"/> 重置后）的新快照立即释放并忽略；
    /// 3. 向画布喂帧时通过 <see cref="VisionFrameSnapshot.CreateOwnedCopy"/> 产出独立显示副本，控制器与画布所有权 100% 隔离，绝无双重释放。
    /// 本类为 UI 线程单线程使用设计（与 WPF 绑定模型一致），不提供跨线程并发访问保证。
    /// </summary>
    public sealed class StudioImageSourceSelectionController : IDisposable
    {
        private StudioRunMediaSnapshot _currentSnapshot;
        private StudioImageSourceKey _selectedKey;
        private long _appliedGenerationId;
        private bool _hasAppliedGeneration;
        private int _disposed;

        /// <summary>
        /// 初始化图像选源控制器（初始为空态）。
        /// </summary>
        public StudioImageSourceSelectionController()
        {
        }

        /// <summary>当前持有的运行媒体快照；空态为 <c>null</c>。</summary>
        public StudioRunMediaSnapshot CurrentSnapshot
        {
            get { return _currentSnapshot; }
        }

        /// <summary>当前可用图像源下拉项只读列表；空态为空列表。</summary>
        public IReadOnlyList<StudioImageSourceItem> ImageSources
        {
            get
            {
                StudioRunMediaSnapshot snapshot = _currentSnapshot;
                return snapshot != null ? snapshot.ImageSources : (IReadOnlyList<StudioImageSourceItem>)Array.Empty<StudioImageSourceItem>();
            }
        }

        /// <summary>当前选中的图像源稳定键；无选中时为 <c>null</c>。</summary>
        public StudioImageSourceKey SelectedKey
        {
            get { return _selectedKey; }
        }

        /// <summary>当前选中的图像源下拉项；无选中时为 <c>null</c>。</summary>
        public StudioImageSourceItem SelectedItem
        {
            get
            {
                StudioRunMediaSnapshot snapshot = _currentSnapshot;
                StudioImageSourceKey key = _selectedKey;
                if (snapshot == null || key == null)
                {
                    return null;
                }

                IReadOnlyList<StudioImageSourceItem> sources = snapshot.ImageSources;
                for (int i = 0; i < sources.Count; i++)
                {
                    if (key.Equals(sources[i].Key))
                    {
                        return sources[i];
                    }
                }

                return null;
            }
        }

        /// <summary>当前是否有选中的图像源。</summary>
        public bool HasSelection
        {
            get { return _selectedKey != null; }
        }

        /// <summary>指示控制器是否已释放。</summary>
        public bool IsDisposed
        {
            get { return Volatile.Read(ref _disposed) != 0; }
        }

        /// <summary>
        /// 应用新一轮运行的媒体快照：
        /// 过期代际号立即释放新快照并忽略；否则释放旧快照并切到新快照，同时保持用户选源（旧键仍存在则保持，否则默认第 1 项，无图像源清空选中）。
        /// 传入 <c>null</c> 等价于 <see cref="Clear"/>。
        /// </summary>
        public void ApplySnapshot(StudioRunMediaSnapshot nextSnapshot)
        {
            if (IsDisposed)
            {
                if (nextSnapshot != null)
                {
                    nextSnapshot.Dispose();
                }

                throw new ObjectDisposedException(nameof(StudioImageSourceSelectionController));
            }

            if (nextSnapshot == null)
            {
                Clear();
                return;
            }

            if (ReferenceEquals(nextSnapshot, _currentSnapshot))
            {
                return;
            }

            if (_hasAppliedGeneration && nextSnapshot.GenerationId < _appliedGenerationId)
            {
                nextSnapshot.Dispose();
                return;
            }

            StudioRunMediaSnapshot previous = _currentSnapshot;
            StudioImageSourceKey previousSelection = _selectedKey;

            _currentSnapshot = nextSnapshot;
            _appliedGenerationId = nextSnapshot.GenerationId;
            _hasAppliedGeneration = true;
            _selectedKey = ResolveSelection(nextSnapshot, previousSelection);

            if (previous != null)
            {
                previous.Dispose();
            }
        }

        /// <summary>
        /// 在当前快照的图像源列表中切换选中项；键为 <c>null</c> 抛 <see cref="ArgumentNullException"/>，
        /// 当前快照不存在该键时返回 false 且保持原选中不变，成功切换返回 true。
        /// </summary>
        public bool SelectSource(StudioImageSourceKey key)
        {
            if (IsDisposed)
            {
                throw new ObjectDisposedException(nameof(StudioImageSourceSelectionController));
            }

            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            StudioRunMediaSnapshot snapshot = _currentSnapshot;
            if (snapshot == null)
            {
                return false;
            }

            IReadOnlyList<StudioImageSourceItem> sources = snapshot.ImageSources;
            for (int i = 0; i < sources.Count; i++)
            {
                if (key.Equals(sources[i].Key))
                {
                    _selectedKey = sources[i].Key;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 从当前选中帧生成独立显示副本，供画布以 <c>SetFrame(displayCopy, takeOwnership: true)</c> 接管；
        /// 画布释放副本绝不会影响本控制器持有的快照原帧。无选中、无帧、已释放或复制失败时返回失败结果。
        /// </summary>
        public OperationResult<VisionFrameSnapshot> CreateOwnedDisplayFrameCopy()
        {
            if (IsDisposed)
            {
                return OperationResult<VisionFrameSnapshot>.Fail(
                    OperationFailureKind.ValidationError,
                    "IMAGE_SOURCE_CONTROLLER_DISPOSED",
                    "图像源控制器已释放，无法生成显示帧副本。");
            }

            StudioRunMediaSnapshot snapshot = _currentSnapshot;
            StudioImageSourceKey key = _selectedKey;
            if (snapshot == null || key == null)
            {
                return OperationResult<VisionFrameSnapshot>.Fail(
                    OperationFailureKind.ValidationError,
                    "IMAGE_SOURCE_NOT_SELECTED",
                    "当前没有选中的图像源。");
            }

            VisionFrameSnapshot frame;
            if (!snapshot.TryGetFrame(key, out frame) || frame == null)
            {
                return OperationResult<VisionFrameSnapshot>.Fail(
                    OperationFailureKind.ValidationError,
                    "IMAGE_SOURCE_FRAME_MISSING",
                    "当前选中的图像源没有可用帧：" + key.KeyText);
            }

            return FrameSnapshotCloner.CreateDisplayCopy(frame);
        }

        /// <summary>
        /// 从当前选中帧生成独立显示副本的便捷重载：成功时 <paramref name="displayCopy"/> 为独立显示副本（调用方需移交画布或自行释放），
        /// 失败时为 <c>null</c> 并返回 false。
        /// </summary>
        public bool CreateOwnedDisplayFrameCopy(out VisionFrameSnapshot displayCopy)
        {
            OperationResult<VisionFrameSnapshot> result = CreateOwnedDisplayFrameCopy();
            if (result.IsSuccess && result.Value != null)
            {
                displayCopy = result.Value;
                return true;
            }

            displayCopy = null;
            return false;
        }

        /// <summary>
        /// 立即释放当前持有的快照并清空选源、复位代际号校验（使 <see cref="Clear"/> 后任意代际的新快照可重新应用）；幂等安全。
        /// </summary>
        public void Clear()
        {
            StudioRunMediaSnapshot previous = _currentSnapshot;
            _currentSnapshot = null;
            _selectedKey = null;
            _appliedGenerationId = 0;
            _hasAppliedGeneration = false;

            if (previous != null)
            {
                previous.Dispose();
            }
        }

        /// <summary>
        /// 终态释放：幂等释放当前快照并清空选源；重复调用无副作用。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Clear();
        }

        private static StudioImageSourceKey ResolveSelection(
            StudioRunMediaSnapshot snapshot,
            StudioImageSourceKey previousSelection)
        {
            IReadOnlyList<StudioImageSourceItem> sources = snapshot.ImageSources;
            if (sources.Count == 0)
            {
                return null;
            }

            if (previousSelection != null)
            {
                for (int i = 0; i < sources.Count; i++)
                {
                    if (previousSelection.Equals(sources[i].Key))
                    {
                        return sources[i].Key;
                    }
                }
            }

            return sources[0].Key;
        }

        /// <summary>
        /// 帧副本复制桥：<c>Veyora.Studio.Wpf</c> 按架构依赖白名单仅引用 <c>Veyora.Wpf.Common</c> 与 <c>Veyora.Platform</c>，
        /// 不直接引用 <c>visiondotnet.dll</c>，因此无法在源码中直接书写 <c>frame.Image</c>（类型 <c>HImage</c> 会触发 CS0012）。
        /// 本桥仅缓存 <see cref="VisionFrameSnapshot"/> 公开成员的只读反射句柄并在运行时调用官方
        /// <c>VisionFrameSnapshot.CreateOwnedCopy</c>（归一化显示域），对外保持强类型结果与失败语义；
        /// 反射句柄为一次性解析的只读静态字段，不构成可变状态。
        /// </summary>
        private static class FrameSnapshotCloner
        {
            private const string ImagePropertyName = "Image";
            private const string CreateOwnedCopyMethodName = "CreateOwnedCopy";

            private static readonly PropertyInfo ImageProperty = typeof(VisionFrameSnapshot).GetProperty(
                ImagePropertyName,
                BindingFlags.Public | BindingFlags.Instance);

            private static readonly MethodInfo CreateOwnedCopyMethod = ResolveCreateOwnedCopyMethod();

            internal static OperationResult<VisionFrameSnapshot> CreateDisplayCopy(VisionFrameSnapshot frame)
            {
                if (ImageProperty == null || CreateOwnedCopyMethod == null)
                {
                    return OperationResult<VisionFrameSnapshot>.Fail(
                        OperationFailureKind.AlgorithmFailed,
                        "FRAME_COPY_BRIDGE_UNAVAILABLE",
                        "无法解析帧副本复制接口。");
                }

                try
                {
                    object sourceImage = ImageProperty.GetValue(frame, null);
                    object[] arguments =
                    {
                        sourceImage,
                        frame.SourceNodeName,
                        frame.Overlays,
                        frame.Texts,
                        true,
                        frame.ScaleXPxToMm,
                        frame.ScaleYPxToMm
                    };
                    object result = CreateOwnedCopyMethod.Invoke(null, arguments);
                    OperationResult<VisionFrameSnapshot> copy = result as OperationResult<VisionFrameSnapshot>;
                    if (copy == null)
                    {
                        return OperationResult<VisionFrameSnapshot>.Fail(
                            OperationFailureKind.AlgorithmFailed,
                            "FRAME_COPY_BRIDGE_INVALID_RESULT",
                            "帧副本复制返回了非预期结果。");
                    }

                    return copy;
                }
                catch (TargetInvocationException ex)
                {
                    Exception inner = ex.InnerException ?? ex;
                    ObjectDisposedException disposed = inner as ObjectDisposedException;
                    if (disposed != null)
                    {
                        return OperationResult<VisionFrameSnapshot>.Fail(
                            OperationFailureKind.ValidationError,
                            "IMAGE_SOURCE_FRAME_DISPOSED",
                            "图像源帧已释放：" + disposed.Message);
                    }

                    return OperationResult<VisionFrameSnapshot>.FromException(inner, "复制显示帧");
                }
                catch (ObjectDisposedException ex)
                {
                    return OperationResult<VisionFrameSnapshot>.Fail(
                        OperationFailureKind.ValidationError,
                        "IMAGE_SOURCE_FRAME_DISPOSED",
                        "图像源帧已释放：" + ex.Message);
                }
                catch (Exception ex)
                {
                    return OperationResult<VisionFrameSnapshot>.FromException(ex, "复制显示帧");
                }
            }

            private static MethodInfo ResolveCreateOwnedCopyMethod()
            {
                if (ImageProperty == null)
                {
                    return null;
                }

                return typeof(VisionFrameSnapshot).GetMethod(
                    CreateOwnedCopyMethodName,
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new[]
                    {
                        ImageProperty.PropertyType,
                        typeof(string),
                        typeof(IReadOnlyList<OverlayShapeDescriptor>),
                        typeof(IReadOnlyList<OverlayTextDescriptor>),
                        typeof(bool),
                        typeof(double),
                        typeof(double)
                    },
                    null);
            }
        }
    }
}
