using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Halcon;

namespace Veyora.Tests
{
    /// <summary>
    /// 测试程序集级初始化：在锁前/锁后并发图片解码线程启动前完成 HALCON 运行时一次性初始化
    /// （与产线端 App 启动预热同口径），避免 Visiondotnet 首次并发进入 CreateProcedure 时的原生崩溃与死锁。
    /// </summary>
    [TestClass]
    public sealed class TestAssemblySetup
    {
        /// <summary>测试程序集启动前执行一次 HALCON 运行时单线程预热。</summary>
        [AssemblyInitialize]
        public static void Initialize(TestContext context)
        {
            HalconRuntime.EnsureInitialized();
        }
    }
}
