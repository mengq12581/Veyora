using System;
using System.Collections.Generic;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core.Contracts;

namespace Veyora.Tests.Core
{
    /// <summary>
    /// 验证结构化日志器、Sink 异常隔离、上下文作用域与可注入时钟。
    /// </summary>
    [TestClass]
    public sealed class LoggingTests
    {
        [TestMethod]
        public void StructuredLogger_FiltersEntriesBelowMinLevel()
        {
            RecordingSink sink = new RecordingSink();
            StructuredVeyoraLogger logger = new StructuredVeyoraLogger(VeyoraLogLevel.Warn, new ILogSink[] { sink }, new FixedClock());

            logger.Log(VeyoraLogLevel.Trace, "trace");
            logger.Log(VeyoraLogLevel.Debug, "debug");
            logger.Log(VeyoraLogLevel.Info, "info");
            logger.Log(VeyoraLogLevel.Warn, "warn");
            logger.Log(VeyoraLogLevel.Error, "error");

            Assert.IsFalse(logger.IsEnabled(VeyoraLogLevel.Info));
            Assert.IsTrue(logger.IsEnabled(VeyoraLogLevel.Warn));
            Assert.AreEqual(2, sink.Entries.Count);
            Assert.AreEqual("warn", sink.Entries[0].Message);
            Assert.AreEqual("error", sink.Entries[1].Message);
        }

        [TestMethod]
        public void StructuredLogger_UsesInjectedClockTimestamp()
        {
            DateTimeOffset fixedUtc = new DateTimeOffset(2026, 12, 30, 12, 34, 56, TimeSpan.Zero);
            RecordingSink sink = new RecordingSink();
            StructuredVeyoraLogger logger = new StructuredVeyoraLogger(
                VeyoraLogLevel.Trace, new ILogSink[] { sink }, new FixedClock(fixedUtc));

            logger.Log(VeyoraLogLevel.Info, "带时间戳");

            Assert.AreEqual(1, sink.Entries.Count);
            Assert.AreEqual(fixedUtc, sink.Entries[0].TimestampUtc);
            Assert.AreEqual("带时间戳", sink.Entries[0].Message);
            Assert.AreEqual(string.Empty, sink.Entries[0].Category);
            Assert.IsNull(sink.Entries[0].SessionId);
            Assert.IsNull(sink.Entries[0].NodeName);
            Assert.IsNull(sink.Entries[0].Exception);
        }

        [TestMethod]
        public void StructuredLogger_ForContext_AttachesCategorySessionAndNode()
        {
            RecordingSink sink = new RecordingSink();
            StructuredVeyoraLogger root = new StructuredVeyoraLogger(
                VeyoraLogLevel.Info, new ILogSink[] { sink }, new FixedClock());
            IVeyoraLogger context = root.ForContext("Matching", "session-001", "匹配0");

            context.Log(VeyoraLogLevel.Info, "找到模板");

            Assert.AreEqual(1, sink.Entries.Count);
            Assert.AreEqual("Matching", sink.Entries[0].Category);
            Assert.AreEqual("session-001", sink.Entries[0].SessionId);
            Assert.AreEqual("匹配0", sink.Entries[0].NodeName);
            Assert.AreEqual("找到模板", sink.Entries[0].Message);
        }

        [TestMethod]
        public void StructuredLogger_ForContext_InheritsParentContextWhenOmitted()
        {
            RecordingSink sink = new RecordingSink();
            StructuredVeyoraLogger root = new StructuredVeyoraLogger(
                VeyoraLogLevel.Info, new ILogSink[] { sink }, new FixedClock());
            StructuredVeyoraLogger parent = (StructuredVeyoraLogger)root.ForContext("Flow", "session-002", "流程0");
            IVeyoraLogger child = parent.ForContext("Child");

            child.Log(VeyoraLogLevel.Info, "子上下文");

            Assert.AreEqual("Child", sink.Entries[0].Category);
            Assert.AreEqual("session-002", sink.Entries[0].SessionId);
            Assert.AreEqual("流程0", sink.Entries[0].NodeName);
        }

        [TestMethod]
        public void StructuredLogger_ForContext_OverridesProvidedContextValues()
        {
            RecordingSink sink = new RecordingSink();
            StructuredVeyoraLogger root = new StructuredVeyoraLogger(
                VeyoraLogLevel.Info, new ILogSink[] { sink }, new FixedClock());
            StructuredVeyoraLogger parent = (StructuredVeyoraLogger)root.ForContext("Flow", "session-002", "流程0");
            IVeyoraLogger child = parent.ForContext("Measure", "session-003", "测圆1");

            child.Log(VeyoraLogLevel.Warn, "覆盖上下文");

            Assert.AreEqual("Measure", sink.Entries[0].Category);
            Assert.AreEqual("session-003", sink.Entries[0].SessionId);
            Assert.AreEqual("测圆1", sink.Entries[0].NodeName);
        }

