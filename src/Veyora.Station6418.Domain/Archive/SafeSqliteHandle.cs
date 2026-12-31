using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

using Microsoft.Win32.SafeHandles;

namespace Veyora.Station6418.Domain.Archive
{
    /// <summary>
    /// Windows 内置 <c>winsqlite3.dll</c> 的安全连接句柄封装。
    /// 每次查询 / 写入使用独立短连接，统一设置 2500ms 忙等待，并支持通过
    /// <see cref="RegisterInterrupt"/> 在取消令牌触发时中断正在执行的 SQL。
    /// </summary>
    public sealed class SafeSqliteHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        /// <summary>忙等待上限（毫秒）；与旧版追溯索引口径一致。</summary>
        public const int DefaultBusyTimeoutMs = 2500;

        private const int SqliteOk = 0;
        private const int SqliteBusy = 5;
        private const int SqliteLocked = 6;
        private const int SqliteInterrupt = 9;
        private const int SqliteRow = 100;
        private const int SqliteDone = 101;
        private const int SqliteTransient = -1;

        private SafeSqliteHandle()
            : base(true)
        {
        }

        /// <summary>
        /// 打开指定 SQLite 数据库文件并设置忙等待超时。
        /// </summary>
        public static SafeSqliteHandle Open(string databasePath)
        {
            return Open(databasePath, DefaultBusyTimeoutMs);
        }

        /// <summary>
        /// 以指定忙等待超时打开 SQLite 数据库文件；打开失败时释放句柄并抛出带上下文的 <see cref="IOException"/>。
        /// </summary>
        public static SafeSqliteHandle Open(string databasePath, int busyTimeoutMs)
        {
            if (string.IsNullOrWhiteSpace(databasePath))
            {
                throw new ArgumentException("SQLite 数据库路径不能为空。", nameof(databasePath));
            }

            IntPtr raw;
            int rc = Native.sqlite3_open16(databasePath, out raw);
            if (rc != SqliteOk)
            {
                string detail = raw == IntPtr.Zero ? string.Empty : ReadError(raw);
                if (raw != IntPtr.Zero)
                {
                    Native.sqlite3_close(raw);
                }

                throw new IOException("历史索引打开失败 " + rc + " " + detail);
            }

            SafeSqliteHandle handle = new SafeSqliteHandle();
            handle.SetHandle(raw);
            int timeoutRc = Native.sqlite3_busy_timeout(raw, busyTimeoutMs);
            if (timeoutRc != SqliteOk)
            {
                string detail = ReadError(raw);
                handle.Dispose();
                throw new IOException("历史索引设置忙等待失败 " + timeoutRc + " " + detail);
            }

            return handle;
        }

        /// <summary>
        /// 注册取消回调：令牌触发时调用 <c>sqlite3_interrupt</c> 中断当前连接上的执行。
        /// 调用方必须在使用连接期间持有并释放返回的注册对象，确保连接关闭后不再被中断。
        /// </summary>
        public CancellationTokenRegistration RegisterInterrupt(CancellationToken ct)
        {
            if (!ct.CanBeCanceled)
            {
                return default(CancellationTokenRegistration);
            }

            return ct.Register(() =>
            {
                bool added = false;
                try
                {
                    DangerousAddRef(ref added);
                    if (added && !IsInvalid && !IsClosed)
                    {
                        Native.sqlite3_interrupt(handle);
                    }
                }
                catch (ObjectDisposedException)
                {
                    // 连接已关闭后到达的取消回调无需再中断；由释放顺序保证不访问已回收句柄。
                }
                finally
                {
                    if (added)
                    {
                        DangerousRelease();
                    }
                }
            });
        }

        /// <summary>执行不返回结果集的语句（建表、建索引、插入）。</summary>
        internal void ExecuteNonQuery(string sql, CancellationToken ct, params object[] arguments)
        {
            EnsureOpen();
            ct.ThrowIfCancellationRequested();
            using (SqliteStatement statement = Prepare(sql, ct))
            {
                Bind(statement, arguments);
                int rc;
                do
                {
                    rc = Native.sqlite3_step(statement.Handle);
                }
                while (rc == SqliteRow);

                if (rc == SqliteDone)
                {
                    return;
                }

                if (rc == SqliteInterrupt || ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException("SQLite 操作已取消。", ct);
                }

                throw CreateError(rc);
            }
        }

        /// <summary>执行查询；每行回调前检查取消令牌。</summary>
        internal void ExecuteQuery(string sql, CancellationToken ct, Action<SqliteStatement> onRow, params object[] arguments)
        {
            EnsureOpen();
            ct.ThrowIfCancellationRequested();
            using (SqliteStatement statement = Prepare(sql, ct))
            {
                Bind(statement, arguments);
                int rc;
                while ((rc = Native.sqlite3_step(statement.Handle)) == SqliteRow)
                {
                    ct.ThrowIfCancellationRequested();
                    onRow(statement);
                }

                if (rc == SqliteDone)
                {
                    return;
                }

                if (rc == SqliteInterrupt || ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException("SQLite 操作已取消。", ct);
                }

                throw CreateError(rc);
            }
        }

