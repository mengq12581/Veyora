using System;
using System.Diagnostics;
using System.Threading;

using HalconDotNet;

using Veyora.Core;

namespace Veyora.Halcon
{
    /// <summary>
    /// HALCON 非托管对象（<see cref="HObject"/>）的明确所有权守卫。
    /// 保证单次释放、支持显式所有权移交，避免跨线程悬空句柄或内存泄漏。
    /// </summary>
    /// <typeparam name="TObject">具体的 HALCON 对象类型（如 <see cref="HImage"/>、<see cref="HRegion"/>）。</typeparam>
    public sealed class HalconObjectGuard<TObject> : IDisposable
        where TObject : HObject
    {
        private TObject _instance;
        private int _disposed;

        /// <summary>
        /// 接管指定 HALCON 对象的所有权。
        /// </summary>
        public HalconObjectGuard(TObject instance)
        {
            _instance = instance ?? throw new ArgumentNullException(nameof(instance));
        }

        /// <summary>
        /// 获取当前受守卫管理的 HALCON 对象；若已释放或已移交所有权则抛出异常。
        /// </summary>
        public TObject Value
        {
            get
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    throw new ObjectDisposedException(nameof(HalconObjectGuard<TObject>));
                }

                TObject current = Volatile.Read(ref _instance);
                if (current == null)
                {
                    if (Volatile.Read(ref _disposed) != 0)
                    {
                        throw new ObjectDisposedException(nameof(HalconObjectGuard<TObject>));
                    }

                    throw new InvalidOperationException("HALCON 对象所有权已移交，当前守卫不再持有实例。");
                }

                return current;
            }
        }

        /// <summary>
        /// 指示当前守卫是否仍持有有效实例。
        /// </summary>
        public bool HasValue => Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _instance) != null;

        /// <summary>
        /// 将所有权移交给调用方，调用后本守卫不再负责释放该对象。
        /// </summary>
        public TObject ReleaseOwnership()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(HalconObjectGuard<TObject>));
            }

            TObject released = Interlocked.Exchange(ref _instance, null);
            if (released == null)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    throw new ObjectDisposedException(nameof(HalconObjectGuard<TObject>));
                }

                throw new InvalidOperationException("HALCON 对象所有权已被移交。");
            }

            return released;
        }

        /// <summary>以原子状态切换终止所有权并至多释放一次。释放异常记录到诊断跟踪，避免覆盖检测异常。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            TObject owned = Interlocked.Exchange(ref _instance, null);
            try
            {
                owned?.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("释放 HALCON 对象 {0} 失败，禁止重复释放。{1}", typeof(TObject).Name, ex);
            }
        }
    }

    /// <summary>
    /// HALCON 18.11 原生运行时（Vision.dll）探针与基础对象创建辅助。
    /// </summary>
    public static class HalconRuntimeProbe
    {
        /// <summary>
        /// 创建一张指定尺寸的 8 位常量灰度图，并由 <see cref="HalconObjectGuard{TObject}"/> 托管所有权。
        /// 用于验证 x64 进程中 Visiondotnet.dll 与 Vision.dll 加载是否正常。
        /// </summary>
        public static OperationResult<HalconObjectGuard<HImage>> CreateTestByteImage(int widthPx, int heightPx)
        {
            if (widthPx <= 0 || heightPx <= 0)
            {
                return OperationResult<HalconObjectGuard<HImage>>.Fail(
                    OperationFailureKind.ValidationError,
                    "HALCON_INVALID_SIZE",
                    $"图像尺寸必须为正整数，当前为 {widthPx}x{heightPx}。");
            }

            HImage image = null;
            try
            {
                HalconRuntime.EnsureInitialized();
                image = new HImage("byte", widthPx, heightPx);
                HalconObjectGuard<HImage> guard = new HalconObjectGuard<HImage>(image);
                image = null;
                return OperationResult<HalconObjectGuard<HImage>>.Ok(guard);
            }
            catch (Exception ex)
            {
                image?.Dispose();
                return OperationResult<HalconObjectGuard<HImage>>.Fail(
                    OperationFailureKind.AlgorithmFailed,
                    "HALCON_CREATE_IMAGE_FAILED",
                    $"创建 HALCON 测试图像失败：{ex.Message}");
            }
        }
    }
}
