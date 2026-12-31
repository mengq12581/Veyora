using System;
using System.IO;

namespace Veyora.Station6418.Domain.Archive
{
    /// <summary>
    /// 历史索引 SQLite 遇到 <c>SQLITE_BUSY</c> / <c>SQLITE_LOCKED</c>（忙等待超时）时抛出的可重试异常。
    /// 继承 <see cref="IOException"/> 以保持既有调用方对 I/O 失败的捕获与错误消息口径。
    /// </summary>
    public sealed class SqliteBusyException : IOException
    {
        /// <summary>
        /// 使用忙等待失败详情初始化异常。
        /// </summary>
        /// <param name="message">包含 SQLite 返回码与错误详情的消息。</param>
        public SqliteBusyException(string message)
            : base(message)
        {
        }
    }
}