        /// <summary>释放 SQLite 连接。</summary>
        protected override bool ReleaseHandle()
        {
            return Native.sqlite3_close(handle) == SqliteOk;
        }

        private static void Bind(SqliteStatement statement, object[] arguments)
        {
            if (arguments == null)
            {
                return;
            }

            for (int i = 0; i < arguments.Length; i++)
            {
                int index = i + 1;
                if (arguments[i] is int)
                {
                    Check(Native.sqlite3_bind_int(statement.Handle, index, (int)arguments[i]), statement.Owner, "绑定整型参数失败");
                }
                else
                {
                    string text = arguments[i] == null ? string.Empty : arguments[i].ToString();
                    Check(Native.sqlite3_bind_text16(statement.Handle, index, text, -1, new IntPtr(SqliteTransient)), statement.Owner, "绑定文本参数失败");
                }
            }
        }

        private void EnsureOpen()
        {
            if (IsClosed || IsInvalid)
            {
                throw new ObjectDisposedException(nameof(SafeSqliteHandle), "SQLite 连接已关闭。");
            }
        }

        private SqliteStatement Prepare(string sql, CancellationToken ct)
        {
            EnsureOpen();
            IntPtr stmt;
            int rc = Native.sqlite3_prepare16_v2(handle, sql, -1, out stmt, IntPtr.Zero);
            if (rc != SqliteOk)
            {
                if (rc == SqliteInterrupt || ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException("SQLite 操作已取消。", ct);
                }

                throw CreateError(rc);
            }

            if (stmt == IntPtr.Zero)
            {
                throw new IOException("历史索引 SQL 解析失败：语句为空。");
            }

            return new SqliteStatement(this, stmt);
        }

        private IOException CreateError(int code)
        {
            string detail = ReadError(handle);
            if (code == SqliteBusy || code == SqliteLocked)
            {
                return new SqliteBusyException("历史索引忙等待超时 " + code + " " + detail);
            }

            return new IOException("历史索引执行失败 " + code + " " + detail);
        }

        private static string ReadError(IntPtr db)
        {
            if (db == IntPtr.Zero)
            {
                return string.Empty;
            }

            IntPtr message = Native.sqlite3_errmsg16(db);
            return message == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(message) ?? string.Empty;
        }

        private static void Check(int rc, SafeSqliteHandle owner, string context)
        {
            if (rc == SqliteOk)
            {
                return;
            }

            if (rc == SqliteInterrupt)
            {
                throw new OperationCanceledException("SQLite 操作已中断。");
            }

            if (rc == SqliteBusy || rc == SqliteLocked)
            {
                throw new SqliteBusyException("历史索引忙等待超时 " + rc + " " + ReadError(owner.handle));
            }

            throw new IOException(context + " " + rc + " " + ReadError(owner.handle));
        }

        /// <summary>预编译语句包装；退出作用域时必定 finalize。</summary>
        internal sealed class SqliteStatement : IDisposable
        {
            private IntPtr _statement;
            private readonly SafeSqliteHandle _owner;

            internal SqliteStatement(SafeSqliteHandle owner, IntPtr statement)
            {
                _owner = owner;
                _statement = statement;
            }

            internal IntPtr Handle => _statement;

            internal SafeSqliteHandle Owner => _owner;

            /// <summary>读取指定列的 UTF-16 文本；NULL 转为空串。</summary>
            internal string GetText(int column)
            {
                IntPtr text = Native.sqlite3_column_text16(_statement, column);
                return text == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(text) ?? string.Empty;
            }

            public void Dispose()
            {
                if (_statement != IntPtr.Zero)
                {
                    Native.sqlite3_finalize(_statement);
                    _statement = IntPtr.Zero;
                }
            }
        }

        private static class Native
        {
            private const string Library = "winsqlite3.dll";

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            internal static extern int sqlite3_open16(string filename, out IntPtr db);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int sqlite3_close(IntPtr db);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern IntPtr sqlite3_errmsg16(IntPtr db);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            internal static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int byteCount, out IntPtr statement, IntPtr tail);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
            internal static extern int sqlite3_bind_text16(IntPtr statement, int index, string text, int byteCount, IntPtr destructor);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int sqlite3_bind_int(IntPtr statement, int index, int value);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern IntPtr sqlite3_column_text16(IntPtr statement, int column);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int sqlite3_step(IntPtr statement);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int sqlite3_finalize(IntPtr statement);

            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            internal static extern void sqlite3_interrupt(IntPtr db);
        }
    }
}
