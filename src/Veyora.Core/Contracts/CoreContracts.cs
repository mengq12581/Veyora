using System;
using System.Threading;
using System.Threading.Tasks;

namespace Veyora.Core.Contracts
{
    /// <summary>
    /// 日志级别定义。
    /// </summary>
    public enum VeyoraLogLevel
    {
        Trace = 0,
        Debug = 1,
        Info = 2,
        Warn = 3,
        Error = 4
    }

    /// <summary>
    /// 平台统一日志抽象，支持级别守卫以避开高频路径下的字符串拼接开销。
    /// </summary>
    public interface IVeyoraLogger
    {
        /// <summary>
        /// 指示当前是否启用了指定日志级别。
        /// </summary>
        bool IsEnabled(VeyoraLogLevel level);

        /// <summary>
        /// 写入一条日志记录。
        /// </summary>
        void Log(VeyoraLogLevel level, string message, Exception exception = null);
    }

    /// <summary>
    /// 统一配置读写契约（严禁使用 BinaryFormatter，由实现层采用显式版本化文本格式）。
    /// </summary>
    public interface IConfigurationStore
    {
        /// <summary>
        /// 异步读取指定键对应的配置对象。
        /// </summary>
        Task<OperationResult<TConfig>> LoadAsync<TConfig>(string key, CancellationToken ct)
            where TConfig : class;

        /// <summary>
        /// 异步保存指定键对应的配置对象。
        /// </summary>
        Task<OperationResult> SaveAsync<TConfig>(string key, TConfig config, CancellationToken ct)
            where TConfig : class;
    }
}
