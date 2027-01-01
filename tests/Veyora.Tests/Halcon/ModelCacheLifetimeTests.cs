using System;
using System.IO;
using System.Threading.Tasks;

using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Halcon;
using Veyora.Tests.Flow;

namespace Veyora.Tests.Halcon
{
    [TestClass]
    public sealed class ModelCacheLifetimeTests
    {
        private const MatchingModelKind Kind = MatchingModelKind.Shape;

        private static string ModelPath => Path.Combine(FlowTestKit.BaselineDirectory,
            "migrated-rvproj", "models", "6418-demo-0-1.shm");

        [TestMethod]
        public void ReplaceAtSamePath_RequiresExplicitRefresh()
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".shm");
            try
            {
                File.Copy(ModelPath, path);
                using (var cache = new HalconModelCache())
                {
                    var old = cache.Borrow(path, Kind).Value;
                    File.Delete(path);
                    Assert.AreSame(old, cache.Borrow(path, Kind).Value);
                    Assert.IsTrue(cache.Invalidate(path));
                    Assert.IsFalse(cache.Invalidate(path));
                    Assert.IsFalse(cache.Borrow(path, Kind).IsSuccess);
                    File.Copy(ModelPath, path);
                    Assert.AreNotSame(old, cache.Borrow(path, Kind).Value);
                    Assert.IsTrue(old.IsInitialized());
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod, Timeout(15000)]
        public async Task ConcurrentRefresh_IsolatesGenerationsAndOtherPaths()
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".shm");
            try
            {
                File.Copy(ModelPath, path);
                using (var cache = new HalconModelCache())
                using (var other = cache.Rent(ModelPath, Kind).Value)
                using (var first = cache.Rent(path, Kind).Value)
                using (var second = cache.Rent(path, Kind).Value)
                {
                    var old = (HShapeModel)first.Value;
                    Assert.AreSame(old, second.Value);
                    old.GetShapeModelOrigin(out double row, out double column);
                    await Task.Run(() =>
                    {
                        using (var replacement = new MatchingService().LoadModel(ModelPath, Kind).Value)
                        {
                            var shape = (HShapeModel)replacement.Value;
                            shape.SetShapeModelOrigin(row + 3, column + 5);
                            shape.WriteShapeModel(path);
                        }

                        Assert.IsTrue(cache.Invalidate(path.ToUpperInvariant()));
                    });

                    using (var current = cache.Rent(path, Kind).Value)
                    using (var unchanged = cache.Rent(ModelPath, Kind).Value)
                    {
                        Assert.AreSame(other.Value, unchanged.Value);
                        Assert.AreNotSame(old, current.Value);
                        ((HShapeModel)current.Value).GetShapeModelOrigin(out double newRow, out double newColumn);
                        Assert.AreEqual(row + 3, newRow, 1e-6);
                        Assert.AreEqual(column + 5, newColumn, 1e-6);
                        await Task.WhenAll(Task.Run(first.Dispose), Task.Run(first.Dispose));
                        Assert.ThrowsException<ObjectDisposedException>(() => first.Value.IsInitialized());
                        old.GetShapeModelOrigin(out double oldRow, out double oldColumn);
                        Assert.AreEqual(row, oldRow);
                        Assert.AreEqual(column, oldColumn);
                        second.Dispose();
                        Assert.IsFalse(old.IsInitialized());
                        Assert.IsTrue(current.Value.IsInitialized());
                    }
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public void FailedOperation_ReturnsRetiredLeaseAndIdleInvalidationReclaimsImmediately()
        {
            using (var cache = new HalconModelCache())
            {
                var lease = cache.Rent(ModelPath, Kind).Value;
                var handle = lease.Value;
                Assert.ThrowsException<InvalidOperationException>(() =>
                {
                    using (lease)
                    {
                        cache.Invalidate(ModelPath);
                        Assert.IsTrue(handle.IsInitialized());
                        throw new InvalidOperationException("模拟匹配异常");
                    }
                });
                Assert.IsFalse(handle.IsInitialized());
                using (var next = cache.Rent(ModelPath, Kind).Value)
                    handle = next.Value;
                Assert.IsTrue(handle.IsInitialized());
                cache.Invalidate(ModelPath);
                Assert.IsFalse(handle.IsInitialized());
            }
        }

        [TestMethod]
        public void MixedBorrow_CloseBeforeLastReturnDefersRetiredHandle()
        {
            using (var cache = new HalconModelCache())
            {
                var raw = cache.Borrow(ModelPath, Kind).Value;
                using (var lease = cache.Rent(ModelPath, Kind).Value)
                {
                    cache.Invalidate(ModelPath);
                    cache.Dispose();
                    Assert.IsTrue(lease.Value.IsInitialized());
                }

                Assert.IsFalse(raw.IsInitialized());
            }
        }

        [TestMethod, Timeout(15000)]
        public async Task ConcurrentInvalidationAndReturn_DoNotReleaseNextGeneration()
        {
            using (var cache = new HalconModelCache())
            {
                for (int i = 0; i < 20; i++)
                {
                    using (var lease = cache.Rent(ModelPath, Kind).Value)
                    {
                        var old = lease.Value;
                        await Task.WhenAll(Task.Run(lease.Dispose), Task.Run(() =>
                        {
                            Assert.IsTrue(cache.Invalidate(ModelPath));
                            using (var next = cache.Rent(ModelPath, Kind).Value)
                                Assert.AreNotSame(old, next.Value);
                        }));
                        Assert.IsFalse(old.IsInitialized());
                        using (var current = cache.Rent(ModelPath, Kind).Value)
                            Assert.IsTrue(current.Value.IsInitialized());
                    }
                }
            }
        }

        [TestMethod]
        public void MixedBorrow_PinsOnlyItsGenerationUntilCloseAndOutstandingLeaseSurvivesClose()
        {
            using (var cache = new HalconModelCache())
            using (var first = cache.Rent(ModelPath, Kind).Value)
            {
                var raw = cache.Borrow(ModelPath, Kind).Value;
                Assert.AreSame(raw, first.Value);
                cache.Invalidate(ModelPath);
                first.Dispose();
                Assert.IsTrue(raw.IsInitialized());
                using (var active = cache.Rent(ModelPath, Kind).Value)
                {
                    var current = active.Value;
                    Assert.AreNotSame(raw, current);
                    cache.Dispose();
                    cache.Dispose();
                    Assert.IsFalse(raw.IsInitialized());
                    Assert.IsTrue(current.IsInitialized());
                    Assert.IsFalse(cache.Rent(ModelPath, Kind).IsSuccess);
                    active.Dispose();
                    active.Dispose();
                    Assert.IsFalse(current.IsInitialized());
                }
            }
        }
    }
}
