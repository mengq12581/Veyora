using System;
using System.Runtime.InteropServices;

using HalconDotNet;

namespace Veyora.Halcon
{
    /// <summary>
    /// HALCON 18.11 运行时的进程级初始化闸门。
    /// Visiondotnet 的 <c>HalconAPI.CreateProcedure</c> 在进程首次调用时不是线程安全的：
    /// 多个线程同时首次进入 HALCON 原生层（例如锁前/锁后两个解码线程同时 <c>new HImage(path)</c>，
    /// 或界面线程与解码线程同时首次渲染）可能触发访问冲突、堆损坏或原生死锁。
    /// 所有 HALCON 入口在触碰原生对象前先经本闸门完成一次单线程预热初始化，初始化完成后仍可并发执行。
    /// </summary>
    public static class HalconRuntime
    {
        private static readonly object InitLock = new object();
        private static volatile bool _initialized;

        /// <summary>
        /// 确保当前进程已完成 HALCON 运行时一次性初始化；可并发调用，首次仅由单个线程执行预热。
        /// </summary>
        public static void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }

            lock (InitLock)
            {
                if (_initialized)
                {
                    return;
                }

                Warmup();
                _initialized = true;
            }
        }

        private static void Warmup()
        {
            // 与产线端 App 启动预热同口径：单线程创建 1×1 8 位内存图并立即释放，完成程序表初始化。
            byte[] data = new byte[1];
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            HImage image = null;
            try
            {
                image = new HImage("byte", 1, 1, pin.AddrOfPinnedObject());
            }
            finally
            {
                image?.Dispose();
                pin.Free();
            }
        }
    }
}