        [TestMethod]
        public void StructuredLogger_ForContext_WithNullCategoryInheritsParentCategory()
        {
            RecordingSink sink = new RecordingSink();
            StructuredVeyoraLogger root = new StructuredVeyoraLogger(
                VeyoraLogLevel.Info, new ILogSink[] { sink }, new FixedClock());
            StructuredVeyoraLogger parent = (StructuredVeyoraLogger)root.ForContext("Parent");
            IVeyoraLogger child = parent.ForContext(null, "session-x");

            child.Log(VeyoraLogLevel.Info, "继承分类");

            Assert.AreEqual("Parent", sink.Entries[0].Category);
            Assert.AreEqual("session-x", sink.Entries[0].SessionId);
        }

        [TestMethod]
        public void StructuredLogger_InstancesAreIsolatedFromEachOther()
        {
            RecordingSink sinkA = new RecordingSink();
            RecordingSink sinkB = new RecordingSink();
            StructuredVeyoraLogger loggerA = new StructuredVeyoraLogger(
                VeyoraLogLevel.Info, new ILogSink[] { sinkA }, new FixedClock());
            StructuredVeyoraLogger loggerB = new StructuredVeyoraLogger(
                VeyoraLogLevel.Error, new ILogSink[] { sinkB }, new FixedClock());

            loggerA.Log(VeyoraLogLevel.Info, "仅 A");
            loggerB.Log(VeyoraLogLevel.Info, "低于 B 的级别");
            loggerA.ForContext("A").Log(VeyoraLogLevel.Error, "A 上下文");

            Assert.AreEqual(2, sinkA.Entries.Count);
            Assert.AreEqual(0, sinkB.Entries.Count);
            Assert.IsTrue(loggerB.IsEnabled(VeyoraLogLevel.Error));
            Assert.IsFalse(loggerA.IsEnabled(VeyoraLogLevel.Trace));
        }

        [TestMethod]
        public void StructuredLogger_FansOutToAllSinks()
        {
            RecordingSink first = new RecordingSink();
            RecordingSink second = new RecordingSink();
            StructuredVeyoraLogger logger = new StructuredVeyoraLogger(
                VeyoraLogLevel.Info, new ILogSink[] { first, second }, new FixedClock());

            logger.Log(VeyoraLogLevel.Info, "广播消息");

            Assert.AreEqual(1, first.Entries.Count);
            Assert.AreEqual(1, second.Entries.Count);
            Assert.AreEqual("广播消息", first.Entries[0].Message);
            Assert.AreEqual("广播消息", second.Entries[0].Message);
        }

        [TestMethod]
        public void StructuredLogger_IsolatesThrowingSinkAndContinues()
        {
            RecordingSink healthy = new RecordingSink();
            StructuredVeyoraLogger logger = new StructuredVeyoraLogger(
                VeyoraLogLevel.Info, new ILogSink[] { new ThrowingSink(), healthy }, new FixedClock());

            logger.Log(VeyoraLogLevel.Info, "第一条");
            logger.ForContext("Flow").Log(VeyoraLogLevel.Error, "第二条");

            Assert.AreEqual(2, healthy.Entries.Count);
            Assert.AreEqual("第一条", healthy.Entries[0].Message);
            Assert.AreEqual("第二条", healthy.Entries[1].Message);
            Assert.AreEqual("Flow", healthy.Entries[1].Category);
            Assert.AreEqual(2, logger.SinkFailureCount);
        }

        [TestMethod]
        public void StructuredLogger_DisabledLevelSkipsClockAndSinks()
        {
            RecordingSink sink = new RecordingSink();
            CountingClock clock = new CountingClock();
            StructuredVeyoraLogger logger = new StructuredVeyoraLogger(
                VeyoraLogLevel.Error, new ILogSink[] { sink }, clock);

            logger.Log(VeyoraLogLevel.Info, "被过滤");

            Assert.AreEqual(0, sink.Entries.Count);
            Assert.AreEqual(0, clock.UtcNowReads);
        }

