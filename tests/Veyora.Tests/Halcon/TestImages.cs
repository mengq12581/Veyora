using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Roi;
using Veyora.Halcon;

namespace Veyora.Tests.Halcon
{
    [TestClass, DoNotParallelize]
    public sealed partial class KernelTests
    {
        [TestMethod]
        public void CleanupContinuesAfterFailure()
        {
            bool called = false;
            var bag = new HalconResourceBag();
            bag.Own(new Callback(() => called = true));
            bag.Own(new Callback(() => throw new InvalidOperationException("模拟释放失败")));
            Assert.ThrowsException<AggregateException>(bag.Dispose);
            Assert.IsTrue(called);
            bag.Dispose();
        }

        [TestMethod]
        public void SnapshotRejectsNegativeScale()
        {
            using (var image = Sample())
                Assert.IsFalse(VisionFrameSnapshot.CreateOwnedCopy(image, "bad", scaleXPxToMm: -1).IsSuccess);
        }

        [TestMethod]
        public void ZeroInnerRadiusIncludesCenter()
        {
            using (var image = Sample())
            using (var crop = Success(_roi.CreateRoi(image, new CreateRoiRequest(new AnnulusRoiShape("a", 100, 100, 0, 20)))).CroppedImage)
            using (var domain = crop.Value.GetDomain())
                Assert.AreEqual(1, domain.TestRegionPoint(20, 20));
        }

        private readonly HalconImageService _images = new HalconImageService();

        private static T Success<T>(OperationResult<T> result)
        {
            Assert.IsTrue(result.IsSuccess, result.Message);
            return result.Value;
        }

        private static void Near(double expected, double actual)
        {
            Assert.IsTrue(Math.Abs(expected - actual) < 1e-6, $"{expected:R} != {actual:R}");
        }

        private static double Pixel(HImage image, int row, int col)
        {
            using (var pixel = image.GetGrayval(row, col))
                return pixel[0].D;
        }

        [TestMethod]
        public void MonoBufferIsCopied()
        {
            var data = new byte[]
            {
                7,
                8,
                9,
                10
            };
            using (var guard = Success(_images.CreateFromMono8Buffer(data, 2, 2)))
            {
                data[0] = 0;
                Near(7, Pixel(guard.Value, 0, 0));
            }
        }

        [TestMethod]
        public void BufferSizeChecked()
        {
            Assert.AreEqual(OperationFailureKind.ValidationError, _images.CreateFromMono8Buffer(new byte[1], 2, 2).FailureKind);
        }

        [TestMethod]
        public void NegativeDimensionsRejected()
        {
            Assert.IsFalse(_images.CreateFromMono8Buffer(new byte[1], -1, -1).IsSuccess);
        }

        [TestMethod]
        public void MissingFileFails()
        {
            Assert.IsFalse(_images.ReadImageFromFile("absent.png").IsSuccess);
        }

        [TestMethod]
        public void NullSnapshotFails()
        {
            Assert.IsFalse(VisionFrameSnapshot.CreateOwnedCopy(null, "test").IsSuccess);
        }

        [TestMethod]
        public void SnapshotSurvivesSource()
        {
            VisionFrameSnapshot copy;
            using (var guard = Success(_images.CreateFromMono8Buffer(new byte[] { 19 }, 1, 1)))
                copy = Success(VisionFrameSnapshot.CreateOwnedCopy(guard.Value, "source"));
            using (copy)
            {
                Assert.AreEqual(1, copy.ChannelCount);
                Near(19, Pixel(copy.Image, 0, 0));
            }

            Assert.ThrowsException<ObjectDisposedException>(() => copy.Image.CountChannels());
        }

        [TestMethod]
        public void BagReleasesLifo()
        {
            var log = new List<int>();
            using (var bag = new HalconResourceBag())
            {
                bag.Own(new Callback(() => log.Add(1)));
                bag.Own(new Callback(() => log.Add(2)));
            }

            CollectionAssert.AreEqual(new[] { 2, 1 }, log);
        }

        private sealed class Callback : IDisposable
        {
            private readonly Action _action;
            public Callback(Action action)
            {
                _action = action;
            }

            public void Dispose() => _action();
        }

        [TestMethod]
        public void ClosedBagRejectsOwnership()
        {
            var bag = new HalconResourceBag();
            bag.Dispose();
            Assert.ThrowsException<ObjectDisposedException>(() => bag.Own(new Callback(() => Assert.Fail())));
        }

