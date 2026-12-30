using System;
using System.Collections.Generic;

namespace Veyora.Flow
{
    /// <summary>
    /// 会话级可变变量表，从工程文档 <see cref="VariableTable"/> 深克隆，绝不回写或污染原工程对象。
    /// 所有读写均在实例锁内完成，可安全供同一流程内的异步续体访问。
    /// </summary>
    public sealed class RuntimeVariableTable
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, double> _numbers = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _integers = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _flags = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _text = new Dictionary<string, string>(StringComparer.Ordinal);

        private RuntimeVariableTable()
        {
        }

        /// <summary>
        /// 从工程变量表深克隆一份独立运行期变量表；传入 null 时返回空表。
        /// </summary>
        public static RuntimeVariableTable CloneFrom(VariableTable persisted)
        {
            var table = new RuntimeVariableTable();
            if (persisted == null)
            {
                return table;
            }

            if (persisted.Numbers != null)
            {
                foreach (KeyValuePair<string, double> pair in persisted.Numbers)
                {
                    table._numbers[pair.Key] = pair.Value;
                }
            }

            if (persisted.Integers != null)
            {
                foreach (KeyValuePair<string, long> pair in persisted.Integers)
                {
                    table._integers[pair.Key] = pair.Value;
                }
            }

            if (persisted.Flags != null)
            {
                foreach (KeyValuePair<string, bool> pair in persisted.Flags)
                {
                    table._flags[pair.Key] = pair.Value;
                }
            }

            if (persisted.Text != null)
            {
                foreach (KeyValuePair<string, string> pair in persisted.Text)
                {
                    table._text[pair.Key] = pair.Value;
                }
            }

            return table;
        }

        /// <summary>
        /// 读取浮点变量。
        /// </summary>
        public bool TryGetNumber(string key, out double value)
        {
            value = 0.0;
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            lock (_sync)
            {
                return _numbers.TryGetValue(key, out value);
            }
        }

        /// <summary>
        /// 写入浮点变量；拒绝 NaN 与 Infinity，避免非有限值污染下游比较与公式计算。
        /// </summary>
        public void SetNumber(string key, double value)
        {
            RequireKey(key);
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "变量值必须是有限数。");
            }

            lock (_sync)
            {
                _numbers[key] = value;
                _integers.Remove(key);
                _flags.Remove(key);
                _text.Remove(key);
            }
        }

        /// <summary>
        /// 读取整数变量。
        /// </summary>
        public bool TryGetInteger(string key, out long value)
        {
            value = 0L;
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            lock (_sync)
            {
                return _integers.TryGetValue(key, out value);
            }
        }

        /// <summary>
        /// 写入整数变量。
        /// </summary>
        public void SetInteger(string key, long value)
        {
            RequireKey(key);
            lock (_sync)
            {
                _integers[key] = value;
                _numbers.Remove(key);
                _flags.Remove(key);
                _text.Remove(key);
            }
        }

        /// <summary>
        /// 读取布尔变量。
        /// </summary>
        public bool TryGetFlag(string key, out bool value)
        {
            value = false;
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            lock (_sync)
            {
                return _flags.TryGetValue(key, out value);
            }
        }

        /// <summary>
        /// 写入布尔变量。
        /// </summary>
        public void SetFlag(string key, bool value)
        {
            RequireKey(key);
            lock (_sync)
            {
                _flags[key] = value;
                _numbers.Remove(key);
                _integers.Remove(key);
                _text.Remove(key);
            }
        }

        /// <summary>
        /// 读取文本变量。
        /// </summary>
        public bool TryGetText(string key, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            lock (_sync)
            {
                return _text.TryGetValue(key, out value);
            }
        }

        /// <summary>
        /// 写入文本变量。
        /// </summary>
        public void SetText(string key, string value)
        {
            RequireKey(key);
            lock (_sync)
            {
                _text[key] = value;
                _numbers.Remove(key);
                _integers.Remove(key);
                _flags.Remove(key);
            }
        }

        private static void RequireKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("变量名不能为空。", nameof(key));
            }
        }
    }
}