        [TestMethod]
        public void StructuredLogger_PreservesExceptionReference()
        {
            RecordingSink sink = new RecordingSink();
            StructuredVeyoraLogger logger = new StructuredVeyoraLogger(
                VeyoraLogLevel.Info, new ILogSink[] { sink }, new FixedClock());
            InvalidOperationException error = new InvalidOperationException("算子异常");

            logger.Log(VeyoraLogLevel.Error, "执行失败", error);

            Assert.AreSame(error, sink.Entries[0].Exception);
            Assert.AreEqual(VeyoraLogLevel.Error, sink.Entries[0].Level);
        }

        [TestMethod]
        public void StructuredLogger_RejectsNullSinksOrNullElements()
        {
            Assert.ThrowsException<ArgumentNullException>(
                () => new StructuredVeyoraLogger(VeyoraLogLevel.Info, null));
            Assert.ThrowsException<ArgumentException>(
                () => new StructuredVeyoraLogger(VeyoraLogLevel.Info, new ILogSink[] { null }));
        }

        [TestMethod]
        public void StructuredLogger_DefaultsToSystemClockWhenClockOmitted()
        {
            RecordingSink sink = new RecordingSink();
            StructuredVeyoraLogger logger = new StructuredVeyoraLogger(
                VeyoraLogLevel.Info, new ILogSink[] { sink });
            DateTimeOffset before = DateTimeOffset.UtcNow;

            logger.Log(VeyoraLogLevel.Info, "系统时钟");

            DateTimeOffset after = DateTimeOffset.UtcNow;
            Assert.IsTrue(sink.Entries[0].TimestampUtc >= before);
            Assert.IsTrue(sink.Entries[0].TimestampUtc <= after);
        }

        [TestMethod]
        public void NullLogger_IsDisabledForAllLevelsAndLogIsNoOp()
        {
            NullVeyoraLogger logger = NullVeyoraLogger.Instance;

            Assert.AreSame(logger, NullVeyoraLogger.Instance);
            foreach (VeyoraLogLevel level in Enum.GetValues(typeof(VeyoraLogLevel)))
            {
                Assert.IsFalse(logger.IsEnabled(level));
            }

            logger.Log(VeyoraLogLevel.Error, "不会抛出", new InvalidOperationException("忽略"));
            new NullVeyoraLogger().Log(VeyoraLogLevel.Info, "实例调用同样安全");
        }

        [TestMethod]
        public void SystemClock_ReportsUtcAndLocalTime()
        {
            SystemClock clock = SystemClock.Instance;
            DateTimeOffset beforeUtc = DateTimeOffset.UtcNow;
            DateTime local = DateTime.Now;

            DateTimeOffset utc = clock.UtcNow;
            DateTime localNow = clock.LocalNow;

            Assert.IsTrue(utc >= beforeUtc);
            Assert.IsTrue(utc.Offset == TimeSpan.Zero);
            Assert.IsTrue(Math.Abs((localNow - local).TotalSeconds) < 10.0);
            Assert.IsTrue(Math.Abs((utc.LocalDateTime - localNow).TotalSeconds) < 10.0);
        }

        [TestMethod]
        public void LogEntry_NormalizesNullCategoryAndMessage()
        {
            DateTimeOffset timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

            LogEntry entry = new LogEntry(timestamp, VeyoraLogLevel.Debug, null, null);

            Assert.AreEqual(timestamp, entry.TimestampUtc);
            Assert.AreEqual(VeyoraLogLevel.Debug, entry.Level);
            Assert.AreEqual(string.Empty, entry.Category);
            Assert.AreEqual(string.Empty, entry.Message);
            Assert.IsNull(entry.SessionId);
            Assert.IsNull(entry.NodeName);
            Assert.IsNull(entry.Exception);
        }

        private sealed class RecordingSink : ILogSink
        {
            public List<LogEntry> Entries { get; } = new List<LogEntry>();

            public void Write(LogEntry entry)
            {
                Entries.Add(entry);
            }
        }

        private sealed class ThrowingSink : ILogSink
        {
            public void Write(LogEntry entry)
            {
                throw new InvalidOperationException("模拟日志 Sink 故障");
            }
        }

        private sealed class FixedClock : IClock
        {
            public FixedClock()
                : this(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero))
            {
            }

            public FixedClock(DateTimeOffset utcNow)
            {
                UtcNow = utcNow;
            }

            public DateTimeOffset UtcNow { get; }

            public DateTime LocalNow => UtcNow.LocalDateTime;
        }

        private sealed class CountingClock : IClock
        {
            public int UtcNowReads { get; private set; }

            public DateTimeOffset UtcNow
            {
                get
                {
                    UtcNowReads++;
                    return new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);
                }
            }

            public DateTime LocalNow => DateTime.Now;
        }
    }
}
