using System;
using System.Collections.Generic;
using System.Globalization;

namespace Veyora.Flow
{
    /// <summary>
    /// 会话级强类型数据总线：按 (NodeName, PortName) 存储节点输出，支持链接与变量解析，
    /// 并在新一轮开始或会话销毁时按 LIFO 释放 <c>takeOwnership=true</c> 的非托管资源。
    /// </summary>
    public sealed class TypedDataBus : IDisposable
    {
        private readonly object _sync = new object();
        private readonly Dictionary<BusKey, BusEntry> _entries = new Dictionary<BusKey, BusEntry>();
        private readonly List<IDisposable> _owned = new List<IDisposable>();
        private Dictionary<string, string> _nodeAliases;
        private bool _disposed;

        /// <summary>
        /// 当前会话绑定的变量表；供链接解析识别变量引用。
        /// </summary>
        public RuntimeVariableTable Variables { get; set; }

        /// <summary>
        /// 绑定流程节点身份别名：显示名、节点 ID 与 <c>@ID</c> 统一归一化到规范运行时键（ID 优先，legacy 回退显示名）。
        /// 每轮执行开始前由执行器重新绑定，避免改名或复制后旧键残留。
        /// </summary>
        public void BindNodeIdentities(NodeIdentitySnapshot snapshot)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ProjectNode node in snapshot.Nodes)
            {
                if (node == null)
                {
                    continue;
                }

                string canonical = snapshot.GetRuntimeKey(node);
                AddAlias(aliases, node.Name, canonical);
                if (!string.IsNullOrEmpty(node.Id))
                {
                    AddAlias(aliases, node.Id, canonical);
                    AddAlias(aliases, NodeIds.ReferencePrefix + node.Id, canonical);
                }
            }

