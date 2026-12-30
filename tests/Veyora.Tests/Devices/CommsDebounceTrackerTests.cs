using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Devices.Comms;

namespace Veyora.Tests.Devices
{
    /// <summary>
    /// 通信去抖跟踪器：注入时钟的固定窗口判定，零线程休眠。
    /// </summary>
    [TestClass]
    public sealed class CommsDebounceTrackerTests
    {
        [TestMethod]
        public void ShouldAccept_EnforcesFixedWindowWithoutExtendingOnDuplicates()
        {
            MutableClock clock = new MutableClock();
            CommsDebounceTracker tracker = new CommsDebounceTracker(100, clock);

            Assert.IsTrue(tracker.ShouldAccept("ERR-01"));
            Assert.IsTrue(tracker.IsWithinWindow("ERR-01"));

            clock.Advance(60);
            Assert.IsFalse(tracker.ShouldAccept("ERR-01"));
            Assert.IsTrue(tracker.IsWithinWindow("ERR-01"));

            // 重复事件不延长窗口：距首次接受满 100ms 即再次接受。
            clock.Advance(40);
            Assert.IsFalse(tracker.IsWithinWindow("ERR-01"));
            Assert.IsTrue(tracker.ShouldAccept("ERR-01"));

            clock.Advance(60);
            Assert.IsFalse(tracker.ShouldAccept("ERR-01"));
            clock.Advance(40);
            Assert.IsTrue(tracker.ShouldAccept("ERR-01"));
        }

        [TestMethod]
        public void KeysAreTrackedIndependently_AndResetAndClearWork()
        {
            MutableClock clock = new MutableClock();
            CommsDebounceTracker tracker = new CommsDebounceTracker(100, clock);

            Assert.IsTrue(tracker.ShouldAccept("A"));
            Assert.IsTrue(tracker.ShouldAccept("B"));
            Assert.AreEqual(2, tracker.TrackedKeyCount);

            Assert.IsTrue(tracker.Reset("A"));
            Assert.IsFalse(tracker.Reset("A"));
            Assert.AreEqual(1, tracker.TrackedKeyCount);

            // A 已重置可立即接受；B 仍在窗口内被抑制。
            Assert.IsTrue(tracker.ShouldAccept("A"));
            Assert.IsFalse(tracker.ShouldAccept("B"));

            tracker.Clear();
            Assert.AreEqual(0, tracker.TrackedKeyCount);
            Assert.IsFalse(tracker.IsWithinWindow("B"));
            Assert.IsTrue(tracker.ShouldAccept("B"));
        }

        [TestMethod]
        public void ZeroWindow_AlwaysAcceptsAtSameTimestamp()
        {
            MutableClock clock = new MutableClock();
            CommsDebounceTracker tracker = new CommsDebounceTracker(0, clock);

            Assert.IsTrue(tracker.ShouldAccept("X"));
            Assert.IsTrue(tracker.ShouldAccept("X"));
            Assert.IsFalse(tracker.IsWithinWindow("X"));
        }

        [TestMethod]
        public void ClockMovingBackwards_IsTreatedAsWithinWindow()
        {
            MutableClock clock = new MutableClock();
            CommsDebounceTracker tracker = new CommsDebounceTracker(100, clock);

            Assert.IsTrue(tracker.ShouldAccept("K"));
            clock.Advance(-50);
            Assert.IsTrue(tracker.IsWithinWindow("K"));
            Assert.IsFalse(tracker.ShouldAccept("K"));
        }

        [TestMethod]
        public void InvalidArguments_Throw()
        {
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CommsDebounceTracker(-1));
            CommsDebounceTracker tracker = new CommsDebounceTracker(100, new MutableClock());
            Assert.ThrowsException<ArgumentNullException>(() => tracker.ShouldAccept(null));
            Assert.ThrowsException<ArgumentException>(() => tracker.ShouldAccept("  "));
            Assert.ThrowsException<ArgumentNullException>(() => tracker.IsWithinWindow(null));
            Assert.ThrowsException<ArgumentNullException>(() => tracker.Reset(null));
        }
    }
}
