using System;
using System.Threading;

using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Halcon;

namespace Veyora.Tests
{
    /// <summary>
    /// HALCON 18.11 (Visiondotnet.dll + x64 Vision.dll) 运行时与 WPF 控件 STA 烟雾测试。
    /// </summary>
    [TestClass]
    public sealed class HalconRuntimeSmokeTests
    {
        [TestMethod]
        public void GuardRemainsDisposedWhenNativeCleanupFails()
        {
            var resource = new FailingObject();
            var guard = new HalconObjectGuard<FailingObject>(resource);
            guard.Dispose();
            Assert.IsFalse(guard.HasValue);
            Assert.ThrowsException<ObjectDisposedException>(() => guard.ReleaseOwnership());
            Assert.ThrowsException<ObjectDisposedException>(() => { var value = guard.Value; });
            guard.Dispose();
            Assert.AreEqual(1, resource.Attempts);
        }

        private sealed class FailingObject : HObject
        {
            public int Attempts { get; private set; }

            public override void Dispose()
            {
                Attempts++;
                base.Dispose();
                throw new InvalidOperationException("模拟释放失败");
            }
        }

        [TestMethod]
        public void Process_RunsAs64Bit_MatchingHalconNativeRuntime()
        {
            Assert.IsTrue(Environment.Is64BitProcess, "测试宿主必须以 x64 运行以匹配 64 位 HALCON Vision.dll。");
        }

        [TestMethod]
        public void HalconImage_CreateAndDisposeThroughGuard_Succeeds()
        {
            OperationResult<HalconObjectGuard<HImage>> result = HalconRuntimeProbe.CreateTestByteImage(64, 48);

            Assert.IsTrue(result.IsSuccess, result.Message);
            Assert.IsNotNull(result.Value);

            using (HalconObjectGuard<HImage> guard = result.Value)
            {
                Assert.IsTrue(guard.HasValue);
                guard.Value.GetImageSize(out int widthPx, out int heightPx);

                Assert.AreEqual(64, widthPx);
                Assert.AreEqual(48, heightPx);
            }
        }

        [TestMethod]
        public void HSmartWindowControlWpf_CreateOnStaThread_Succeeds()
        {
            Exception caught = null;
            bool created = false;

            Thread staThread = new Thread(() =>
            {
                try
                {
                    HSmartWindowControlWPF control = new HSmartWindowControlWPF();
                    created = control != null;
                }
                catch (Exception ex)
                {
                    caught = ex;
                }
            });

            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            bool exited = staThread.Join(TimeSpan.FromSeconds(10));

            Assert.IsTrue(exited, "STA 线程创建 HSmartWindowControlWPF 超时。");
            Assert.IsNull(caught, caught?.ToString());
            Assert.IsTrue(created, "未能成功实例化 HSmartWindowControlWPF。");
        }
    }
}