        [TestMethod]
        public void HandleCannotBeBorrowedAfterDisposal()
        {
            var guard = new HalconHandleGuard<HHandle>(new HShapeModel());
            guard.Dispose();
            guard.Dispose();
            Assert.ThrowsException<ObjectDisposedException>(() => guard.Value.ToString());
        }

        [TestMethod]
        public void PngRoundTrip()
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Guid.NewGuid() + ".png");
            try
            {
                using (var guard = Success(_images.CreateFromMono8Buffer(new byte[] { 255, 2 }, 2, 1)))
                    Assert.IsTrue(_images.WriteLosslessPng(guard.Value, path).IsSuccess);
                using (var read = Success(_images.ReadImageFromFile(path)))
                    Near(255, Pixel(read.Value, 0, 0));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public void BlankPngPathIsValidationError()
        {
            using (var guard = Success(_images.CreateFromMono8Buffer(new byte[] { 1 }, 1, 1)))
            {
                var result = _images.WriteLosslessPng(guard.Value, "   ");
                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.ValidationError, result.FailureKind);
            }
        }

        private sealed class CountingObject : HObject
        {
            private int _disposeCount;

            public int DisposeCount => Volatile.Read(ref _disposeCount);

            public override void Dispose()
            {
                Interlocked.Increment(ref _disposeCount);
                base.Dispose();
            }
        }

        private sealed class CountingHandle : HHandle
        {
            private int _disposeCount;

            public int DisposeCount => Volatile.Read(ref _disposeCount);

            public override void Dispose()
            {
                Interlocked.Increment(ref _disposeCount);
                base.Dispose();
            }
        }

        [TestMethod]
        public void ObjectGuardConcurrentDisposeDisposesExactlyOnce()
        {
            for (int round = 0; round < 100; round++)
            {
                var target = new CountingObject();
                var guard = new HalconObjectGuard<HObject>(target);
                using (var gate = new ManualResetEventSlim(false))
                {
                    var tasks = new Task[16];
                    for (int i = 0; i < tasks.Length; i++)
                    {
                        tasks[i] = Task.Run(() =>
                        {
                            gate.Wait();
                            guard.Dispose();
                        });
                    }

                    gate.Set();
                    Task.WaitAll(tasks);
                }

                Assert.AreEqual(1, target.DisposeCount);
                Assert.IsFalse(guard.HasValue);
                Assert.ThrowsException<ObjectDisposedException>(() => guard.Value);
            }
        }

        [TestMethod]
        public void ObjectGuardConcurrentReleaseOwnershipAndDisposeNeverDoubleDisposes()
        {
            for (int round = 0; round < 200; round++)
            {
                var target = new CountingObject();
                var guard = new HalconObjectGuard<HObject>(target);
                HObject released = null;
                int releaseWins = 0;
                int expectedRejections = 0;
                using (var gate = new ManualResetEventSlim(false))
                {
                    var releaser = Task.Run(() =>
                    {
                        gate.Wait();
                        try
                        {
                            released = guard.ReleaseOwnership();
                            Interlocked.Increment(ref releaseWins);
                        }
                        catch (ObjectDisposedException)
                        {
                            Interlocked.Increment(ref expectedRejections);
                        }
                        catch (InvalidOperationException)
                        {
                            Interlocked.Increment(ref expectedRejections);
                        }
                    });
                    var disposer = Task.Run(() =>
                    {
                        gate.Wait();
                        guard.Dispose();
                    });

                    gate.Set();
                    Task.WaitAll(releaser, disposer);
                }

                Assert.AreEqual(1, releaseWins + expectedRejections);
                if (releaseWins == 1)
                {
                    Assert.AreSame(target, released);
                    Assert.AreEqual(0, target.DisposeCount);
                    released.Dispose();
                }

                Assert.AreEqual(1, target.DisposeCount);
                Assert.IsFalse(guard.HasValue);
            }
        }

        [TestMethod]
        public void HandleGuardConcurrentDisposeDisposesExactlyOnce()
        {
            for (int round = 0; round < 100; round++)
            {
                var target = new CountingHandle();
                var guard = new HalconHandleGuard<HHandle>(target);
                using (var gate = new ManualResetEventSlim(false))
                {
                    var tasks = new Task[16];
                    for (int i = 0; i < tasks.Length; i++)
                    {
                        tasks[i] = Task.Run(() =>
                        {
                            gate.Wait();
                            guard.Dispose();
                        });
                    }

                    gate.Set();
                    Task.WaitAll(tasks);
                }

                Assert.AreEqual(1, target.DisposeCount);
                Assert.IsFalse(guard.HasValue);
                Assert.ThrowsException<ObjectDisposedException>(() => guard.Value);
            }
        }
    }
}
