using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Veyora.Flow
{
    /// <summary>
    /// 单次运行的只读参数覆盖表，彻底取代旧架构篡改上游模块字段的做法。
    /// 构造时深拷贝输入字典，调用方后续修改原始字典不会影响已创建实例。
    /// </summary>
    public sealed class FlowRunOverrides
    {
        private static readonly IReadOnlyDictionary<string, object> EmptyValues =
            new ReadOnlyDictionary<string, object>(new Dictionary<string, object>(StringComparer.Ordinal));

        private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> EmptyNodeOverrides =
            new ReadOnlyDictionary<string, IReadOnlyDictionary<string, object>>(
                new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal));

        /// <summary>
        /// 无任何覆盖的共享只读实例。
        /// </summary>
        public static FlowRunOverrides Empty { get; } = new FlowRunOverrides(null, null);

        private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> _nodeParameterOverrides;
        private readonly IReadOnlyDictionary<string, object> _ambientValues;

        /// <summary>
        /// 创建不可变的运行期覆盖表。
        /// </summary>
        /// <param name="nodeParameterOverrides">按节点名分组的参数覆盖；为 null 时视为空。</param>
        /// <param name="ambientValues">环境级只读值（如单孔目标钉色、有效阈值快照）；为 null 时视为空。</param>
        public FlowRunOverrides(
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> nodeParameterOverrides = null,
            IReadOnlyDictionary<string, object> ambientValues = null)
        {
            _nodeParameterOverrides = CopyNodeOverrides(nodeParameterOverrides);
            _ambientValues = CopyAmbientValues(ambientValues);
        }

        /// <summary>
        /// 按节点名分组的只读参数覆盖表。
        /// </summary>
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> NodeParameterOverrides
        {
            get { return _nodeParameterOverrides; }
        }

        /// <summary>
        /// 环境级只读值表。
        /// </summary>
        public IReadOnlyDictionary<string, object> AmbientValues
        {
            get { return _ambientValues; }
        }

        /// <summary>
        /// 尝试读取指定节点的覆盖参数并按目标类型转换；未命中或类型不可转换时返回 false。
        /// </summary>
        public bool TryGetNodeOverride<T>(string nodeName, string key, out T value)
        {
            value = default(T);
            object raw;
            if (!TryGetNodeOverrideRaw(nodeName, key, out raw))
            {
                return false;
            }

            return FlowValueConversion.TryConvert(raw, out value);
        }

        /// <summary>
        /// 尝试读取环境级值并按目标类型转换。
        /// </summary>
        public bool TryGetAmbientValue<T>(string key, out T value)
        {
            value = default(T);
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            object raw;
            if (!_ambientValues.TryGetValue(key, out raw))
            {
                return false;
            }

            return FlowValueConversion.TryConvert(raw, out value);
        }

        /// <summary>
        /// 读取原始覆盖对象，供参数绑定器在转换前做类型判定与错误诊断。
        /// </summary>
        internal bool TryGetNodeOverrideRaw(string nodeName, string key, out object value)
        {
            value = null;
            if (string.IsNullOrEmpty(nodeName) || string.IsNullOrEmpty(key))
            {
                return false;
            }

            IReadOnlyDictionary<string, object> nodeOverrides;
            if (!_nodeParameterOverrides.TryGetValue(nodeName, out nodeOverrides))
            {
                return false;
            }

            return nodeOverrides.TryGetValue(key, out value);
        }

        private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> CopyNodeOverrides(
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, object>> source)
        {
            if (source == null || source.Count == 0)
            {
                return EmptyNodeOverrides;
            }

            var copy = new Dictionary<string, IReadOnlyDictionary<string, object>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, IReadOnlyDictionary<string, object>> pair in source)
            {
                if (string.IsNullOrEmpty(pair.Key))
                {
                    throw new ArgumentException("节点覆盖参数表不得包含空节点名。", nameof(source));
                }

                var inner = new Dictionary<string, object>(StringComparer.Ordinal);
                if (pair.Value != null)
                {
                    foreach (KeyValuePair<string, object> item in pair.Value)
                    {
                        if (string.IsNullOrEmpty(item.Key))
                        {
                            throw new ArgumentException("节点 " + pair.Key + " 的覆盖参数键不能为空。", nameof(source));
                        }

                        inner[item.Key] = item.Value;
                    }
                }

                copy[pair.Key] = new ReadOnlyDictionary<string, object>(inner);
            }

            return new ReadOnlyDictionary<string, IReadOnlyDictionary<string, object>>(copy);
        }

        private static IReadOnlyDictionary<string, object> CopyAmbientValues(IReadOnlyDictionary<string, object> source)
        {
            if (source == null || source.Count == 0)
            {
                return EmptyValues;
            }

            var copy = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> pair in source)
            {
                if (string.IsNullOrEmpty(pair.Key))
                {
                    throw new ArgumentException("环境覆盖值键不能为空。", nameof(source));
                }

                copy[pair.Key] = pair.Value;
            }

            return new ReadOnlyDictionary<string, object>(copy);
        }
    }
}
