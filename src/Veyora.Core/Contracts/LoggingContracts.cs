using System;
using System.Collections.Generic;
using System.Threading;

namespace Veyora.Core.Contracts
{
    /// <summary>
    /// 结构化日志条目（不可变值载体）。
    /// </summary>
    public sealed class LogEntry
    {
        /// <summary>
        /// 初始化日志条目。
        /// </summary>
        /// <param name="timestampUtc">记录时间（UTC）。</param>
        /// <param name="level">日志级别。</param>
        /// <param name="category">来源分类（如节点类型名）。</param>
        /// <param name="message">日志正文。</param>
        /// <param name="sessionId">流程会话标识（可选）。</param>
        /// <param name="nodeName">流程节点名（可选）。</param>
        /// <param name="exception">关联异常（可选）。</param>
        public LogEntry(
            DateTimeOffset timestampUtc,
            VeyoraLogLevel level,
            string category,
            string message,
            string sessionId = null,
            string nodeName = null,
            Exception exception = null)
        {
            TimestampUtc = timestampUtc;
            Level = level;
            Category = category ?? string.Empty;
            Message = message ?? string.Empty;
            SessionId = sessionId;
            NodeName = nodeName;
            Exception = exception;
        }

        /// <summary>
        /// 记录时间（UTC）。
        /// </summary>
        public DateTimeOffset TimestampUtc { get; }

        /// <summary>
        /// 日志级别。
        /// </summary>
        public VeyoraLogLevel Level { get; }

        /// <summary>
        /// 来源分类。
        /// </summary>
        public string Category { get; }

        /// <summary>
        /// 日志正文。
        /// </summary>
        public string Message { get; }

        /// <summary>
        /// 流程会话标识；未绑定上下文时为 null。
        /// </summary>
        public string SessionId { get; }

        /// <summary>
        /// 流程节点名；未绑定上下文时为 null。
        /// </summary>
        public string NodeName { get; }

        /// <summary>
        /// 关联异常；无异常时为 null。
        /// </summary>
        public Exception Exception { get; }
    }

    /// <summary>
    /// 日志落点契约。实现方应自行保证线程安全，且不得向调用方抛出异常。
    /// </summary>
    public interface ILogSink
    {
        /// <summary>
        /// 写入一条日志。
        /// </summary>
        void Write(LogEntry entry);
    }

    /// <summary>
    /// 可注入时钟契约，用于日志时间戳与超时逻辑的可测试化。
    /// </summary>
    public interface IClock
    {
        /// <summary>
        /// 当前 UTC 时间。
        /// </summary>
        DateTimeOffset UtcNow { get; }

        /// <summary>
        /// 当前本地时间。
        /// </summary>
        DateTime LocalNow { get; }
    }

    /// <summary>
    /// 系统时钟实现；实例无状态，可安全共享。
    /// </summary>
    public sealed class SystemClock : IClock
    {
        /// <summary>
        /// 只读无状态共享实例。
        /// </summary>
        public static SystemClock Instance { get; } = new SystemClock();

        /// <inheritdoc />
        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

        /// <inheritdoc />
        public DateTime LocalNow => DateTime.Now;
    }

    /// <summary>
    /// 实例级结构化日志器，支持节点上下文作用域；零静态状态。
    /// </summary>
    public sealed class StructuredVeyoraLogger : IVeyoraLogger
    {
        private readonly SinkPipeline _pipeline;
        private readonly string _category;
        private readonly string _sessionId;
        private readonly string _nodeName;

        /// <summary>
        /// 初始化结构化日志器。
        /// </summary>
        /// <param name="minLevel">最低输出级别。</param>
        /// <param name="sinks">日志落点集合，至少可包含多个；单个落点异常不会中断主流程。</param>
        /// <param name="clock">时钟；为 null 时使用 <see cref="SystemClock.Instance"/>。</param>
        public StructuredVeyoraLogger(VeyoraLogLevel minLevel, IEnumerable<ILogSink> sinks, IClock clock = null)
        {
            _pipeline = new SinkPipeline(minLevel, sinks, clock);
            _category = string.Empty;
            _sessionId = null;
            _nodeName = null;
        }