            lock (_sync)
            {
                _nodeAliases = aliases;
            }
        }

        private static void AddAlias(Dictionary<string, string> aliases, string alias, string canonical)
        {
            if (string.IsNullOrEmpty(alias) || string.IsNullOrEmpty(canonical))
            {
                return;
            }

            string existing;
            if (aliases.TryGetValue(alias, out existing) && !string.Equals(existing, canonical, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("NODE_ALIAS_CONFLICT: 节点身份别名冲突：" + alias);
            }

            aliases[alias] = canonical;
        }

        private string ResolveNodeKeyLocked(string key)
        {
            if (string.IsNullOrEmpty(key) || _nodeAliases == null)
            {
                return key;
            }

            string canonical;
            return _nodeAliases.TryGetValue(key, out canonical) ? canonical : key;
        }

        /// <summary>
        /// 写入节点端口值。若同一键此前保存了由总线接管的可释放对象，则先释放旧对象避免泄漏。
        /// </summary>
        public void Set<T>(string nodeName, string portName, T value, bool takeOwnership = false)
        {
            RequireKeyPart(nodeName, nameof(nodeName));
            RequireKeyPart(portName, nameof(portName));

            IDisposable replacedOwned = null;
            lock (_sync)
            {
                ThrowIfDisposed();
                BusKey key = new BusKey(ResolveNodeKeyLocked(nodeName), portName);
                BusEntry existing;
                if (_entries.TryGetValue(key, out existing) && existing.Owned)
                {
                    IDisposable existingDisposable = existing.Value as IDisposable;
                    if (existingDisposable != null)
                    {
                        replacedOwned = existingDisposable;
                    }
                }

                bool owned = takeOwnership && value is IDisposable;
                _entries[key] = new BusEntry(value, owned);

                if (owned)
                {
                    IDisposable resource = (IDisposable)(object)value;
                    if (!ContainsOwnedLocked(resource))
                    {
                        _owned.Add(resource);
                    }
                }

                if (replacedOwned != null && IsOwnedStillReferencedLocked(replacedOwned))
                {
                    replacedOwned = null;
                }
                else if (replacedOwned != null)
                {
                    RemoveOwnedReferenceLocked(replacedOwned);
                }
            }

            if (replacedOwned != null)
            {
                replacedOwned.Dispose();
            }
        }

        /// <summary>
        /// 返回指定节点当前已发布到总线的全部端口名（按 <c>StringComparer.Ordinal</c> 升序）。
        /// 供属性检查器与工具目录一致性回归使用，不返回端口值也不改变所有权。
        /// </summary>
        public IReadOnlyList<string> GetPortNames(string nodeName)
        {
            var names = new List<string>();
            if (string.IsNullOrEmpty(nodeName))
            {
                return names.AsReadOnly();
            }

            lock (_sync)
            {
                ThrowIfDisposed();
                string canonical = ResolveNodeKeyLocked(nodeName);
                foreach (BusKey key in _entries.Keys)
                {
                    if (string.Equals(key.NodeName, canonical, StringComparison.Ordinal))
                    {
                        names.Add(key.PortName);
                    }
                }
            }

            names.Sort(StringComparer.Ordinal);
            return names.AsReadOnly();
        }

        /// <summary>
        /// 节点执行前强制清空该节点全部端口，防止失败后残留上一轮或半途输出；被接管资源一并释放。
        /// </summary>
        public void ClearNode(string nodeName)
        {
            RequireKeyPart(nodeName, nameof(nodeName));

            List<IDisposable> toDispose = null;
            lock (_sync)
            {
                ThrowIfDisposed();
                string canonical = ResolveNodeKeyLocked(nodeName);

                List<BusKey> keys = null;
                foreach (BusKey key in _entries.Keys)
                {
                    if (string.Equals(key.NodeName, canonical, StringComparison.Ordinal))
                    {
                        if (keys == null)
                        {
                            keys = new List<BusKey>();
                        }

                        keys.Add(key);
                    }
                }

                if (keys == null)
                {
                    return;
                }

                foreach (BusKey key in keys)
                {
                    _entries.Remove(key);
                }

                for (int i = _owned.Count - 1; i >= 0; i--)
                {
                    IDisposable resource = _owned[i];
                    if (!IsOwnedStillReferencedLocked(resource))
                    {
                        _owned.RemoveAt(i);
                        if (toDispose == null)
                        {
                            toDispose = new List<IDisposable>();
                        }

                        toDispose.Add(resource);
                    }
                }
            }

            if (toDispose != null)
            {
                DisposeAll(toDispose);
            }
        }

        /// <summary>
        /// 按强类型读取节点端口值；类型不完全匹配时返回 false。
        /// </summary>
        public bool TryGet<T>(string nodeName, string portName, out T value)
        {
            value = default(T);
            object raw;
            if (!TryGetRaw(nodeName, portName, out raw))
            {
                return false;
            }

            if (raw == null)
            {
                return !typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) != null;
            }

            if (raw is T)
            {
                value = (T)raw;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 解析链接表达式：支持 "模块名:端口名"、变量引用（"$变量名" 或直接变量名）与数值/文本类型转换。
        /// </summary>
        public bool TryResolveLink<T>(string linkExpression, out T value)
        {
            value = default(T);
            if (string.IsNullOrWhiteSpace(linkExpression))
            {
                return false;
            }

            string expression = linkExpression.Trim();
            int colon = expression.IndexOf(':');
            if (colon > 0)
            {
                string nodeName = expression.Substring(0, colon).Trim();
                string portName = expression.Substring(colon + 1).Trim();
                if (nodeName.Length == 0 || portName.Length == 0)
                {
                    return false;
                }

                object raw;
                if (!TryGetRaw(nodeName, portName, out raw))
                {
                    return false;
                }

                return FlowValueConversion.TryConvert(raw, out value);
            }

            string variableKey = expression.StartsWith("$", StringComparison.Ordinal)
                ? expression.Substring(1).Trim()
                : expression;
            if (variableKey.Length == 0)
            {
                return false;
            }

            RuntimeVariableTable variables = Variables;
            if (variables == null)
            {
                return false;
            }

            return TryResolveVariable(variables, variableKey, out value);
        }

        /// <summary>
        /// 解析数字字面量、链接或变量引用为原始 IEEE 754 double；拒绝 NaN 与 Infinity，
        /// 数值比较严禁经格式化文本中转。
        /// </summary>
        public bool TryResolveNumber(string expressionOrLiteral, out double value)
        {
            value = 0.0;
            if (string.IsNullOrWhiteSpace(expressionOrLiteral))
            {
                return false;
            }

            string expression = expressionOrLiteral.Trim();
            double literal;
            if (double.TryParse(expression, NumberStyles.Float, CultureInfo.InvariantCulture, out literal))
            {
                if (double.IsNaN(literal) || double.IsInfinity(literal))
                {
                    return false;
                }

                value = literal;
                return true;
            }

            double resolved;
            if (TryResolveLink(expression, out resolved))
            {
                if (double.IsNaN(resolved) || double.IsInfinity(resolved))
                {
                    return false;
                }

                value = resolved;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 释放本轮所有由总线接管的可释放对象（按接管顺序的逆序 LIFO）并清空端口字典。
        /// </summary>
        public void ResetCycle()
        {
            lock (_sync)
            {
                ThrowIfDisposed();
            }

            ResetCore();
        }

        /// <summary>
        /// 释放总线及其全部接管资源；可重复调用。
        /// </summary>
        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _nodeAliases = null;
            }

            ResetCore();
        }

        private void ResetCore()
        {
            List<IDisposable> toDispose;
            lock (_sync)
            {
                _entries.Clear();
                toDispose = new List<IDisposable>(_owned);
                _owned.Clear();
            }

            if (toDispose.Count > 0)
            {
                toDispose.Reverse();
                DisposeAll(toDispose);
            }
        }

        private static void DisposeAll(List<IDisposable> resources)
        {
            List<Exception> failures = null;
            foreach (IDisposable resource in resources)
            {
                try
                {
                    resource.Dispose();
                }
                catch (Exception ex)
                {
                    if (failures == null)
                    {
                        failures = new List<Exception>();
                    }

                    failures.Add(ex);
                }
            }

            if (failures != null)
            {
                throw new AggregateException("数据总线释放接管资源时发生异常。", failures);
            }
        }

        private bool TryGetRaw(string nodeName, string portName, out object value)
        {
            value = null;
            if (string.IsNullOrEmpty(nodeName) || string.IsNullOrEmpty(portName))
            {
                return false;
            }

            lock (_sync)
            {
                if (_disposed)
                {
                    return false;
                }

                BusEntry entry;
                if (!_entries.TryGetValue(new BusKey(ResolveNodeKeyLocked(nodeName), portName), out entry))
                {
                    return false;
                }

                value = entry.Value;
                return true;
            }
        }

        private static bool TryResolveVariable<T>(RuntimeVariableTable variables, string key, out T value)
        {
            value = default(T);
            Type target = typeof(T);

            if (target == typeof(double))
            {
                double number;
                if (variables.TryGetNumber(key, out number) && !double.IsNaN(number) && !double.IsInfinity(number))
                {
                    value = (T)(object)number;
                    return true;
                }

                long integer;
                if (variables.TryGetInteger(key, out integer))
                {
                    value = (T)(object)(double)integer;
                    return true;
                }

                return false;
            }

            if (target == typeof(string))
            {
                string text;
                if (variables.TryGetText(key, out text))
                {
                    value = (T)(object)text;
                    return true;
                }

                double number;
                if (variables.TryGetNumber(key, out number) && !double.IsNaN(number) && !double.IsInfinity(number))
                {
                    value = (T)(object)number.ToString("G17", CultureInfo.InvariantCulture);
                    return true;
                }

                long integer;
                if (variables.TryGetInteger(key, out integer))
                {
                    value = (T)(object)integer.ToString(CultureInfo.InvariantCulture);
                    return true;
                }

                bool flag;
                if (variables.TryGetFlag(key, out flag))
                {
                    value = (T)(object)(flag ? "true" : "false");
                    return true;
                }

                return false;
            }

            if (target == typeof(bool))
            {
                bool flag;
                if (variables.TryGetFlag(key, out flag))
                {
                    value = (T)(object)flag;
                    return true;
                }

                return false;
            }

            if (target == typeof(long))
            {
                long integer;
                if (variables.TryGetInteger(key, out integer))
                {
                    value = (T)(object)integer;
                    return true;
                }

                return false;
            }

            if (target == typeof(int))
            {
                long integer;
                if (variables.TryGetInteger(key, out integer) && integer >= int.MinValue && integer <= int.MaxValue)
                {
                    value = (T)(object)(int)integer;
                    return true;
                }

                return false;
            }

            if (target == typeof(object))
            {
                object found;
                if (variables.TryGetText(key, out string text))
                {
                    found = text;
                }
                else if (variables.TryGetNumber(key, out double number))
                {
                    found = number;
                }
                else if (variables.TryGetInteger(key, out long integer))
                {
                    found = integer;
                }
                else if (variables.TryGetFlag(key, out bool flag))
                {
                    found = flag;
                }
                else
                {
                    return false;
                }

                value = (T)found;
                return true;
            }

            return false;
        }

        private bool ContainsOwnedLocked(IDisposable resource)
        {
            for (int i = 0; i < _owned.Count; i++)
            {
                if (ReferenceEquals(_owned[i], resource))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsOwnedStillReferencedLocked(IDisposable resource)
        {
            foreach (BusEntry entry in _entries.Values)
            {
                if (entry.Owned && ReferenceEquals(entry.Value, resource))
                {
                    return true;
                }
            }

            return false;
        }

        private void RemoveOwnedReferenceLocked(IDisposable resource)
        {
            for (int i = _owned.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(_owned[i], resource))
                {
                    _owned.RemoveAt(i);
                }
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(TypedDataBus));
            }
        }

        private static void RequireKeyPart(string value, string paramName)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("节点名与端口名均不能为空。", paramName);
            }
        }

        private struct BusKey : IEquatable<BusKey>
        {
            public BusKey(string nodeName, string portName)
            {
                NodeName = nodeName;
                PortName = portName;
            }

            public string NodeName { get; }

            public string PortName { get; }

            public bool Equals(BusKey other)
            {
                return string.Equals(NodeName, other.NodeName, StringComparison.Ordinal)
                    && string.Equals(PortName, other.PortName, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is BusKey && Equals((BusKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int nodeHash = NodeName == null ? 0 : StringComparer.Ordinal.GetHashCode(NodeName);
                    int portHash = PortName == null ? 0 : StringComparer.Ordinal.GetHashCode(PortName);
                    return (nodeHash * 397) ^ portHash;
                }
            }
        }

        private struct BusEntry
        {
            public BusEntry(object value, bool owned)
            {
                Value = value;
                Owned = owned;
            }

            public object Value { get; }

            public bool Owned { get; }
        }
    }
}