        private StructuredVeyoraLogger(SinkPipeline pipeline, string category, string sessionId, string nodeName)
        {
            _pipeline = pipeline;
            _category = category ?? string.Empty;
            _sessionId = sessionId;
            _nodeName = nodeName;
        }

        /// <summary>
        /// 当前实例及其派生上下文累计观察到的日志落点异常次数，便于诊断落点故障而不影响主流程。
        /// </summary>
        public int SinkFailureCount => _pipeline.SinkFailureCount;

        /// <summary>
        /// 创建带节点上下文作用域的子日志器；未提供的字段继承父作用域。
        /// </summary>
        public IVeyoraLogger ForContext(string category, string sessionId = null, string nodeName = null)
        {
            return new StructuredVeyoraLogger(
                _pipeline,
                string.IsNullOrWhiteSpace(category) ? _category : category,
                sessionId ?? _sessionId,
                nodeName ?? _nodeName);
        }

        /// <inheritdoc />
        public bool IsEnabled(VeyoraLogLevel level)
        {
            return _pipeline.IsEnabled(level);
        }

        /// <inheritdoc />
        public void Log(VeyoraLogLevel level, string message, Exception exception = null)
        {
            if (!_pipeline.IsEnabled(level))
            {
                return;
            }

            _pipeline.Write(level, _category, _sessionId, _nodeName, message, exception);
        }

        /// <summary>
        /// 根日志器与所有上下文子日志器共享的落点管线与故障计数。
        /// </summary>
        private sealed class SinkPipeline
        {
            private readonly ILogSink[] _sinks;
            private readonly IClock _clock;
            private readonly VeyoraLogLevel _minLevel;
            private int _sinkFailureCount;

            public SinkPipeline(VeyoraLogLevel minLevel, IEnumerable<ILogSink> sinks, IClock clock)
            {
                if (sinks == null)
                {
                    throw new ArgumentNullException(nameof(sinks));
                }

                List<ILogSink> collected = new List<ILogSink>();
                foreach (ILogSink sink in sinks)
                {
                    if (sink == null)
                    {
                        throw new ArgumentException("日志落点集合不得包含 null 元素。", nameof(sinks));
                    }

                    collected.Add(sink);
                }

                _sinks = collected.ToArray();
                _clock = clock ?? SystemClock.Instance;
                _minLevel = minLevel;
            }

            public int SinkFailureCount => Volatile.Read(ref _sinkFailureCount);

            public bool IsEnabled(VeyoraLogLevel level)
            {
                return level >= _minLevel;
            }

            public void Write(
                VeyoraLogLevel level,
                string category,
                string sessionId,
                string nodeName,
                string message,
                Exception exception)
            {
                LogEntry entry = new LogEntry(_clock.UtcNow, level, category, message, sessionId, nodeName, exception);
                foreach (ILogSink sink in _sinks)
                {
                    try
                    {
                        sink.Write(entry);
                    }
                    catch (Exception)
                    {
                        // 单个落点故障不得中断业务主流程或影响其他落点；故障次数可通过 SinkFailureCount 诊断。
                        Interlocked.Increment(ref _sinkFailureCount);
                    }
                }
            }
        }
    }

    /// <summary>
    /// 只读无状态空日志器，供无日志需求的测试与默认注入使用。
    /// </summary>
    public sealed class NullVeyoraLogger : IVeyoraLogger
    {
        /// <summary>
        /// 只读无状态共享实例。
        /// </summary>
        public static NullVeyoraLogger Instance { get; } = new NullVeyoraLogger();

        /// <inheritdoc />
        public bool IsEnabled(VeyoraLogLevel level)
        {
            return false;
        }

        /// <inheritdoc />
        public void Log(VeyoraLogLevel level, string message, Exception exception = null)
        {
        }
    }
}
